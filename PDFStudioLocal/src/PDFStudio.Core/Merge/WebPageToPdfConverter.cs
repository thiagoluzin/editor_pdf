using System.Net;
using System.Text.RegularExpressions;
using PDFStudio.Core.Editing;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Core.Merge;

public enum WebRenderEngine
{
    BuiltInHtml = 0,
    Auto = 1
}

public sealed record WebPagePdfOptions(
    WebRenderEngine Engine = WebRenderEngine.BuiltInHtml,
    float PageWidthPt = 595f,
    float PageHeightPt = 842f,
    float MarginPt = 42f,
    bool IncludeHeaderFooter = true,
    int TimeoutSeconds = 30);

public sealed record WebPagePdfResult(
    string OutputPath,
    int PageCount,
    string Title,
    string SourceUrl,
    string EngineUsed);

public sealed record WebPageInsertResult(
    string OutputPath,
    int InsertedPages,
    int TotalPages,
    string SourceTitle,
    string SourceUrl);

/// <summary>
/// Conversor de páginas Web / HTML local para PDF e inserção de páginas da web em PDF existente.
/// </summary>
public static partial class WebPageToPdfConverter
{
    private sealed record HtmlBlock(string Tag, string Text, float FontSize, bool Bold);

    public static async Task<WebPagePdfResult> ConvertUrlToPdfAsync(
        string urlOrFilePath,
        string outputPdf,
        WebPagePdfOptions? options = null,
        CancellationToken ct = default,
        HttpMessageHandler? httpHandler = null)
    {
        options ??= new WebPagePdfOptions();
        if (string.IsNullOrWhiteSpace(urlOrFilePath))
            throw new ArgumentException("Informe uma URL ou arquivo HTML.", nameof(urlOrFilePath));

        var trimmed = urlOrFilePath.Trim();
        var (html, sourceLabel) = await FetchHtmlAsync(trimmed, options.TimeoutSeconds, httpHandler, ct).ConfigureAwait(false);
        var fullOut = Path.GetFullPath(outputPdf);
        var outDir = Path.GetDirectoryName(fullOut);
        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

        var (title, pages) = RenderHtmlToPdf(html, sourceLabel, fullOut, options);
        return new WebPagePdfResult(fullOut, pages, title, sourceLabel, "BuiltInHtml");
    }

