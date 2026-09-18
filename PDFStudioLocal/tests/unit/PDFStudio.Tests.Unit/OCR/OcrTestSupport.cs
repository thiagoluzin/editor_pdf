using PDFStudio.OCR;

namespace PDFStudio.Tests.Unit.OCR;

/// <summary>
/// Apoio dos testes de OCR: onde ficam os modelos e se eles existem.
/// </summary>
/// <remarks>
/// <b>Os modelos nao vao no git.</b> Sao 14 MB de binario em
/// <c>models/ocr/</c> (o <c>.gitignore</c> ignora <c>models/</c>). Teste que
/// precisa de modelo tem de <b>falar claramente</b> quando eles faltam: passar
/// silenciosamente significaria "OCR verde" numa maquina sem OCR instalado.
/// </remarks>
public static class OcrTestSupport
{
    public static string RepoRoot { get; } = FindRepoRoot();

    /// <summary>Diretorio dos modelos do RapidOCR.</summary>
    public static string ModelDirectory => Path.Combine(RepoRoot, "models", "ocr");

    /// <summary>Verdadeiro quando os tres .onnx e o dicionario estao em disco.</summary>
    public static bool ModelosPresentes =>
        OcrModelSet.TryFromDirectory(ModelDirectory, out _, out _);

    /// <summary>
    /// Opcoes usadas pelos testes: inferencia com poucas threads.
    /// </summary>
    /// <remarks>
    /// <b>Por que nao deixar o ONNX escolher.</b> Com as threads default (todos
    /// os nucleos), os testes de OCR tomam a maquina inteira e um teste de
    /// <b>tempo</b> de outra sessao — a indexacao de 300 mil termos da S06, que
    /// tem orcamento de 30 s e roda em paralelo — estoura por falta de CPU, nao
    /// por defeito nenhum. Medido: isolado ele faz 9 s; em suíte com o OCR
    /// solto, passou de 90 s. Limitar a duas threads devolve a folga sem mudar
    /// nada no que o teste de OCR verifica.
    /// </remarks>
    public static OcrEngineOptions OpcoesDeTeste { get; } = new()
    {
        // Uma thread so: o teste de tempo da S06 (300 mil termos em 30 s) roda
        // em paralelo e perde a corrida por CPU se o OCR usar a maquina inteira.
        IntraOpThreads = 1,
        InterOpThreads = 1,
    };

    /// <summary>
    /// Opcoes para lotes de teste: alem das threads, um detector menor, porque
    /// o que esta em jogo e o controle do lote e nao a acuracia.
    /// </summary>
    public static OcrEngineOptions OpcoesDeTesteRapidas { get; } = OpcoesDeTeste with
    {
        // 128 e o menor lado em que o detector ainda acha a linha nas paginas
        // de teste (240x120): abaixo disso o texto vira poucos pixels e as
        // caixas somem. Continua sendo o motor real, so que numa resolucao que
        // nao toma a CPU da suíte inteira.
        DetectionLimitSideLen = 128,
    };

    /// <summary>
    /// Motor compartilhado por todos os testes (opcoes default de teste).
    /// </summary>
    /// <remarks>
    /// <b>Por que um so motor em vez de um por teste.</b> Cada
    /// <c>RapidOcrEngine</c> carrega tres modelos ONNX: sao ~14 MB de binario
    /// parseados e ~10 sessoes por teste ao longo da suite. Dez construcoes
    /// somam mais de 400 MB de alocacao nativa e segundos de parse, e essa
    /// pressao de memoria encarece a coleta de lixo <b>para o processo
    /// inteiro</b> — o teste de tempo da S06, que roda em paralelo, sente. O
    /// motor nao tem estado por chamada (a sessao do ONNX e reentrante e os
    /// tensores sao criados por chamada), entao compartilhar nao muda o que
    /// nenhum teste verifica.
    /// </remarks>
    public static RapidOcrEngine MotorPadrao => _motorPadrao.Value;

    /// <summary>Igual a <see cref="MotorPadrao"/>, com o detector reduzido.</summary>
    public static RapidOcrEngine MotorRapido => _motorRapido.Value;

    // Nunca descartados: vivem pelo processo de teste. Descartar no fim de um
    // teste quebraria o proximo.
    private static readonly Lazy<RapidOcrEngine> _motorPadrao = new(CriarPadrao);
    private static readonly Lazy<RapidOcrEngine> _motorRapido = new(CriarRapido);

    private static RapidOcrEngine CriarPadrao() =>
        new(OcrModelSet.FromDirectory(ModelDirectory), OpcoesDeTeste);

    private static RapidOcrEngine CriarRapido() =>
        new(OcrModelSet.FromDirectory(ModelDirectory), OpcoesDeTesteRapidas);

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "PDFStudioLocal.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            "Raiz do repositorio nao encontrada (procurei PDFStudioLocal.slnx a partir de " +
            $"'{AppContext.BaseDirectory}').");
    }
}
