using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PDFStudio.Core;

namespace PDFStudio.Storage;

public sealed record DocumentVersion(Guid Id, string Name, DateTimeOffset Created, long Bytes, string Sha256)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Display => $"{Name} · {Created.ToLocalTime():g}";
}

public sealed class DocumentVersions
{
    private readonly string _folder;
    public DocumentVersions(string document, string? root = null)
    {
        var identity = Path.GetFullPath(document).ToUpperInvariant();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        _folder = Path.Combine(root ?? Path.Combine(AppPaths.LocalAppDataRoot, "versions"), key);
    }
    private string FileFor(Guid id) => Path.Combine(_folder, $"{id:N}.pdfversion");

    public IReadOnlyList<DocumentVersion> List()
    {
        if (!Directory.Exists(_folder)) return [];
        var versions = new List<DocumentVersion>();
        foreach (var path in Directory.EnumerateFiles(_folder, "*.pdfversion"))
        {
            try
            {
                using var archive = ZipFile.OpenRead(path);
                var version = ReadMetadata(archive);
                if (string.Equals(FileFor(version.Id), path, StringComparison.OrdinalIgnoreCase)) versions.Add(version);
            }
            catch (FileNotFoundException) { } // Removed by a second window during enumeration.
            catch (Exception ex) when (ex is InvalidDataException or JsonException)
            {
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id))
                    versions.Add(new(id, "Versão com descrição ilegível", File.GetLastWriteTimeUtc(path), 0, string.Empty));
            }
        }
        return versions.OrderByDescending(version => version.Created).ToArray();
    }

    public async Task<DocumentVersion> CaptureAsync(string revision, string name, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Directory.CreateDirectory(_folder);
        var id = Guid.NewGuid();
        var destination = FileFor(id);
        var pending = destination + ".tmp";
        try
        {
            DocumentVersion version;
            using (var archive = ZipFile.Open(pending, ZipArchiveMode.Create))
            {
                using (var input = File.OpenRead(revision))
                using (var output = archive.CreateEntry("document.pdf", CompressionLevel.NoCompression).Open())
                {
                    var digest = await CopyAndHashAsync(input, output, token).ConfigureAwait(false);
                    version = new(id, name.Trim(), DateTimeOffset.UtcNow, input.Length, digest);
                }
                using var metadata = archive.CreateEntry("version.json").Open();
                await JsonSerializer.SerializeAsync(metadata, version, cancellationToken: token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            File.Move(pending, destination);
            return version;
        }
        finally { File.Delete(pending); }
    }

    public async Task ExtractAsync(Guid id, string destination, CancellationToken token)
    {
        var output = Path.GetFullPath(destination);
        var temp = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var archive = ZipFile.OpenRead(FileFor(id));
            var version = ReadMetadata(archive);
            var pdf = archive.GetEntry("document.pdf") ?? throw new InvalidDataException("PDF ausente na versão guardada.");
            if (version.Id != id || pdf.Length != version.Bytes) throw new InvalidDataException("A versão guardada está incompleta.");
            using (var input = pdf.Open())
            using (var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var hash = await CopyAndHashAsync(input, target, token).ConfigureAwait(false);
                if (hash != version.Sha256) throw new InvalidDataException("O conteúdo da versão guardada mudou.");
                target.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, output, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    public void Delete(Guid id) => File.Delete(FileFor(id));

    private static DocumentVersion ReadMetadata(ZipArchive archive)
    {
        using var input = archive.GetEntry("version.json")?.Open() ?? throw new InvalidDataException("Descrição da versão ausente.");
        return JsonSerializer.Deserialize<DocumentVersion>(input) ?? throw new InvalidDataException("Descrição da versão inválida.");
    }

    private static async Task<string> CopyAndHashAsync(Stream input, Stream output, CancellationToken token)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            int count;
            while ((count = await input.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
            {
                digest.AppendData(buffer, 0, count);
                await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            }
            return Convert.ToHexString(digest.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }
}
