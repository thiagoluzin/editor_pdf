using PDFStudio.Security;
using System.Globalization;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Core.Pdf;

public static class KnockoutGroups
{
    public static bool OnPage(string path, int index, CancellationToken token)
    {
        using var pdf = PdfDocument.Open(path, PdfReadOptions.Create());
        var page = PdfTokenNavigator.FindPage(pdf, index, token);
        if (page is null) return false;
        var visited = new HashSet<IToken>(ReferenceEqualityComparer.Instance);
        var references = new HashSet<UglyToad.PdfPig.Core.IndirectReference>();
        var pending = new Stack<IToken>();
        void Enqueue(IToken? value) { if (value != null) pending.Push(value); }
        Enqueue(PdfTokenNavigator.Get(page, "Group"));
        Enqueue(PdfTokenNavigator.Get(page, "Annots"));
        var parents = new HashSet<DictionaryToken>(ReferenceEqualityComparer.Instance);
        for (var node = page; node != null && parents.Add(node); node = PdfTokenNavigator.GetDictionary(pdf, node, "Parent"))
        {
            if (PdfTokenNavigator.Get(node, "Resources") is { } resources) { Enqueue(resources); break; }
        }
        while (pending.TryPop(out var value))
        {
            token.ThrowIfCancellationRequested();
            if (value is IndirectReferenceToken reference && !references.Add(reference.Data)) continue;
            var item = PdfTokenNavigator.Resolve(pdf, value);
            if (item == null || !visited.Add(item)) continue;
            if (item is ArrayToken array) { foreach (var child in array.Data) Enqueue(child); continue; }
            var dictionary = item is StreamToken stream ? stream.StreamDictionary : item as DictionaryToken;
            if (dictionary == null) continue;
            if (PdfTokenNavigator.GetName(dictionary, "Type") is "Pages" or "Page" or "Catalog") continue;
            if (PdfTokenNavigator.GetName(dictionary, "S") == "Transparency" &&
                PdfTokenNavigator.Resolve(pdf, PdfTokenNavigator.Get(dictionary, "K")) is BooleanToken { Data: true }) return true;
            if (PdfTokenNavigator.GetName(dictionary, "Type") == "Annot")
            {
                Enqueue(PdfTokenNavigator.Get(dictionary, "AP"));
                continue;
            }
            foreach (var child in dictionary.Data)
            {
                Enqueue(child.Value);
            }
        }
        return false;
    }

    public static SKBitmap Render(string source, int page, double scaleX, double scaleY, int fullHeight,
        SKRectI region, bool transparent, bool printing, CancellationToken token, bool showComments = true)
    {
        static string N(double value) => value.ToString("0.#########", CultureInfo.InvariantCulture);
        var folder = Directory.CreateTempSubdirectory("pdfstudio-transparencia-");
        try
        {
            var output = Path.Combine(folder.FullName, "trecho.png");
            string annotationFilter = showComments ? "" :
                "/ShowAnnotTypes [/Link /Widget /Screen /PrinterMark /TrapNet /Watermark /3D /RichMedia /Movie /XFAWidget /Redact] def ";
            string[] args = [transparent ? "-sDEVICE=pngalpha" : "-sDEVICE=png16m",
                "-dUseCropBox", "-dFIXEDMEDIA", printing ? "-dPrinted=true" : "-dPrinted=false", "-dGraphicsAlphaBits=4", "-dTextAlphaBits=4",
                $"-dFirstPage={page+1}", $"-dLastPage={page+1}", $"-r{N(72*scaleX)}x{N(72*scaleY)}", $"-g{region.Width}x{region.Height}",
                "-sOutputFile=" + output, "-c", annotationFilter + $"<</PageOffset [{N(-region.Left/scaleX)} {N((fullHeight-region.Bottom)/scaleY)}]>> setpagedevice",
                "-f", source];
            GhostscriptRunner.RunAsync(folder.FullName, args, token).GetAwaiter().GetResult();
            token.ThrowIfCancellationRequested();
            return SKBitmap.Decode(output, new SKImageInfo(region.Width, region.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul))
                ?? throw new InvalidDataException("Não foi possível abrir a imagem do grupo de transparência.");
        }
        finally { folder.Delete(true); }
    }
}
