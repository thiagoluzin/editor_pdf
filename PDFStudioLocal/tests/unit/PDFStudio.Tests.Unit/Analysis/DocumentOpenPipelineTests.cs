using PDFStudio.Analysis;
using PDFStudio.DocumentModel;
using Xunit;

namespace PDFStudio.Tests.Unit.Analysis;

/// <summary>
/// Pipeline de abertura (item 3 da S08): integridade → segurança → varredura →
/// classificação, e <b>falha em uma etapa não derruba as outras</b>.
/// </summary>
public sealed class DocumentOpenPipelineTests
{
    [Fact]
    public void Pipeline_Normal_RodaAsQuatroEtapasEmOrdem()
    {
        var report = new DocumentOpenPipeline().Run(
            AnalysisTestSupport.CorpusPath("sample-02-texto-3paginas.pdf"));

        Assert.False(report.HasFailure);

        // Ordem exata — nao so "todas rodaram".
        Assert.Equal(
            [OpenStage.Integrity, OpenStage.Security, OpenStage.PageScan, OpenStage.Classification],
            report.Stages.Select(s => s.Stage).ToArray());

        Assert.All(report.Stages, s => Assert.Equal(StageStatus.Ok, s.Status));

        // 3 paginas, 3 classificacoes.
        Assert.Equal(3, report.Classifications.Count);
        Assert.All(report.Classifications, c => Assert.Equal(PageKind.Digital, c.Kind));
        Assert.False(report.RequiresOcr);
        Assert.Equal(0, report.OcrPageCount);
    }

    [Fact]
    public void Pipeline_ScanComOcr_MarcaOcrNoRelatorio()
    {
        var report = new DocumentOpenPipeline().Run(
            AnalysisTestSupport.CorpusPath("hard-11-scan-com-camada-ocr.pdf"));

        Assert.True(report.RequiresOcr);
        Assert.Equal(1, report.OcrPageCount);

        var classification = report.Stage(OpenStage.Classification);
        Assert.NotNull(classification);
        Assert.Contains("OCR", classification!.Detail, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Documento com senha: a etapa de segurança vira <c>Warning</c> (não é
    /// falha) e as seguintes viram <c>Skipped</c> — o relatório continua útil.
    /// </summary>
    [Fact]
    public void Pipeline_PdfComSenha_SecurityWarningESeguintesSkipped()
    {
        var report = new DocumentOpenPipeline().Run(
            AnalysisTestSupport.CorpusPath("sample-04-protegido.pdf"));

        Assert.True(report.IsEncrypted);
        Assert.False(report.HasFailure);

        Assert.Equal(StageStatus.Ok, report.Stage(OpenStage.Integrity)!.Status);
        Assert.Equal(StageStatus.Warning, report.Stage(OpenStage.Security)!.Status);
        Assert.Equal(StageStatus.Skipped, report.Stage(OpenStage.PageScan)!.Status);
        Assert.Equal(StageStatus.Skipped, report.Stage(OpenStage.Classification)!.Status);

        Assert.Empty(report.Classifications);
        Assert.False(report.RequiresOcr);
    }

    /// <summary>
    /// Arquivo inexistente: a primeira etapa falha e o pipeline <b>para</b> sem
    /// lançar — as seguintes ficam de fora em vez de estourar.
    /// </summary>
    [Fact]
    public void Pipeline_ArquivoInexistente_FalhaNaIntegridadeSemLancar()
    {
        var path = Path.Combine(AnalysisTestSupport.CorpusDirectory, "nao-existe-mesmo.pdf");

        var report = new DocumentOpenPipeline().Run(path);

        Assert.True(report.HasFailure);
        Assert.Equal(StageStatus.Failed, report.Stage(OpenStage.Integrity)!.Status);

        // Nao foi adiante: sem varredura e sem classificacao.
        Assert.Null(report.Model);
        Assert.Empty(report.Classifications);
        Assert.Single(report.Stages);
    }

    [Fact]
    public void Pipeline_ClassificaTodoOCorpusSemDerrubar()
    {
        var pipeline = new DocumentOpenPipeline();

        foreach (var file in AnalysisTestSupport.CorpusFiles)
        {
            var report = pipeline.Run(file);

            // Nenhum arquivo do corpus pode fazer o pipeline lancar; o pior caso
            // aceitavel e uma etapa marcada como falha, com o motivo escrito.
            Assert.NotEmpty(report.Stages);
            Assert.All(report.Stages, s => Assert.False(string.IsNullOrWhiteSpace(s.Detail)));

            var model = report.Model;
            if (model is not null && model.Pages.Count > 0)
            {
                Assert.Equal(model.Pages.Count, report.Classifications.Count);
            }
        }
    }
}
