using PDFStudio.Security;
using System.Globalization;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;
using static PDFStudio.Core.Pdf.PdfTokenNavigator;

namespace PDFStudio.Core.Pdf;

public sealed record EmbeddedTargetStep(bool Parent, string? Key = null, int? Page = null, string? PageName = null,
    int? Annotation = null, string? AnnotationName = null);

public sealed record EmbeddedPdfLink(IReadOnlyList<EmbeddedTargetStep> Steps, int? Page, string? View,
    string? NamedDestination, string? ExternalFile)
{
    private static int? Index(IToken? value) => value is NumericToken n && n.Double is >= 0 and <= int.MaxValue &&
        n.Double == Math.Truncate(n.Double) ? n.Int : null;

    internal static EmbeddedPdfLink? Read(PdfDocument pdf, DictionaryToken action)
    {
        string? external = null;
        if (Has(action, "F"))
        {
            var file = Resolve(pdf, Get(action, "F"));
            if (file is DictionaryToken spec)
            {
                if (GetName(spec, "FS") == "URL" || Has(spec,"EF")) return null;
                file = Get(spec, "UF") ?? Get(spec, "F");
            }
            external = ArticleThreadLinks.TextString(pdf, file);
            if (string.IsNullOrWhiteSpace(external)) return null;
        }
        List<EmbeddedTargetStep> steps = [];
        var container = action;
        while (Has(container, "T"))
        {
            if (steps.Count >= 64 || GetDictionary(pdf, container, "T") is not { } next) return null;
            container = next;
            if (GetName(next, "R") == "P") { steps.Add(new(true)); continue; }
            if (GetName(next, "R") != "C") return null;
            if (ArticleThreadLinks.TextString(pdf, Get(next, "N")) is { Length: > 0 } key)
            {
                steps.Add(new(false, Key: key));
                continue;
            }
            var p = Resolve(pdf, Get(next, "P"));
            var a = Resolve(pdf, Get(next, "A"));
            var child = new EmbeddedTargetStep(false, Page: Index(p), PageName: ArticleThreadLinks.TextString(pdf, p),
                Annotation: Index(a), AnnotationName: ArticleThreadLinks.TextString(pdf, a));
            if (child.Page == null && child.PageName == null || child.Annotation == null && child.AnnotationName == null) return null;
            steps.Add(child);
        }
        if (steps.Count == 0 && external == null) return null;
        var destination = Resolve(pdf, Get(action, "D"));
        if (destination is ArrayToken { Data.Count: >= 2 } array && Index(Resolve(pdf, array.Data[0])) is { } page)
        {
            var syntax = string.Join(" ", array.Data.Skip(1).Select(t => Resolve(pdf,t) switch
            {
                NameToken name => "/" + name.Data, NumericToken n => n.Double.ToString("0.################", CultureInfo.InvariantCulture),
                NullToken => "null", _ => "?"
            }));
            return PdfDestinationView.Parse(syntax) != null ? new(steps, page, syntax, null, external) : null;
        }
        var named = destination is NameToken nameToken ? nameToken.Data : ArticleThreadLinks.TextString(pdf, destination);
        return string.IsNullOrEmpty(named) ? null : new(steps, null, null, named, external);
    }

    public static async Task<string> ExtractChildAsync(string source, EmbeddedTargetStep step, int? page, string output, CancellationToken token)
    {
        if (step.Key is { } key)
        {
            var member = PdfPortfolio.ListMembers(source, token).FirstOrDefault(m => m.IsNamedAttachment && m.Key == key)
                ?? throw new InvalidDataException("O anexo indicado pelo link não foi encontrado.");
            await PdfPortfolio.ExtractAsync(source, member, output, token).ConfigureAwait(false);
            return member.Name;
        }
        using var pdf = PdfDocument.Open(source, PdfReadOptions.Create());
        var annots = GetArray(pdf, FindPage(pdf, page ?? throw new InvalidDataException("Página do anexo ausente."), token), "Annots");
        var annotation = step.Annotation is { } index && (uint)index < annots.Count ? ResolveDictionary(pdf, annots[index]) :
            step.AnnotationName is null ? null : annots.Select(a => ResolveDictionary(pdf,a)).FirstOrDefault(a =>
                GetName(a,"Subtype") == "FileAttachment" && ArticleThreadLinks.TextString(pdf, Get(a,"NM")) == step.AnnotationName);
        if (GetName(annotation, "Subtype") != "FileAttachment") throw new InvalidDataException("A anotação de arquivo não foi encontrada.");
        var spec = GetDictionary(pdf, annotation, "FS");
        var files = GetDictionary(pdf, spec, "EF");
        var stream = GetStream(pdf, files, "UF") ?? GetStream(pdf, files, "F") ?? throw new InvalidDataException("O anexo não contém um arquivo incorporado.");
        if (!PdfStreamDecoder.TryDecode(pdf, stream, out var bytes, out var error)) throw new InvalidDataException(error);
        await File.WriteAllBytesAsync(output, bytes, token).ConfigureAwait(false);
        return ArticleThreadLinks.TextString(pdf, Get(spec, "UF") ?? Get(spec, "F")) ?? "PDF anexado";
    }
}
