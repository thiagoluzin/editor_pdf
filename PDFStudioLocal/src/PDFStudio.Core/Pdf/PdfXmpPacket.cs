using PDFStudio.Security;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Core.Pdf;

public static class PdfXmpPacket
{
    public const string Empty = """
        <x:xmpmeta xmlns:x="adobe:ns:meta/">
          <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" />
          </rdf:RDF>
        </x:xmpmeta>
        """;

    public static string? Read(string path)
    {
        using var pdf = PdfDocument.Open(path, PdfReadOptions.Create());
        return ReadXml(pdf)?.ToString(SaveOptions.DisableFormatting);
    }

    private static XDocument? ReadXml(PdfDocument pdf)
    {
        if (!pdf.TryGetXmpMetadata(out var packet)) return null;
        using var stream = new MemoryStream(packet.GetXmlMemory().ToArray());
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    public static IReadOnlyList<string> ReadDeclaredStandards(string path)
    {
        using var pdf = PdfDocument.Open(path, PdfReadOptions.Create());
        var declarations = new List<string>();
        var info = pdf.Information.DocumentInformationDictionary;
        foreach (var key in new[] { "GTS_PDFXVersion", "GTS_PDFXConformance" })
        {
            var token = PdfTokenNavigator.Resolve(pdf, PdfTokenNavigator.Get(info, key));
            string? value = token switch { StringToken s => s.Data, HexToken h => h.Data, _ => null };
            if (!string.IsNullOrWhiteSpace(value)) declarations.Add(value.Trim() + " (Info)");
        }

        XDocument? xmp;
        try { xmp = ReadXml(pdf); }
        catch (XmlException) { declarations.Add("Não foi possível ler o XML dos metadados XMP."); return declarations; }
        var descriptions = DocumentDescriptions(xmp);
        XNamespace accessible = "http://www.aiim.org/pdfua/ns/id/";
        XNamespace print = "http://www.npes.org/pdfx/ns/id/";
        string? Property(XName name) => XmpProperty(descriptions, name);
        if (ArchiveLevel(descriptions) is { } level) declarations.Add(level + " (XMP)");
        if (Property(accessible + "part") is { } ua)
        {
            string revision = Property(accessible + "rev") is { } rev ? ":" + rev : "";
            declarations.Add("PDF/UA-" + ua + revision + " (XMP)");
        }
        foreach (var name in new[] { "GTS_PDFXVersion", "GTS_PDFXConformance" })
            if (Property(print + name) is { } value) declarations.Add(value + " (XMP)");
        return declarations.Distinct().ToArray();
    }

    public static string? ReadArchiveLevel(string path)
    {
        using var pdf = PdfDocument.Open(path, PdfReadOptions.Create());
        return ArchiveLevel(DocumentDescriptions(ReadXml(pdf)));
    }

    private static XElement[] DocumentDescriptions(XDocument? xmp)
    {
        XNamespace rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        return xmp?.Descendants(rdf + "RDF").Where(node => !node.Ancestors(rdf + "RDF").Any())
            .Elements(rdf + "Description").Where(d => string.IsNullOrEmpty((string?)d.Attribute(rdf + "about"))).ToArray() ?? [];
    }

    private static string? XmpProperty(XElement[] descriptions, XName name) =>
        descriptions.SelectMany(d => d.Attributes(name).Select(a => a.Value).Concat(d.Elements(name).Select(e => e.Value)))
            .Select(value => value.Trim()).FirstOrDefault(value => value.Length > 0);

    private static string? ArchiveLevel(XElement[] descriptions)
    {
        XNamespace archive = "http://www.aiim.org/pdfa/ns/id/";
        return XmpProperty(descriptions, archive + "part") is { } part
            ? "PDF/A-" + part + XmpProperty(descriptions, archive + "conformance")?.ToLowerInvariant() : null;
    }

    public static XDocument Parse(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        XName rdf = XName.Get("RDF", "http://www.w3.org/1999/02/22-rdf-syntax-ns#");
        if (document.Root?.Name != rdf && !(document.Root?.Name == XName.Get("xmpmeta", "adobe:ns:meta/") && document.Root.Element(rdf) is not null))
            throw new InvalidDataException("O pacote XMP precisa conter o elemento rdf:RDF.");
        return document;
    }

    public static async Task RemoveStandardIdentificationAsync(string source, string destination, string standard, CancellationToken token)
    {
        string id = standard switch { "PDF/A" => "pdfa", "PDF/X" => "pdfx", _ => throw new ArgumentOutOfRangeException(nameof(standard)) };
        await PdfCraftCommands.OnDocumentAsync(source, [new JsonObject { ["tool"] = "standards_remove_id",
            ["args"] = new JsonObject { ["doc"] = 1, ["standard"] = id } }], destination, token).ConfigureAwait(false);
    }

    public static void Write(string source, string destination, string xml, CancellationToken token)
    {
        var document = Parse(xml);
        var update = new PdfCatalogUpdate(source, token);
        update.Catalog["/Metadata"] = update.NextReference;
        var folder = Directory.CreateTempSubdirectory("pdfstudio-xmp-");
        try
        {
            var packet = Path.Combine(folder.FullName, "pacote.xmp");
            using (var writer = XmlWriter.Create(packet, new XmlWriterSettings { Encoding = new UTF8Encoding(false),
                OmitXmlDeclaration = document.Declaration is null, NewLineHandling = NewLineHandling.None }))
                document.Save(writer);
            update.SetStream(update.NextReference, new JsonObject { ["/Type"] = "/Metadata", ["/Subtype"] = "/XML" }, packet);
            update.Write(folder.FullName, destination, "1.4");
        }
        finally { folder.Delete(true); }
    }
}
