using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using PDFStudio.Analysis;
using PDFStudio.DocumentModel;
using PDFStudio.Layout;
using PDFStudio.Office;
using PDFStudio.Tests.Unit.Analysis;
using PDFStudio.Tests.Unit.Layout;

namespace PDFStudio.Tests.Unit.Office;

/// <summary>
/// S22 — o <see cref="ExcelExporter"/> grava um XLSX de verdade: celulas tipadas
/// (soma funciona no Excel), cabecalho em negrito, mesclagens e aviso quando nao
/// ha tabela.
/// </summary>
public class S22ExcelExporterTests
{
    private static readonly CultureInfo PtBr = new("pt-BR");

    private static string TempXlsx() =>
        Path.Combine(Path.GetTempPath(), $"s22-{Guid.NewGuid():N}.xlsx");

    private static LayoutTable FirstTable(LayoutDocument doc) =>
        doc.Pages.SelectMany(p => p.Columns).SelectMany(c => c.Blocks)
            .Where(b => b.Kind == LayoutBlockKind.Table && b.Table is not null)
            .Select(b => b.Table!)
            .First();

    private static LayoutTableCell Cell(string text, bool bold = false) =>
        new([new LayoutSpan(text, new LayoutTextStyle(null, 12, bold, false, ModelColor.Black))]);

    private static LayoutTable Table(IReadOnlyList<IReadOnlyList<(string Text, bool Bold)>> grid)
    {
        var rows = grid
            .Select(r => new LayoutTableRow(r.Select(c => Cell(c.Text, c.Bold)).ToList()))
            .ToList();
        var columns = Enumerable.Range(0, grid[0].Count).Select(i => (double)i * 100).ToList();
        return new LayoutTable(rows, columns);
    }

    private record CellDump(string? Type, string? Text, uint? Style);

    private static CellDump ReadCell(string path, string reference)
    {
        using var doc = SpreadsheetDocument.Open(path, false);
        var wb = doc.WorkbookPart!;
        var sheet = wb.Workbook.Descendants<Sheet>().First();
        var ws = (WorksheetPart)wb.GetPartById(sheet.Id!);
        var cell = ws.Worksheet.Descendants<Cell>().First(c => c.CellReference == reference);

        string? text = null;
        if (cell.DataType is not null && cell.DataType.Value == CellValues.InlineString && cell.InlineString is not null)
        {
            text = cell.InlineString.Text?.Text;
        }
        else if (cell.CellValue is not null)
        {
            text = cell.CellValue.Text;
        }

        var type = cell.DataType is null ? null : cell.DataType.InnerText switch
        {
            "n" => "Number",
            "inlineStr" => "InlineString",
            "s" => "SharedString",
            "str" => "String",
            "b" => "Boolean",
            "e" => "Error",
            _ => cell.DataType.InnerText,
        };
        return new CellDump(type, text, cell.StyleIndex?.Value);
    }

    private static int ReadRowCount(string path)
    {
        using var doc = SpreadsheetDocument.Open(path, false);
        var wb = doc.WorkbookPart!;
        var sheet = wb.Workbook.Descendants<Sheet>().First();
        var ws = (WorksheetPart)wb.GetPartById(sheet.Id!);
        return ws.Worksheet.Descendants<Row>().Count();
    }

    private static bool HasMerge(string path, string reference)
    {
        using var doc = SpreadsheetDocument.Open(path, false);
        var wb = doc.WorkbookPart!;
        var sheet = wb.Workbook.Descendants<Sheet>().First();
        var ws = (WorksheetPart)wb.GetPartById(sheet.Id!);
        var merges = ws.Worksheet.Elements<MergeCells>().FirstOrDefault();
        return merges is not null && merges.Elements<MergeCell>().Any(m => m.Reference?.Value == reference);
    }

