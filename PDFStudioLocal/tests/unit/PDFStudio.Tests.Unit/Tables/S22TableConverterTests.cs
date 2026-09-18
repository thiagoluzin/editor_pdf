using System.Globalization;
using PDFStudio.DocumentModel;
using PDFStudio.Layout;
using PDFStudio.Tables;

namespace PDFStudio.Tests.Unit.Tables;

/// <summary>
/// S22 — o <see cref="TableConverter"/> traduz a <see cref="LayoutTable"/> ja
/// detectada pela S21 em celulas tipadas (respeitando pt-BR), com cabecalho e
/// mesclagens.
/// </summary>
public class S22TableConverterTests
{
    private static readonly CultureInfo PtBr = new("pt-BR");

    /// <summary>Celula simples de tabela: texto e (opcional) negrito.</summary>
    private static LayoutTableCell Cell(string text, bool bold = false) =>
        new([new LayoutSpan(text, new LayoutTextStyle(null, 12, bold, false, ModelColor.Black))]);

    /// <summary>Monta uma tabela a partir de uma grade (texto, negrito) por celula.</summary>
    private static LayoutTable Table(IReadOnlyList<IReadOnlyList<(string Text, bool Bold)>> grid)
    {
        var rows = grid
            .Select(r => new LayoutTableRow(r.Select(c => Cell(c.Text, c.Bold)).ToList()))
            .ToList();

        var columns = Enumerable.Range(0, grid[0].Count).Select(i => (double)i * 100).ToList();
        return new LayoutTable(rows, columns);
    }

    [Fact]
    public void TabelaTresColunas_ColunaNumericaViraNumero()
    {
        var tabela = Table(
        [
            [("Item", false), ("Qtd", false), ("Preco", false)],
            [("Parafuso", false), ("120", false), ("0,45", false)],
            [("Porca M8", false), ("80", false), ("0,22", false)],
        ]);

        var planilha = new TableConverter(PtBr).Convert(tabela);

        Assert.True(planilha.HasHeader);
        Assert.Equal(3, planilha.RowCount);
        Assert.Equal(3, planilha.ColumnCount);

        // 120 e 80 saem como numero, nao como texto.
        Assert.Equal(CellKind.Number, planilha.Rows[1][1].Kind);
        Assert.Equal(120.0, planilha.Rows[1][1].Value);
        Assert.Equal(80.0, planilha.Rows[2][1].Value);

        // 0,45 e 0,22 (decimal pt-BR) tambem sao numero.
        Assert.Equal(CellKind.Number, planilha.Rows[1][2].Kind);
        Assert.Equal(0.45, planilha.Rows[1][2].Value);
    }

    [Fact]
    public void SeparadorDeMilhar_QuatrocentosMil_ViraNumero()
    {
        // pt-BR: "20.000" = 20000; "1.250,00" = 1250,00.
        var tabela = Table(
        [
            [("Cod", false), ("Valor", false)],
            [("A", false), ("20.000", false)],
            [("B", false), ("1.250,00", false)],
        ]);

        var planilha = new TableConverter(PtBr).Convert(tabela);

        Assert.Equal(20000.0, planilha.Rows[1][1].Value);
        Assert.Equal(1250.0, planilha.Rows[2][1].Value);
    }

    [Fact]
    public void ValoresEmMoeda_ViramCurrencyComValorNumerico()
    {
        var tabela = Table(
        [
            [("Prod", false), ("Preco", false)],
            [("X", false), ("R$ 4,50", false)],
            [("Y", false), ("R$ 10,00", false)],
        ]);

        var planilha = new TableConverter(PtBr).Convert(tabela);

        Assert.Equal(CellKind.Currency, planilha.Rows[1][1].Kind);
        Assert.Equal(4.5, planilha.Rows[1][1].Value);
        Assert.Equal(10.0, planilha.Rows[2][1].Value);
    }

