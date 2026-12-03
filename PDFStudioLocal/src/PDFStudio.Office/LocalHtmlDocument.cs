using System.Text;
using HtmlAgilityPack;
using Markdig;

namespace PDFStudio.Office;

internal static class LocalHtmlDocument
{
    public static string Prepare(string path, string scratch, CancellationToken token)
    {
        var document = new HtmlDocument { OptionDefaultStreamEncoding = Encoding.UTF8 };
        bool markdown = Path.GetExtension(path).ToLowerInvariant() is ".md" or ".markdown";
        if (markdown)
        {
            var body = Markdown.ToHtml(File.ReadAllText(path), new MarkdownPipelineBuilder().UseAdvancedExtensions().Build());
            document.LoadHtml("<!doctype html><html><head><meta charset='utf-8'></head><body>" + body + "</body></html>");
        }
        else document.DetectEncodingAndLoad(path);
        var source = new Uri(Path.GetFullPath(path));
        var declared = document.DocumentNode.SelectSingleNode("//base[@href]");
        var location = Uri.TryCreate(source, HtmlEntity.DeEntitize(declared?.GetAttributeValue("href", "") ?? ""), out var resolved)
            ? resolved : source;
        bool changed = markdown;
        foreach (var image in document.DocumentNode.Descendants("img"))
        {
            token.ThrowIfCancellationRequested();
            var reference = HtmlEntity.DeEntitize(image.GetAttributeValue("src", ""));
            if (!TryLocalFile(location, reference, out var file)) continue;
            string? mime = Path.GetExtension(file).ToLowerInvariant() switch
            {
                ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif",
                ".webp" => "image/webp", ".svg" => "image/svg+xml", ".bmp" => "image/bmp",
                ".tif" or ".tiff" => "image/tiff", _ => null
            };
            if (mime is null) continue;
            image.SetAttributeValue("src", "data:" + mime + ";base64," + Convert.ToBase64String(File.ReadAllBytes(file)));
            changed = true;
        }
        foreach (var link in document.DocumentNode.Descendants("link").ToArray())
        {
            token.ThrowIfCancellationRequested();
            if (!link.GetAttributeValue("rel", "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Contains("stylesheet", StringComparer.OrdinalIgnoreCase) ||
                !TryLocalFile(location, HtmlEntity.DeEntitize(link.GetAttributeValue("href", "")), out var file)) continue;
            var style = document.CreateElement("style");
            if (link.Attributes["media"] is { } media) style.SetAttributeValue("media", media.Value);
            style.AppendChild(document.CreateTextNode(File.ReadAllText(file)));
            link.ParentNode!.ReplaceChild(style, link);
            changed = true;
        }
        if (!changed) return path;
        foreach (var anchor in document.DocumentNode.Descendants("a"))
        {
            string href = HtmlEntity.DeEntitize(anchor.GetAttributeValue("href", ""));
            if (href.Length > 0 && href[0] != '#' && Uri.TryCreate(location, href, out var target))
                anchor.SetAttributeValue("href", HtmlEntity.Entitize(target.AbsoluteUri));
        }
        var targetFile = Path.Combine(scratch, markdown ? Path.ChangeExtension(Path.GetFileName(path), ".html") : Path.GetFileName(path));
        document.Save(targetFile, document.Encoding ?? Encoding.UTF8);
        return targetFile;
    }

    private static bool TryLocalFile(Uri origin, string reference, out string file)
    {
        file = "";
        if (string.IsNullOrWhiteSpace(reference) || !Uri.TryCreate(origin, reference, out var target) ||
            !target.IsFile || target.IsUnc) return false;
        file = target.LocalPath;
        return File.Exists(file);
    }
}
