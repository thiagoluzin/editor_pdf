using System.Globalization;
using System.Text;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Analysis;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// Evidencia da S15 em <b>documento do corpus</b>: <c>artifacts/analysis/s15/</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que <c>sample-02</c>.</b> E o unico arquivo do corpus com mais de uma
/// pagina (3). Nenhum outro mede reordenacao, e inventar um quarto arquivo so
/// para isso seria medir o gerador, nao o writer. Cada pagina exibe
/// "Pagina N de 3", o que da a conferencia de ordem sem depender de indice.
/// </para>
/// <para>
/// O que nao se mede aqui, nao se afirma: <c>/Outlines</c> (bookmark orfao) e
/// <c>/Annots</c> na duplicata nao tem amostra no corpus e ficam registrados em
/// <c>PENDENCIAS.md</c>.
/// </para>
/// </remarks>
public sealed class S15EvidenceTests(ITestOutputHelper output)
{
    private const string Doc = "sample-02-texto-3paginas.pdf";

    private static string OutputDirectory =>
        Path.Combine(AnalysisTestSupport.ArtifactsDirectory, "s15");

    // ==================================================================
    //  Reordenar
    // ==================================================================

    [Fact]
    public void Reordenar_em_documento_real_mantem_a_ordem_no_arquivo_salvo()
    {
        var source = AnalysisTestSupport.CorpusPath(Doc);
        var original = File.ReadAllBytes(source);
        Directory.CreateDirectory(OutputDirectory);

        var sequence = new PageSequence(3);
        sequence.ApplyMove(sequence.All[2].Id, 0);   // a terceira vai para a primeira

        var saved = Save(source, Path.Combine(OutputDirectory, "reordenado.pdf"), sequence);

        var bytes = File.ReadAllBytes(saved);
        Assert.True(
            bytes.AsSpan(0, original.Length).SequenceEqual(original),
            "O prefixo do original tem de sobreviver byte a byte (regra de ouro).");

        // Leitura de volta por PdfPig: a ordem tem de ser 3,1,2.
        Assert.Equal([3, 1, 2], MarksOf(saved));
        output.WriteLine($"reordenado: {string.Join(",", MarksOf(saved))}");
    }

    // ==================================================================
    //  Girar
    // ==================================================================

    [Fact]
    public void Girar_em_documento_real_grava_Rotate_so_na_pagina_pedida()
    {
        var source = AnalysisTestSupport.CorpusPath(Doc);
        Directory.CreateDirectory(OutputDirectory);

        var sequence = new PageSequence(3);
        sequence.ApplyRotate([sequence.All[1].Id], 1);

        var saved = Save(source, Path.Combine(OutputDirectory, "girada.pdf"), sequence);
        var tree = IncrementalPatchWriter.ReadPageTree(saved);

        Assert.Equal(90, tree.PageAt(1).Rotate);
        Assert.Null(tree.PageAt(0).Rotate);
        Assert.Null(tree.PageAt(2).Rotate);
        Assert.Null(tree.Interior[tree.RootObjectNumber].Rotate);
    }

    // ==================================================================
    //  Excluir
    // ==================================================================

    [Fact]
    public void Excluir_em_documento_real_reduz_a_contagem_e_o_Count()
    {
        var source = AnalysisTestSupport.CorpusPath(Doc);
        Directory.CreateDirectory(OutputDirectory);

        var sequence = new PageSequence(3);
        new DeletePageCommand(sequence, [sequence.All[1].Id]).Execute();

        var saved = Save(source, Path.Combine(OutputDirectory, "sem-pagina-2.pdf"), sequence);
        var tree = IncrementalPatchWriter.ReadPageTree(saved);

        Assert.Equal(2, tree.PageCount);
        Assert.Equal(2, tree.Interior[tree.RootObjectNumber].Count);
        Assert.Equal([1, 3], MarksOf(saved));
    }

    // ==================================================================
    //  Duplicar — copy-on-write (armadilha nº 1)
    // ==================================================================

