using PDFStudio.Core.Pdf;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Analysis;

public sealed record PdfFileProperties(long Bytes, string? Language, bool HasStructureTree, bool IsEncrypted,
    double FirstPageWidth, double FirstPageHeight, int Rotation, bool HasEmbeddedFiles, string? PageLayout)
{
    public static PdfFileProperties Read(PdfDocument pdf, long bytes)
    {
        var catalog = pdf.Structure.Catalog.CatalogDictionary;
        var lang = PdfTokenNavigator.Resolve(pdf, PdfTokenNavigator.Get(catalog, "Lang")) switch
        {
            StringToken s => s.Data, HexToken h => h.Data, _ => null
        };
        var names = PdfTokenNavigator.GetDictionary(pdf, catalog, "Names");
        var page = pdf.NumberOfPages > 0 ? pdf.GetPage(1) : null;
        return new(bytes, lang, PdfTokenNavigator.GetDictionary(pdf, catalog, "StructTreeRoot") != null,
            pdf.IsEncrypted, page?.Width ?? 0, page?.Height ?? 0, page?.Rotation.Value ?? 0,
            PdfTokenNavigator.Has(names, "EmbeddedFiles"), PdfTokenNavigator.GetName(catalog, "PageLayout"));
    }
}
