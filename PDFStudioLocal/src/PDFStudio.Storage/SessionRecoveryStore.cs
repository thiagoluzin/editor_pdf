using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;
using PDFStudio.Core;

namespace PDFStudio.Storage;

/// <summary>
/// Registro persistente de uma sessão de edição com alterações ainda não salvas,
/// protegido por SQLite WAL para recuperação após queda abrupta da aplicação.
/// </summary>
public sealed record SessionRecoveryEntry(
    string SessionId,
    string OriginalPath,
    string EditableSourcePath,
    string SnapshotPdfPath,
    int ProcessId,
    bool IsDirty,
    DateTimeOffset UpdatedUtc,
    string? PendingTextJson = null);

/// <summary>
/// Armazém SQLite (modo WAL) de autosave e crash recovery para sessões ativas do
/// <c>PdfDocumentSession</c>. Complementa o <c>PublicationRecovery</c>: enquanto aquele
/// recupera salvamentos interrompidos, este recupera edições em andamento antes do <c>Ctrl+S</c>.
/// </summary>
public sealed class SessionRecoveryStore : IDisposable
{
    private const int SchemaVersion = 2;

    private readonly string _rootDirectory;
    private readonly string _snapshotsDirectory;
    private readonly string _revisionsDirectory;
    private readonly string _databasePath;
    private readonly object _gate = new();
    private SqliteConnection? _connection;
    private bool _disposed;

    public static string DefaultDirectory =>
        Environment.GetEnvironmentVariable("PDFSTUDIO_SESSION_RECOVERY_ROOT")
        ?? Path.Combine(AppPaths.LocalAppDataRoot, "session-recovery");

    public SessionRecoveryStore(string? rootDirectory = null)
    {
        _rootDirectory = Path.GetFullPath(rootDirectory ?? DefaultDirectory);
        _snapshotsDirectory = Path.Combine(_rootDirectory, "snapshots");
        _revisionsDirectory = Path.Combine(_rootDirectory, "snapshot-revisions");
        _databasePath = Path.Combine(_rootDirectory, "sessions.db");
    }

    public string RootDirectory => _rootDirectory;

