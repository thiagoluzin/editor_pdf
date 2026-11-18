using System.Globalization;
using System.Text;
using PDFStudio.Core.Annotations;
using PDFStudio.Core.Split;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Outlines;

/// <summary>Um objeto novo para gravar a árvore de marcadores (<c>/Outlines</c>).</summary>
public sealed record OutlineNewObject(int ObjectNumber, string Dictionary);

/// <summary>
/// Leitura e construção incremental da árvore de marcadores (<c>/Outlines</c>, ISO 32000-1 §12.3.3).
/// </summary>
public static class PdfOutlineEngine
{
    /// <summary>Lê marcadores existentes do arquivo preservando níveis e destinos de página.</summary>
    public static IReadOnlyList<PdfBookmarkNode> ReadBookmarks(string pdfPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        var outline = PdfOutlineReader.ReadFile(pdfPath);
        var result = new List<PdfBookmarkNode>(outline.Items.Count);
        foreach (var item in outline.Items)
        {
            result.Add(new PdfBookmarkNode
            {
                Title = string.IsNullOrWhiteSpace(item.Title) ? "(Sem título)" : item.Title,
                PageIndex = Math.Max(0, item.PageIndex ?? 0),
                Level = Math.Max(1, item.Level),
            });
        }
        return result;
    }

    /// <summary>
    /// Gera o objeto raiz <c>/Type /Outlines</c> e todos os nós de marcador encadeados via <c>/Prev</c>/<c>/Next</c>/<c>/First</c>/<c>/Last</c>.
    /// </summary>
    public static (int OutlinesRootObjectNumber, IReadOnlyList<OutlineNewObject> Objects) BuildOutlines(
        IReadOnlyList<PdfBookmarkNode> nodes,
        IReadOnlyList<int> pageObjectNumbers,
        Func<int> allocate)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(pageObjectNumbers);
        ArgumentNullException.ThrowIfNull(allocate);

        if (nodes.Count == 0 || pageObjectNumbers.Count == 0)
        {
            var emptyRoot = allocate();
            return (emptyRoot, [new OutlineNewObject(emptyRoot, "<< /Type /Outlines /Count 0 >>")]);
        }

        var rootObj = allocate();
        var itemObjs = new List<int>(nodes.Count);
        for (var i = 0; i < nodes.Count; i++)
        {
            itemObjs.Add(allocate());
        }

        var objects = new List<OutlineNewObject>(nodes.Count + 1)
        {
            new(rootObj, string.Create(
                CultureInfo.InvariantCulture,
                $"<< /Type /Outlines /First {itemObjs[0]} 0 R /Last {itemObjs[^1]} 0 R /Count {nodes.Count} >>"))
        };

        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            var clampedPage = Math.Clamp(node.PageIndex, 0, pageObjectNumbers.Count - 1);
            var pageObj = pageObjectNumbers[clampedPage];

            var sb = new StringBuilder();
            sb.Append("<< /Title (").Append(PdfAnnotationEngine.EscapePdfString(node.Title)).Append(')');
            sb.Append(" /Parent ").Append(rootObj).Append(" 0 R");
            if (i > 0)
            {
                sb.Append(" /Prev ").Append(itemObjs[i - 1]).Append(" 0 R");
            }
            if (i + 1 < nodes.Count)
            {
                sb.Append(" /Next ").Append(itemObjs[i + 1]).Append(" 0 R");
            }

            if (node.TopY is { } topY)
            {
                sb.Append(" /Dest [").Append(pageObj).Append(" 0 R /XYZ null ")
                  .Append(topY.ToString("0.##", CultureInfo.InvariantCulture)).Append(" null]");
            }
            else
            {
                sb.Append(" /Dest [").Append(pageObj).Append(" 0 R /Fit]");
            }

            sb.Append(" >>");
            objects.Add(new OutlineNewObject(itemObjs[i], sb.ToString()));
        }

        return (rootObj, objects);
    }
}
