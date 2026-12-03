using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics;
using UglyToad.PdfPig.Parser;

namespace PDFStudio.Core.Editing;

public sealed partial class IncrementalPatchWriter
{
    /// <summary>Isola o conteúdo original com q/Q quando ele altera o estado herdado pela inserção.</summary>
    private static string? GraphicsRestoreOperators(PatchSource source, IReadOnlyDictionary<int, (long offset, int gen)> map,
        IReadOnlyList<(int objNum, int gen)> references, bool isolateAppearance)
    {
        var depth = 0;
        var inText = false;
        var marked = 0;
        var pendingPath = false;
        var altered = false;
        using var joined = new MemoryStream();
        ReadOnlyMemory<byte> content = default;
        foreach (var (number, _) in references)
        {
            content = ReadDecodedStream(source, number, map[number]);
            if (references.Count == 1) break;
            joined.Write(content.Span);
            joined.WriteByte((byte)'\n');
        }

        if (references.Count > 1) content = joined.GetBuffer().AsMemory(0, checked((int)joined.Length));
        var parser = new PageContentParser(ReflectionGraphicsStateOperationFactory.Instance, new StackDepthGuard(256), true);
        using var input = new MemoryInputBytes(content);
        foreach (var op in parser.Parse(0, input, new ParsingOptions().Logger))
        {
            switch (op.Operator)
            {
                case "q": depth++; break;
                case "Q" when depth > 0: depth--; break;
                case "BT" when !inText: inText = true; break;
                case "ET" when inText: inText = false; break;
                case "BMC" or "BDC": marked++; break;
                case "EMC" when marked > 0: marked--; break;
                case "m" or "l" or "c" or "v" or "y" or "re": pendingPath = true; break;
                case "n" or "S" or "s" or "f" or "F" or "f*" or "B" or "B*" or "b" or "b*": pendingPath = false; break;
                case "Q" or "BT" or "ET" or "EMC":
                    throw new InvalidDataException("A página contém operadores gráficos desequilibrados.");
                case "cm" or "gs" or "W" or "W*" or "Tr" or "ri" or "i" when depth == 0:
                    altered = true;
                    break;
                // Inserted text explicitly sets its fill colour and text state. An imported widget face can inherit them.
                case "w" or "J" or "j" or "M" or "d"
                    or "G" or "g" or "RG" or "rg" or "K" or "k" or "CS" or "cs" or "SC" or "sc" or "SCN" or "scn"
                    or "Ts" or "Tc" or "Tw" or "Tz" when depth == 0 && isolateAppearance:
                    altered = true;
                    break;
            }
        }
        if (!altered && depth == 0 && !inText && marked == 0 && !pendingPath) return null;
        var restore = new StringBuilder(inText ? "ET\n" : "");
        for (var i = 0; i < marked; i++) restore.Append("EMC\n");
        restore.Append("n\n"); // Discard any unfinished path before restoring the original clipping path.
        for (var i = 0; i <= depth; i++) restore.Append("Q\n");
        return restore.ToString();
    }
}
