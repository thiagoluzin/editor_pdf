namespace PDFStudio.DocumentModel;

public sealed record BookmarkFileDestination(string FileName, int? PageIndex, string? NamedDestination, string? View);

/// <summary>Nó da árvore de marcadores (<c>/Outlines</c>) do documento PDF.</summary>
public sealed class PdfBookmarkNode
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    public required string Title { get; set; }
    public int SourceObjectNumber { get; init; }
    public string? SourceDictionary { get; init; }
    public string? SourceTitle { get; init; }
    public int? SourcePageIndex { get; init; }
    public string? DestinationView { get; set; }
    public bool DestinationEdited { get; set; }
    public string? UriAction { get; set; }
    public string? ActionName { get; set; }
    public BookmarkFileDestination? FileDestination { get; set; }
    public bool HasUnresolvedTarget { get; set; }
    public bool HasPageDestination => PageIndex >= 0;
    [System.Text.Json.Serialization.JsonIgnore]
    public double Indent => 12 * Math.Clamp(Level - 1, 0, 12);
    [System.Text.Json.Serialization.JsonIgnore]
    public string DestinationLabel => HasPageDestination ? $"Página {OneBasedPage}"
        : UriAction ?? FileDestination?.FileName ?? ActionName ?? (HasUnresolvedTarget ? "Ação ou destino externo" : "Sem destino");

    /// <summary>Índice zero-based da página de destino.</summary>
    public int PageIndex { get; set; }

    /// <summary>Nível hierárquico (1 = raiz).</summary>
    public int Level { get; set; } = 1;

    /// <summary>Coordenada Y de destino em pontos PDF (opcional).</summary>
    public double? TopY { get; set; }

    public List<PdfBookmarkNode> Children { get; } = [];

    /// <summary>Página em numeração de usuário (1-based).</summary>
    public int OneBasedPage => PageIndex + 1;

    public PdfBookmarkNode WithChanges(string title, int? page, int level)
    {
        var copy = (PdfBookmarkNode)MemberwiseClone();
        copy.Title = title;
        copy.Level = level;
        if (page.HasValue)
        {
            copy.PageIndex = page.Value;
            copy.DestinationEdited = true;
            copy.TopY = null;
            copy.DestinationView = null;
            copy.UriAction = null;
            copy.ActionName = null;
            copy.FileDestination = null;
            copy.HasUnresolvedTarget = false;
        }
        return copy;
    }
}
