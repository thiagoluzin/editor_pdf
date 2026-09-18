using System.Globalization;
using System.IO;
using System.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using PDFStudio.DocumentModel;
using PDFStudio.Layout;
using PDFStudio.Office;
using Xunit;

namespace PDFStudio.Tests.Unit.Tables;

/// <summary>
/// S22a — o **formato numerico** gravado no XLSX.
/// </summary>
/// <remarks>
/// <para>
/// <b>Existe por causa de um achado da revisao da S22 (R1).</b> A S22 declarava
/// quatro formatos numericos no <c>Stylesheet</c> (<c>NumberFormatId</c> 164, 165,
/// 10 e 14) com <c>ApplyNumberFormat</c>, mas as <b>unicas</b> assercoes de
/// <c>StyleIndex</c> nos testes do exportador eram <c>Assert.Equal(1u, a1.Style)</c>
/// — o negrito do cabecalho, duas vezes. Nenhum teste afirmava qual formato uma
/// celula de moeda, percentual ou data recebia: trocar 164 por 165, tirar o
/// <c>ApplyNumberFormat</c> ou apontar a data para o formato de numero
/// <b>sobrevivia</b> a suite inteira.
/// </para>
/// <para>
/// O item 3 do DoD ("datas em pt-BR viram <b>data</b>, nao texto") so estava
/// provado ate o <c>CellKind.Date</c> do conversor, e nao ate o arquivo. Estes
/// testes fecham a distancia: leem o pacote gravado.
/// </para>
/// </remarks>
public class S22FormatoTests
{
    private static readonly CultureInfo PtBr = new("pt-BR");

    /// <summary>Indices do <c>CellFormats</c>, na ordem em que o exportador os declara.</summary>
    private const int IndiceNegrito = 1;
    private const int IndiceNumero = 2;
    private const int IndiceMoeda = 3;
    private const int IndicePercentual = 4;
    private const int IndiceData = 5;

    [Fact]
    public void Moeda_TemFormatoDeMoedaEOSimboloNoCodigo()
    {
        var caminho = Exportar(
        [
            [("Prod", true), ("Preco", true)],
            [("X", false), ("R$ 4,50", false)],
            [("Y", false), ("R$ 10,00", false)],
        ]);

        var celula = LerCelula(caminho, "B2");
        Assert.Equal(CellValues.Number, celula.DataType!.Value);
        Assert.Equal((uint)IndiceMoeda, celula.StyleIndex!.Value);

        var formato = FormatoDaCelula(caminho, IndiceMoeda);
        Assert.Equal(165u, formato.NumberFormatId!.Value);
        Assert.True(formato.ApplyNumberFormat?.Value, "o formato tem de ser APLICADO, nao so declarado");

        // O codigo do formato carrega o simbolo: sem isso a celula e um numero
        // com duas casas e a moeda some do arquivo.
        var codigo = CodigoDoFormato(caminho, 165);
        Assert.Contains("R$", codigo, StringComparison.Ordinal);
    }

    [Fact]
    public void Numero_TemFormatoDeDuasCasas()
    {
        var caminho = Exportar(
        [
            [("Item", true), ("Qtd", true)],
            [("A", false), ("120", false)],
            [("B", false), ("340", false)],
        ]);

        var celula = LerCelula(caminho, "B2");
        Assert.Equal(CellValues.Number, celula.DataType!.Value);
        Assert.Equal((uint)IndiceNumero, celula.StyleIndex!.Value);

        var formato = FormatoDaCelula(caminho, IndiceNumero);
        Assert.Equal(164u, formato.NumberFormatId!.Value);
        Assert.True(formato.ApplyNumberFormat?.Value);
        Assert.Equal("#,##0.00", CodigoDoFormato(caminho, 164));
    }

    [Fact]
    public void Percentual_TemFormatoDePercentual()
    {
        var caminho = Exportar(
        [
            [("Item", true), ("Taxa", true)],
            [("A", false), ("12%", false)],
            [("B", false), ("30%", false)],
        ]);

        var celula = LerCelula(caminho, "B2");
        Assert.Equal(CellValues.Number, celula.DataType!.Value);
        Assert.Equal((uint)IndicePercentual, celula.StyleIndex!.Value);

        var formato = FormatoDaCelula(caminho, IndicePercentual);

        // 10 e o percentual EMBUTIDO do formato de arquivo: nao tem
        // `NumberingFormat` declarado, entao a prova e o id + o ApplyNumberFormat.
        Assert.Equal(10u, formato.NumberFormatId!.Value);
        Assert.True(formato.ApplyNumberFormat?.Value);
    }

