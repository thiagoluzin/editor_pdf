using System.Text;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokenization;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Core.Editing;

public sealed partial class IncrementalPatchWriter
{
    // An optimizer may place visible page content in the same stream as our OCR.
    // Clear only complete line blocks in the format emitted by BuildContentStream.
    private static byte[]? RemoveScannedLinesFromMixedContent(byte[] content)
    {
        var scanner = new CoreTokenScanner(new MemoryInputBytes(content), true, StackDepthGuard.Infinite, ScannerScope.None,
            new Dictionary<NameToken, IReadOnlyList<NameToken>>(), useLenientParsing: true, isStream: false, isCMapParser: false);
        var removals = new List<OperatorReplacement>();
        List<string>? operators = null;
        OperatorReplacement? show = null;
        IToken? previous = null;
        long previousStart = 0;
        int depth = 0;
        try
        {
            while (scanner.MoveNext())
            {
                var token = scanner.CurrentToken;
                if (token is CommentToken) continue;
                if (token is OperatorToken op)
                {
                    if (op.Data == "q") { depth++; operators = null; }
                    else if (op.Data == "Q") { operators = null; if (--depth == 0) break; }
                    else if (depth == 1 && op.Data == "BT") { operators = []; show = null; }
                    else if (operators != null)
                    {
                        if (op.Data == "ET")
                        {
                            if (operators is ["Tf", "Tr", "Tz", "Td" or "Tm", "Tj"] && show.HasValue)
                                removals.Add(show.Value);
                            operators = null;
                        }
                        else if (operators.Count >= 5 || (op.Data == "Tr" && previous is not NumericToken { Double: 3 }))
                            operators = null;
                        else
                        {
                            operators.Add(op.Data);
                            if (op.Data == "Tj" && previous is StringToken or HexToken)
                                show = new(previousStart, scanner.CurrentPosition, "() Tj"u8.ToArray());
                        }
                    }
                }
                previous = token;
                previousStart = scanner.CurrentTokenStart;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
        if (removals.Count == 0) return null;
        var cleaned = ApplyReplacements(content, removals);
        // Future saves must treat the retained graphics and comments as ordinary page content.
        cleaned[Array.IndexOf(cleaned, (byte)'%') + 1] = (byte)' ';
        return cleaned;
    }

    private sealed class MarkedTextScope(int offset, int length)
    {
        public int Start { get; } = offset;
        public int Length { get; } = length;
        public int Shows { get; set; }
        public string? Changed { get; set; }
    }

    private static void UpdateMarkedText(byte[] stream, List<OperatorReplacement> edits)
    {
        if (stream.AsSpan().IndexOf("BDC"u8) < 0 || !edits.Any(e => e.UpdatedText is not null)) return;
        var changes = edits.Where(e => e.UpdatedText is not null).OrderBy(e => e.Start).ToArray();
        var scanner = new CoreTokenScanner(new MemoryInputBytes(stream), true, StackDepthGuard.Infinite, ScannerScope.None,
            new Dictionary<NameToken, IReadOnlyList<NameToken>>(), useLenientParsing: true, isStream: false, isCMapParser: false);
        var active = new Stack<MarkedTextScope?>();
        var scopes = new List<MarkedTextScope>();
        MarkedTextScope? properties = null;
        int change = 0;
        while (scanner.MoveNext())
        {
            int at = checked((int)scanner.CurrentTokenStart);
            int end = checked((int)scanner.CurrentPosition);
            if (scanner.CurrentToken is DictionaryToken dictionary && dictionary.Data.ContainsKey("ActualText"))
            {
                properties = new(at, end - at);
                continue;
            }
            if (scanner.CurrentToken is OperatorToken op)
                switch (op.Data)
                {
                    case "BMC": active.Push(null); break;
                    case "BDC":
                        active.Push(properties);
                        if (properties is not null) scopes.Add(properties);
                        break;
                    case "EMC" when active.Count > 0: active.Pop(); break;
                    case "Tj" or "TJ" or "'" or "\"":
                        while (change < changes.Length && changes[change].End <= at) change++;
                        foreach (var scope in active)
                        {
                            if (scope is null) continue;
                            scope.Shows++;
                            if (change < changes.Length && changes[change].Start <= at && changes[change].End >= end)
                                scope.Changed = changes[change].UpdatedText;
                        }
                        break;
                }
            properties = null;
        }
        foreach (var scope in scopes.Where(s => s.Changed is not null))
        {
            string original = Encoding.Latin1.GetString(stream, scope.Start, scope.Length);
            string dict = PdfDictionaryText.RemoveEntry(original, "ActualText");
            // A single replacement supplies the full accessible label. A multi-show span may
            // include untouched text, in which case readers should use its individual glyph maps.
            if (scope.Shows == 1) dict = PdfDictionaryText.InsertEntry(dict, dict.LastIndexOf(">>", StringComparison.Ordinal) + 2,
                "ActualText", "<FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(scope.Changed!)) + ">");
            edits.Add(new(scope.Start, scope.Start + scope.Length, Encoding.Latin1.GetBytes(dict)));
        }
    }
}
