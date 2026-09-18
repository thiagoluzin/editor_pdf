using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using PDFStudio.Analysis;
using PDFStudio.DocumentModel;
using PDFStudio.Layout;
using PDFStudio.Office;
using PDFStudio.Tests.Unit.Analysis;
using Xunit;

namespace PDFStudio.Tests.Unit.Office;

/// <summary>
/// S22a — evidencia em disco da exportacao XLSX.
/// </summary>
/// <remarks>
/// <para>
/// <b>Existe por causa de um achado da revisao da S22 (R2).</b> A S22 nao deixou
/// nenhum artefato: <c>artifacts/analysis/s22/</c> nao existia e nao havia um unico
/// <c>.xlsx</c> em <c>artifacts/</c> — os arquivos dos testes iam para <c>%TEMP%</c>
/// e eram esquecidos. A S21 e a S24 deixaram as suas; a S22 e a S23 nao.
/// </para>
/// <para>
/// Aqui os XLSX ficam versionaveis-fora-do-git (<c>artifacts/</c> e ignorado, de
/// proposito) junto de um <c>export.txt</c> no formato do
/// <c>artifacts/analysis/s21/export.txt</c>: um resumo por arquivo com folhas,
/// linhas e o <b>formato</b> de cada coluna.
/// </para>
/// </remarks>
public class S22EvidenciaTests
{
    private static readonly CultureInfo PtBr = new("pt-BR");

    private static string EvidenceDirectory =>
        Path.Combine(AnalysisTestSupport.ArtifactsDirectory, "s22");

    [Fact]
    public void Gerar_Evidencia_Dos_Xlsx()
    {
        Directory.CreateDirectory(EvidenceDirectory);

        var resumo = new StringBuilder();
        resumo.AppendLine("S22 — exportacao XLSX (evidencia)");
        resumo.AppendLine("Arquivos .xlsx neste diretorio, um por entrada.");
        resumo.AppendLine();

        // 1) Documento REAL do corpus, pelo caminho de producao inteiro.
        var real = AnalysisTestSupport.CorpusPath("real-03-excel.pdf");
        Assert.True(File.Exists(real), $"Sem PDF no corpus: {real}");

        var modelo = new PdfAnalyzer().Analyze(real);
        var documento = new LayoutEngine().Build(modelo);
        var caminhoReal = Path.Combine(EvidenceDirectory, "real-03-excel.xlsx");
        var resultadoReal = new ExcelExporter(PtBr).Export(documento, caminhoReal);

        Assert.True(resultadoReal.Success);
        Assert.True(File.Exists(caminhoReal));
        Descrever(resumo, "real-03-excel.pdf", caminhoReal, resultadoReal);

        // 2) Tabela LONGA construida (40 linhas), para a evidencia nao depender de
        //    o corpus ter uma tabela que atravesse pagina.
        var longa = TabelaLonga(40);
        var caminhoLonga = Path.Combine(EvidenceDirectory, "tabela-40-linhas.xlsx");
        var resultadoLonga = new ExcelExporter(PtBr).ExportTables([longa], caminhoLonga);

        Assert.True(resultadoLonga.Success);
        Assert.True(File.Exists(caminhoLonga));
        Descrever(resumo, "tabela-40-linhas (fixture)", caminhoLonga, resultadoLonga);

        File.WriteAllText(Path.Combine(EvidenceDirectory, "export.txt"), resumo.ToString(), Encoding.UTF8);
    }

    private static void Descrever(StringBuilder resumo, string origem, string caminho, ExcelExportResult resultado)
    {
        using var doc = SpreadsheetDocument.Open(caminho, false);
        var wb = doc.WorkbookPart!;
        var folhas = wb.Workbook.Descendants<Sheet>().ToList();

        resumo.AppendLine($"### {origem} -> {Path.GetFileName(caminho)} ({new FileInfo(caminho).Length} bytes)");
        resumo.AppendLine($"   folhas={resultado.SheetCount} tabelas={resultado.TableCount}");

        foreach (var folha in folhas)
        {
            var ws = ((WorksheetPart)wb.GetPartById(folha.Id!)).Worksheet;
            var linhas = ws.Descendants<Row>().ToList();
            var formatos = ws.Descendants<Cell>()
                .Where(c => c.StyleIndex is not null)
                .Select(c => c.StyleIndex!.Value)
                .Distinct()
                .OrderBy(v => v)
                .ToList();

            resumo.AppendLine(
                $"   folha '{folha.Name}' linhas={linhas.Count} " +
                $"estilosUsados=[{string.Join(",", formatos)}]");

            if (linhas.Count > 0)
            {
                var primeira = string.Join(" | ", linhas[0].Elements<Cell>().Select(TextoDe));
                resumo.AppendLine($"   cabecalho: {primeira}");
            }
        }

        resumo.AppendLine();
    }

    private static string TextoDe(Cell celula)
    {
        if (celula.InlineString is not null)
        {
            return celula.InlineString.Text?.Text ?? string.Empty;
        }

        return celula.CellValue?.Text ?? string.Empty;
    }

    private static LayoutTable TabelaLonga(int linhas)
    {
        var todas = new List<LayoutTableRow>
        {
            new([
                Celula("Item", bold: true),
                Celula("Qtd", bold: true),
                Celula("Preco", bold: true),
                Celula("Data", bold: true),
            ]),
        };

        for (var i = 0; i < linhas; i++)
        {
            todas.Add(new([
                Celula($"Linha {i + 1}"),
                Celula((i + 1).ToString(CultureInfo.InvariantCulture)),
                Celula($"R$ {(i + 1) * 1.5:0.00}".Replace('.', ',')),
                Celula($"{1 + (i % 28):00}/03/2026"),
            ]));
        }

        var colunas = Enumerable.Range(0, 4).Select(i => (double)i * 100).ToList();
        return new LayoutTable(todas, colunas);
    }

    private static LayoutTableCell Celula(string texto, bool bold = false) =>
        new([new LayoutSpan(texto, new LayoutTextStyle(null, 12, bold, false, ModelColor.Black))]);
}