    [Fact]
    public void Data_TemFormatoDeDataENaoDeNumero()
    {
        var caminho = Exportar(
        [
            [("Data", true), ("Venda", true)],
            [("15/03/2026", false), ("R$ 4,50", false)],
            [("01/01/2025", false), ("R$ 10,00", false)],
        ]);

        var celula = LerCelula(caminho, "A2");
        Assert.Equal(CellValues.Number, celula.DataType!.Value);

        // O valor gravado e o serial OADate, nao o texto "15/03/2026".
        Assert.Equal(new System.DateTime(2026, 3, 15).ToOADate().ToString(CultureInfo.InvariantCulture), celula.CellValue!.Text);

        // O que faz o Excel MOSTRAR uma data e o formato — e ele tem de ser o de
        // data (14, embutido), nunca o de numero (164).
        Assert.Equal((uint)IndiceData, celula.StyleIndex!.Value);

        var formato = FormatoDaCelula(caminho, IndiceData);
        Assert.Equal(14u, formato.NumberFormatId!.Value);
        Assert.True(formato.ApplyNumberFormat?.Value);

        var deNumero = FormatoDaCelula(caminho, IndiceNumero);
        Assert.NotEqual(formato.NumberFormatId!.Value, deNumero.NumberFormatId!.Value);
    }

    [Fact]
    public void Cabecalho_UsaOEstiloDeNegritoEUmaFonteDiferenteDoCorpo()
    {
        var caminho = Exportar(
        [
            [("Item", true), ("Qtd", true)],
            [("A", false), ("120", false)],
        ]);

        var cabecalho = LerCelula(caminho, "A1");
        var corpo = LerCelula(caminho, "A2");

        Assert.Equal((uint)IndiceNegrito, cabecalho.StyleIndex!.Value);

        // O corpo NAO carrega `StyleIndex`: o exportador so o escreve quando o
        // estilo nao e o 0 (`if (style > 0)`), e o 0 e o formato padrao do
        // arquivo. Escrever "0" explicito em toda celula de texto engordaria o
        // XML sem mudar nada — a assercao e de AUSENCIA de proposito.
        Assert.Null(corpo.StyleIndex);

        using var doc = SpreadsheetDocument.Open(caminho, false);
        var fontes = doc.WorkbookPart!.WorkbookStylesPart!.Stylesheet.Elements<Fonts>().First();

        // O estilo 1 e o que aponta para a fonte 1; ela e a que tem <b/>.
        var formatoNegrito = FormatoDaCelula(caminho, IndiceNegrito);
        Assert.Equal(1u, formatoNegrito.FontId!.Value);
        Assert.True(formatoNegrito.ApplyFont?.Value);
        Assert.NotNull(fontes.Elements<Font>().ElementAt(1).Elements<Bold>().FirstOrDefault());
    }

    // --- apoio ---------------------------------------------------------------

    private static string Exportar(IReadOnlyList<IReadOnlyList<(string Text, bool Bold)>> grid)
    {
        var caminho = Path.Combine(Path.GetTempPath(), $"s22a-formato-{System.Guid.NewGuid():N}.xlsx");
        var tabela = Tabela(grid);
        var resultado = new ExcelExporter(PtBr).ExportTables([tabela], caminho);
        Assert.True(resultado.Success);
        return caminho;
    }

    private static LayoutTable Tabela(IReadOnlyList<IReadOnlyList<(string Text, bool Bold)>> grid)
    {
        var linhas = grid
            .Select(r => new LayoutTableRow(
                r.Select(c => new LayoutTableCell(
                    [new LayoutSpan(c.Text, new LayoutTextStyle(null, 12, c.Bold, false, ModelColor.Black))]))
                    .ToList()))
            .ToList();

        var colunas = Enumerable.Range(0, grid[0].Count).Select(i => (double)i * 100).ToList();
        return new LayoutTable(linhas, colunas);
    }

    private static Cell LerCelula(string caminho, string referencia)
    {
        using var doc = SpreadsheetDocument.Open(caminho, false);
        var planilha = PrimeiraPlanilha(doc);
        return planilha.Descendants<Cell>().First(c => c.CellReference == referencia);
    }

    private static CellFormat FormatoDaCelula(string caminho, int indice)
    {
        using var doc = SpreadsheetDocument.Open(caminho, false);
        return doc.WorkbookPart!.WorkbookStylesPart!.Stylesheet
            .Elements<CellFormats>().First()
            .Elements<CellFormat>().ElementAt(indice);
    }

    private static string CodigoDoFormato(string caminho, uint id)
    {
        using var doc = SpreadsheetDocument.Open(caminho, false);
        var declarados = doc.WorkbookPart!.WorkbookStylesPart!.Stylesheet
            .Elements<NumberingFormats>().First()
            .Elements<NumberingFormat>();

        return declarados.First(f => f.NumberFormatId!.Value == id).FormatCode!.Value!;
    }

    private static Worksheet PrimeiraPlanilha(SpreadsheetDocument doc)
    {
        var wb = doc.WorkbookPart!;
        var sheet = wb.Workbook.Descendants<Sheet>().First();
        return ((WorksheetPart)wb.GetPartById(sheet.Id!)).Worksheet;
    }
}
