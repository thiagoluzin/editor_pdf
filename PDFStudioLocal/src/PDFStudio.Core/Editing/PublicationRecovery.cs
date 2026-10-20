using System.Security.Cryptography;
using System.Text.Json;

namespace PDFStudio.Core.Editing;

public enum PublicationRecoveryStatus { Completed, Recovered, NeedsAttention, Active }

public sealed record PublicationRecoveryItem(string JournalPath, string? Destination,
    PublicationRecoveryStatus Status, string Message, string? PreservedRevision = null);

internal sealed record PublicationRecord(int Version, string Id, string Destination,
    string Staged, string Backup, string? PreviousSha256, string NewSha256);

/// <summary>
/// Recovery of an already staged save, not autosave of edits in memory. The durable
/// intent precedes the first rename. Existing destinations are never replaced by
/// recovery; ambiguous or changed files and malformed records are preserved.
/// </summary>
public sealed class PublicationRecovery
{
    public static string DefaultDirectory => Environment.GetEnvironmentVariable("PDFSTUDIO_PUBLICATION_JOURNAL_ROOT")
        ?? Path.Combine(AppPaths.LocalAppDataRoot, "publication-recovery");

    public PublicationRecovery(string? directory = null) => DirectoryPath = Path.GetFullPath(directory ?? DefaultDirectory);
    public string DirectoryPath { get; }

    internal FileStream Record(PublicationRecord record)
    {
        Directory.CreateDirectory(DirectoryPath);
        var path = Path.Combine(DirectoryPath, record.Id + ".json");
        var stream = ProtectedPdfPublication.CreateJournal(path);
        try
        {
            JsonSerializer.Serialize(stream, record);
            stream.Flush(flushToDisk: true);
            return stream; // Kept open until publication ends: other instances skip active saves.
        }
        catch { stream.Dispose(); throw; } // A partial record is preserved for diagnosis.
    }

    public IReadOnlyList<PublicationRecoveryItem> RecoverAll()
    {
        if (!Directory.Exists(DirectoryPath)) return [];
        try { return Directory.EnumerateFiles(DirectoryPath, "*.json").Order().Select(Recover).ToArray(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [new(DirectoryPath, null, PublicationRecoveryStatus.NeedsAttention,
                $"Não foi possível examinar a recuperação. Os arquivos foram preservados: {ex.Message}")];
        }
    }

    public PublicationRecoveryItem Recover(string journalPath)
    {
        PublicationRecord? record = null;
        try
        {
            // Exclusive access distinguishes an interrupted save from a live process.
            using var journal = ProtectedPdfPublication.OpenProtected(journalPath);
            record = Read(journal, journalPath);
            using var destination = OpenIfPresent(record.Destination);
            var destinationHash = destination is null ? null : Hash(destination);
            if (destinationHash == record.NewSha256)
            {
                var cleaned = CleanupOwned(record);
                if (cleaned) ProtectedPdfPublication.MarkForDeletion(journal.SafeFileHandle);
                return new(journalPath, record.Destination,
                    cleaned ? PublicationRecoveryStatus.Completed : PublicationRecoveryStatus.NeedsAttention,
                    cleaned ? "A revisão salva já estava instalada. Limpeza concluída."
                        : "A revisão salva está instalada; temporários diferentes ou ocupados foram preservados.");
            }

            if (destinationHash is not null)
                return new(journalPath, record.Destination, PublicationRecoveryStatus.NeedsAttention,
                    "O destino existe e não foi substituído. Salve a revisão preservada em outro arquivo para comparar.",
                    VerifiedRevision(record));

            var candidate = VerifiedRevision(record);
            if (candidate is null)
                return new(journalPath, record.Destination, PublicationRecoveryStatus.NeedsAttention,
                    "Nenhuma revisão disponível corresponde aos hashes registrados. Todos os arquivos foram preservados.");

            var expected = candidate == record.Staged ? record.NewSha256 : record.PreviousSha256!;
            // Rename by protected handle: no check/copy/delete race and no overwrite.
            using (var source = ProtectedPdfPublication.OpenProtected(candidate))
            {
                if (Hash(source) != expected) throw new IOException("A revisão mudou durante a recuperação.");
                ProtectedPdfPublication.Rename(source.SafeFileHandle, record.Destination);
            }
            var cleanup = candidate == record.Staged ? CleanupOwned(record) : !File.Exists(record.Staged);
            if (cleanup) ProtectedPdfPublication.MarkForDeletion(journal.SafeFileHandle);
            return new(journalPath, record.Destination, PublicationRecoveryStatus.Recovered,
                candidate == record.Staged ? "A revisão salva foi recuperada no destino que estava ausente."
                    : "A revisão anterior foi restaurada. A revisão nova não estava disponível; confira o documento.");
        }
        catch (FileNotFoundException) when (record is null)
        {
            return new(journalPath, record?.Destination, PublicationRecoveryStatus.Completed, "Registro já resolvido ou arquivo ausente; nenhuma sobrescrita realizada.");
        }
        catch (IOException ex) when (record is null && (ex.HResult & 0xffff) == 32)
        {
            return new(journalPath, null, PublicationRecoveryStatus.Active, "Publicação em uso por outro processo; não foi alterada.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return new(journalPath, record?.Destination, PublicationRecoveryStatus.NeedsAttention,
                $"Recuperação não concluída. Registro e arquivos preservados: {ex.Message}");
        }
    }

    /// <summary>Explicit user choice. Creates a new file, never replaces any existing path.</summary>
    public void CopyPreservedRevision(string journalPath, string outputPath)
    {
        using var journal = ProtectedPdfPublication.OpenProtected(journalPath);
        var record = Read(journal, journalPath);
        var revision = VerifiedRevision(record) ?? throw new IOException("Não há revisão íntegra para copiar.");
        using var source = ProtectedPdfPublication.OpenProtected(revision);
        var expected = revision == record.Staged ? record.NewSha256 : record.PreviousSha256!;
        if (Hash(source) != expected) throw new IOException("A revisão mudou; nada foi copiado.");
        source.Position = 0;
        var target = Path.GetFullPath(outputPath);
        var staged = Path.Combine(Path.GetDirectoryName(target)!, $".pdfstudio-copy-{Guid.NewGuid():N}.pdf");
        try
        {
            using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                source.CopyTo(output);
                output.Flush(flushToDisk: true);
            }
            using var prepared = ProtectedPdfPublication.OpenProtected(staged);
            if (Hash(prepared) != expected) throw new IOException("A cópia foi alterada durante o preparo.");
            ProtectedPdfPublication.Rename(prepared.SafeFileHandle, target);
        }
        finally { ProtectedPdfPublication.DeleteIfMatches(staged, expected); }
    }

