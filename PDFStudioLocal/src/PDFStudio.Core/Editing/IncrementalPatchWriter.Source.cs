using System.Text;

namespace PDFStudio.Core.Editing;

public sealed partial class IncrementalPatchWriter
{
    private sealed class PatchSource : IDisposable
    {
        public FileStream Stream { get; }
        public long Length => Stream.Length;
        public string? Trailer { get; set; }
        public PdfPageTree? PageTree { get; set; }
        public Dictionary<int, List<int>> PageContents { get; } = [];
        public int HighestObject { get; set; }
        private readonly byte[] _buffer = new byte[65536];

        public PatchSource(string path)
        {
            Stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }

        private PatchSource(FileStream stream) => Stream = stream;

        public static PatchSource CreateTemporary()
        {
            var path = Path.Combine(Path.GetTempPath(), $"pdfstudio-form-{Guid.NewGuid():N}.pdf");
            return new PatchSource(new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite,
                FileShare.Read | FileShare.Delete, 65536, FileOptions.DeleteOnClose));
        }

        public byte[] Read(long offset, long count)
        {
            if (offset < 0 || count < 0 || offset > Length - count || count > Array.MaxLength)
                throw new InvalidDataException("O intervalo de um objeto PDF excede os limites de leitura.");
            var result = new byte[(int)count];
            Stream.Position = offset;
            Stream.ReadExactly(result);
            return result;
        }

        public int ByteAt(long offset)
        {
            Stream.Position = offset;
            return Stream.ReadByte();
        }

        public long SkipTrivia(long start)
        {
            Stream.Position = start;
            int ch;
            while ((ch = Stream.ReadByte()) >= 0)
            {
                if (IsWs((byte)ch)) continue;
                if (ch != '%') return Stream.Position - 1;
                while ((ch = Stream.ReadByte()) is not (-1 or 10 or 13)) { }
            }
            return Length;
        }

        public string? ReadDictionary(long offset) => ReadDictionary(offset, out _);

        public string? ReadDictionary(long offset, out long end)
        {
            end = -1;
            long header = Find("obj", offset, Length);
            if (header < 0) return null;
            long start = SkipTrivia(header + 3);
            if (start + 1 >= Length || ByteAt(start) != '<' || ByteAt(start + 1) != '<') return null;
            long remaining = Length - start;
            for (long window = Math.Min(1024L, remaining); ; window = Math.Min(window * 2, remaining))
            {
                var text = Encoding.Latin1.GetString(Read(start, window));
                if (PdfDictionaryText.ReadBalancedDictionary(text, 0) is { } dictionary)
                {
                    end = start + dictionary.Length;
                    return dictionary;
                }
                if (window == remaining) return null;
            }
        }

        public long Find(string marker, long start, long end, bool backwards = false)
        {
            byte[] needle = Encoding.ASCII.GetBytes(marker);
            if (start < 0 || end > Length || needle.Length == 0 || needle.Length > _buffer.Length)
                throw new InvalidDataException("Intervalo de busca inválido no PDF.");
            int window = Math.Max(1024, needle.Length);
            while (end - start >= needle.Length)
            {
                int count = (int)Math.Min(window, end - start);
                long block = backwards ? end - count : start;
                Stream.Position = block;
                var data = _buffer.AsSpan(0, count);
                Stream.ReadExactly(data);
                int at = backwards ? data.LastIndexOf(needle) : data.IndexOf(needle);
                if (at >= 0) return block + at;
                if (backwards) end = block + needle.Length - 1;
                else start += count - needle.Length + 1;
                window = Math.Min(window * 2, _buffer.Length);
            }
            return -1;
        }

        public void Dispose() => Stream.Dispose();
    }
}