    /// <summary>
    /// Persiste atomicamente o rascunho de trabalho atual da sessão e registra a intenção
    /// no journal SQLite WAL. Nunca toca no PDF original do usuário.
    /// </summary>
    public void UpsertAutosave(
        string sessionId,
        string originalPath,
        string editableSourcePath,
        string workingRevisionPdfPath,
        bool immutableRevision = false, string? appliedDraft = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(originalPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(editableSourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingRevisionPdfPath);

        if (!File.Exists(workingRevisionPdfPath))
        {
            return;
        }

        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed) return;
            PublishSnapshot(sessionId, originalPath, editableSourcePath, workingRevisionPdfPath, immutableRevision, appliedDraft, null, cancellationToken);
        }
    }

    private void PublishSnapshot(string sessionId, string originalPath, string baseline, string revision, bool immutable,
        string? appliedDraft, string? pendingText, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || sessionId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Identificador inválido de sessão.", nameof(sessionId));
        var conn = EnsureConnection();
        using var tx = conn.BeginTransaction();
        string? previous = RecordedSnapshot(sessionId, tx, dirtyOnly: pendingText is not null);
        if (pendingText is not null && IsManagedSnapshot(sessionId, previous) && File.Exists(previous))
        {
            UpdatePendingText(sessionId, pendingText, conn, tx);
            tx.Commit();
            return;
        }
        if (pendingText is not null && previous is null) previous = RecordedSnapshot(sessionId, tx);
        Directory.CreateDirectory(_revisionsDirectory);
        var snapshotPath = Path.Combine(_revisionsDirectory, $"{Guid.NewGuid():N}.pdf");
        // Switch the snapshot and the matching typing record in one database commit.
        try
        {
            bool originalFile = string.Equals(Path.GetFullPath(revision), Path.GetFullPath(originalPath), StringComparison.OrdinalIgnoreCase);
            if (!immutable || originalFile || !ImmutableRevisionFile.TryLink(revision, snapshotPath))
            {
                using var input = File.OpenRead(revision);
                using var output = new FileStream(snapshotPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                input.CopyTo(output);
                output.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO sessions (session_id, original_path, editable_source_path, snapshot_pdf_path, process_id, is_dirty, updated_utc, pending_text)
                VALUES ($id, $orig, $edit, $snap, $pid, 1, $updated, $pending)
                ON CONFLICT(session_id) DO UPDATE SET
                    original_path = excluded.original_path,
                    editable_source_path = excluded.editable_source_path,
                    snapshot_pdf_path = excluded.snapshot_pdf_path,
                    process_id = excluded.process_id,
                    is_dirty = 1,
                    pending_text = CASE WHEN $pending IS NOT NULL THEN $pending WHEN pending_text = $applied THEN NULL ELSE pending_text END,
                    updated_utc = excluded.updated_utc;
                """;
            cmd.Parameters.AddWithValue("$id", sessionId);
            cmd.Parameters.AddWithValue("$orig", Path.GetFullPath(originalPath));
            cmd.Parameters.AddWithValue("$edit", Path.GetFullPath(baseline));
            cmd.Parameters.AddWithValue("$snap", snapshotPath);
            cmd.Parameters.AddWithValue("$pid", Environment.ProcessId);
            cmd.Parameters.AddWithValue("$applied", (object?)appliedDraft ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$pending", (object?)pendingText ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
        }
        catch { TryDeleteFile(snapshotPath); throw; }
        tx.Commit();
        DeleteRecordedSnapshot(sessionId, previous);
    }

    private static string? RecordedSnapshot(string id, SqliteTransaction tx, bool dirtyOnly = false)
    {
        using var cmd = tx.Connection!.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT snapshot_pdf_path FROM sessions WHERE session_id=$id" + (dirtyOnly ? " AND is_dirty=1" : "");
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>Marca a sessão como limpa em relação ao disco e remove o rascunho de snapshot.</summary>
    public void MarkClean(string sessionId, bool preservePendingText = false, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed)
            {
                return;
            }

            if (!File.Exists(_databasePath))
            {
                return;
            }

            var conn = EnsureConnection();
            using var tx = conn.BeginTransaction();
            var previous = RecordedSnapshot(sessionId, tx);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE sessions SET is_dirty = 0, pending_text = NULL, updated_utc = $updated WHERE session_id = $id" +
                (preservePendingText ? " AND pending_text IS NULL" : "");
            cmd.Parameters.AddWithValue("$id", sessionId);
            cmd.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            bool changed = cmd.ExecuteNonQuery() != 0;
            tx.Commit();
            if (changed) DeleteRecordedSnapshot(sessionId, previous);
        }
    }

    public void SetPendingText(string sessionId, string originalPath, string baselinePath, string? json)
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (json is not null)
                PublishSnapshot(sessionId, originalPath, baselinePath, baselinePath, true, null, json, default);
            else if (File.Exists(_databasePath))
                UpdatePendingText(sessionId, null, EnsureConnection(), null);
        }
    }

    private static void UpdatePendingText(string sessionId, string? json, SqliteConnection conn, SqliteTransaction? tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE sessions SET pending_text = $text, updated_utc = $updated WHERE session_id = $id";
        cmd.Parameters.AddWithValue("$text", (object?)json ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$id", sessionId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Remove completamente a sessão após fechamento normal ou conclusão da recuperação.</summary>
    public void RemoveSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (!File.Exists(_databasePath))
            {
                return;
            }

            var conn = EnsureConnection();
            using var tx = conn.BeginTransaction();
            var previous = RecordedSnapshot(sessionId, tx);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM sessions WHERE session_id = $id;";
            cmd.Parameters.AddWithValue("$id", sessionId);
            cmd.ExecuteNonQuery();
            tx.Commit();
            DeleteRecordedSnapshot(sessionId, previous);
        }
    }

    /// <summary>
    /// Retorna sessões com alterações não salvas deixadas por processos encerrados abruptamente,
    /// ordenadas da mais recente para a mais antiga, podando registros órfãos.
    /// </summary>
    public IReadOnlyList<SessionRecoveryEntry> FindRecoverableSessions(Func<int, bool>? isProcessAlive = null)
    {
        lock (_gate)
        {
            if (_disposed || !File.Exists(_databasePath))
            {
                return [];
            }

            var conn = EnsureConnection();
            var allRows = new List<SessionRecoveryEntry>();
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    SELECT session_id, original_path, editable_source_path, snapshot_pdf_path, process_id, is_dirty, updated_utc, pending_text
                    FROM sessions
                    ORDER BY updated_utc DESC;
                    """;
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var updated = DateTimeOffset.TryParse(
                        reader.GetString(6),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind,
                        out var parsed)
                        ? parsed
                        : DateTimeOffset.MinValue;
                    allRows.Add(new SessionRecoveryEntry(
                        reader.GetString(0),
                        reader.GetString(1),
                        reader.GetString(2),
                        reader.GetString(3),
                        reader.GetInt32(4),
                        reader.GetInt32(5) != 0,
                        updated, reader.IsDBNull(7) ? null : reader.GetString(7)));
                }
            }

            var recoverable = new List<SessionRecoveryEntry>();
            var obsolete = new List<SessionRecoveryEntry>();

            foreach (var row in allRows)
            {
                if (isProcessAlive?.Invoke(row.ProcessId) ?? IsProcessRunning(row.ProcessId, row.UpdatedUtc))
                {
                    continue;
                }

                if (row.IsDirty && IsManagedSnapshot(row.SessionId, row.SnapshotPdfPath) && File.Exists(row.SnapshotPdfPath))
                {
                    recoverable.Add(row);
                }
                else
                {
                    obsolete.Add(row);
                }
            }

            foreach (var row in obsolete)
            {
                using var del = conn.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM sessions WHERE session_id = $id;";
                del.Parameters.AddWithValue("$id", row.SessionId);
                del.ExecuteNonQuery();
            }
            if (Directory.Exists(_revisionsDirectory))
            {
                var referenced = allRows.Select(r => r.SnapshotPdfPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (var file in Directory.EnumerateFiles(_revisionsDirectory, "*.pdf"))
                        if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _) && !referenced.Contains(file))
                            TryDeleteFile(file);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            tx.Commit();
            foreach (var row in obsolete) DeleteRecordedSnapshot(row.SessionId, row.SnapshotPdfPath);

            return recoverable;
        }
    }

    public string CreateRecoveredCopy(SessionRecoveryEntry entry)
    {
        using var input = OpenRecordedSnapshot(entry);
        var directory = Directory.CreateDirectory(Path.Combine(_rootDirectory, "recuperados")).FullName;
        var temporary = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        var name = Path.GetFileNameWithoutExtension(entry.OriginalPath);
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                input.CopyTo(output);
                output.Flush(flushToDisk: true);
            }
            for (int copy = 1; ; copy++)
            {
                var suffix = copy == 1 ? "recuperado" : $"recuperado {copy}";
                var destination = Path.Combine(directory, $"{name} ({suffix}).pdf");
                try { File.Move(temporary, destination); return destination; }
                catch (IOException) when (File.Exists(destination)) { }
            }
        }
        finally { TryDeleteFile(temporary); }
    }

    private FileStream OpenRecordedSnapshot(SessionRecoveryEntry entry)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!IsManagedSnapshot(entry.SessionId, entry.SnapshotPdfPath) || !File.Exists(_databasePath))
                throw new IOException("O arquivo do rascunho não corresponde à sessão.");
            var conn = EnsureConnection();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT COUNT(*) FROM sessions WHERE session_id=$id AND is_dirty=1 AND snapshot_pdf_path=$path AND pending_text IS $draft";
            cmd.Parameters.AddWithValue("$id", entry.SessionId);
            cmd.Parameters.AddWithValue("$path", entry.SnapshotPdfPath);
            cmd.Parameters.AddWithValue("$draft", (object?)entry.PendingTextJson ?? DBNull.Value);
            if ((long)cmd.ExecuteScalar()! != 1)
                throw new IOException("O rascunho mudou. Atualize a lista de sessões para recuperar a edição mais recente.");
            return new FileStream(entry.SnapshotPdfPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }
    }

    private bool IsManagedSnapshot(string sessionId, string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(sessionId)
            || sessionId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        return string.Equals(path, Path.Combine(_snapshotsDirectory, sessionId + ".pdf"), StringComparison.OrdinalIgnoreCase)
            || (string.Equals(Path.GetDirectoryName(path), _revisionsDirectory, StringComparison.OrdinalIgnoreCase)
                && string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)
                && Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _));
    }

    private void DeleteRecordedSnapshot(string sessionId, string? path)
    {
        if (IsManagedSnapshot(sessionId, path)) TryDeleteFile(path!);
    }

    private SqliteConnection EnsureConnection()
    {
        if (_connection is not null)
        {
            return _connection;
        }

        Directory.CreateDirectory(_rootDirectory);
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        };

        var conn = new SqliteConnection(builder.ToString());
        conn.Open();
        Exec(conn, "PRAGMA journal_mode = WAL;");
        Exec(conn, "PRAGMA synchronous = FULL;");
        Exec(conn, "PRAGMA busy_timeout = 5000;");

        using var migration = conn.BeginTransaction();
        using var command = conn.CreateCommand();
        command.Transaction = migration;
        command.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (version > SchemaVersion)
        {
            conn.Dispose();
            throw new InvalidDataException("O registro de rascunhos pertence a uma versão mais recente.");
        }
        if (version < SchemaVersion)
        {
            command.CommandText = version == 0 ?
                """
                CREATE TABLE sessions (
                    session_id TEXT PRIMARY KEY,
                    original_path TEXT NOT NULL,
                    editable_source_path TEXT NOT NULL,
                    snapshot_pdf_path TEXT NOT NULL,
                    process_id INTEGER NOT NULL,
                    is_dirty INTEGER NOT NULL,
                    updated_utc TEXT NOT NULL,
                    pending_text TEXT
                );
                """ : "ALTER TABLE sessions ADD COLUMN pending_text TEXT;";
            command.ExecuteNonQuery();
            command.CommandText = $"PRAGMA user_version = {SchemaVersion};";
            command.ExecuteNonQuery();
        }
        migration.Commit();
        _connection = conn;
        return conn;
    }

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static bool IsProcessRunning(int pid, DateTimeOffset updatedUtc)
    {
        if (pid <= 0)
        {
            return false;
        }

        try
        {
            using var proc = Process.GetProcessById(pid);
            return !proc.HasExited && proc.StartTime.ToUniversalTime() <= updatedUtc.UtcDateTime;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_connection is not null)
            {
                var conn = _connection;
                _connection = null;
                try
                {
                    Exec(conn, "PRAGMA wal_checkpoint(TRUNCATE);");
                }
                catch (SqliteException) { }
                conn.Dispose();
                SqliteConnection.ClearAllPools();
            }
        }
    }
}
