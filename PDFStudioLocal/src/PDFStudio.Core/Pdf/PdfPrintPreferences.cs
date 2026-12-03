using PDFStudio.Security;
using System.Text.Json.Nodes;
using PDFStudio.Core.Split;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Core.Pdf;

public sealed record PdfPrintPreferences(string? Duplex = null, int? Copies = null, bool ActualSize = false,
    bool PickTrayBySize = false, string Pages = "")
{
    public static PdfPrintPreferences Read(string source)
    {
        using var pdf = PdfDocument.Open(source, PdfReadOptions.Create());
        return Read(pdf);
    }

    public static PdfPrintPreferences Read(PdfDocument pdf)
    {
        var prefs = PdfTokenNavigator.GetDictionary(pdf, pdf.Structure.Catalog.CatalogDictionary, "ViewerPreferences");
        string? Name(string key) => (PdfTokenNavigator.Resolve(pdf, PdfTokenNavigator.Get(prefs,key)) as NameToken)?.Data;
        int? copies = (PdfTokenNavigator.Resolve(pdf,PdfTokenNavigator.Get(prefs,"NumCopies")) as NumericToken)?.Int;
        var limits = PdfTokenNavigator.GetArray(pdf,prefs,"PrintPageRange");
        var ranges = new List<PageRange>();
        for (int i = 0; i+1 < limits.Count; i+=2)
        {
            if (PdfTokenNavigator.Resolve(pdf,limits[i]) is NumericToken first && PdfTokenNavigator.Resolve(pdf,limits[i+1]) is NumericToken last &&
                first.Int >= 0 && last.Int >= first.Int && last.Int < pdf.NumberOfPages)
                ranges.Add(new(first.Int+1,last.Int+1));
        }
        string? duplex = Name("Duplex");
        return new(duplex is "Simplex" or "DuplexFlipLongEdge" or "DuplexFlipShortEdge" ? duplex : null,
            copies is >= 1 and <= 999 ? copies : null, Name("PrintScaling") == "None",
            PdfTokenNavigator.Resolve(pdf,PdfTokenNavigator.Get(prefs,"PickTrayByPDFSize")) is BooleanToken { Data: true },
            string.Join(",",ranges));
    }

    public static void Write(string source, string destination, PdfPrintPreferences settings, CancellationToken token)
    {
        var update = new PdfCatalogUpdate(source,token);
        var prefs = update.Catalog["/ViewerPreferences"] switch
        {
            null => new JsonObject(), JsonObject direct => direct.DeepClone().AsObject(),
            JsonValue reference => update.ReadDictionary((string)reference!),
            _ => throw new InvalidDataException("Preferências de visualização inválidas.")
        };
        foreach (var key in new[] { "/Duplex","/NumCopies","/PrintScaling","/PickTrayByPDFSize","/PrintPageRange" }) prefs.Remove(key);
        if (settings.Duplex != null)
        {
            if (settings.Duplex is not ("Simplex" or "DuplexFlipShortEdge" or "DuplexFlipLongEdge")) throw new ArgumentException("Opção de frente e verso inválida.");
            prefs["/Duplex"] = "/" + settings.Duplex;
        }
        if (settings.Copies.HasValue)
        {
            if (settings.Copies is < 1 or > 999) throw new ArgumentException("Informe de 1 a 999 cópias.");
            prefs["/NumCopies"] = settings.Copies.Value;
        }
        if (settings.ActualSize) prefs["/PrintScaling"] = "/None";
        if (settings.PickTrayBySize) prefs["/PickTrayByPDFSize"] = true;
        if (!string.IsNullOrWhiteSpace(settings.Pages))
        {
            using var pdf = PdfDocument.Open(source, PdfReadOptions.Create());
            var pages = PageRangeParser.Parse(settings.Pages,pdf.NumberOfPages);
            if (pages.HasErrors) throw new ArgumentException(pages.Errors[0].Message);
            var limits = new JsonArray();
            foreach (var range in pages.Ranges) { limits.Add(range.From-1); limits.Add(range.To-1); }
            prefs["/PrintPageRange"] = limits;
        }
        if (prefs.Count == 0) update.Catalog.Remove("/ViewerPreferences");
        else update.Catalog["/ViewerPreferences"] = prefs;
        var folder = Directory.CreateTempSubdirectory("pdfstudio-impressao-");
        try { update.Write(folder.FullName,destination,"1.7"); }
        finally { folder.Delete(true); }
    }
}
