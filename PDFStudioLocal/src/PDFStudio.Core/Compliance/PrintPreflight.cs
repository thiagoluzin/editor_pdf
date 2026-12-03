using System.Text.Json.Nodes;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using PDFStudio.Core.Editing;

namespace PDFStudio.Core.Compliance;

/// <summary>Inspeções de produção sobre os objetos e as caixas do PDF que será enviado à gráfica.</summary>
public static class PrintPreflight
{
    public static IReadOnlyList<string> Profiles { get; } = ["PDF/X-1a:2001", "PDF/X-3:2002", "PDF/X-4", "PDF/E-1", "PDF/VT-1"];

    public static IReadOnlyList<string> Inspect(string path, string profile, CancellationToken token = default)
    {
        if (!Profiles.Contains(profile)) throw new ArgumentOutOfRangeException(nameof(profile));
        bool isPdfE = profile == "PDF/E-1";
        bool isPdfVt = profile == "PDF/VT-1";
        bool checkPdfXBoxesAndIntents = !isPdfE;
        var result = new QpdfTool().Run(["--json", "--json-key=qpdf", "--json-key=pages", "--json-stream-data=none",
            Path.GetFullPath(path)], token);
        if (!result.Success) throw new IOException(result.StandardError.Trim());
        var json = JsonNode.Parse(result.StandardOutput) ?? throw new InvalidDataException("O PDF não pôde ser lido.");
        var objects = json["qpdf"]![1]!.AsObject();
        JsonNode? Resolve(JsonNode? node)
        {
            if (node is JsonValue v && v.TryGetValue<string>(out var id) && id.EndsWith(" R", StringComparison.Ordinal))
            {
                var obj = objects["obj:" + id];
                return obj?["value"] ?? obj?["stream"]?["dict"];
            }
            return node;
        }
        var trailer = objects["trailer"]!["value"]!;
        var catalog = Resolve(trailer["/Root"])!.AsObject();
        var info = Resolve(trailer["/Info"]);
        var issues = new List<string>();
        if (trailer["/Encrypt"] is not null) issues.Add("Documento protegido por criptografia.");
        if (checkPdfXBoxesAndIntents)
        {
            if (string.IsNullOrWhiteSpace(((string?)info?["/Title"])?.Replace("u:", ""))) issues.Add("Título do documento ausente.");
            if ((string?)info?["/Trapped"] is not ("/True" or "/False")) issues.Add("Indicação de trapping ausente ou indefinida.");
            var version = profile == "PDF/X-1a:2001" ? "PDF/X-1:2001" : profile;
            if ((string?)info?["/GTS_PDFXVersion"] != "u:" + version && profile is not ("PDF/X-4" or "PDF/VT-1"))
                issues.Add($"Identificação da versão {version} ausente no dicionário Info.");
            if (profile == "PDF/X-1a:2001" && (string?)info?["/GTS_PDFXConformance"] != "u:" + profile)
                issues.Add("Identificação da conformidade PDF/X-1a:2001 ausente.");
            if ((profile is "PDF/X-4" or "PDF/VT-1") && !HasX4Metadata(path, (string?)catalog["/Metadata"], token))
                issues.Add("Identificação PDF/X-4 ausente ou inválida nos metadados XMP.");
        }
        if (isPdfE && !HasXmpProperty(path, (string?)catalog["/Metadata"], "http://www.aiim.org/pdfe/ns/id/", "ISO_PDFEVersion", "PDF/E-1", token))
            issues.Add("Identificação ISO_PDFEVersion (PDF/E-1) ausente nos metadados XMP.");
        if (isPdfVt)
        {
            if (Resolve(catalog["/DPartRoot"]) is not JsonObject dpart || (string?)dpart["/Type"] != "/DPartRoot")
                issues.Add("Catálogo PDF/VT-1 sem estrutura /DPartRoot.");
            if (!HasXmpProperty(path, (string?)catalog["/Metadata"], "http://www.npes.org/pdfvt/ns/id/", "GTS_PDFVTVersion", "PDF/VT-1", token))
                issues.Add("Identificação GTS_PDFVTVersion (PDF/VT-1) ausente nos metadados XMP.");
        }

        if (checkPdfXBoxesAndIntents)
        {
            var intents = Resolve(catalog["/OutputIntents"]) as JsonArray;
            var printIntents = intents?.Select(Resolve).OfType<JsonObject>().Where(i => i["/S"]?.ToString() == "/GTS_PDFX").ToList() ?? [];
            if (printIntents.Count != 1) issues.Add("O catálogo deve indicar uma única condição de impressão PDF/X.");
            else
            {
                var intent = printIntents[0]!;
                if (string.IsNullOrWhiteSpace(((string?)intent["/OutputConditionIdentifier"])?.Replace("u:", ""))) issues.Add("Identificador da condição de impressão ausente.");
                var iccRef = intent["/DestOutputProfile"]?.ToString();
                var icc = Resolve(intent["/DestOutputProfile"]) as JsonObject;
                if (profile is "PDF/X-4" or "PDF/VT-1" && icc is null) issues.Add("Perfil ICC de saída não incorporado.");
                if (icc is not null)
                {
                    var channels = (int?)icc["/N"];
                    if (channels is not (1 or 3 or 4)) issues.Add("Número de canais inválido no perfil ICC.");
                    if (profile == "PDF/X-1a:2001" && channels == 3) issues.Add("O perfil de saída PDF/X-1a deve ser CMYK ou cinza.");
                    if (iccRef is null || !iccRef.EndsWith(" R", StringComparison.Ordinal) ||
                        !HasValidProfileAsync(path, iccRef, channels, token).GetAwaiter().GetResult())
                        issues.Add("Cabeçalho, tamanho ou espaço de cor inválido nos dados do perfil ICC.");
                }
            }
        }
        var index = 0;
        foreach (var entry in json["pages"]!.AsArray())
        {
            index++;
            var page = Resolve(entry!["object"])!;
            var trim = Resolve(page["/TrimBox"]) as JsonArray;
            var art = Resolve(page["/ArtBox"]) as JsonArray;
            if (checkPdfXBoxesAndIntents && (trim is null) == (art is null))
                issues.Add($"Página {index} · defina uma caixa de acabamento (TrimBox ou ArtBox).");
            var visited = new HashSet<JsonNode>(ReferenceEqualityComparer.Instance);
            var parent = page;
            JsonArray? media = null;
            while (parent is JsonObject tree && visited.Add(parent))
            {
                if (Resolve(tree["/MediaBox"]) is JsonArray m) { media = m; break; }
                parent = Resolve(tree["/Parent"]);
            }
            var bleed = Resolve(page["/BleedBox"]) as JsonArray;
            if (media is null || !PositiveBox(media)) issues.Add($"Página {index} · MediaBox inválida.");
            else if (new[] { trim, art, bleed }.OfType<JsonArray>().Any(b => !PositiveBox(b) || !Contains(media, b)))
                issues.Add($"Página {index} · caixa vazia ou fora da MediaBox.");
            if ((trim ?? art) is { } box && bleed is not null && !Contains(bleed, box))
                issues.Add($"Página {index} · a sangria não contém a caixa de acabamento.");
        }
        foreach (var (id, value) in objects)
        {
            token.ThrowIfCancellationRequested();
            if (!id.StartsWith("obj:", StringComparison.Ordinal)) continue;
            if ((value?["value"] ?? value?["stream"]?["dict"]) is not JsonObject d) continue;
            var type = d["/Type"]?.ToString();
            var subtype = d["/Subtype"]?.ToString();
            var location = "Objeto " + id[4..] + " · ";
            if (type == "/Font" && subtype is not ("/Type0" or "/Type3"))
            {
                var fd = Resolve(d["/FontDescriptor"]);
                if (fd?["/FontFile"] is null && fd?["/FontFile2"] is null && fd?["/FontFile3"] is null)
                    issues.Add(location + $"fonte {d["/BaseFont"]} não incorporada.");
            }
            if (d["/S"]?.ToString() == "/JavaScript") issues.Add(location + "ação JavaScript presente.");
            if (profile is not ("PDF/X-4" or "PDF/E-1" or "PDF/VT-1") && (type == "/OCG" || catalog["/OCProperties"] is not null && type == "/Catalog"))
                issues.Add(location + "conteúdo opcional declarado.");
            if (profile is not ("PDF/X-4" or "PDF/E-1" or "PDF/VT-1") && (OpacityBelowOne(d["/CA"]) || OpacityBelowOne(d["/ca"]) ||
                (d["/SMask"] is { } mask && mask.ToString() != "/None") || (Resolve(d["/Group"]) as JsonObject)?["/S"]?.ToString() == "/Transparency"))
                issues.Add(location + "transparência declarada para um perfil que exige achatamento.");
        }
        return issues;
    }