    public static async Task<WebPageInsertResult> InsertFromWebAsync(
        string sourcePdf,
        string urlOrFilePath,
        int insertAtPage1Based,
        string outputPdf,
        WebPagePdfOptions? options = null,
        CancellationToken ct = default,
        HttpMessageHandler? httpHandler = null)
    {
        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDest = Path.GetFullPath(outputPdf);
        if (!File.Exists(fullSource))
            throw new FileNotFoundException("PDF base não encontrado.", fullSource);
        if (string.Equals(fullSource, fullDest, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um caminho de saída diferente do PDF original.");

        var stage = Directory.CreateTempSubdirectory("pdfstudio-webins-");
        try
        {
            var webPdf = Path.Combine(stage.FullName, "webpage.pdf");
            var converted = await ConvertUrlToPdfAsync(urlOrFilePath, webPdf, options, ct, httpHandler).ConfigureAwait(false);

            int sourcePages;
            using (var doc = PdfDocument.Open(fullSource))
                sourcePages = doc.NumberOfPages;

            int insertAt = Math.Clamp(insertAtPage1Based, 1, sourcePages + 1);
            var qpdf = new QpdfTool();
            var stagedOut = Path.Combine(stage.FullName, "merged.pdf");

            var args = new List<string> { fullSource, "--pages" };
            if (insertAt <= 1)
            {
                args.AddRange([webPdf, "1-z", fullSource, "1-z"]);
            }
            else if (insertAt > sourcePages)
            {
                args.AddRange([fullSource, "1-z", webPdf, "1-z"]);
            }
            else
            {
                args.AddRange([fullSource, $"1-{insertAt - 1}", webPdf, "1-z", fullSource, $"{insertAt}-z"]);
            }
            args.AddRange(["--", stagedOut]);

            var merged = qpdf.Run(args.ToArray(), ct);
            if (!merged.Success)
                throw new IOException(string.IsNullOrWhiteSpace(merged.StandardError) ? "Falha ao inserir páginas da web." : merged.StandardError.Trim());

            var destDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
            File.Move(stagedOut, fullDest, overwrite: true);

            return new WebPageInsertResult(
                fullDest,
                converted.PageCount,
                sourcePages + converted.PageCount,
                converted.Title,
                converted.SourceUrl);
        }
        finally
        {
            try { stage.Delete(recursive: true); } catch { }
        }
    }

    private static async Task<(string Html, string Label)> FetchHtmlAsync(
        string input,
        int timeoutSeconds,
        HttpMessageHandler? handler,
        CancellationToken ct)
    {
        if (File.Exists(input))
        {
            var full = Path.GetFullPath(input);
            return (await File.ReadAllTextAsync(full, ct).ConfigureAwait(false), full);
        }

        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri))
            throw new ArgumentException($"Endereço ou arquivo HTML inválido: '{input}'.", nameof(input));

        if (uri.Scheme == Uri.UriSchemeFile)
        {
            var local = uri.LocalPath;
            if (!File.Exists(local))
                throw new FileNotFoundException("Arquivo HTML não encontrado.", local);
            return (await File.ReadAllTextAsync(local, ct).ConfigureAwait(false), uri.AbsoluteUri);
        }

        if (uri.Scheme is not ("http" or "https"))
            throw new NotSupportedException($"Esquema de URL não permitido para conversão: '{uri.Scheme}'. Use http://, https:// ou arquivo local.");

        using var client = handler is null
            ? new HttpClient()
            : new HttpClient(handler, disposeHandler: false);
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 5, 120));
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PDFStudioLocal/1.0");
        var html = await client.GetStringAsync(uri, ct).ConfigureAwait(false);
        return (html, uri.AbsoluteUri);
    }

    internal static (string Title, int PageCount) RenderHtmlToPdf(
        string html,
        string sourceLabel,
        string outputPdf,
        WebPagePdfOptions options)
    {
        var titleMatch = TitleRegex().Match(html);
        var title = titleMatch.Success
            ? CollapseWhitespace(WebUtility.HtmlDecode(titleMatch.Groups[1].Value))
            : sourceLabel;
        if (string.IsNullOrWhiteSpace(title)) title = "Página Web";

        var cleaned = ScriptStyleCommentRegex().Replace(html, " ");
        var blocks = ExtractBlocks(cleaned, title);

        var stage = outputPdf + $".{Guid.NewGuid():N}.tmp";
        try
        {
            float pw = Math.Max(200f, options.PageWidthPt);
            float ph = Math.Max(200f, options.PageHeightPt);
            float margin = Math.Clamp(options.MarginPt, 16f, 120f);
            float topY = options.IncludeHeaderFooter ? margin + 18f : margin;
            float bottomLimit = options.IncludeHeaderFooter ? ph - margin - 18f : ph - margin;
            float maxTextWidth = pw - (2 * margin);

            int pageCount = 0;
            using (var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var doc = SKDocument.CreatePdf(stream))
            {
                using var regularFace = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Normal);
                using var boldFace = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold);
                using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
                using var mutedPaint = new SKPaint { Color = new SKColor(95, 95, 95), IsAntialias = true };

                SKCanvas? canvas = null;
                float cursorY = topY;

                void StartPage()
                {
                    pageCount++;
                    canvas = doc.BeginPage(pw, ph);
                    canvas.Clear(SKColors.White);
                    cursorY = topY;

                    if (options.IncludeHeaderFooter)
                    {
                        using var hdrFont = new SKFont(regularFace, 8.5f);
                        canvas.DrawText(Truncate(title, 90), margin, margin + 6f, SKTextAlign.Left, hdrFont, mutedPaint);
                        canvas.DrawText(
                            $"{Truncate(sourceLabel, 70)} · Página {pageCount}",
                            margin,
                            ph - margin + 10f,
                            SKTextAlign.Left,
                            hdrFont,
                            mutedPaint);
                    }
                }

                StartPage();

                foreach (var block in blocks)
                {
                    if (block.Tag == "hr")
                    {
                        if (cursorY + 14f > bottomLimit)
                        {
                            doc.EndPage();
                            canvas?.Dispose();
                            StartPage();
                        }
                        canvas!.DrawLine(margin, cursorY + 4f, pw - margin, cursorY + 4f, mutedPaint);
                        cursorY += 14f;
                        continue;
                    }

                    using var font = new SKFont(block.Bold ? boldFace : regularFace, block.FontSize);
                    float lineHeight = block.FontSize * 1.42f;
                    var wrapped = WrapText(block.Text, font, maxTextWidth);

                    foreach (var line in wrapped)
                    {
                        if (cursorY + lineHeight > bottomLimit)
                        {
                            doc.EndPage();
                            canvas?.Dispose();
                            StartPage();
                        }

                        canvas!.DrawText(line, margin, cursorY + block.FontSize, SKTextAlign.Left, font, paint);
                        cursorY += lineHeight;
                    }

                    cursorY += block.FontSize * 0.45f;
                }

                doc.EndPage();
                canvas?.Dispose();
                doc.Close();
            }

            File.Move(stage, outputPdf, overwrite: true);
            return (title, Math.Max(1, pageCount));
        }
        finally
        {
            if (File.Exists(stage)) File.Delete(stage);
        }
    }

    private static List<HtmlBlock> ExtractBlocks(string cleanedHtml, string fallbackTitle)
    {
        var blocks = new List<HtmlBlock>();
        var bodyMatch = BodyRegex().Match(cleanedHtml);
        var content = bodyMatch.Success ? bodyMatch.Groups[1].Value : cleanedHtml;

        content = BrRegex().Replace(content, "\n");
        var matches = BlockRegex().Matches(content);

        if (matches.Count > 0)
        {
            foreach (Match m in matches)
            {
                var tag = m.Groups["tag"].Value.ToLowerInvariant();
                if (tag == "hr")
                {
                    blocks.Add(new HtmlBlock("hr", "", 10f, false));
                    continue;
                }

                var rawInner = StripTagsRegex().Replace(m.Groups["inner"].Value, " ");
                var text = CollapseWhitespace(WebUtility.HtmlDecode(rawInner));
                if (string.IsNullOrWhiteSpace(text)) continue;

                if (tag == "li") text = "• " + text;

                var (size, bold) = tag switch
                {
                    "h1" => (18f, true),
                    "h2" => (15f, true),
                    "h3" or "h4" => (13f, true),
                    "th" => (11f, true),
                    _ => (11f, false)
                };
                blocks.Add(new HtmlBlock(tag, text, size, bold));
            }
        }

        if (blocks.Count == 0)
        {
            var plain = CollapseWhitespace(WebUtility.HtmlDecode(StripTagsRegex().Replace(content, " ")));
            if (string.IsNullOrWhiteSpace(plain)) plain = fallbackTitle;
            blocks.Add(new HtmlBlock("p", plain, 11f, false));
        }

        return blocks;
    }

    private static List<string> WrapText(string text, SKFont font, float maxWidth)
    {
        var lines = new List<string>();
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return [""];

        var current = words[0];
        for (int i = 1; i < words.Length; i++)
        {
            var candidate = current + " " + words[i];
            if (font.MeasureText(candidate) <= maxWidth)
            {
                current = candidate;
            }
            else
            {
                lines.Add(current);
                current = words[i];
            }
        }
        lines.Add(current);
        return lines;
    }

    private static string CollapseWhitespace(string s) =>
        WhitespaceRegex().Replace(s, " ").Trim();

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..(max - 1)] + "…";

    [GeneratedRegex(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleRegex();

    [GeneratedRegex(@"<body[^>]*>(.*?)</body>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex BodyRegex();

    [GeneratedRegex(@"<!--.*?-->|<script[^>]*>.*?</script>|<style[^>]*>.*?</style>|<noscript[^>]*>.*?</noscript>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptStyleCommentRegex();

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex BrRegex();

    [GeneratedRegex(@"<(?'tag'h[1-6]|p|li|blockquote|pre|tr|hr)(?:\s[^>]*)?(?:/>|>(?'inner'.*?)</\k'tag'>)", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex BlockRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex StripTagsRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