    [Fact]
    public void TabelaTresColunas_CelulasCorretasENumericas()
    {
        var doc = S21.Build(S21.SimpleTable());
        var outPath = TempXlsx();

        var result = new ExcelExporter(PtBr).ExportTables([FirstTable(doc)], outPath);

        Assert.True(result.Success);
        Assert.True(File.Exists(outPath));

        // Cabecalho e texto e vai em negrito (estilo 1).
        var a1 = ReadCell(outPath, "A1");
        Assert.Equal("Item", a1.Text);
        Assert.Equal("InlineString", a1.Type);
        Assert.Equal(1u, a1.Style);

        // "120" e numero (soma funciona), nao texto.
        var b2 = ReadCell(outPath, "B2");
        Assert.Equal("Number", b2.Type);
        Assert.Equal("120", b2.Text);

        // "0,45" vira 0.45 (decimal pt-BR), gravado como numero.
        var c2 = ReadCell(outPath, "C2");
        Assert.Equal("Number", c2.Type);
        Assert.Equal("0.45", c2.Text);
    }

    [Fact]
    public void CorpusReal_ExcelPdf_TrezeLinhasQuatroColunas()
    {
        var modelo = new PdfAnalyzer().Analyze(AnalysisTestSupport.CorpusPath("real-03-excel.pdf"));
        var doc = new LayoutEngine().Build(modelo);
        var outPath = TempXlsx();

        var result = new ExcelExporter(PtBr).Export(doc, outPath);

        Assert.True(result.Success);
        Assert.Equal(1, result.SheetCount);

        // 13 linhas (cabecalho + 12 de dados) na planilha.
        Assert.Equal(13, ReadRowCount(outPath));

        var a1 = ReadCell(outPath, "A1");
        Assert.Equal("Item", a1.Text);
        Assert.Equal(1u, a1.Style); // negrito no cabecalho

        // Coluna "Qtd" (C) tem numero: primeira linha de dado e Number.
        var c2 = ReadCell(outPath, "C2");
        Assert.Equal("Number", c2.Type);
    }

    [Fact]
    public void PDFSemTabela_EmiteAvisoESemArquivo()
    {
        var doc = S21.Build(S21.HeadingAndBody());
        var outPath = TempXlsx();

        var result = new ExcelExporter(PtBr).Export(doc, outPath);

        Assert.False(result.Success);
        Assert.NotNull(result.Warning);
        Assert.False(File.Exists(outPath), "nao deve gerar arquivo enganoso quando nao ha tabela");
    }

    [Fact]
    public void ValoresEmMoeda_ViramNumeroComFormato()
    {
        var tabela = Table(
        [
            [("Prod", true), ("Preco", true)],
            [("X", false), ("R$ 4,50", false)],
            [("Y", false), ("R$ 10,00", false)],
        ]);
        var outPath = TempXlsx();

        new ExcelExporter(PtBr).ExportTables([tabela], outPath);

        var b2 = ReadCell(outPath, "B2");
        Assert.Equal("Number", b2.Type);
        Assert.Equal("4.5", b2.Text); // valor tipado, nao o texto "R$ 4,50"
    }

    [Fact]
    public void MesclagemVertical_VaiParaAPlanilha()
    {
        var tabela = Table(
        [
            [("Grupo", false), ("Item", false)],
            [("A", false), ("x", false)],
            [("", false), ("y", false)],
            [("", false), ("z", false)],
            [("B", false), ("w", false)],
        ]);
        var outPath = TempXlsx();

        new ExcelExporter(PtBr).ExportTables([tabela], outPath);

        // A celula "A" ocupa as linhas 2, 3 e 4 (0-based 1..3).
        Assert.True(HasMerge(outPath, "A2:A4"));
    }

    [Fact]
    public void TabelaLongaComQuebraDePagina_ContinuacaoViraUmaFolha()
    {
        // Duas tabelas de mesma largura (a tabela atravessou a quebra de pagina):
        // com MergeContinuations elas viram uma so folha.
        var parte1 = Table(
        [
            [("Item", true), ("Qtd", true)],
            [("A", false), ("1", false)],
            [("B", false), ("2", false)],
        ]);
        var parte2 = Table(
        [
            [("Item", true), ("Qtd", true)],
            [("C", false), ("3", false)],
            [("D", false), ("4", false)],
        ]);
        var outPath = TempXlsx();

        var result = new ExcelExporter(PtBr).ExportTables(
            [parte1, parte2], outPath, new ExcelExportOptions { OneSheetPerTable = false });

        Assert.True(result.Success);
        Assert.Equal(1, result.SheetCount);
        // Parte1 (cabecalho + 2) + Parte2 (cabecalho repetido e ignorado + 2) = 5 linhas.
        Assert.Equal(5, ReadRowCount(outPath));
    }
}
