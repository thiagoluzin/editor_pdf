using PDFStudio.Security;
using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;

namespace PDFStudio.Core.Pdf;

public enum NamedPageAction { FirstPage, PrevPage, NextPage, LastPage, GoBack, GoForward }

public static class NamedPageLinks
{
    public static NamedPageAction? Read(string path, int pageIndex, int annotationIndex, string? password = null)
        => Read(path, pageIndex, annotationIndex, out _, out _, password);

    public static NamedPageAction? Read(string path, int pageIndex, int annotationIndex, out ArticleRegion? article, out LinkedArticleFile? file, string? password = null)
        => Read(path, pageIndex, annotationIndex, out article, out file, out _, password);

    public static NamedPageAction? Read(string path, int pageIndex, int annotationIndex, out ArticleRegion? article, out LinkedArticleFile? file,
        out EmbeddedPdfLink? embedded, string? password = null)
        => Read(path, pageIndex, annotationIndex, out article, out file, out embedded, out _, password);

    public static NamedPageAction? Read(string path, int pageIndex, int annotationIndex, out ArticleRegion? article, out LinkedArticleFile? file,
        out EmbeddedPdfLink? embedded, out PdfLayerAction? layers, string? password = null)
    {
        layers = null;
        article = null;
        file = null;
        embedded = null;
        using var pdf = PdfDocument.Open(path, PdfReadOptions.Create(password));
        var page = PdfTokenNavigator.FindPage(pdf, pageIndex, default);
        var annotations = PdfTokenNavigator.GetArray(pdf, page, "Annots");
        if ((uint)annotationIndex >= annotations.Count) return null;
        var link = PdfTokenNavigator.ResolveDictionary(pdf, annotations[annotationIndex]);
        var action = PdfTokenNavigator.GetDictionary(pdf, link, "A");
        if (PdfTokenNavigator.GetName(link, "Subtype") != "Link" || action is null) return null;
        if (PdfTokenNavigator.GetName(action, "S") == "SetOCGState")
        {
            layers = PdfLayerAction.Read(pdf, action);
            return null;
        }
        if (PdfTokenNavigator.GetName(action, "S") == "GoToE")
        {
            embedded = EmbeddedPdfLink.Read(pdf, action);
            return null;
        }
        if (PdfTokenNavigator.GetName(action, "S") == "Thread")
        {
            if (PdfTokenNavigator.Has(action, "F")) file = ArticleThreadLinks.ReadFile(pdf, action);
            else article = ArticleThreadLinks.Read(pdf, action);
            return null;
        }
        if (PdfTokenNavigator.GetName(action, "S") != "Named") return null;
        var name = PdfTokenNavigator.GetName(action, "N");
        return Enum.TryParse<NamedPageAction>(name, out var result) && result.ToString() == name && Enum.IsDefined(result) ? result : null;
    }

    public static void Add(string source, int pageIndex, ModelBounds bounds, NamedPageAction action, string destination, CancellationToken token)
    {
        if (!Enum.IsDefined(action)) throw new ArgumentOutOfRangeException(nameof(action));
        Add(source, pageIndex, bounds, new JsonObject { ["/S"] = "/Named", ["/N"] = "/" + action }, destination, token);
    }

