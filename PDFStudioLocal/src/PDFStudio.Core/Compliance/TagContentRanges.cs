using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokenization;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Core.Compliance;

internal readonly record struct TagContentRange(int Start, int End, string Role, string? XObject = null);

internal static class TagContentRanges
{
    private static readonly IReadOnlyDictionary<NameToken, IReadOnlyList<NameToken>> Keys =
        new Dictionary<NameToken, IReadOnlyList<NameToken>>();

    public static List<TagContentRange> Read(byte[] bytes, CancellationToken token)
    {
        var scanner = new CoreTokenScanner(new MemoryInputBytes(bytes), true, StackDepthGuard.Infinite,
            ScannerScope.None, Keys, useLenientParsing: true, isStream: false, isCMapParser: false);
        var result = new List<TagContentRange>();
        var marked = new Stack<bool>();
        var operands = new List<IToken>();
        int start = -1, inline = -1, path = -1;
        while (scanner.MoveNext())
        {
            token.ThrowIfCancellationRequested();
            var current = scanner.CurrentToken;
            int at = checked((int)scanner.CurrentTokenStart);
            int end = checked((int)scanner.CurrentPosition);
            if (current is InlineImageDataToken && inline >= 0)
            {
                if (!marked.TryPeek(out var skip) || !skip) result.Add(new(inline, end, "Figure"));
                inline = -1;
            }
            else if (current is OperatorToken op)
            {
                int from = start < 0 ? at : start;
                var hidden = marked.TryPeek(out var artifact) && artifact;
                switch (op.Data)
                {
                    case "BMC": case "BDC":
                        marked.Push(hidden || operands.FirstOrDefault() is NameToken { Data: "Artifact" });
                        break;
                    case "EMC":
                        if (!marked.TryPop(out _)) throw new InvalidDataException("Marcação sem abertura no fluxo da página.");
                        break;
                    case "BI": inline = at; break;
                    case "m": case "re": if (path < 0) path = from; break;
                    case "n": path = -1; break;
                    case "S": case "s": case "f": case "F": case "f*": case "B": case "B*": case "b": case "b*":
                        if (!hidden) result.Add(new(path >= 0 ? path : from, end, "Figure"));
                        path = -1;
                        break;
                    case "Tj": case "TJ": case "'": case "\"":
                        if (!hidden) result.Add(new(from, end, "P"));
                        break;
                    case "sh": if (!hidden) result.Add(new(from, end, "Figure")); break;
                    case "Do":
                        if (!hidden && operands.LastOrDefault() is NameToken name)
                            result.Add(new(from, end, "Figure", "/" + name.Data));
                        break;
                }
            }
            else
            {
                if (start < 0) start = at;
                operands.Add(current);
                continue;
            }
            operands.Clear();
            start = -1;
        }
        if (inline >= 0 || marked.Count > 0) throw new InvalidDataException("Fluxo de conteúdo incompleto.");
        return result;
    }
}
