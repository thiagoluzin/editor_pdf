using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using PDFStudio.Layout;
using PDFStudio.Tables;

namespace PDFStudio.Office;

/// <summary>Opcoes da exportacao para Excel.</summary>
public sealed record ExcelExportOptions
{
    /// <summary>
    /// Uma planilha por tabela detectada. Quando falso, tabelas em sequencia de
    /// mesma largura sao reunidas numa so folha (caso da tabela longa que atravessa
    /// a quebra de pagina). Padrao: true.
    /// </summary>
    public bool OneSheetPerTable { get; init; } = true;

    /// <summary>Cabecalho em negrito. Padrao: true.</summary>
    public bool BoldHeader { get; init; } = true;

    /// <summary>Mesclar tabelas adjacentes de mesma largura numa so folha. Padrao: true.</summary>
    public bool MergeContinuations { get; init; } = true;

    /// <summary>Cultura para formatar numeros/datas. Padrao: pt-BR.</summary>
    public CultureInfo? Culture { get; init; }
}

/// <summary>Resultado da exportacao.</summary>
public sealed record ExcelExportResult(
    string? Path,
    bool Success,
    string? Warning,
    int TableCount,
    int SheetCount);

/// <summary>
/// Escreve um XLSX de verdade a partir das tabelas do PDF — nao uma imagem colada.
/// </summary>
/// <remarks>
/// <para>
/// <b>Valor tipado, nao string.</b> Celula que e numero vira <c>CellValues.Number</c>
/// com o <see cref="double"/>; a soma funciona no Excel. Moeda, percentual e data
/// usam formatos nativos. Texto vai como <c>InlineString</c>.
/// </para>
/// <para>
/// <b>Sem tabela, sem arquivo enganoso.</b> Se o PDF nao tiver tabela detectada, o
/// exportador devolve um aviso e nao grava nada — gerar um XLSX vazio ou com o
/// texto "achatado" seria pior que avisar.
/// </para>
/// <para>
/// <b>Ordem dos filhos do OOXML e uma sequencia.</b> <c>Columns</c> antes de
/// <c>SheetData</c>, <c>MergeCells</c> depois; o SDK nao reordena e fora de ordem
/// o arquivo fica invalido (o validador acusa e o Excel oferece reparo).
/// </para>
/// </remarks>
public sealed class ExcelExporter
{
    private readonly CultureInfo _culture;

    public ExcelExporter(CultureInfo? culture = null)
    {
        _culture = culture ?? new CultureInfo("pt-BR");
    }

    /// <summary>Exporta todas as tabelas do documento lido.</summary>
    public ExcelExportResult Export(LayoutDocument document, string outputPath, ExcelExportOptions? options = null)
    {
        options ??= new ExcelExportOptions();

        var tables = document.Pages
            .SelectMany(p => p.Columns).SelectMany(c => c.Blocks)
            .Where(b => b.Kind == LayoutBlockKind.Table && b.Table is not null)
            .Select(b => b.Table!)
            .ToList();

        return ExportTables(tables, outputPath, options);
    }

    /// <summary>Exporta tabelas ja isoladas (atalho para testes e para quem ja leu o PDF).</summary>
    public ExcelExportResult ExportTables(
        IReadOnlyList<LayoutTable> tables,
        string outputPath,
        ExcelExportOptions? options = null)
    {
        options ??= new ExcelExportOptions();
        var culture = options.Culture ?? _culture;
        var converter = new TableConverter(culture);

        if (tables.Count == 0)
        {
            return new ExcelExportResult(
                null, false,
                "Nenhuma tabela foi detectada no PDF; nenhum arquivo XLSX foi gerado.",
                0, 0);
        }

        var spreadsheets = tables
            .Select(t => converter.Convert(t, new TableConvertOptions { Culture = culture }))
            .ToList();

        var sheets = GroupSheets(spreadsheets, options);

        if (File.Exists(outputPath))
        {
            File.Delete(outputPath);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);

        using (var doc = SpreadsheetDocument.Create(outputPath, SpreadsheetDocumentType.Workbook))
        {
            var workbookPart = doc.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();

            var stylesPart = workbookPart.AddNewPart<WorkbookStylesPart>();
            stylesPart.Stylesheet = BuildStylesheet();
            stylesPart.Stylesheet.Save();

            var sheetsElement = new Sheets();
            workbookPart.Workbook.Append(sheetsElement);

            for (var i = 0; i < sheets.Count; i++)
            {
                var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
                WriteSheet(worksheetPart, sheets[i], options);

                var relId = workbookPart.GetIdOfPart(worksheetPart);
                var sheet = new Sheet
                {
                    Id = relId,
                    SheetId = (uint)(i + 1),
                    Name = SheetName(i, sheets.Count),
                };
                sheetsElement.Append(sheet);
            }

            workbookPart.Workbook.Save();
        }

        return new ExcelExportResult(outputPath, true, null, tables.Count, sheets.Count);
    }

