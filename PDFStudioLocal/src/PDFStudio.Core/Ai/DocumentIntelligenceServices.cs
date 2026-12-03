using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PDFStudio.Core.Pdf;
using PDFStudio.Security;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Core.Ai;

public sealed record TranslatedPdfResult(string OutputPath, string TargetLanguage, int PageCount);

/// <summary>
/// Traduz o texto extraído de cada página via IAiProvider (desativado por padrão) e gera um novo PDF.
/// </summary>
public static class DocumentTranslator
{
    public static async Task<TranslatedPdfResult> TranslateToPdfAsync(
        string sourcePdf,
        string destinationPdf,
        string targetLanguage,
        IAiProvider provider,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (!provider.IsEnabled)
            throw new InvalidOperationException("Ative um provedor de IA antes de traduzir documentos.");

        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDest = Path.GetFullPath(destinationPdf);
        if (!File.Exists(fullSource)) throw new FileNotFoundException("PDF não encontrado.", fullSource);

        var pagesJson = new JsonArray();
        using (var doc = PdfDocument.Open(fullSource, PdfReadOptions.Create()))
        {
            for (int p = 1; p <= doc.NumberOfPages; p++)
            {
                ct.ThrowIfCancellationRequested();
                var page = doc.GetPage(p);
                var text = string.Join(" ", page.GetWords().Select(w => w.Text));
                if (string.IsNullOrWhiteSpace(text)) text = page.Text ?? "";
                pagesJson.Add(new JsonObject { ["page"] = p, ["text"] = text });
            }
        }

        var requestPayload = new JsonObject
        {
            ["targetLanguage"] = targetLanguage,
            ["pages"] = pagesJson
        };
        var reply = await provider.CompleteAsync(
            new AiCompletionRequest("translate", "Traduza cada página preservando o significado.", requestPayload.ToJsonString()),
            ct).ConfigureAwait(false);

        var translatedPages = AltTextSuggestionService.ParseJsonArrayLenient(reply.Content);
        var stage = fullDest + $".{Guid.NewGuid():N}.tmp";
        try
        {
            var destDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);

            using (var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var outDoc = SKDocument.CreatePdf(stream))
            {
                using var titleFont = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold), 13f);
                using var bodyFont = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Normal), 11f);
                using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };

                foreach (var node in translatedPages)
                {
                    int pageNum = (int?)node?["page"] ?? 1;
                    var text = (string?)node?["translatedText"] ?? "";
                    using var canvas = outDoc.BeginPage(595f, 842f);
                    canvas.Clear(SKColors.White);
                    canvas.DrawText($"Tradução ({targetLanguage}) · Página {pageNum}", 42f, 48f, SKTextAlign.Left, titleFont, paint);

                    float y = 76f;
                    foreach (var line in WrapLines(text, bodyFont, 510f))
                    {
                        if (y > 800f) break;
                        canvas.DrawText(line, 42f, y, SKTextAlign.Left, bodyFont, paint);
                        y += 16f;
                    }
                    outDoc.EndPage();
                }
                outDoc.Close();
            }

            File.Move(stage, fullDest, overwrite: true);
            return new TranslatedPdfResult(fullDest, targetLanguage, Math.Max(1, translatedPages.Count));
        }
        finally
        {
            if (File.Exists(stage)) File.Delete(stage);
        }
    }

    internal static IReadOnlyList<string> WrapLines(string text, SKFont font, float maxWidth)
    {
        var lines = new List<string>();
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return [];
        var current = words[0];
        for (int i = 1; i < words.Length; i++)
        {
            var next = current + " " + words[i];
            if (font.MeasureText(next) <= maxWidth)
                current = next;
            else
            {
                lines.Add(current);
                current = words[i];
            }
        }
        lines.Add(current);
        return lines;
    }
}

public sealed record ContractKeyTerms(
    string FilePath,
    IReadOnlyList<string> Parties,
    IReadOnlyList<string> Dates,
    IReadOnlyList<string> MonetaryAmounts,
    IReadOnlyList<string> DetectedClauses,
    string? GoverningLaw,
    string? RenewalTerm);

public sealed record ContractComparisonRow(
    string Field,
    IReadOnlyList<string> ValuesPerContract,
    bool HasDifferences);

