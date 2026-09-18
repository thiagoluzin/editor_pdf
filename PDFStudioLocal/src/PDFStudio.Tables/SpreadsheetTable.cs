namespace PDFStudio.Tables;

/// <summary>
/// Tabela pronta para virar planilha: celulas tipadas, com cabecalho e mesclagens.
/// </summary>
/// <param name="Rows">Linhas na ordem de leitura; cada linha tem o mesmo numero de celulas.</param>
/// <param name="HasHeader">A primeira linha e o cabecalho (vai em negrito na planilha).</param>
/// <param name="MergedRegions">
/// Regioes mescladas, como (linha, coluna, linhas, colunas). A celula no topo-esquerdo
/// guarda o valor; as demais posicoes da regiao ficam vazias e sao cobertas pela mesclagem.
/// </param>
public sealed record SpreadsheetTable(
    IReadOnlyList<IReadOnlyList<SpreadsheetCell>> Rows,
    bool HasHeader,
    IReadOnlyList<(int Row, int Column, int RowSpan, int ColSpan)> MergedRegions)
{
    /// <summary>Numero de linhas.</summary>
    public int RowCount => Rows.Count;

    /// <summary>Numero de colunas (0 se nao houver linhas).</summary>
    public int ColumnCount => Rows.Count == 0 ? 0 : Rows[0].Count;
}