    [Fact]
    public void Percentual_ViraFracao()
    {
        var tabela = Table(
        [
            [("Taxa", false)],
            [("45%", false)],
            [("10%", false)],
        ]);

        var planilha = new TableConverter(PtBr).Convert(tabela);

        Assert.Equal(CellKind.Percentage, planilha.Rows[1][0].Kind);
        Assert.Equal(0.45, planilha.Rows[1][0].Value);
        Assert.Equal(0.10, planilha.Rows[2][0].Value);
    }

    [Fact]
    public void DataPtBr_ViraDate()
    {
        var tabela = Table(
        [
            [("Data", false)],
            [("15/03/2026", false)],
            [("01/01/2025", false)],
        ]);

        var planilha = new TableConverter(PtBr).Convert(tabela);

        Assert.Equal(CellKind.Date, planilha.Rows[1][0].Kind);
        Assert.Equal(new DateTime(2026, 3, 15), planilha.Rows[1][0].Value);
    }

    [Fact]
    public void LinhaTodaNumerica_NaoEhCabecalho()
    {
        // Todas as celulas numericas: a primeira linha nao e cabecalho.
        var tabela = Table(
        [
            [("1", false), ("2", false)],
            [("3", false), ("4", false)],
        ]);

        var planilha = new TableConverter(PtBr).Convert(tabela);

        Assert.False(planilha.HasHeader);
        Assert.Equal(CellKind.Number, planilha.Rows[0][0].Kind);
    }

    [Fact]
    public void CabecalhoEmNegrito_EReconhecido()
    {
        var tabela = Table(
        [
            [("Item", true), ("Qtd", true)],
            [("Parafuso", false), ("120", false)],
        ]);

        var planilha = new TableConverter(PtBr).Convert(tabela);

        Assert.True(planilha.HasHeader);
        // O cabecalho fica texto, nao numero.
        Assert.Equal(CellKind.Text, planilha.Rows[0][0].Kind);
        Assert.Equal(CellKind.Number, planilha.Rows[1][1].Kind);
    }

    [Fact]
    public void MesclagemVertical_CelulasVaziasSobPreenchida_SaoCobertas()
    {
        var tabela = Table(
        [
            [("Grupo", false), ("Item", false), ("Qtd", false)],
            [("A", false), ("x", false), ("1", false)],
            [("", false), ("y", false), ("2", false)],
            [("", false), ("z", false), ("3", false)],
            [("B", false), ("w", false), ("4", false)],
        ]);

        var planilha = new TableConverter(PtBr).Convert(tabela);

        // A celula "A" na linha 1 (0-based) ocupa 3 linhas.
        var merge = Assert.Single(planilha.MergedRegions);
        Assert.Equal((1, 0, 3, 1), merge);

        Assert.Equal("A", planilha.Rows[1][0].RawText);
        Assert.True(planilha.Rows[2][0].IsEmpty, "celula coberta pela mesclagem deve ficar vazia");
        Assert.True(planilha.Rows[3][0].IsEmpty, "celula coberta pela mesclagem deve ficar vazia");
        Assert.Equal("B", planilha.Rows[4][0].RawText);
    }

    [Fact]
    public void TabelaLonga_QuarentaLinhas_TodasPreservadas()
    {
        var grid = new List<IReadOnlyList<(string Text, bool Bold)>>
        {
            new (string, bool)[] { ("Cod", false), ("Valor", false) },
        };
        for (var i = 0; i < 40; i++)
        {
            grid.Add(new (string, bool)[] { ($"C{i}", false), (((i + 1) * 10.0).ToString("0", PtBr), false) });
        }

        var tabela = Table(grid);
        var planilha = new TableConverter(PtBr).Convert(tabela);

        Assert.Equal(41, planilha.RowCount);
        Assert.Equal(CellKind.Number, planilha.Rows[40][1].Kind);
        Assert.Equal(400.0, planilha.Rows[40][1].Value);
    }
}