    private static async Task<bool> HasValidProfileAsync(string path, string reference, int? channels, CancellationToken token)
    {
        var qpdf = new QpdfTool().ExecutablePath ?? throw new FileNotFoundException("qpdf indisponível.");
        var info = new ProcessStartInfo(qpdf) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "--show-object=" + reference[..^2].Replace(' ', ','), "--filtered-stream-data", Path.GetFullPath(path) } };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        timeout.Token.ThrowIfCancellationRequested();
        using var process = Process.Start(info) ?? throw new IOException("Falha ao abrir o perfil de saída.");
        var error = process.StandardError.ReadToEndAsync();
        var header = new byte[128];
        var buffer = new byte[65536];
        long size = 0;
        try
        {
            var stream = process.StandardOutput.BaseStream;
            int read;
            while ((read = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (size < header.Length) Array.Copy(buffer, 0, header, (int)size, Math.Min(read, header.Length - (int)size));
                size += read;
            }
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            await error.ConfigureAwait(false);
        }
        finally
        {
            if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync().ConfigureAwait(false); }
        }
        var length = BinaryPrimitives.ReadUInt32BigEndian(header);
        var expected = Encoding.ASCII.GetString(header, 16, 4) switch { "CMYK" => 4, "GRAY" => 1, "RGB " or "Lab " or "XYZ " => 3, _ => 0 };
        return process.ExitCode == 0 && size >= 128 && length >= 128 && length <= size &&
            header.AsSpan(36, 4).SequenceEqual("acsp"u8) && expected == channels;
    }

    private static bool HasX4Metadata(string path, string? reference, CancellationToken token) =>
        HasXmpProperty(path, reference, "http://www.npes.org/pdfx/ns/id/", "GTS_PDFXVersion", "PDF/X-4", token);

    private static bool HasXmpProperty(
        string path,
        string? reference,
        string namespaceUri,
        string localName,
        string expectedValue,
        CancellationToken token)
    {
        if (reference is null || !reference.EndsWith(" R", StringComparison.Ordinal)) return false;
        var result = new QpdfTool().Run(["--json-output", "--json-object=" + reference[..^2].Replace(' ', ','),
            "--decode-level=all", "--json-stream-data=inline", Path.GetFullPath(path)], token);
        if (!result.Success) throw new IOException(result.StandardError.Trim());
        var data = (string?)JsonNode.Parse(result.StandardOutput)?["qpdf"]?[1]?["obj:" + reference]?["stream"]?["data"];
        if (data is null) return false;
        using var stream = new MemoryStream(Convert.FromBase64String(data));
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        try
        {
            var xml = XDocument.Load(reader);
            XName key = XName.Get(localName, namespaceUri);
            return xml.Descendants(key).Any(n => string.Equals(n.Value.Trim(), expectedValue, StringComparison.Ordinal)) ||
                xml.Descendants().Attributes(key).Any(a => string.Equals(a.Value.Trim(), expectedValue, StringComparison.Ordinal));
        }
        catch (XmlException) { return false; }
    }

    private static bool OpacityBelowOne(JsonNode? value) => value is JsonValue n && n.TryGetValue<double>(out var alpha) && alpha < 1;
    private static bool PositiveBox(JsonArray box) => box.Count == 4 &&
        box.All(v => v is JsonValue n && n.TryGetValue<double>(out var d) && double.IsFinite(d)) &&
        (double?)box[0] < (double?)box[2] && (double?)box[1] < (double?)box[3];
    private static bool Contains(JsonArray outer, JsonArray inner) => PositiveBox(outer) && PositiveBox(inner) &&
        (double?)outer[0] <= (double?)inner[0] && (double?)outer[1] <= (double?)inner[1] &&
        (double?)outer[2] >= (double?)inner[2] && (double?)outer[3] >= (double?)inner[3];
}
