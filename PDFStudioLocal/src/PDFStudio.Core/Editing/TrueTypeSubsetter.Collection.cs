using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using SkiaSharp;

namespace PDFStudio.Core.Editing;

public static partial class TrueTypeSubsetter
{
    internal static int CollectionCount(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[12];
        if (stream.Length < header.Length) return 0;
        stream.ReadExactly(header);
        uint count = BinaryPrimitives.ReadUInt32BigEndian(header[8..]);
        return header[..4].SequenceEqual("ttcf"u8) && count <= 4096 && 12L + 4L * count <= stream.Length
            ? (int)count : 0;
    }

    internal static string? ExtractCollectionFace(string path, int index)
    {
        try
        {
            using var face = SKTypeface.FromFile(path, index);
            if (face is null || face.GetTableSize(0x676c7966) == 0) return null;
            var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
            Span<byte> bytes = stackalloc byte[4];
            foreach (uint tag in face.GetTableTags())
            {
                BinaryPrimitives.WriteUInt32BigEndian(bytes, tag);
                string name = Encoding.ASCII.GetString(bytes);
                if (name == "DSIG") continue;
                if (face.GetTableData(tag) is not { } data) return null;
                tables.Add(name, data);
            }
            if (!tables.TryGetValue("head", out var head) || head.Length < 54) return null;
            head.AsSpan(8, 4).Clear();
            var font = AssembleSfnt(0x00010000, tables);
            var dir = Directory.CreateDirectory(Path.Combine(AppPaths.CacheDirectory, "fontes"));
            var destination = Path.Combine(dir.FullName, Convert.ToHexString(SHA256.HashData(font)) + ".ttf");
            if (File.Exists(destination) && new FileInfo(destination).Length == font.Length) return destination;
            var staging = Path.Combine(dir.FullName, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(staging, font);
                try { File.Move(staging, destination, true); }
                catch (IOException) when (File.Exists(destination) && new FileInfo(destination).Length == font.Length) { }
                return destination;
            }
            finally { File.Delete(staging); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
