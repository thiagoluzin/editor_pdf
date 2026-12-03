using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PDFStudio.Core.Redaction;
using PDFStudio.Core.Pdf;
using PDFStudio.Rendering.Native;

namespace PDFStudio.Rendering;

public sealed record LocatedText(int PageIndex, IReadOnlyList<PdfRect> Rectangles);

public static class PdfTextRegionSearch
{
    /// <summary>Finds text in the displayed page geometry. Rectangles are normalized from the top left.</summary>
    public static IReadOnlyList<LocatedText> Find(string path, string phrase, int keepSuffix, bool matchCase, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(phrase);
        if (phrase.Contains('\0') || keepSuffix < 0 || keepSuffix >= StringInfo.ParseCombiningCharacters(phrase).Length)
            throw new ArgumentException("A marca precisa cobrir pelo menos um caractere do trecho.");
        return FindCore(path, phrase, keepSuffix, matchCase, null, token);
    }

    public static IReadOnlyList<LocatedText> FindPattern(string path, RedactionPreset preset, string expression,
        int keepSuffix, bool matchCase, CancellationToken token)
    {
        if (keepSuffix < 0) throw new ArgumentOutOfRangeException(nameof(keepSuffix));
        var patterns = PdfRedactionEngine.ResolvePatterns(preset, expression, true, matchCase);
        return FindCore(path, expression, keepSuffix, matchCase, patterns, token);
    }

    public static IReadOnlyList<LocatedText> LocateExpected(string path, IEnumerable<(int Page, string Text, int Count)> expected,
        CancellationToken token)
    {
        using var doc = (PdfiumDocument)new PdfiumDocumentService().Open(path);
        if (doc.IsEncrypted) throw new InvalidOperationException("Abra o documento no editor de PDFs protegidos.");
        List<LocatedText> result = [];
        foreach (var (page, text, count) in expected)
        {
            int previous = result.Count;
            doc.FindTextRegions(page, text, 0, true, null, result, token);
            if (result.Count - previous < count)
                throw new InvalidDataException($"Confira visualmente os dados da página {page + 1}. Não foi possível medir todas as ocorrências.");
        }
        return result;
    }

    private static IReadOnlyList<LocatedText> FindCore(string path, string phrase, int keepSuffix, bool matchCase,
        IReadOnlyList<Regex>? patterns, CancellationToken token)
    {
        using var doc = (PdfiumDocument)new PdfiumDocumentService().Open(path);
        if (doc.IsEncrypted) throw new InvalidOperationException("Abra o documento no editor de PDFs protegidos.");
        List<LocatedText> hits = [];
        for (var page = 0; page < doc.PageCount; page++)
            doc.FindTextRegions(page, phrase, keepSuffix, matchCase, patterns, hits, token);
        return hits;
    }
}

internal sealed partial class PdfiumDocument
{
    public IReadOnlyList<PdfRect> GetTextRegions(int page, CancellationToken token)
    {
        List<LocatedText> hits = [];
        FindTextRegions(page, null, 0, false, null, hits, token);
        return hits.SelectMany(m => m.Rectangles).ToArray();
    }

    internal void FindTextRegions(int index, string? phrase, int keepSuffix, bool matchCase, IReadOnlyList<Regex>? patterns, List<LocatedText> hits, CancellationToken token)
    {
        PdfiumLibrary.Gate.Wait(token);
        nint page = 0, text = 0;
        try
        {
            page = PdfiumNative.FPDF_LoadPage(_document, index);
            if (page == 0) throw new InvalidDataException($"Falha ao abrir a página {index + 1}.");
            text = PdfiumNative.FPDFText_LoadPage(page);
            if (text == 0) throw new InvalidDataException($"Falha ao localizar o texto da página {index + 1}.");
            IEnumerable<(int, int)> ranges = phrase is null ? [(0, PdfiumNative.FPDFText_CountChars(text))] :
                patterns is null ? LiteralRanges(text, phrase, matchCase) : PatternRanges(text, patterns, token);
            foreach (var (start, length) in ranges)
            {
                token.ThrowIfCancellationRequested();
                if (length == 0) continue;
                if (length < 0) throw new InvalidDataException($"Falha ao contar os caracteres da página {index + 1}.");
                int count = keepSuffix > 0 ? PrefixLength(text, start, length, keepSuffix) : length;
                int total = PdfiumNative.FPDFText_CountRects(text, start, count);
                List<PdfRect> rectangles = [];
                for (var i = 0; i < total; i++)
                {
                    if (PdfiumNative.FPDFText_GetRect(text, i, out var l, out var t, out var r, out var b) == 0)
                        throw new InvalidDataException($"Falha ao medir o texto da página {index + 1}.");
                    var bounds = NormalizedTextBounds(page, l - .2, t + .2, r + .2, b - .2) ??
                        throw new InvalidDataException($"Falha ao posicionar a marca na página {index + 1}.");
                    if (!bounds.IsEmpty) rectangles.Add(bounds);
                }
                if (rectangles.Count == 0) throw new InvalidDataException($"O trecho da página {index + 1} precisa ser marcado visualmente.");
                hits.Add(new(index, rectangles));
            }
        }
        finally
        {
            if (text != 0) PdfiumNative.FPDFText_ClosePage(text);
            if (page != 0) PdfiumNative.FPDF_ClosePage(page);
            PdfiumLibrary.Gate.Release();
        }
    }

