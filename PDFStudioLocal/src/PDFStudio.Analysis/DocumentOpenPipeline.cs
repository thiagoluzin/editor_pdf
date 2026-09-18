using PDFStudio.DocumentModel;

namespace PDFStudio.Analysis;

/// <summary>Etapa do pipeline de abertura, na ordem em que roda.</summary>
public enum OpenStage
{
    /// <summary>O arquivo abre e o PdfPig consegue ler a estrutura.</summary>
    Integrity = 0,

    /// <summary>Criptografia: da para ler sem senha?</summary>
    Security = 1,

    /// <summary>Varredura das paginas (o modelo de objetos da S07).</summary>
    PageScan = 2,

    /// <summary>Classificacao das paginas (a S08).</summary>
    Classification = 3,
}

/// <summary>Como uma etapa terminou.</summary>
public enum StageStatus
{
    /// <summary>Rodou e nao encontrou problema.</summary>
    Ok = 0,

    /// <summary>Rodou, mas com ressalva (paginas que falharam, PDF com senha).</summary>
    Warning = 1,

    /// <summary>Falhou.</summary>
    Failed = 2,

    /// <summary>Nao rodou porque uma etapa anterior nao deixou.</summary>
    Skipped = 3,
}

/// <summary>Resultado de uma etapa, com o motivo legivel.</summary>
public sealed record OpenStageResult(OpenStage Stage, StageStatus Status, string Detail);

/// <summary>
/// O que a abertura produziu, etapa por etapa.
/// </summary>
/// <remarks>
/// <b>Falha em uma etapa nao derruba as outras</b> (item 3 da S08): o relatorio
/// diz exatamente ate onde foi. Sem isso, um PDF com uma pagina estranha viraria
/// "nao abriu", e o usuario nao teria nem o viewer nem o motivo.
/// </remarks>
public sealed class DocumentOpenReport
{
    public required string FilePath { get; init; }

    /// <summary>O modelo de objetos, quando a varredura chegou a rodar.</summary>
    public PdfDocumentModel? Model { get; init; }

    /// <summary>Uma classificacao por pagina, na ordem. Vazio quando nao houve varredura.</summary>
    public IReadOnlyList<PageClassification> Classifications { get; init; } = [];

    public IReadOnlyList<OpenStageResult> Stages { get; init; } = [];

    /// <summary>O documento exige senha (a abertura com senha e a S25).</summary>
    public bool IsEncrypted { get; init; }

    /// <summary>Alguma pagina precisa de OCR.</summary>
    public bool RequiresOcr => Classifications.Any(c => c.RequiresOcr);

    /// <summary>Quantas paginas precisam de OCR.</summary>
    public int OcrPageCount => Classifications.Count(c => c.RequiresOcr);

    /// <summary>Houve alguma falha de etapa.</summary>
    public bool HasFailure => Stages.Any(s => s.Status == StageStatus.Failed);

    public OpenStageResult? Stage(OpenStage stage) => Stages.FirstOrDefault(s => s.Stage == stage);
}

/// <summary>
/// Pipeline de abertura: <b>integridade → seguranca → varredura → classificacao</b>.
/// </summary>
/// <remarks>
/// <para>
/// Cada etapa roda dentro do proprio <c>try</c> e o resultado e registrado
/// separadamente. Uma etapa que falha marca <see cref="StageStatus.Failed"/> e
/// as seguintes viram <see cref="StageStatus.Skipped"/> — o relatorio continua
/// utilizavel em vez de virar excecao.
/// </para>
/// <para>
/// <b>Nota de escopo.</b> A integridade aqui e a do <b>PdfPig</b> (parser). O
/// viewer abre o mesmo arquivo pelo PDFium, que ja valida e devolve
/// <c>PdfException</c> tipada — nao duplicamos isso aqui de proposito, senao a
/// mesma pagina seria validada duas vezes na abertura.
/// </para>
/// </remarks>
public sealed class DocumentOpenPipeline
{
    private readonly IPdfAnalyzer _analyzer;
    private readonly IPageClassifier _classifier;

    public DocumentOpenPipeline(IPdfAnalyzer? analyzer = null, IPageClassifier? classifier = null)
    {
        _analyzer = analyzer ?? new PdfAnalyzer();
        _classifier = classifier ?? new PageClassifier();
    }

