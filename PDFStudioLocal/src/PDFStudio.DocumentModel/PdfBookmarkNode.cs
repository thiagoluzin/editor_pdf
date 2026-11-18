namespace PDFStudio.DocumentModel;

/// <summary>Nó da árvore de marcadores (<c>/Outlines</c>) do documento PDF.</summary>
public sealed class PdfBookmarkNode
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    public required string Title { get; set; }

    /// <summary>Índice zero-based da página de destino.</summary>
    public int PageIndex { get; set; }

    /// <summary>Nível hierárquico (1 = raiz).</summary>
    public int Level { get; set; } = 1;

    /// <summary>Coordenada Y de destino em pontos PDF (opcional).</summary>
    public double? TopY { get; set; }

    public List<PdfBookmarkNode> Children { get; } = [];

    /// <summary>Página em numeração de usuário (1-based).</summary>
    public int OneBasedPage => PageIndex + 1;
}