    /// <summary>Agrupa as planilhas: mescla continuacoes adjacentes de mesma largura quando pedido.</summary>
    private static List<SpreadsheetTable> GroupSheets(List<SpreadsheetTable> tables, ExcelExportOptions options)
    {
        var result = new List<SpreadsheetTable>();

        foreach (var table in tables)
        {
            if (options.OneSheetPerTable)
            {
                result.Add(table);
                continue;
            }

            if (options.MergeContinuations && result.Count > 0)
            {
                var last = result[^1];
                if (last.ColumnCount == table.ColumnCount)
                {
                    var extra = table.HasHeader ? table.Rows.Skip(1).ToList() : table.Rows;
                    var merged = last.Rows.Concat(extra).ToList();
                    result[^1] = last with { Rows = merged, MergedRegions = [.. last.MergedRegions, .. table.MergedRegions] };
                    continue;
                }
            }

            result.Add(table);
        }

        return result;
    }

    private static string SheetName(int index, int total)
    {
        var name = "Tabela" + (index + 1);
        if (name.Length > 31)
        {
            name = name[..31];
        }

        return name;
    }

    private void WriteSheet(WorksheetPart part, SpreadsheetTable table, ExcelExportOptions options)
    {
        var worksheet = new Worksheet();

        var columns = new Columns();
        for (var c = 0; c < table.ColumnCount; c++)
        {
            columns.Append(new Column { Min = (uint)(c + 1), Max = (uint)(c + 1), Width = 22, CustomWidth = true });
        }

        worksheet.Append(columns);

        var data = new SheetData();
        for (var r = 0; r < table.RowCount; r++)
        {
            var row = new Row { RowIndex = (uint)(r + 1) };
            var isHeaderRow = table.HasHeader && r == 0;

            for (var c = 0; c < table.ColumnCount; c++)
            {
                row.Append(MakeCell(table.Rows[r][c], isHeaderRow, r, c, options));
            }

            data.Append(row);
        }

        worksheet.Append(data);

        if (table.MergedRegions.Count > 0)
        {
            var merges = new MergeCells();
            foreach (var (row, col, rowSpan, colSpan) in table.MergedRegions)
            {
                var topLeft = ColumnLetter(col) + (row + 1);
                var bottomRight = ColumnLetter(col + colSpan - 1) + (row + rowSpan);
                merges.Append(new MergeCell { Reference = topLeft + ":" + bottomRight });
            }

            worksheet.Append(merges);
        }

        part.Worksheet = worksheet;
    }

    private Cell MakeCell(SpreadsheetCell cell, bool isHeaderRow, int row, int col, ExcelExportOptions options)
    {
        var element = new Cell { CellReference = ColumnLetter(col) + (row + 1) };

        if (cell.IsEmpty)
        {
            return element;
        }

        uint style;
        switch (cell.Kind)
        {
            case CellKind.Number:
                element.DataType = CellValues.Number;
                element.CellValue = new CellValue(FormatDouble(cell.Value));
                style = 2;
                break;

            case CellKind.Currency:
                element.DataType = CellValues.Number;
                element.CellValue = new CellValue(FormatDouble(cell.Value));
                style = 3;
                break;

            case CellKind.Percentage:
                element.DataType = CellValues.Number;
                element.CellValue = new CellValue(FormatDouble(cell.Value));
                style = 4;
                break;

            case CellKind.Date:
                element.DataType = CellValues.Number;
                element.CellValue = new CellValue(FormatDouble(cell.Value is DateTime dt ? dt.ToOADate() : cell.Value));
                style = 5;
                break;

            default:
                element.DataType = CellValues.InlineString;
                element.InlineString = new InlineString(new Text(cell.RawText ?? string.Empty));
                style = isHeaderRow && options.BoldHeader ? 1u : 0u;
                break;
        }

        if (style > 0)
        {
            element.StyleIndex = style;
        }

        return element;
    }

    private static string FormatDouble(object? value) =>
        value is double d
            ? d.ToString(CultureInfo.InvariantCulture)
            : value is DateTime dt
                ? dt.ToOADate().ToString(CultureInfo.InvariantCulture)
                : string.Empty;

    private static string ColumnLetter(int index)
    {
        var letters = string.Empty;
        var n = index;
        while (n >= 0)
        {
            letters = (char)('A' + (n % 26)) + letters;
            n = n / 26 - 1;
        }

        return letters;
    }

    /// <summary>Estilos: fontes (normal/negrito), formatos de numero, e os CellFormats indexados.</summary>
    private static Stylesheet BuildStylesheet()
    {
        return new Stylesheet(
            new NumberingFormats(
                new NumberingFormat { NumberFormatId = 164, FormatCode = "#,##0.00" },
                new NumberingFormat { NumberFormatId = 165, FormatCode = "\"R$\" #,##0.00" }),
            new Fonts(
                new Font(),
                new Font(new Bold())),
            new Fills(
                new Fill(new PatternFill { PatternType = PatternValues.None }),
                new Fill(new PatternFill { PatternType = PatternValues.Gray125 })),
            new Borders(new Border()),
            new CellStyleFormats(new CellFormat()),
            new CellFormats(
                new CellFormat(),
                new CellFormat { FontId = 1, ApplyFont = true },
                new CellFormat { NumberFormatId = 164, ApplyNumberFormat = true },
                new CellFormat { NumberFormatId = 165, ApplyNumberFormat = true },
                new CellFormat { NumberFormatId = 10, ApplyNumberFormat = true },
                new CellFormat { NumberFormatId = 14, ApplyNumberFormat = true }));
    }
}