    public static void Add(string source, int pageIndex, ModelBounds bounds, ArticleLocation location, string destination, CancellationToken token,
        string? articleFile = null, string? fileSpecification = null)
    {
        using var pdf = PdfDocument.Open(articleFile ?? source, PdfReadOptions.Create());
        var threads = PdfTokenNavigator.GetArray(pdf, pdf.Structure.Catalog.CatalogDictionary, "Threads");
        if ((uint)location.ThreadIndex >= threads.Count || location.BeadIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(location));
        var thread = threads[location.ThreadIndex];
        var bead = ArticleThreadLinks.Beads(pdf, PdfTokenNavigator.ResolveDictionary(pdf, thread)).ElementAtOrDefault(location.BeadIndex);
        if (bead is null) throw new InvalidDataException("O trecho escolhido já não existe no artigo.");
        var action = new JsonObject { ["/S"] = "/Thread" };
        if (articleFile != null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileSpecification);
            action["/F"] = new JsonObject { ["/Type"] = "/Filespec", ["/F"] = "u:" + fileSpecification, ["/UF"] = "u:" + fileSpecification };
            action["/D"] = location.ThreadIndex;
            action["/B"] = location.BeadIndex;
        }
        else
        {
            action["/D"] = PdfTokenNavigator.ReferenceOf(thread) is { } reference ? JsonValue.Create(reference) : JsonValue.Create(location.ThreadIndex);
            action["/B"] = PdfTokenNavigator.ReferenceOf(bead);
        }
        Add(source, pageIndex, bounds, action, destination, token);
    }

    private static void Add(string source, int pageIndex, ModelBounds bounds, JsonObject action, string destination, CancellationToken token)
    {
        if (!double.IsFinite(bounds.Left + bounds.Right + bounds.Top + bounds.Bottom) ||
            bounds.Width <= 0 || bounds.Height <= 0) throw new ArgumentException("Escolha uma área e uma ação de navegação.");
        var listing = new QpdfTool().Run(["--json", "--json-key=pages", source], token);
        if (!listing.Success) throw new IOException(listing.StandardError);
        var pages = JsonNode.Parse(listing.StandardOutput)!["pages"]!.AsArray();
        if ((uint)pageIndex >= pages.Count) throw new ArgumentOutOfRangeException(nameof(pageIndex));
        var pageRef = (string)pages[pageIndex]!["object"]!;
        var update = new PdfCatalogUpdate(source, token);
        var page = update.ReadDictionary(pageRef);
        var annotations = page["/Annots"] switch
        {
            JsonValue reference => update.ReadValue((string)reference!).AsArray(),
            JsonArray entries => entries.DeepClone().AsArray(),
            null => new JsonArray(),
            _ => throw new InvalidDataException("A lista de anotações da página é inválida.")
        };
        annotations.Add(update.NextReference);
        page["/Annots"] = annotations;
        update.SetDictionary(pageRef, page);
        update.SetDictionary(update.NextReference, new JsonObject {
            ["/Type"] = "/Annot", ["/Subtype"] = "/Link", ["/P"] = pageRef,
            ["/Rect"] = new JsonArray(bounds.Left, bounds.Bottom, bounds.Right, bounds.Top),
            ["/Border"] = new JsonArray(0, 0, 0), ["/A"] = action
        });
        var work = Directory.CreateTempSubdirectory("pdfstudio-link-");
        string version = (string?)action["/S"] switch { "/GoToE" => "1.6", "/SetOCGState" => "1.5", _ => action.ContainsKey("/F") ? "1.7" : "1.1" };
        try { update.Write(work.FullName, destination, version); }
        finally { work.Delete(true); }
    }

    public static void AddLayers(string source, int pageIndex, ModelBounds bounds, PdfLayerAction action, string destination, CancellationToken token)
    {
        var groups = PdfLayerActions.List(source, token).Select(g => g.Reference).ToHashSet();
        if (action.Changes.Count == 0 || action.Changes.Any(c => !groups.Contains(c.Reference) || !Enum.IsDefined(c.Operation)))
            throw new InvalidDataException("Escolha pelo menos uma camada do documento.");
        var states = new JsonArray();
        LayerOperation? last = null;
        foreach (var change in action.Changes)
        {
            if (last != change.Operation) states.Add("/" + change.Operation);
            states.Add(change.Reference);
            last = change.Operation;
        }
        Add(source, pageIndex, bounds, new JsonObject { ["/S"] = "/SetOCGState", ["/State"] = states,
            ["/PreserveRB"] = action.PreserveRadioGroups }, destination, token);
    }

    public static void AddEmbedded(string source, int pageIndex, ModelBounds bounds, string key, int targetPage, string destination, CancellationToken token)
    {
        if (targetPage < 0) throw new ArgumentOutOfRangeException(nameof(targetPage));
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        Add(source, pageIndex, bounds, new JsonObject {
            ["/S"] = "/GoToE", ["/D"] = new JsonArray(targetPage, "/Fit"),
            ["/T"] = new JsonObject { ["/R"] = "/C", ["/N"] = "u:" + key }
        }, destination, token);
    }
}