/// <summary>
/// Extrai termos-chave de contratos (partes, datas, valores, cláusulas e foro) e compara múltiplos contratos.
/// </summary>
public static partial class ContractAnalyzer
{
    private static readonly (string Name, string Pattern)[] ClausePatterns =
    [
        ("Confidencialidade", @"\b(confidencial\w*|sigilo|nda|confidential\w*)\b"),
        ("Rescisão", @"\b(rescis[aã]o|den[uú]ncia|t[eé]rmino|terminat\w*)\b"),
        ("Renovação", @"\b(renova[cç][aã]o|prorroga[cç][aã]o|renew\w*)\b"),
        ("Multa / Penalidade", @"\b(multa|penalidade|indeniza[cç][aã]o|penalt\w*)\b"),
        ("LGPD / Privacidade", @"\b(lgpd|gdpr|dados pessoais|prote[cç][aã]o de dados|privac\w*)\b"),
        ("Propriedade Intelectual", @"\b(propriedade intelectual|direitos autorais|licen[cç]a|intellectual property)\b")
    ];

    public static ContractKeyTerms AnalyzeContract(string pdfPath)
    {
        var full = Path.GetFullPath(pdfPath);
        if (!File.Exists(full)) throw new FileNotFoundException("Contrato PDF não encontrado.", full);

        var sb = new StringBuilder();
        using (var doc = PdfDocument.Open(full, PdfReadOptions.Create()))
        {
            foreach (var page in doc.GetPages())
            {
                var words = string.Join(" ", page.GetWords().Select(w => w.Text));
                sb.AppendLine(string.IsNullOrWhiteSpace(words) ? page.Text : words);
            }
        }

        var fullText = sb.ToString();
        var parties = PartyRegex().Matches(fullText)
            .Select(m => m.Groups[1].Value.Trim())
            .Where(s => s.Length > 2)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var dates = DateRegex().Matches(fullText)
            .Select(m => m.Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var amounts = AmountRegex().Matches(fullText)
            .Select(m => m.Value.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var clauses = ClausePatterns
            .Where(c => Regex.IsMatch(fullText, c.Pattern, RegexOptions.IgnoreCase))
            .Select(c => c.Name)
            .ToArray();

        var lawMatch = GoverningLawRegex().Match(fullText);
        var renewalMatch = RenewalRegex().Match(fullText);

        return new ContractKeyTerms(
            full,
            parties,
            dates,
            amounts,
            clauses,
            lawMatch.Success ? lawMatch.Groups[1].Value.Trim() : null,
            renewalMatch.Success ? renewalMatch.Value.Trim() : null);
    }

    public static IReadOnlyList<ContractComparisonRow> CompareContracts(IReadOnlyList<string> pdfPaths)
    {
        ArgumentNullException.ThrowIfNull(pdfPaths);
        if (pdfPaths.Count < 2)
            throw new ArgumentException("Selecione ao menos dois contratos para comparar.", nameof(pdfPaths));

        var analyzed = pdfPaths.Select(AnalyzeContract).ToArray();
        static ContractComparisonRow Row(string label, IEnumerable<string> values)
        {
            var arr = values.ToArray();
            bool diff = arr.Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
            return new ContractComparisonRow(label, arr, diff);
        }

        return
        [
            Row("Partes identificadas", analyzed.Select(a => string.Join("; ", a.Parties))),
            Row("Valores monetários", analyzed.Select(a => string.Join("; ", a.MonetaryAmounts))),
            Row("Datas citadas", analyzed.Select(a => string.Join("; ", a.Dates))),
            Row("Cláusulas detectadas", analyzed.Select(a => string.Join(", ", a.DetectedClauses))),
            Row("Foro / Lei aplicável", analyzed.Select(a => a.GoverningLaw ?? "Não identificado")),
            Row("Renovação", analyzed.Select(a => a.RenewalTerm ?? "Não identificada"))
        ];
    }

    [GeneratedRegex(@"(?:CONTRATANTE|CONTRATADA|PARTES?|FORNECEDOR|CLIENTE)\s*[:\-]\s*([^\r\n;,]{3,60})", RegexOptions.IgnoreCase)]
    private static partial Regex PartyRegex();

    [GeneratedRegex(@"\b(?:\d{2}/\d{2}/\d{4}|\d{4}-\d{2}-\d{2})\b")]
    private static partial Regex DateRegex();

    [GeneratedRegex(@"(?:R\$|US\$|EUR)\s?\d{1,3}(?:[.,]\d{3})*(?:[.,]\d{2})?")]
    private static partial Regex AmountRegex();

    [GeneratedRegex(@"(?:foro|comarca|leis?\s+d[oa])\s+([^\r\n.;,]{3,45})", RegexOptions.IgnoreCase)]
    private static partial Regex GoverningLawRegex();

    [GeneratedRegex(@"(?:renova[cç][aã]o\s+(?:autom[aá]tica|por\s+\d+\s+meses?|anual)|aviso\s+pr[eé]vio\s+de\s+\d+\s+dias?)", RegexOptions.IgnoreCase)]
    private static partial Regex RenewalRegex();
}

public sealed record PlannedCommandAction(
    string NaturalInstruction,
    GuidedAction Action,
    IReadOnlyList<string> HumanSummary);

/// <summary>
/// Mapeia instruções em linguagem natural para ações registradas e validadas de GuidedAction, exigindo confirmação.
/// </summary>
public static class ConversationalCommandPlanner
{
    public static async Task<PlannedCommandAction> PlanAsync(
        string instruction,
        IAiProvider provider,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instruction);
        ArgumentNullException.ThrowIfNull(provider);
        if (!provider.IsEnabled)
            throw new InvalidOperationException("Ative um provedor de IA antes de planejar edição em linguagem natural.");

        var reply = await provider.CompleteAsync(
            new AiCompletionRequest(
                "plan-commands",
                "Converta a instrução apenas em passos permitidos: [{\"step\":\"set_title\",\"arg\":\"...\"}].",
                instruction),
            ct).ConfigureAwait(false);

        var array = AltTextSuggestionService.ParseJsonArrayLenient(reply.Content);
        var validTypes = GuidedAction.Types.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var steps = new List<GuidedStep>();
        var summaries = new List<string>();

        foreach (var node in array)
        {
            var stepId = ((string?)node?["step"])?.Trim() ?? "";
            if (!validTypes.TryGetValue(stepId, out var typeInfo)) continue;
            var arg = ((string?)node?["arg"])?.Trim();
            if (typeInfo.UsesText && string.IsNullOrWhiteSpace(arg)) continue;
            steps.Add(new GuidedStep(stepId, typeInfo.UsesText ? arg : null, Ask: false));
            summaries.Add(typeInfo.UsesText ? $"{typeInfo.Label}: {arg}" : typeInfo.Label);
        }

        if (steps.Count == 0)
            throw new InvalidOperationException("Não foi possível mapear a instrução para comandos suportados.");

        var action = new GuidedAction("Edição por IA", [.. steps]);
        action.Validate();
        return new PlannedCommandAction(instruction.Trim(), action, summaries);
    }

    public static Task<string> ExecuteConfirmedPlanAsync(
        PlannedCommandAction plan,
        string sourcePdf,
        string destinationFolder,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.Action.ApplyToCopyAsync(sourcePdf, destinationFolder, ct);
    }
}

public sealed record ChartDataPoint(string Label, double Value);

/// <summary>
/// Extrai séries numéricas do PDF e gera gráficos de barras em PNG e PDF usando SkiaSharp.
/// </summary>
public static partial class DocumentChartGenerator
{
    public static IReadOnlyList<ChartDataPoint> ExtractSeriesFromPdf(string pdfPath)
    {
        var full = Path.GetFullPath(pdfPath);
        if (!File.Exists(full)) throw new FileNotFoundException("PDF não encontrado.", full);

        var points = new List<ChartDataPoint>();
        using var doc = PdfDocument.Open(full, PdfReadOptions.Create());
        foreach (var page in doc.GetPages())
        {
            var text = string.Join(" ", page.GetWords().Select(w => w.Text));
            foreach (Match m in SeriesRegex().Matches(text))
            {
                var label = m.Groups[1].Value.Trim();
                var rawNum = m.Groups[2].Value.Replace(".", "", StringComparison.Ordinal).Replace(',', '.');
                if (double.TryParse(rawNum, NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
                    points.Add(new ChartDataPoint(label, val));
            }
        }
        return points;
    }

    public static void RenderBarChartPng(
        IReadOnlyList<ChartDataPoint> data,
        string title,
        string outputPngPath,
        int width = 800,
        int height = 460)
    {
        if (data.Count == 0) throw new ArgumentException("Forneça ao menos um ponto de dados.", nameof(data));
        var full = Path.GetFullPath(outputPngPath);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        using var bmp = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bmp);
        DrawBarChart(canvas, data, title, width, height);

        using var image = SKImage.FromBitmap(bmp);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(full, encoded.ToArray());
    }

    public static void ExportChartPdf(
        IReadOnlyList<ChartDataPoint> data,
        string title,
        string outputPdfPath)
    {
        if (data.Count == 0) throw new ArgumentException("Forneça ao menos um ponto de dados.", nameof(data));
        var full = Path.GetFullPath(outputPdfPath);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var stage = full + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var doc = SKDocument.CreatePdf(stream))
            using (var canvas = doc.BeginPage(800f, 460f))
            {
                DrawBarChart(canvas, data, title, 800, 460);
                doc.EndPage();
                doc.Close();
            }
            File.Move(stage, full, overwrite: true);
        }
        finally
        {
            if (File.Exists(stage)) File.Delete(stage);
        }
    }