    private static PdfRect? NormalizedTextBounds(nint page, double left, double top, double right, double bottom)
    {
        const int grid = 1_000_000;
        if (PdfiumNative.FPDF_PageToDevice(page, 0, 0, grid, grid, 0, left, top, out var x1, out var y1) == 0 ||
            PdfiumNative.FPDF_PageToDevice(page, 0, 0, grid, grid, 0, right, bottom, out var x2, out var y2) == 0) return null;
        static double Fraction(int position) => Math.Clamp(position,0,grid) / (double)grid;
        return PdfRect.FromEdges(Fraction(x1),Fraction(y1),Fraction(x2),Fraction(y2));
    }

    private static IEnumerable<(int, int)> LiteralRanges(nint text, string phrase, bool matchCase)
    {
        var search = PdfiumNative.FPDFText_FindStart(text, phrase, matchCase ? 1u : 0u, 0);
        if (search == 0) throw new InvalidDataException("Não foi possível iniciar a pesquisa da página.");
        try
        {
            while (PdfiumNative.FPDFText_FindNext(search) != 0)
                yield return (PdfiumNative.FPDFText_GetSchResultIndex(search), PdfiumNative.FPDFText_GetSchCount(search));
        }
        finally { PdfiumNative.FPDFText_FindClose(search); }
    }

    private static IEnumerable<(int, int)> PatternRanges(nint text, IReadOnlyList<Regex> patterns, CancellationToken token)
    {
        int count = PdfiumNative.FPDFText_CountChars(text);
        if (count < 0) throw new InvalidDataException("Falha ao ler os caracteres da página.");
        var offsets = new int[count + 1];
        var buffer = new StringBuilder(count);
        for (var i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            offsets[i] = buffer.Length;
            var code = (int)PdfiumNative.FPDFText_GetUnicode(text, i);
            buffer.Append(Rune.TryCreate(code, out var rune) ? rune.ToString() : Rune.ReplacementChar.ToString());
        }
        offsets[count] = buffer.Length;
        string value = buffer.ToString();
        var found = new HashSet<(int, int)>();
        foreach (var regex in patterns)
        foreach (Match match in regex.Matches(value))
        {
            token.ThrowIfCancellationRequested();
            if (match.Length == 0) continue;
            int start = Array.BinarySearch(offsets, match.Index);
            int end = Array.BinarySearch(offsets, match.Index + match.Length);
            if (start < 0 || end < 0) throw new InvalidDataException("A expressão selecionou parte de um caractere Unicode.");
            if (found.Add((start, end))) yield return (start, end - start);
        }
    }

    private static int PrefixLength(nint text, int start, int count, int keepSuffix)
    {
        var value = new StringBuilder();
        var offsets = new List<int>(count);
        for (int i = 0; i < count; i++)
        {
            offsets.Add(value.Length);
            int code = (int)PdfiumNative.FPDFText_GetUnicode(text, start + i);
            value.Append(Rune.TryCreate(code, out var rune) ? rune.ToString() : "\uFFFD");
        }
        var elements = StringInfo.ParseCombiningCharacters(value.ToString());
        int prefix = elements.Length > keepSuffix ? offsets.IndexOf(elements[^keepSuffix]) : 0;
        return prefix > 0 ? prefix : throw new InvalidDataException("O trecho encontrado é curto demais para preservar esse sufixo.");
    }
}
