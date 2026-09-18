namespace PDFStudio.Tables;

/// <summary>
/// Uma celula ja resolvida para a planilha: texto, tipo e valor tipado.
/// </summary>
/// <param name="RawText">O texto original da celula no PDF (nulo quando a celula e coberta por uma mesclagem).</param>
/// <param name="Kind">Tipo inferido.</param>
/// <param name="Value">Valor tipado para gravacao: <see cref="double"/> para numero/moeda/percentual, <see cref="DateTime"/> para data, <see cref="string"/> para texto. Nulo quando vazio.</param>
/// <param name="RowSpan">Linhas que a celula ocupa (mesclagem vertical). 1 = sem mesclagem.</param>
/// <param name="ColSpan">Colunas que a celula ocupa (mesclagem horizontal). 1 = sem mesclagem.</param>
public sealed record SpreadsheetCell(
    string? RawText,
    CellKind Kind,
    object? Value = null,
    int RowSpan = 1,
    int ColSpan = 1)
{
    /// <summary>Verdadeiro quando a celula nao tem conteudo.</summary>
    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(RawText) && Value is null;
}