    private static void DrawBarChart(SKCanvas canvas, IReadOnlyList<ChartDataPoint> data, string title, float w, float h)
    {
        canvas.Clear(SKColors.White);
        using var titleFont = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold), 18f);
        using var labelFont = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Normal), 11f);
        using var textPaint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        using var axisPaint = new SKPaint { Color = new SKColor(120, 120, 120), StrokeWidth = 1.5f };
        using var barPaint = new SKPaint { Color = new SKColor(42, 108, 178), IsAntialias = true };

        canvas.DrawText(title, 50f, 38f, SKTextAlign.Left, titleFont, textPaint);

        float plotLeft = 65f, plotRight = w - 35f, plotTop = 65f, plotBottom = h - 55f;
        canvas.DrawLine(plotLeft, plotTop, plotLeft, plotBottom, axisPaint);
        canvas.DrawLine(plotLeft, plotBottom, plotRight, plotBottom, axisPaint);

        double maxVal = Math.Max(1.0, data.Max(d => Math.Abs(d.Value)));
        float slot = (plotRight - plotLeft) / data.Count;
        float barW = Math.Max(16f, slot * 0.62f);

        for (int i = 0; i < data.Count; i++)
        {
            var pt = data[i];
            float bh = (float)(Math.Abs(pt.Value) / maxVal) * (plotBottom - plotTop - 20f);
            float bx = plotLeft + (i * slot) + ((slot - barW) / 2f);
            float by = plotBottom - bh;

            canvas.DrawRect(bx, by, barW, bh, barPaint);
            canvas.DrawText(pt.Value.ToString("0.##", CultureInfo.InvariantCulture), bx, Math.Max(plotTop, by - 6f), SKTextAlign.Left, labelFont, textPaint);
            canvas.DrawText(pt.Label.Length > 14 ? pt.Label[..14] : pt.Label, bx, plotBottom + 18f, SKTextAlign.Left, labelFont, textPaint);
        }
    }

    [GeneratedRegex(@"([A-Za-zÀ-ÿ0-9_\-]{2,20})\s*:\s*(\d+(?:[.,]\d+)?)")]
    private static partial Regex SeriesRegex();
}

