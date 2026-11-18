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
    DateTimeOffset UpdatedUtc);

/// <summary>
/// Armazém SQLite (modo WAL) de autosave e crash recovery para sessões ativas do
/// <c>PdfDocumentSession</c>. Complementa o <c>PublicationRecovery</c>: enquanto aquele
/// recupera salvamentos interrompidos, este recupera edições em andamento antes do <c>Ctrl+S</c>.
/// </summary>
public sealed class SessionRecoveryStore : IDisposable
{
    private const int SchemaVersion = 1;

    private readonly string _rootDirectory;
    private readonly string _snapshotsDirectory;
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
        string workingRevisionPdfPath)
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
            if (_disposed)
            {
                return;
            }

            Directory.CreateDirectory(_snapshotsDirectory);
            var snapshotPath = SnapshotPathFor(sessionId);
            if (!string.Equals(Path.GetFullPath(workingRevisionPdfPath), Path.GetFullPath(snapshotPath), StringComparison.OrdinalIgnoreCase))
            {
                var tempPath = Path.Combine(_snapshotsDirectory, $"{sessionId}.{Guid.NewGuid():N}.tmp");
                File.Copy(workingRevisionPdfPath, tempPath, overwrite: true);
                File.Move(tempPath, snapshotPath, overwrite: true);
            }

            var conn = EnsureConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO sessions (session_id, original_path, editable_source_path, snapshot_pdf_path, process_id, is_dirty, updated_utc)
                VALUES ($id, $orig, $edit, $snap, $pid, 1, $updated)
                ON CONFLICT(session_id) DO UPDATE SET
                    original_path = excluded.original_path,
                    editable_source_path = excluded.editable_source_path,
                    snapshot_pdf_path = excluded.snapshot_pdf_path,
                    process_id = excluded.process_id,
                    is_dirty = 1,
                    updated_utc = excluded.updated_utc;
                """;
            cmd.Parameters.AddWithValue("$id", sessionId);
            cmd.Parameters.AddWithValue("$orig", Path.GetFullPath(originalPath));
            cmd.Parameters.AddWithValue("$edit", Path.GetFullPath(editableSourcePath));
            cmd.Parameters.AddWithValue("$snap", snapshotPath);
            cmd.Parameters.AddWithValue("$pid", Environment.ProcessId);
            cmd.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Marca a sessão como limpa em relação ao disco e remove o rascunho de snapshot.</summary>
    public void MarkClean(string sessionId)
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

            TryDeleteFile(SnapshotPathFor(sessionId));
            if (!File.Exists(_databasePath))
            {
                return;
            }

            var conn = EnsureConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE sessions SET is_dirty = 0, updated_utc = $updated WHERE session_id = $id;";
            cmd.Parameters.AddWithValue("$id", sessionId);
            cmd.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
        }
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

            TryDeleteFile(SnapshotPathFor(sessionId));
            if (!File.Exists(_databasePath))
            {
                return;
            }

            var conn = EnsureConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM sessions WHERE session_id = $id;";
            cmd.Parameters.AddWithValue("$id", sessionId);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Retorna sessões com alterações não salvas deixadas por processos encerrados abruptamente,
    /// ordenadas da mais recente para a mais antiga, podando registros órfãos.
    /// </summary>
    public IReadOnlyList<SessionRecoveryEntry> FindRecoverableSessions(Func<int, bool>? isProcessAlive = null)
    {
        isProcessAlive ??= static pid => pid == Environment.ProcessId || IsProcessRunning(pid);

        lock (_gate)
        {
            if (_disposed || !File.Exists(_databasePath))
            {
                return [];
            }

            var conn = EnsureConnection();
            var allRows = new List<SessionRecoveryEntry>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT session_id, original_path, editable_source_path, snapshot_pdf_path, process_id, is_dirty, updated_utc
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
                        updated));
                }
            }

            var recoverable = new List<SessionRecoveryEntry>();
            var obsoleteIds = new List<string>();

            foreach (var row in allRows)
            {
                if (isProcessAlive(row.ProcessId))
                {
                    continue;
                }

                if (row.IsDirty && File.Exists(row.SnapshotPdfPath))
                {
                    recoverable.Add(row);
                }
                else
                {
                    obsoleteIds.Add(row.SessionId);
                }
            }

            if (obsoleteIds.Count > 0)
            {
                using var tx = conn.BeginTransaction();
                foreach (var id in obsoleteIds)
                {
                    TryDeleteFile(SnapshotPathFor(id));
                    using var del = conn.CreateCommand();
                    del.Transaction = tx;
                    del.CommandText = "DELETE FROM sessions WHERE session_id = $id;";
                    del.Parameters.AddWithValue("$id", id);
                    del.ExecuteNonQuery();
                }
                tx.Commit();
            }

            return recoverable;
        }
    }

    private string SnapshotPathFor(string sessionId) =>
        Path.Combine(_snapshotsDirectory, $"{sessionId}.pdf");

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
        Exec(conn, "PRAGMA synchronous = NORMAL;");
        Exec(conn, "PRAGMA busy_timeout = 5000;");

        if (ReadUserVersion(conn) != SchemaVersion)
        {
            Exec(conn, """
                DROP TABLE IF EXISTS sessions;
                CREATE TABLE sessions (
                    session_id TEXT PRIMARY KEY,
                    original_path TEXT NOT NULL,
                    editable_source_path TEXT NOT NULL,
                    snapshot_pdf_path TEXT NOT NULL,
                    process_id INTEGER NOT NULL,
                    is_dirty INTEGER NOT NULL,
                    updated_utc TEXT NOT NULL
                );
                """);
            Exec(conn, $"PRAGMA user_version = {SchemaVersion};");
        }

        _connection = conn;
        return conn;
    }

    private static int ReadUserVersion(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static bool IsProcessRunning(int pid)
    {
        if (pid <= 0)
        {
            return false;
        }

        try
        {
            using var proc = Process.GetProcessById(pid);
            return !proc.HasExited;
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
