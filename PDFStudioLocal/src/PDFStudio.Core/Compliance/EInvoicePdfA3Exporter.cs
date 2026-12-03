using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Split;

namespace PDFStudio.Core.Compliance;

public sealed record EInvoiceOptions(
    string XmlFilePath,
    string AttachmentName = "factur-x.xml",
    string ConformanceLevel = "BASIC",
    string Version = "1.0",
    string Description = "Electronic Invoice XML (Factur-X / ZUGFeRD)");

public sealed record EInvoiceInfo(
    string AttachmentKey,
    string FileName,
    string? Relationship,
    string? ConformanceLevel,
    string XmlContent);

/// <summary>
/// Embute faturas eletrônicas XML (Factur-X / ZUGFeRD) em PDF/A-3b validado pelo veraPDF
/// com /AF (/AFRelationship /Alternative) e extensão XMP fx:.
/// </summary>
public static class EInvoicePdfA3Exporter
{
    private const string FxNs = "urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#";

    public static async Task<EInvoiceInfo> ExportAsync(
        string sourcePdf,
        string destinationPdf,
        EInvoiceOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDest = Path.GetFullPath(destinationPdf);
        var fullXml = Path.GetFullPath(options.XmlFilePath);
        if (!File.Exists(fullSource)) throw new FileNotFoundException("PDF não encontrado.", fullSource);
        if (!File.Exists(fullXml)) throw new FileNotFoundException("XML da fatura não encontrado.", fullXml);
        if (string.Equals(fullSource, fullDest, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um destino diferente da origem.");

        var xmlText = await File.ReadAllTextAsync(fullXml, Encoding.UTF8, ct).ConfigureAwait(false);
        using (var reader = XmlReader.Create(new StringReader(xmlText),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
        {
            _ = XDocument.Load(reader);
        }

        var stageDir = Directory.CreateTempSubdirectory("pdfstudio-einvoice-");
        try
        {
            var pdfA3Path = Path.Combine(stageDir.FullName, "base-pdfa3.pdf");
            await PrintCopyExporter.ExportAsync(fullSource, pdfA3Path, "PDF/A-3b", null, ct).ConfigureAwait(false);

            var finalStaged = Path.Combine(stageDir.FullName, "final-einvoice.pdf");
            EmbedXmlAndFacturXXmpIncremental(pdfA3Path, finalStaged, xmlText, options, ct);

            var report = await Task.Run(() => PdfAEngine.Validate(finalStaged, "PDF/A-3b"), ct).ConfigureAwait(false);
            if (!report.IsCompliant)
                throw new InvalidDataException("PDF/A-3 com fatura falhou na validação: " + string.Join("; ", report.Issues.Select(i => i.Message)));

            var destDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
            File.Move(finalStaged, fullDest, overwrite: true);

            return new EInvoiceInfo(
                options.AttachmentName,
                options.AttachmentName,
                "Alternative",
                options.ConformanceLevel,
                xmlText);
        }
        finally
        {
            try { stageDir.Delete(recursive: true); } catch { }
        }
    }

    public static EInvoiceInfo? TryRead(string pdfPath, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(pdfPath);
        if (!File.Exists(full)) return null;

        var members = PdfPortfolio.ListMembers(full, ct);
        var xmlMember = members.FirstOrDefault(m =>
            string.Equals(m.Key, "factur-x.xml", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(m.Key, "zugferd-invoice.xml", StringComparison.OrdinalIgnoreCase) ||
            m.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
        if (xmlMember is null) return null;

        var qpdf = new QpdfTool();
        var show = qpdf.Run(["--show-attachment=" + xmlMember.Key, full], ct);
        if (!show.Success || string.IsNullOrWhiteSpace(show.StandardOutput))
            return null;

        string? conformance = null;
        var xmp = PdfXmpPacket.Read(full);
        if (!string.IsNullOrWhiteSpace(xmp))
        {
            try
            {
                var doc = PdfXmpPacket.Parse(xmp);
                XName confName = XName.Get("ConformanceLevel", FxNs);
                conformance = doc.Descendants(confName).FirstOrDefault()?.Value.Trim()
                    ?? doc.Descendants().Attributes(confName).FirstOrDefault()?.Value.Trim();
            }
            catch { }
        }

        return new EInvoiceInfo(
            xmlMember.Key,
            xmlMember.Name,
            xmlMember.Relationship,
            conformance,
            show.StandardOutput);
    }

    private static void EmbedXmlAndFacturXXmpIncremental(
        string sourcePdf,
        string destinationPdf,
        string xmlText,
        EInvoiceOptions options,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var existingXml = PdfXmpPacket.Read(sourcePdf)
            ?? throw new InvalidDataException("Pacote XMP ausente no PDF/A-3b.");
        var doc = PdfXmpPacket.Parse(existingXml);

        XNamespace rdfNs = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        XNamespace pdfaExt = "http://www.aiim.org/pdfa/ns/extension/";
        XNamespace pdfaSchema = "http://www.aiim.org/pdfa/ns/schema#";
        XNamespace pdfaProp = "http://www.aiim.org/pdfa/ns/property#";
        XNamespace fx = FxNs;

        var rdf = doc.Descendants(rdfNs + "RDF").FirstOrDefault()
            ?? throw new InvalidDataException("Elemento rdf:RDF ausente no XMP.");

        rdf.Add(new XElement(rdfNs + "Description",
            new XAttribute(rdfNs + "about", ""),
            new XAttribute(XNamespace.Xmlns + "fx", fx.NamespaceName),
            new XElement(fx + "DocumentType", "INVOICE"),
            new XElement(fx + "DocumentFileName", options.AttachmentName),
            new XElement(fx + "Version", options.Version),
            new XElement(fx + "ConformanceLevel", options.ConformanceLevel)));

        static XElement MakeProp(XNamespace rNs, XNamespace prop, string name, string valueType, string category, string desc) =>
            new(rNs + "li",
                new XAttribute(rNs + "parseType", "Resource"),
                new XElement(prop + "name", name),
                new XElement(prop + "valueType", valueType),
                new XElement(prop + "category", category),
                new XElement(prop + "description", desc));

        rdf.Add(new XElement(rdfNs + "Description",
            new XAttribute(rdfNs + "about", ""),
            new XAttribute(XNamespace.Xmlns + "pdfaExtension", pdfaExt.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "pdfaSchema", pdfaSchema.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "pdfaProperty", pdfaProp.NamespaceName),
            new XElement(pdfaExt + "schemas",
                new XElement(rdfNs + "Bag",
                    new XElement(rdfNs + "li",
                        new XAttribute(rdfNs + "parseType", "Resource"),
                        new XElement(pdfaSchema + "schema", "Factur-X PDFA Extension Schema"),
                        new XElement(pdfaSchema + "namespaceURI", FxNs),
                        new XElement(pdfaSchema + "prefix", "fx"),
                        new XElement(pdfaSchema + "property",
                            new XElement(rdfNs + "Seq",
                                MakeProp(rdfNs, pdfaProp, "DocumentFileName", "Text", "external", "The name of the embedded XML invoice file"),
                                MakeProp(rdfNs, pdfaProp, "DocumentType", "Text", "external", "The type of the hybrid document (INVOICE)"),
                                MakeProp(rdfNs, pdfaProp, "Version", "Text", "external", "The version of the Factur-X standard"),
                                MakeProp(rdfNs, pdfaProp, "ConformanceLevel", "Text", "external", "The conformance level of the embedded XML data"))))))));

        var xmpText = "<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n"
            + doc.Root!.ToString(SaveOptions.DisableFormatting)
            + "\n<?xpacket end=\"w\"?>";
        var xmpBytes = Encoding.UTF8.GetBytes(xmpText);
        var xmlBytes = Encoding.UTF8.GetBytes(xmlText);

        var bytes = File.ReadAllBytes(sourcePdf);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(bytes);
        int rootObjNum = reader.RootObjectNumber();
        var catalogDict = reader.DictionaryOf(rootObjNum)
            ?? throw new InvalidDataException("Catálogo PDF ausente.");
        int nextObjNum = Math.Max(reader.HighestIndexedObject, PdfAEngine.FindMaxObjectNumber(Encoding.Latin1.GetString(bytes), reader.HighestIndexedObject)) + 1;

        int efStreamObj = nextObjNum++;
        int fileSpecObj = nextObjNum++;
        int efNamesLeafObj = nextObjNum++;
        int namesRootObj = nextObjNum++;
        int xmpObj = nextObjNum++;

        var modDate = DateTimeOffset.UtcNow.ToString("'D:'yyyyMMddHHmmss'+00''00'", CultureInfo.InvariantCulture);
        var efDict = $"<< /Type /EmbeddedFile /Subtype /text#2Fxml /Params << /Size {xmlBytes.Length} /ModDate ({modDate}) >> /Length {xmlBytes.Length} >>";

        var escName = PdfLiteral(options.AttachmentName);
        var escDesc = PdfLiteral(options.Description);
        var fileSpecDict = $"<< /Type /Filespec /F {escName} /UF {escName} /Desc {escDesc} /AFRelationship /Alternative /EF << /F {efStreamObj} 0 R /UF {efStreamObj} 0 R >> >>";
        var efNamesDict = $"<< /Names [{escName} {fileSpecObj} 0 R] >>";
        var namesRootDict = $"<< /EmbeddedFiles {efNamesLeafObj} 0 R >>";

        var updatedCatalog = PdfAEngine.SetEntry(catalogDict, "Metadata", $"{xmpObj} 0 R");
        updatedCatalog = PdfAEngine.SetEntry(updatedCatalog, "Names", $"{namesRootObj} 0 R");
        updatedCatalog = PdfAEngine.SetEntry(updatedCatalog, "AF", $"[{fileSpecObj} 0 R]");

        var objects = new List<(int ObjNum, byte[] BodyBytes)>
        {
            (efStreamObj, PdfAEngine.BuildStreamObjBytes(efStreamObj, efDict, xmlBytes)),
            (fileSpecObj, Encoding.Latin1.GetBytes($"{fileSpecObj} 0 obj\n{fileSpecDict}\nendobj\n")),
            (efNamesLeafObj, Encoding.Latin1.GetBytes($"{efNamesLeafObj} 0 obj\n{efNamesDict}\nendobj\n")),
            (namesRootObj, Encoding.Latin1.GetBytes($"{namesRootObj} 0 obj\n{namesRootDict}\nendobj\n")),
            (xmpObj, PdfAEngine.BuildStreamObjBytes(xmpObj, $"<< /Type /Metadata /Subtype /XML /Length {xmpBytes.Length} >>", xmpBytes)),
            (rootObjNum, Encoding.Latin1.GetBytes($"{rootObjNum} {reader.GenerationOf(rootObjNum)} obj\n{updatedCatalog}\nendobj\n"))
        };
        PdfAEngine.AppendIncrementalObjects(bytes, destinationPdf, objects, nextObjNum - 1, rootObjNum, reader);
    }

    private static string PdfLiteral(string text) =>
        "(" + text.Replace("\\", "\\\\", StringComparison.Ordinal)
                  .Replace("(", "\\(", StringComparison.Ordinal)
                  .Replace(")", "\\)", StringComparison.Ordinal) + ")";
}