public sealed record SlideContent(string Heading, IReadOnlyList<string> Bullets);

/// <summary>
/// Gera uma apresentação widescreen 16:9 em PDF a partir do conteúdo estruturado de um documento.
/// </summary>
public static class PresentationDeckGenerator
{
    public static Task<int> GenerateDeckFromPdfAsync(
        string sourcePdf,
        string outputPdfPath,
        CancellationToken ct = default)
    {
        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDest = Path.GetFullPath(outputPdfPath);
        if (!File.Exists(fullSource)) throw new FileNotFoundException("PDF não encontrado.", fullSource);

        return Task.Run(() =>
        {
            var slides = new List<SlideContent>();
            using (var doc = PdfDocument.Open(fullSource, PdfReadOptions.Create()))
            {
                var docTitle = string.IsNullOrWhiteSpace(doc.Information.Title)
                    ? Path.GetFileNameWithoutExtension(fullSource)
                    : doc.Information.Title!;
                slides.Add(new SlideContent(docTitle, [$"Resumo automático ({doc.NumberOfPages} página(s))"]));

                for (int p = 1; p <= doc.NumberOfPages; p++)
                {
                    ct.ThrowIfCancellationRequested();
                    var page = doc.GetPage(p);
                    var text = string.Join(" ", page.GetWords().Select(w => w.Text));
                    if (string.IsNullOrWhiteSpace(text)) text = page.Text ?? "";
                    var sentences = text.Split(['.', '!', '?'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Take(4)
                        .ToArray();
                    if (sentences.Length == 0) sentences = [$"Conteúdo da página {p}"];
                    slides.Add(new SlideContent($"Página {p}", sentences));
                }
            }

            var stage = fullDest + $".{Guid.NewGuid():N}.tmp";
            try
            {
                var dir = Path.GetDirectoryName(fullDest);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                using (var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var outDoc = SKDocument.CreatePdf(stream))
                {
                    using var headerBg = new SKPaint { Color = new SKColor(26, 48, 86) };
                    using var headingFont = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold), 26f);
                    using var bulletFont = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Normal), 16f);
                    using var whitePaint = new SKPaint { Color = SKColors.White, IsAntialias = true };
                    using var darkPaint = new SKPaint { Color = new SKColor(32, 32, 32), IsAntialias = true };

                    foreach (var slide in slides)
                    {
                        using var canvas = outDoc.BeginPage(960f, 540f);
                        canvas.Clear(new SKColor(248, 250, 252));
                        canvas.DrawRect(0, 0, 960f, 108f, headerBg);
                        canvas.DrawText(slide.Heading, 48f, 66f, SKTextAlign.Left, headingFont, whitePaint);

                        float y = 165f;
                        foreach (var bullet in slide.Bullets)
                        {
                            foreach (var line in DocumentTranslator.WrapLines($"• {bullet}", bulletFont, 850f))
                            {
                                if (y > 495f) break;
                                canvas.DrawText(line, 52f, y, SKTextAlign.Left, bulletFont, darkPaint);
                                y += 28f;
                            }
                            y += 10f;
                        }

                        outDoc.EndPage();
                    }
                    outDoc.Close();
                }

                File.Move(stage, fullDest, overwrite: true);
                return slides.Count;
            }
            finally
            {
                if (File.Exists(stage)) File.Delete(stage);
            }
        }, ct);
    }
}

