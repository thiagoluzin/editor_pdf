namespace PDFStudio.OCR;

/// <summary>
/// Ajustes do motor de OCR. Os valores de fabrica sao os publicados pelo
/// RapidOCR no <c>config.yaml</c> dele — nao inventados aqui.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que os numeros tem de vir de fora e nao do codigo.</b> Cada
/// constante destas foi ajustada junto com o treino do modelo: mexer em
/// <see cref="UnclipRatio"/> ou em <see cref="DetectionThreshold"/> sem
/// revalidar faz as caixas crescerem ou sumirem sem nenhum erro visivel.
/// Reproduzir o <c>config.yaml</c> do RapidOCR e o que garante que o resultado
/// aqui seja comparavel ao da ferramenta de referencia.
/// </para>
/// </remarks>
public sealed record OcrEngineOptions
{
    // ------------------------------------------------------------- execucao --

    /// <summary>
    /// Threads de dentro de um operador. Zero (ou negativo) deixa o ONNX
    /// Runtime escolher a partir da maquina.
    /// </summary>
    public int IntraOpThreads { get; init; }

    /// <summary>Threads entre operadores. Zero deixa o runtime escolher.</summary>
    public int InterOpThreads { get; init; }

    /// <summary>
    /// Falso desliga o aren allocator do ONNX Runtime.
    /// </summary>
    /// <remarks>
    /// O RapidOCR desliga (<c>enable_cpu_mem_arena: false</c>) porque o padrao
    /// cresce a arena e nao devolve, e num processo de editor que abre documento
    /// atras de documento isso vira residencia crescente sem motivo.
    /// </remarks>
    public bool EnableCpuMemArena { get; init; }

    // ------------------------------------------------------------- deteccao --

    /// <summary>Lado de referencia do redimensionamento do detector.</summary>
    public int DetectionLimitSideLen { get; init; } = 736;

    /// <summary>
    /// Qual lado <see cref="DetectionLimitSideLen"/> limita.
    /// </summary>
    /// <remarks>
    /// O RapidOCR usa <c>min</c>: so reduz quando o lado <b>menor</b> esta
    /// abaixo do limite, ou seja, uma pagina A4 a 200 dpi (1654 px de largura)
    /// entra na resolucao original. O PaddleOCR classico usa <c>max</c> com 960,
    /// que reduziria essa pagina a 58% — mais rapido, porem texto de 28 px
    /// cairia para 16 px e linhas pequenas escapam do detector. Como o DoD
    /// prioriza acerto, fica o <c>min</c> da referencia.
    /// </remarks>
    public OcrLimitType DetectionLimitType { get; init; } = OcrLimitType.Min;

    /// <summary>Limiar que binariza o mapa de probabilidade do DBNet.</summary>
    public double DetectionThreshold { get; init; } = 0.3;

    /// <summary>Confianca minima para uma caixa candidata sobreviver.</summary>
    public double BoxThreshold { get; init; } = 0.5;

    /// <summary>
    /// Quanto o contorno eexpandido de volta depois do DBNet.
    /// </summary>
    /// <remarks>
    /// O DBNet <b>encolhe</b> a regiao de texto de proposito (e assim que ele
    /// separa linhas coladas), e este fator desfaz o encolhimento. 1.6 e o valor
    /// do RapidOCR; o PaddleOCR classico usa 1.5.
    /// </remarks>
    public double UnclipRatio { get; init; } = 1.6;

    /// <summary>Teto de candidatos por imagem.</summary>
    public int MaxCandidates { get; init; } = 1000;

    /// <summary>Dilata a mascara binaria antes de achar contornos.</summary>
    public bool UseDilation { get; init; } = true;

    /// <summary>Lado minimo antes de ampliar uma imagem muito pequena.</summary>
    public int MinSideLen { get; init; } = 30;

    /// <summary>Lado maximo antes de reduzir uma imagem enorme.</summary>
    public int MaxSideLen { get; init; } = 2000;

    // --------------------------------------------------------- classificacao --

    /// <summary>
    /// Se usa o classificador de orientacao (0/180 graus) por linha.
    /// </summary>
    /// <remarks>
    /// Custa uma passada extra por linha. Em documento escaneado deitado de
    /// cabeca para baixo e a diferenca entre texto e nada, entao fica ligado.
    /// </remarks>
    public bool UseClassification { get; init; } = true;

    /// <summary>Confianca minima para aceitar "esta linha esta de cabeca para baixo".</summary>
    public double ClassificationThreshold { get; init; } = 0.9;

    public int ClassificationImageHeight { get; init; } = 48;
    public int ClassificationImageWidth { get; init; } = 192;

    // ------------------------------------------------------- reconhecimento --

    public int RecognitionImageHeight { get; init; } = 48;
    public int RecognitionImageWidth { get; init; } = 320;

    /// <summary>Quantas linhas vao juntas numa passada do reconhecedor.</summary>
    /// <remarks>
    /// <b>Por que nao e 1.</b> O reconhecedor aceita lote e o custo fixo por
    /// chamada e alto; agrupar 6 linhas corta o tempo total sem mudar o
    /// resultado, porque cada linha e redimensionada independentemente antes de
    /// entrar no lote.
    /// </remarks>
    public int RecognitionBatchSize { get; init; } = 6;

    /// <summary>Confianca abaixo da qual a linha e descartada do resultado.</summary>
    public double MinTextScore { get; init; } = 0.5;

    /// <summary>Opcoes de fabrica do RapidOCR.</summary>
    public static OcrEngineOptions Default { get; } = new();
}

/// <summary>Qual lado do redimensionamento do detector e limitado.</summary>
public enum OcrLimitType
{
    /// <summary>Limita o lado menor (so reduz imagens pequenas).</summary>
    Min = 0,

    /// <summary>Limita o lado maior (reduz imagens grandes).</summary>
    Max = 1,
}