    /// <summary>Roda o pipeline inteiro. Nunca lanca por causa do arquivo.</summary>
    public DocumentOpenReport Run(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var stages = new List<OpenStageResult>();

        // ---- 1. Integridade -------------------------------------------------
        PdfDocumentModel model;
        try
        {
            model = _analyzer.Analyze(filePath, cancellationToken);

            if (model.Diagnostics.Any(d => d.Code == AnalysisCodes.DocumentOpenFailed))
            {
                stages.Add(new OpenStageResult(
                    OpenStage.Integrity, StageStatus.Failed, "o arquivo nao pode ser lido como PDF"));
                return Finish(filePath, null, [], stages, encrypted: false);
            }

            stages.Add(new OpenStageResult(OpenStage.Integrity, StageStatus.Ok, "estrutura lida"));
        }
        catch (Exception ex)
        {
            stages.Add(new OpenStageResult(
                OpenStage.Integrity, StageStatus.Failed, $"falha ao ler o arquivo: {ex.Message}"));
            return Finish(filePath, null, [], stages, encrypted: false);
        }

        // ---- 2. Seguranca ---------------------------------------------------
        if (model.IsEncrypted)
        {
            // Nao e falha: e um documento que exige senha. Abrir com senha e S25.
            stages.Add(new OpenStageResult(
                OpenStage.Security, StageStatus.Warning, "protegido por senha; abrir com senha e escopo da S25"));
            stages.Add(new OpenStageResult(OpenStage.PageScan, StageStatus.Skipped, "documento criptografado"));
            stages.Add(new OpenStageResult(OpenStage.Classification, StageStatus.Skipped, "documento criptografado"));

            return Finish(filePath, model, [], stages, encrypted: true);
        }

        stages.Add(new OpenStageResult(OpenStage.Security, StageStatus.Ok, "sem criptografia"));

        // ---- 3. Varredura das paginas ---------------------------------------
        var failedPages = model.Pages.Count(p => p.AnalysisFailed);
        if (model.Pages.Count == 0)
        {
            stages.Add(new OpenStageResult(
                OpenStage.PageScan, StageStatus.Warning, "o documento nao tem paginas legiveis"));
        }
        else if (failedPages > 0)
        {
            stages.Add(new OpenStageResult(
                OpenStage.PageScan,
                StageStatus.Warning,
                $"{model.Pages.Count} pagina(s) lidas, {failedPages} com falha na analise"));
        }
        else
        {
            stages.Add(new OpenStageResult(
                OpenStage.PageScan, StageStatus.Ok, $"{model.Pages.Count} pagina(s) lidas"));
        }

        // ---- 4. Classificacao ------------------------------------------------
        IReadOnlyList<PageClassification> classifications;
        try
        {
            var index = new PageClassificationIndex(_classifier);
            classifications = index.ClassifyAll(model, cancellationToken);

            var ocr = classifications.Count(c => c.RequiresOcr);
            var unknown = classifications.Count(c => c.Kind == PageKind.Unknown);

            var detail = ocr > 0
                ? $"{classifications.Count} pagina(s) classificadas; {ocr} precisa(m) de OCR"
                : $"{classifications.Count} pagina(s) classificadas; nenhuma precisa de OCR";

            if (unknown > 0)
            {
                detail += $"; {unknown} sem classificacao";
            }

            stages.Add(new OpenStageResult(
                OpenStage.Classification,
                unknown > 0 ? StageStatus.Warning : StageStatus.Ok,
                detail));
        }
        catch (Exception ex)
        {
            classifications = [];
            stages.Add(new OpenStageResult(
                OpenStage.Classification, StageStatus.Failed, $"falha na classificacao: {ex.Message}"));
        }

        return Finish(filePath, model, classifications, stages, encrypted: false);
    }

    private static DocumentOpenReport Finish(
        string filePath,
        PdfDocumentModel? model,
        IReadOnlyList<PageClassification> classifications,
        IReadOnlyList<OpenStageResult> stages,
        bool encrypted) => new()
        {
            FilePath = filePath,
            Model = model,
            Classifications = classifications,
            Stages = stages,
            IsEncrypted = encrypted,
        };
}