    internal static string Hash(FileStream stream)
    {
        stream.Position = 0;
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string? HashIfPresent(string path)
    {
        try { using var file = ProtectedPdfPublication.OpenProtected(path); return Hash(file); }
        catch (FileNotFoundException) { return null; }
    }

    private static FileStream? OpenIfPresent(string path)
    {
        try { return ProtectedPdfPublication.OpenProtected(path); }
        catch (FileNotFoundException) { return null; }
    }

    private static string? VerifiedRevision(PublicationRecord record)
    {
        if (HashIfPresent(record.Staged) == record.NewSha256) return record.Staged;
        if (record.PreviousSha256 is { } previous && HashIfPresent(record.Backup) == previous) return record.Backup;
        return null;
    }

    internal static bool CleanupOwned(PublicationRecord record)
    {
        var staged = ProtectedPdfPublication.DeleteIfMatches(record.Staged, record.NewSha256);
        var backup = record.PreviousSha256 is null ? !File.Exists(record.Backup)
            : ProtectedPdfPublication.DeleteIfMatches(record.Backup, record.PreviousSha256);
        return staged && backup;
    }

    private PublicationRecord Read(FileStream stream, string journalPath)
    {
        if (stream.Length > 65536) throw new IOException("Registro de recuperação excede o tamanho permitido.");
        var record = JsonSerializer.Deserialize<PublicationRecord>(stream) ?? throw new IOException("Registro vazio.");
        var folder = Path.GetDirectoryName(record.Destination);
        if (record.Version != 1 || !Guid.TryParseExact(record.Id, "N", out _)
            || folder is null || !Path.IsPathFullyQualified(record.Destination)
            || Path.GetFullPath(record.Destination) != record.Destination
            || !string.Equals(Path.GetFullPath(journalPath), Path.Combine(DirectoryPath, record.Id + ".json"), StringComparison.OrdinalIgnoreCase)
            || record.Staged != Path.Combine(folder, $".pdfstudio-{record.Id}.pdf")
            || record.Backup != Path.Combine(folder, $".pdfstudio-backup-{record.Id}.pdf")
            || !ValidHash(record.NewSha256) || (record.PreviousSha256 is not null && !ValidHash(record.PreviousSha256)))
            throw new IOException("Registro incompatível ou caminhos não pertencentes à transação.");
        return record;
    }

    private static bool ValidHash(string value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