    [Fact]
    public void Duplicar_e_editar_uma_copia_nao_mexe_na_outra()
    {
        var source = AnalysisTestSupport.CorpusPath(Doc);
        Directory.CreateDirectory(OutputDirectory);

        // 1. Duplica e grava.
        var sequence = new PageSequence(3);
        new DuplicatePageCommand(sequence, sequence.All[0].Id).Execute();

        var duplicated = Save(source, Path.Combine(OutputDirectory, "duplicada.pdf"), sequence);
        var dupTree = IncrementalPatchWriter.ReadPageTree(duplicated);

        Assert.Equal(4, dupTree.PageCount);
        Assert.Empty(
            dupTree.PageAt(0).ContentObjectNumbers.Intersect(dupTree.PageAt(1).ContentObjectNumbers));

        // 2. Le de volta, edita o texto de UMA das copias e grava de novo.
        var model = new PdfAnalyzer().Analyze(duplicated);
        var copyPage = model.Pages[1];
        var target = copyPage.TextObjects.FirstOrDefault(t => t.OriginalText.Contains("Pagina", StringComparison.Ordinal))
            ?? throw new InvalidOperationException("A copia nao trouxe o texto da original.");

        // Curto de proposito: um texto mais longo forcaria reflow e mediriamos a
        // quebra de linha, nao o copy-on-write.
        target.CurrentText = "COPIA";

        var plans = EditPlanBuilder.CollectDirtyPlans(model.Pages, new TextEngine());
        Assert.NotEmpty(plans);
        output.WriteLine($"plano: stream='{plans[0].State.SourceStreamId}' nivel={plans[0].Level} " +
            $"pode={plans[0].CanApply} texto='{plans[0].NewText}'");

        var edited = Path.Combine(OutputDirectory, "copia-editada.pdf");
        new IncrementalPatchWriter().Apply(duplicated, edited, plans);

        // 3. A outra copia tem de continuar intacta: e o que o copy-on-write compra.
        var final = new PdfAnalyzer().Analyze(edited);
        Assert.Contains("Pagina 1 de 3", final.Pages[0].Text, StringComparison.Ordinal);
        Assert.Contains("COPIA", final.Pages[1].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Pagina 1 de 3", final.Pages[1].Text, StringComparison.Ordinal);
        output.WriteLine($"copia editada: p0='{First(final.Pages[0])}' p1='{First(final.Pages[1])}'");
    }

    // ==================================================================
    //  Levantamento
    // ==================================================================

    [Fact]
    public void Levantamento_grava_os_numeros_medidos()
    {
        Directory.CreateDirectory(OutputDirectory);
        var source = AnalysisTestSupport.CorpusPath(Doc);
        var lines = new List<string>
        {
            "# S15 — Page Manager: numeros medidos",
            string.Empty,
            $"Documento: `{Doc}` (3 paginas, unico multipagina do corpus).",
            string.Empty,
            "## Operacoes sobre PageSequence (500 paginas)",
            string.Empty,
        };

        var sequence = new PageSequence(500);
        lines.AddRange(Measure(sequence, "mover", s =>
            new MovePageCommand(s, [s.All[499].Id], 0).Execute()));
        lines.AddRange(Measure(sequence, "girar", s =>
            new RotatePageCommand(s, [s.All[10].Id], 1).Execute()));
        lines.AddRange(Measure(sequence, "duplicar", s =>
            new DuplicatePageCommand(s, s.All[0].Id).Execute()));
        lines.AddRange(Measure(sequence, "excluir", s =>
            new DeletePageCommand(s, [s.All[200].Id]).Execute()));

        lines.Add(string.Empty);
        lines.Add("## Arquivo do corpus");
        lines.Add(string.Empty);
        lines.Add($"- paginas: {new PdfAnalyzer().Analyze(source).PageCount}");
        lines.Add($"- altura do /Pages: {IncrementalPatchWriter.ReadPageTree(source).Interior.Count} no(s)");

        var path = Path.Combine(OutputDirectory, "levantamento.md");
        File.WriteAllText(path, string.Join('\n', lines), Encoding.UTF8);
        output.WriteLine($"levantamento: {path}");
        Assert.True(File.Exists(path));
    }

    private static IEnumerable<string> Measure(PageSequence sequence, string name, Action<PageSequence> action)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        action(sequence);
        sw.Stop();
        yield return $"- {name}: {sw.Elapsed.TotalMilliseconds.ToString("F2", CultureInfo.InvariantCulture)} ms";
    }

    // ==================================================================
    //  Apoio
    // ==================================================================

    /// <summary>O "N" de "Pagina N de 3" em cada pagina — a ordem vista por leitor externo.</summary>
    private static int[] MarksOf(string pdfPath)
    {
        var model = new PdfAnalyzer().Analyze(pdfPath);
        return model.Pages
            .Select(p => p.Text)
            .Select(text =>
            {
                var marker = text.IndexOf("Pagina ", StringComparison.Ordinal);
                if (marker < 0)
                {
                    return 0;
                }

                var digits = new string(text.Skip(marker + 7).TakeWhile(char.IsAsciiDigit).ToArray());
                return digits.Length == 0 ? 0 : int.Parse(digits, CultureInfo.InvariantCulture);
            })
            .ToArray();
    }

    private static string First(PageModel page) =>
        page.Text.Split('\n').FirstOrDefault() ?? string.Empty;

    private static string Save(string source, string destination, PageSequence sequence)
    {
        new IncrementalPatchWriter().Apply(source, destination, [], sequence);
        return destination;
    }
}
