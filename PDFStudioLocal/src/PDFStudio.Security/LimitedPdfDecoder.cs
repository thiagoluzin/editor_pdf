using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace PDFStudio.Security;

internal static class LimitedPdfDecoder
{
    internal static void CheckSize(long size, int limit)
    {
        if (size > limit) throw new InvalidDataException("O conteúdo do objeto excede o limite de leitura.");
    }

    private sealed class Output(int limit) : IDisposable
    {
        private readonly MemoryStream _stream = new();
        internal Memory<byte> Bytes => _stream.GetBuffer().AsMemory(0, checked((int)_stream.Length));
        internal int Remaining => limit - (int)_stream.Length;
        internal void Write(ReadOnlySpan<byte> bytes)
        {
            long needed = _stream.Length + bytes.Length;
            CheckSize(needed, limit);
            if (needed > _stream.Capacity)
                _stream.Capacity = (int)Math.Min(limit, Math.Max(needed, Math.Max(256, 2L * _stream.Capacity)));
            _stream.Write(bytes);
        }
        public void Dispose() => _stream.Dispose();
    }

    internal static Memory<byte> Inflate(ReadOnlyMemory<byte> input, int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        if (!MemoryMarshal.TryGetArray(input, out var segment)) segment = input.ToArray();
        using var raw = new MemoryStream(segment.Array!, segment.Offset, segment.Count, false);
        using var decoder = new ZLibStream(raw, CompressionMode.Decompress);
        using var output = new Output(limit);
        var buffer = ArrayPool<byte>.Shared.Rent(8192);
        try
        {
            int length;
            while ((length = decoder.Read(buffer, 0, (int)Math.Min(buffer.Length, (long)output.Remaining + 1))) != 0)
                output.Write(buffer.AsSpan(0, length));
            return output.Bytes;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    internal static Memory<byte> RunLength(ReadOnlySpan<byte> input, int limit)
    {
        using var output = new Output(limit);
        Span<byte> repeat = stackalloc byte[128];
        while (!input.IsEmpty)
        {
            int count = input[0];
            input = input[1..];
            if (count == 128) break;
            if (count < 128)
            {
                int length = count + 1;
                if (input.Length < length) throw new InvalidDataException("Sequência literal incompleta.");
                output.Write(input[..length]);
                input = input[length..];
            }
            else
            {
                if (input.IsEmpty) throw new InvalidDataException("Sequência repetida incompleta.");
                var run = repeat[..(257 - count)];
                run.Fill(input[0]);
                output.Write(run);
                input = input[1..];
            }
        }
        return output.Bytes;
    }

    private static bool White(byte b) => b is 0 or 9 or 10 or 12 or 13 or 32;

    internal static Memory<byte> AsciiHex(ReadOnlySpan<byte> input, int limit)
    {
        int digits = 0;
        foreach (byte b in input)
        {
            if (b == '>') break;
            if (!White(b) && b != '<') digits++;
        }
        int size = (int)((digits + 1L) / 2);
        CheckSize(size, limit);
        var result = new byte[size];
        int i = 0;
        foreach (byte b in input)
        {
            if (b == '>') break;
            if (White(b) || b == '<') continue;
            int value = b switch {
                >= 48 and <= 57 => b - '0', >= 65 and <= 70 => b - 'A' + 10,
                >= 97 and <= 102 => b - 'a' + 10, _ => throw new InvalidDataException("Dígito hexadecimal inválido.")
            };
            result[i / 2] |= (byte)(value << ((i & 1) == 0 ? 4 : 0));
            i++;
        }
        return result;
    }

    internal static Memory<byte> Ascii85(ReadOnlySpan<byte> input, int limit)
    {
        using var output = new Output(limit);
        Span<byte> group = stackalloc byte[4];
        ulong value = 0;
        int digits = 0;
        foreach (byte b in input)
        {
            if (White(b)) continue;
            if (b == '~') break;
            if (b == 'z' && digits == 0) { group.Clear(); output.Write(group); continue; }
            if (b < '!' || b > 'u') throw new InvalidDataException("Dígito ASCII85 inválido.");
            value = value * 85 + b - '!';
            if (++digits < 5) continue;
            BinaryPrimitives.WriteUInt32BigEndian(group, checked((uint)value));
            output.Write(group);
            value = 0;
            digits = 0;
        }
        if (digits == 1) throw new InvalidDataException("Grupo ASCII85 incompleto.");
        if (digits > 1)
        {
            for (int i = digits; i < 5; i++) value = value * 85 + 84;
            BinaryPrimitives.WriteUInt32BigEndian(group, (uint)Math.Min(uint.MaxValue, value));
            output.Write(group[..(digits - 1)]);
        }
        return output.Bytes;
    }

    internal static Memory<byte> Lzw(ReadOnlySpan<byte> input, int limit, int earlyChange)
    {
        if (earlyChange is not (0 or 1)) throw new InvalidDataException("Parâmetro EarlyChange inválido.");
        using var output = new Output(limit);
        Span<ushort> prefix = stackalloc ushort[4096];
        Span<byte> suffix = stackalloc byte[4096];
        Span<byte> reversed = stackalloc byte[4097];
        int width = 9, next = 258, previous = -1;
        int offset = 0, available = 0;
        uint bits = 0;
        while (true)
        {
            while (available < width && offset < input.Length)
            {
                bits = (bits << 8) | input[offset++];
                available += 8;
            }
            if (available < width) break;
            available -= width;
            int code = (int)((bits >> available) & ((1u << width) - 1));
            if (code == 257) break;
            if (code == 256) { previous = -1; next = 258; width = 9; continue; }
            if (code > next || (code == next && previous < 0)) throw new InvalidDataException("Código LZW inválido.");
            bool extendPrevious = code == next;
            int cursor = extendPrevious ? previous : code;
            int start = reversed.Length;
            while (cursor >= 258)
            {
                reversed[--start] = suffix[cursor];
                cursor = prefix[cursor];
            }
            byte first = (byte)cursor;
            reversed[--start] = first;
            output.Write(reversed[start..]);
            if (extendPrevious) output.Write(reversed.Slice(start, 1));
            if (previous >= 0 && next < 4096)
            {
                prefix[next] = (ushort)previous;
                suffix[next++] = first;
                if (width < 12 && next + earlyChange == (1 << width)) width++;
            }
            previous = code;
        }
        return output.Bytes;
    }
}
