using PDFStudio.DocumentModel;

namespace PDFStudio.Layout;

/// <summary>
/// Um item da coluna, ja na ordem de leitura: linha de texto, tabela ou imagem.
/// </summary>
/// <remarks>
/// <b>Por que uma lista unica em vez de tres.</b> A ordem de leitura de uma
/// coluna e uma so: o que estiver mais alto vem primeiro, seja texto, tabela ou
/// figura. Montar tres listas separadas e depois concatena-las colocaria todas
/// as imagens no fim do documento — o oposto do "posicao aproximada" que o DoD
/// pede. O item e o ponto de intercalacao, e e ele que quebra um paragrafo
/// quando uma figura entra no meio.
/// </remarks>
internal sealed record PageItem
{
    /// <summary>Ordenada do topo do item, no espaco da pagina (pontos, Y para cima).</summary>
    public required double Top { get; init; }

    /// <summary>Linha de texto, quando o item e texto.</summary>
    public LayoutLine? Line { get; init; }

    /// <summary>Tabela, quando o item e tabela.</summary>
    public DetectedTable? Table { get; init; }

    /// <summary>Imagem, quando o item e figura.</summary>
    public LayoutImage? Image { get; init; }

    /// <summary>Legenda da imagem, quando o item e figura com legenda.</summary>
    public string? Caption { get; init; }
}
