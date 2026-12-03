using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace PDFStudio.OCR;

/// <summary>
/// Um modelo ONNX carregado, com a sessao configurada para CPU.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que enrolar o <c>InferenceSession</c>.</b> Os nomes de entrada e
/// saida destes modelos sao os nomes internos do grafo Paddle
/// (<c>sigmoid_0.tmp_0</c> para o detector, <c>softmax_2.tmp_0</c> para o
/// reconhecedor). Fixa-los em string no meio do pipeline acoplaria o codigo a
/// uma versao do export; lendo da sessao, trocar o modelo nao exige mexer em
/// nada.
/// </para>
/// <para>
/// <b>Por que <see cref="OrtOutput"/> devolve copia.</b> O tensor que o runtime
/// devolve e valido apenas enquanto a colecao de resultados esta viva. Deixar
/// esse tensor escapar e o tipo de defeito que derruba o processo com access
/// violation em vez de lancar excecao — ja custou uma sessao neste projeto com
/// <c>Mat</c> disposto cedo. Copiar custa bytes e compra determinismo.
/// </para>
/// </remarks>
internal sealed class OrtModel : IDisposable
{
    private readonly InferenceSession _session;
    private readonly string[] _outputNames;

    public OrtModel(string modelPath, OcrEngineOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        ArgumentNullException.ThrowIfNull(options);

        using var sessionOptions = new SessionOptions
        {
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
            EnableCpuMemArena = options.EnableCpuMemArena,
        };

        // Negativo ou zero = "deixe o runtime decidir" (o padrao do RapidOCR e -1).
        if (options.IntraOpThreads > 0)
        {
            sessionOptions.IntraOpNumThreads = options.IntraOpThreads;
        }

        if (options.InterOpThreads > 0)
        {
            sessionOptions.InterOpNumThreads = options.InterOpThreads;
        }

        _session = new InferenceSession(modelPath, sessionOptions);
        InputName = _session.InputMetadata.Keys.First();
        _outputNames = _session.OutputMetadata.Keys.ToArray();
    }

    /// <summary>Nome do tensor de entrada do grafo.</summary>
    public string InputName { get; }

    /// <summary>Nome do primeiro tensor de saida do grafo.</summary>
    public string OutputName => _outputNames[0];
    public int OutputClasses => _session.OutputMetadata[OutputName].Dimensions[^1];
    public string? CharacterDictionary => _session.ModelMetadata.CustomMetadataMap.GetValueOrDefault("character");

    /// <summary>
    /// Roda o modelo e devolve o primeiro tensor de saida, ja copiado.
    /// </summary>
    public OrtOutput Predict(float[] input, int[] shape)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(shape);
        if (shape.Length == 0)
        {
            throw new ArgumentException("A forma do tensor nao pode ser vazia.", nameof(shape));
        }

        var entrada = new DenseTensor<float>(new Memory<float>(input), shape);
        var valor = NamedOnnxValue.CreateFromTensor(InputName, entrada);
        using var resultados = _session.Run([valor], _outputNames);

        var primeiro = resultados.First(v => string.Equals(v.Name, OutputName, StringComparison.Ordinal));
        var tensor = primeiro.AsTensor<float>();
        var dados = tensor is DenseTensor<float> dense && !dense.IsReversedStride
            ? dense.Buffer.ToArray() : tensor.ToArray();
        return new OrtOutput(tensor.Dimensions.ToArray(), dados);
    }

    public void Dispose() => _session.Dispose();
}

/// <summary>Um tensor de saida: as dimensoes e os dados (copia).</summary>
internal sealed record OrtOutput(int[] Dimensions, float[] Data);