public sealed record DialogueTurn(string Speaker, string Line);

/// <summary>
/// Gera roteiro de diálogo resumido de dois apresentadores e arquivo WAV PCM 16-bit offline.
/// </summary>
public static class AudioOverviewGenerator
{
    public static IReadOnlyList<DialogueTurn> GenerateScript(string sourcePdf)
    {
        var full = Path.GetFullPath(sourcePdf);
        if (!File.Exists(full)) throw new FileNotFoundException("PDF não encontrado.", full);

        string title;
        string summaryLine;
        int pageCount;
        using (var doc = PdfDocument.Open(full, PdfReadOptions.Create()))
        {
            pageCount = doc.NumberOfPages;
            title = string.IsNullOrWhiteSpace(doc.Information.Title)
                ? Path.GetFileNameWithoutExtension(full)
                : doc.Information.Title!;
            var words = doc.GetPage(1).GetWords().Select(w => w.Text).Take(32).ToArray();
            summaryLine = words.Length > 0 ? string.Join(" ", words) : "Documento sem texto extraível na primeira página.";
        }

        return
        [
            new("Ana", $"Bem-vindo ao resumo em áudio de {title}, com {pageCount} página(s)."),
            new("Bruno", $"O ponto principal na abertura do material destaca: {summaryLine}."),
            new("Ana", "Este áudio foi gerado localmente no seu computador.")
        ];
    }

    public static void WriteFallbackAudioWav(IReadOnlyList<DialogueTurn> script, string outputWavPath)
    {
        ArgumentNullException.ThrowIfNull(script);
        var full = Path.GetFullPath(outputWavPath);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        const int sampleRate = 16000;
        const short bitsPerSample = 16;
        const short channels = 1;
        int totalChars = Math.Max(20, script.Sum(t => t.Line.Length));
        int sampleCount = Math.Clamp(totalChars * 120, 4000, sampleRate * 10);
        int dataBytes = sampleCount * (bitsPerSample / 8);

        using var fs = new FileStream(full, FileMode.Create, FileAccess.Write, FileShare.None);
        using var bw = new BinaryWriter(fs, Encoding.ASCII);

        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write(channels);
        bw.Write(sampleRate);
        bw.Write(sampleRate * channels * (bitsPerSample / 8));
        bw.Write((short)(channels * (bitsPerSample / 8)));
        bw.Write(bitsPerSample);
        bw.Write("data"u8);
        bw.Write(dataBytes);

        for (int i = 0; i < sampleCount; i++)
        {
            double freq = (i < sampleCount / 2) ? 440.0 : 523.25;
            short sample = (short)(Math.Sin(2.0 * Math.PI * freq * i / sampleRate) * 2400);
            bw.Write(sample);
        }
    }
}
