using PDFStudio.Security;
using System.Text.Json.Nodes;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Core.Pdf;

public static class PdfBaseAddress
{
    public static string? Read(string source)
    {
        using var pdf = PdfDocument.Open(source, PdfReadOptions.Create());
        var uri = PdfTokenNavigator.GetDictionary(pdf, pdf.Structure.Catalog.CatalogDictionary, "URI");
        return PdfTokenNavigator.Resolve(pdf, PdfTokenNavigator.Get(uri, "Base")) switch
        {
            StringToken text => text.Data,
            HexToken hex => hex.Data,
            _ => null
        };
    }

    public static bool IsValid(string value) => value.Length == 0 ||
        (Uri.TryCreate(value, UriKind.Absolute, out var address) && address.Scheme is "https" or "http" && address.Host.Length > 0);

    public static void Write(string source, string destination, string value, CancellationToken token)
    {
        value = value.Trim();
        if (!IsValid(value)) throw new ArgumentException("Informe um endereço completo que comece com https:// ou http://.");
        var update = new PdfCatalogUpdate(source, token);
        var uri = update.Catalog["/URI"] switch
        {
            null => new JsonObject(),
            JsonObject direct => direct.DeepClone().AsObject(),
            JsonValue reference => update.ReadDictionary((string)reference!),
            _ => throw new InvalidDataException("O dicionário de endereços do PDF é inválido.")
        };
        if (value.Length == 0) uri.Remove("/Base");
        else uri["/Base"] = "u:" + new Uri(value).AbsoluteUri;
        if (uri.Count == 0) update.Catalog.Remove("/URI");
        else update.Catalog["/URI"] = uri;
        var folder = Directory.CreateTempSubdirectory("pdfstudio-endereco-");
        try { update.Write(folder.FullName, destination, "1.1"); }
        finally { folder.Delete(true); }
    }
}
