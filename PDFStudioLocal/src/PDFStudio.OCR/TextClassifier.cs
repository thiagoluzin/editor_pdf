using System.Runtime.InteropServices;
using OpenCvSharp;

namespace PDFStudio.OCR;

/// <summary>
/// Diz se uma linha recortada esta de cabeca para baixo (0 ou 180 graus).
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que existe, se o detector ja da a caixa.</b> O detector diz
/// <b>onde</b> esta a linha, nao <b>de que lado</b> ela se le. Numa pagina
/// escaneada deitada — ou num recorte de coluna estreita que a homografia
/// girou — a linha chega invertida e o reconhecedor, treinado so na
/// horizontal, devolve lixo com confianca alta. E o unico defeito de OCR que
/// nao aparece como erro: aparece como texto errado.
/// </para>
/// <para>
/// <b>Saida do modelo ja e probabilidade.</b> O export ONNX termina em softmax,
/// entao o valor lido na classe vencedora e a confianca — nao ha o que
/// normalizar aqui.
/// </para>
/// </remarks>
public sealed class TextClassifier : IDisposable
{
    // Ordem das classes do modelo: indice 0 = "0 graus", indice 1 = "180 graus".

    private readonly OrtModel _modelo;
    private readonly OcrEngineOptions _opcoes;

    public TextClassifier(OcrModelSet models, OcrEngineOptions options)
    {
        ArgumentNullException.ThrowIfNull(models);
        ArgumentNullException.ThrowIfNull(options);
        _opcoes = options;
        _modelo = new OrtModel(models.ClassificationPath, options);
    }

    /// <summary>
    /// Classifica os recortes.
    /// </summary>
    /// <returns>
    /// Um resultado por recorte: se a linha esta de cabeca para baixo <b>e</b>
    /// aceita pelo limiar, e a confianca da classe vencedora.
    /// </returns>
    /// <remarks>
    /// <b>Abaixo do limiar nao inverte.</b> O classificador e treinado em duas
    /// classes e, em recorte ambiguo (numeros puros, uma letra so), responde
    /// 180 com confianca media. Inverter nesse caso trocaria um acerto por um
    /// erro; o limiar de 0.9 da referencia e justamente o ponto em que a
    /// inversao passa a valer a pena.
    /// </remarks>
    public IReadOnlyList<(bool UpsideDown, double Score)> Classify(IReadOnlyList<Mat> crops)
    {
        ArgumentNullException.ThrowIfNull(crops);
        if (crops.Count == 0)
        {
            return [];
        }

        var resultados = new (bool UpsideDown, double Score)[crops.Count];
        var lote = Math.Max(1, _opcoes.RecognitionBatchSize);

        for (var inicio = 0; inicio < crops.Count; inicio += lote)
        {
            var fim = Math.Min(inicio + lote, crops.Count);
            var quantos = fim - inicio;
            var altura = _opcoes.ClassificationImageHeight;
            var largura = _opcoes.ClassificationImageWidth;
            var entrada = new float[quantos * 3 * altura * largura];

            for (var k = 0; k < quantos; k++)
            {
                using var normalizado = Normalizar(crops[inicio + k]);
                CopiarCanais(normalizado, entrada, k * 3 * altura * largura, altura, largura);
            }

            var saida = _modelo.Predict(entrada, [quantos, 3, altura, largura]);
            for (var k = 0; k < quantos; k++)
            {
                var base_ = k * 2;
                var vitoria = saida.Data[base_ + 1] > saida.Data[base_] ? 1 : 0;
                var confianca = saida.Data[base_ + vitoria];
                resultados[inicio + k] = (vitoria == 1 && confianca > _opcoes.ClassificationThreshold, confianca);
            }
        }

        return resultados;
    }

    private Mat Normalizar(Mat crop)
    {
        var fonte = crop;
        if (crop.Channels() == 1)
        {
            fonte = new Mat();
            Cv2.CvtColor(crop, fonte, ColorConversionCodes.GRAY2BGR);
        }
        else if (crop.Channels() == 4)
        {
            fonte = new Mat();
            Cv2.CvtColor(crop, fonte, ColorConversionCodes.BGRA2BGR);
        }

        try
        {
            var altura = _opcoes.ClassificationImageHeight;
            var razao = fonte.Cols / (double)Math.Max(1, fonte.Rows);
            var larguraRedimensionada = Math.Ceiling(altura * razao) > _opcoes.ClassificationImageWidth
                ? _opcoes.ClassificationImageWidth
                : (int)Math.Ceiling(altura * razao);
            larguraRedimensionada = Math.Max(1, larguraRedimensionada);

            var redimensionada = new Mat();
            Cv2.Resize(fonte, redimensionada, new Size(larguraRedimensionada, altura), 0, 0, InterpolationFlags.Linear);
            using (redimensionada)
            {
                var flutuante = new Mat();
                redimensionada.ConvertTo(flutuante, MatType.CV_32FC3, 2.0 / 255.0, -1.0);
                return flutuante;
            }
        }
        finally
        {
            if (!ReferenceEquals(fonte, crop))
            {
                fonte.Dispose();
            }
        }
    }

    private static void CopiarCanais(Mat bgr32f, float[] destino, int deslocamento, int altura, int largura)
    {
        Cv2.Split(bgr32f, out var canais);
        try
        {
            var plano = altura * largura;
            for (var c = 0; c < 3; c++)
            {
                var baseCanal = deslocamento + (c * plano);
                for (var y = 0; y < canais[c].Rows; y++)
                {
                    Marshal.Copy(canais[c].Ptr(y), destino, baseCanal + (y * largura), canais[c].Cols);
                }
            }
        }
        finally
        {
            foreach (var canal in canais)
            {
                canal.Dispose();
            }
        }
    }

    public void Dispose() => _modelo.Dispose();
}
