using System.Text;
using System.Xml.Linq;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Editing;
using PDFStudio.Security;

namespace PDFStudio.Core.Compliance;

public enum ColorRenderingIntent
{
    Perceptual = 0,
    RelativeColorimetric = 1,
    Saturation = 2,
    AbsoluteColorimetric = 3
}

public sealed record PdfOutputIntent(string? ProfilePath, string? Identifier, string? Condition);

public static class PrintCopyExporter
{
    public const string FastWebView = "PDF linearizado";
    public const string Deterministic = "PDF com gravação reproduzível";
    public static IReadOnlyList<string> Formats { get; } = Array.AsReadOnly(new[]
        { "PDF/A-2b", "PDF/A-2u", "PDF/A-2a", "PDF/A-1b", "PDF/A-3b", "PDF/A-3u", "PDF/A-3a", "PDF/X-1a:2001", "PDF/X-3:2002", "PDF/X-4", "PDF/E-1", "PDF/VT-1", FastWebView, Deterministic });

    public static async Task ExportAsync(string source, string destination, string format, string? cmykProfile,
        CancellationToken token, PdfOutputIntent? intent = null,
        ColorRenderingIntent renderingIntent = ColorRenderingIntent.RelativeColorimetric,
        bool blackPointCompensation = true)
    {
        var input = Path.GetFullPath(source);
        var output = Path.GetFullPath(destination);
        if (string.Equals(input, output, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha outro nome para a cópia.");
        if (!Formats.Contains(format)) throw new ArgumentOutOfRangeException(nameof(format));
        if (format is FastWebView or Deterministic)
        {
            var staged = Path.Combine(Path.GetDirectoryName(output)!, $".pdfstudio-{Guid.NewGuid():N}.pdf");
            try
            {
                await Task.Run(() =>
                {
                    var qpdf = new QpdfTool();
                    bool linear = format == FastWebView;
                    var result = qpdf.Run([linear ? "--linearize" : "--deterministic-id", input, staged], token);
                    if (!result.Success) throw new IOException(result.StandardError);
                    var check = qpdf.Run([linear ? "--check-linearization" : "--check", staged], token);
                    if (!check.Success || (linear && check.StandardOutput.Contains("not linearized", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException($"Falha ao validar o PDF exportado. {check.StandardError}");
                }, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                File.Move(staged, output, overwrite: true);
            }
            finally { File.Delete(staged); }
            return;
        }
        var archival = format.StartsWith("PDF/A-", StringComparison.Ordinal);
        bool isPdfE = format == "PDF/E-1";
        bool isPdfVt = format == "PDF/VT-1";
        var profile = intent?.ProfilePath?.Trim();
        bool defaultArchiveProfile = (archival || isPdfE || isPdfVt) && string.IsNullOrEmpty(profile);
        if (string.IsNullOrEmpty(profile))
            profile = (archival || isPdfE || isPdfVt)
                ? Path.Combine(GhostscriptRunner.DirectoryPath(), "iccprofiles", "srgb.icc")
                : cmykProfile ?? throw new ArgumentException("Selecione o perfil ICC da gráfica.");
        var stage = new DirectoryInfo(Path.GetDirectoryName(output)!).CreateSubdirectory(".pdfstudio-" + Guid.NewGuid().ToString("N"));
        try
        {
            var icc = Path.Combine(stage.FullName, "profile.icc");
            File.Copy(profile, icc);
            (string strategy, int channels) color;
            using (var stream = File.OpenRead(icc))
            {
                var header = new byte[128];
                stream.ReadExactly(header);
                if (Encoding.ASCII.GetString(header, 36, 4) != "acsp")
                    throw new InvalidDataException("O arquivo não contém um perfil ICC.");
                color = Encoding.ASCII.GetString(header, 16, 4) switch
                {
                    "RGB " when format != "PDF/X-1a:2001" => ("RGB", 3),
                    "CMYK" => ("CMYK", 4),
                    "GRAY" => ("Gray", 1),
                    _ => throw new InvalidDataException("O espaço de cor do perfil ICC não corresponde à exportação.")
                };
            }
            var identifier = intent?.Identifier?.Trim();
            if (string.IsNullOrEmpty(identifier)) identifier = defaultArchiveProfile ? "sRGB" : Path.GetFileNameWithoutExtension(profile);
            string condition = string.IsNullOrWhiteSpace(intent?.Condition) ? "" : "/OutputCondition " + PdfString(intent.Condition.Trim());
            var standard = format switch
            {
                "PDF/A-1b" => "-dPDFA=1",
                "PDF/A-2b" or "PDF/A-2u" or "PDF/A-2a" => "-dPDFA=2",
                "PDF/A-3b" or "PDF/A-3u" or "PDF/A-3a" => "-dPDFA=3",
                "PDF/X-1a:2001" => "-dPDFX=1",
                "PDF/X-3:2002" => "-dPDFX=3",
                "PDF/E-1" => "-dCompatibilityLevel=1.6",
                _ => "-dPDFX=4"
            };
            var info = format switch
            {
                _ when archival => "",
                "PDF/E-1" => "/Trapped /False",
                "PDF/X-1a:2001" => "/GTS_PDFXVersion (PDF/X-1:2001) /GTS_PDFXConformance (PDF/X-1a:2001) /Trapped /False",
                "PDF/VT-1" => "/GTS_PDFXVersion (PDF/X-4) /Trapped /False",
                _ => $"/GTS_PDFXVersion ({format}) /Trapped /False"
            };
            var intentSubtype = isPdfE ? "GTS_PDFA1" : archival ? "GTS_PDFA1" : "GTS_PDFX";
            var embedAll = isPdfE ? "<</NeverEmbed [] /EmbedAllFonts true>> setdistillerparams\n" : "";
            var prefix = $$"""
                %!
                {{embedAll}}[ /Title {{PdfString(Path.GetFileNameWithoutExtension(output))}} {{info}} /DOCINFO pdfmark
                [/_objdef {profile} /type /stream /OBJ pdfmark
                [{profile} << /N {{color.channels}} >> /PUT pdfmark
                [{profile} (profile.icc) (r) file /PUT pdfmark
                [/_objdef {intent} /type /dict /OBJ pdfmark
                [{intent} << /Type /OutputIntent /S /{{intentSubtype}}
                    /DestOutputProfile {profile} /OutputConditionIdentifier {{PdfString(identifier)}} {{condition}}
                    >> /PUT pdfmark
                [{Catalog} << /OutputIntents [{intent}] >> /PUT pdfmark
                """;
            File.WriteAllText(Path.Combine(stage.FullName, "intent.ps"), prefix, Encoding.ASCII);
            await GhostscriptRunner.RunAsync(stage.FullName, [standard, "-dPDFACompatibilityPolicy=2",
                "-sColorConversionStrategy=" + color.strategy,
                "-dRenderIntent=" + (int)renderingIntent,
                "-dBlackPtComp=" + (blackPointCompensation ? "1" : "0"),
                "-sOutputICCProfile=profile.icc", "--permit-file-read=profile.icc", "-sDEVICE=pdfwrite",
                "-sOutputFile=copy.pdf", "-f", "intent.ps", input], token).ConfigureAwait(false);
            var generated = Path.Combine(stage.FullName, "copy.pdf");
            if (archival && format[^1] is 'u' or 'a')
            {
                if (format[^1] == 'a')
                {
                    var tagged = Path.Combine(stage.FullName, "copy-tagged.pdf");
                    await AccessibilitySetup.ApplyAsync(
                        generated,
                        tagged,
                        autoTag: true,
                        tabOrder: true,
                        language: "pt-BR",
                        title: Path.GetFileNameWithoutExtension(output),
                        token).ConfigureAwait(false);
                    File.Move(tagged, generated, overwrite: true);
                }

                var updated = Path.Combine(stage.FullName, "copy-level.pdf");
                var conformance = char.ToUpperInvariant(format[^1]).ToString();
                UpdatePdfAConformance(generated, updated, conformance, token);
                File.Move(updated, generated, overwrite: true);
            }
            if (isPdfE)
            {
                var updated = Path.Combine(stage.FullName, "copy-pdfe.pdf");
                AppendStandardXmpElement(generated, updated, "pdfe", "http://www.aiim.org/pdfe/ns/id/",
                    new Dictionary<string, string> { ["ISO_PDFEVersion"] = "PDF/E-1" }, token);
                File.Move(updated, generated, overwrite: true);
            }
            if (isPdfVt)
            {
                int pageCount;
                using (var doc = UglyToad.PdfPig.PdfDocument.Open(generated, PdfReadOptions.Create()))
                    pageCount = Math.Max(1, doc.NumberOfPages);

                var withDPart = Path.Combine(stage.FullName, "copy-dpart.pdf");
                PdfDocumentParts.WriteToCopy(
                    generated,
                    withDPart,
                    new DPartDocumentStructure(
                        ["Document", "Recipient"],
                        new DPartNode("Batch", 1, pageCount,
                            new Dictionary<string, string> { ["Recipient"] = "All", ["DocumentType"] = "Transactional" })),
                    token,
                    setPdf20Version: false);

                var updated = Path.Combine(stage.FullName, "copy-pdfvt.pdf");
                AppendStandardXmpElement(withDPart, updated, "pdfvtid", "http://www.npes.org/pdfvt/ns/id/",
                    new Dictionary<string, string>
                    {
                        ["GTS_PDFVTVersion"] = "PDF/VT-1",
                        ["GTS_PDFVTModDate"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssK")
                    }, token);
                File.Move(updated, generated, overwrite: true);
            }
            if (archival)
            {
                var report = await Task.Run(() => PdfAEngine.Validate(generated, format), token).ConfigureAwait(false);
                if (!report.IsCompliant) throw new InvalidDataException(string.Join(Environment.NewLine, report.Issues.Select(i => i.Message)));
            }
            else
            {
                var issues = await Task.Run(() => PrintPreflight.Inspect(generated, format, token), token).ConfigureAwait(false);
                if (issues.Count > 0) throw new InvalidDataException(string.Join(Environment.NewLine, issues));
            }
            token.ThrowIfCancellationRequested();
            File.Move(generated, output, overwrite: true);
        }
        finally { if (Directory.Exists(stage.FullName)) Directory.Delete(stage.FullName, true); }
    }

    private static void UpdatePdfAConformance(string source, string destination, string conformance, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var xml = PdfXmpPacket.Read(source) ?? throw new InvalidDataException("O PDF/A gerado não contém pacote XMP de conformidade.");
        var document = PdfXmpPacket.Parse(xml);
        XNamespace pdfaid = "http://www.aiim.org/pdfa/ns/id/";
        bool updated = false;
        foreach (var element in document.Descendants(pdfaid + "conformance"))
        {
            element.Value = conformance;
            updated = true;
        }
        foreach (var attribute in document.Descendants().Attributes(pdfaid + "conformance"))
        {
            attribute.Value = conformance;
            updated = true;
        }
        if (!updated)
            throw new InvalidDataException("O pacote XMP não contém pdfaid:conformance.");

        var xmpText = "<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n"
            + document.Root!.ToString(SaveOptions.DisableFormatting)
            + "\n<?xpacket end=\"w\"?>";
        var xmpBytes = Encoding.UTF8.GetBytes(xmpText);

        var sourceBytes = File.ReadAllBytes(source);
        using var reader = Split.PdfTextObjectReader.OpenSignatureSnapshot(sourceBytes);
        int rootObjNum = reader.RootObjectNumber();
        var catalogDict = reader.DictionaryOf(rootObjNum)
            ?? throw new InvalidDataException("Catálogo PDF ausente ao atualizar conformidade PDF/A.");
        int nextObjNum = Math.Max(reader.HighestIndexedObject, PdfAEngine.FindMaxObjectNumber(Encoding.Latin1.GetString(sourceBytes), reader.HighestIndexedObject)) + 1;
        var updatedCatalog = PdfAEngine.SetEntry(catalogDict, "Metadata", $"{nextObjNum} 0 R");
        if (string.Equals(conformance, "A", StringComparison.Ordinal)
            && PdfDictionaryText.FindTopLevelKey(updatedCatalog, "MarkInfo") < 0)
        {
            updatedCatalog = PdfAEngine.SetEntry(updatedCatalog, "MarkInfo", "<< /Marked true >>");
        }

        var objects = new List<(int ObjNum, byte[] BodyBytes)>
        {
            (nextObjNum, PdfAEngine.BuildStreamObjBytes(nextObjNum, $"<< /Type /Metadata /Subtype /XML /Length {xmpBytes.Length} >>", xmpBytes)),
            (rootObjNum, Encoding.Latin1.GetBytes($"{rootObjNum} {reader.GenerationOf(rootObjNum)} obj\n{updatedCatalog}\nendobj\n"))
        };
        PdfAEngine.AppendIncrementalObjects(sourceBytes, destination, objects, nextObjNum, rootObjNum, reader);
    }

    private static void AppendStandardXmpElement(
        string source,
        string destination,
        string prefix,
        string namespaceUri,
        IReadOnlyDictionary<string, string> properties,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var existingXml = PdfXmpPacket.Read(source);
        XDocument document;
        XNamespace rdfNs = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        XNamespace xNs = "adobe:ns:meta/";
        XNamespace extNs = namespaceUri;

        if (!string.IsNullOrWhiteSpace(existingXml))
        {
            document = PdfXmpPacket.Parse(existingXml);
        }
        else
        {
            document = new XDocument(
                new XElement(xNs + "xmpmeta",
                    new XAttribute(XNamespace.Xmlns + "x", xNs.NamespaceName),
                    new XElement(rdfNs + "RDF",
                        new XAttribute(XNamespace.Xmlns + "rdf", rdfNs.NamespaceName))));
        }

        var rdf = document.Descendants(rdfNs + "RDF").FirstOrDefault()
            ?? throw new InvalidDataException("Pacote XMP sem elemento rdf:RDF.");
        var desc = new XElement(rdfNs + "Description",
            new XAttribute(rdfNs + "about", ""),
            new XAttribute(XNamespace.Xmlns + prefix, extNs.NamespaceName));
        foreach (var (key, value) in properties)
            desc.Add(new XElement(extNs + key, value));
        rdf.Add(desc);

        var xmpText = "<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n"
            + document.Root!.ToString(SaveOptions.DisableFormatting)
            + "\n<?xpacket end=\"w\"?>";
        var xmpBytes = Encoding.UTF8.GetBytes(xmpText);

        var sourceBytes = File.ReadAllBytes(source);
        using var reader = Split.PdfTextObjectReader.OpenSignatureSnapshot(sourceBytes);
        int rootObjNum = reader.RootObjectNumber();
        var catalogDict = reader.DictionaryOf(rootObjNum)
            ?? throw new InvalidDataException("Catálogo PDF ausente ao gravar XMP.");
        int nextObjNum = Math.Max(reader.HighestIndexedObject, PdfAEngine.FindMaxObjectNumber(Encoding.Latin1.GetString(sourceBytes), reader.HighestIndexedObject)) + 1;
        var updatedCatalog = PdfAEngine.SetEntry(catalogDict, "Metadata", $"{nextObjNum} 0 R");

        var objects = new List<(int ObjNum, byte[] BodyBytes)>
        {
            (nextObjNum, PdfAEngine.BuildStreamObjBytes(nextObjNum, $"<< /Type /Metadata /Subtype /XML /Length {xmpBytes.Length} >>", xmpBytes)),
            (rootObjNum, Encoding.Latin1.GetBytes($"{rootObjNum} {reader.GenerationOf(rootObjNum)} obj\n{updatedCatalog}\nendobj\n"))
        };
        PdfAEngine.AppendIncrementalObjects(sourceBytes, destination, objects, nextObjNum, rootObjNum, reader);
    }

    private static string PdfString(string value) =>
        "<FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(value)) + ">";
}
