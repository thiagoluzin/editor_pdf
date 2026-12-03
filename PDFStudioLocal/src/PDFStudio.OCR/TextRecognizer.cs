using System.Runtime.InteropServices;
using OpenCvSharp;

namespace PDFStudio.OCR;

/// <summary>
/// Le o texto de linhas ja recortadas (PP-OCRv3 latino).
/// </summary>
/// <remarks>
/// <para>
/// <b>Entrada:</b> recortes <b>horizontais</b>, um por linha, na ordem em que
/// devem ser lidos. A saida respeita essa ordem mesmo por dentro do lote, onde
/// as linhas sao reordenadas por proporcao (ver <see cref="Recognize"/>).
/// </para>
/// <para>
/// <b>Dicionario conferido no construtor.</b> Se o numero de chaves nao bater
/// com <see cref="OcrModelSet.ExpectedRecognitionClasses"/>, o reconhecedor
/// lanca em vez de devolver lixo: um dicionario errado nao da erro em tempo de
/// execucao, apenas desloca cada caractere de uma posicao.
/// </para>
/// </remarks>
public sealed class TextRecognizer : IDisposable
{
    private readonly OrtModel _modelo;
    private readonly OcrEngineOptions _opcoes;
    private readonly string[] _chaves;
    private readonly bool _arabic;

    public TextRecognizer(OcrModelSet models, OcrEngineOptions options)
    {
        ArgumentNullException.ThrowIfNull(models);
        ArgumentNullException.ThrowIfNull(options);
        _opcoes = options;
        _arabic = models.Profile?.Id == "arabic";
        _modelo = new OrtModel(models.RecognitionPath, options);
        try
        {
            _chaves = models.Profile is null ? CtcDecoder.LoadKeys(models.RecognitionKeysPath) :
                _modelo.CharacterDictionary is { } dictionary
                    ? ["blank", .. dictionary.TrimEnd('\n', '\r').ReplaceLineEndings("\n").Split('\n'), " "]
                    : throw new InvalidDataException("O modelo de reconhecimento não inclui seu alfabeto.");
            if (_chaves.Length != _modelo.OutputClasses)
                throw new InvalidDataException($"O dicionário contém {_chaves.Length} classes e o modelo requer {_modelo.OutputClasses}.");
        }
        catch { _modelo.Dispose(); throw; }
    }

    /// <summary>Quantas classes o modelo emite (igual ao tamanho do dicionario).</summary>
    public int ClassCount => _chaves.Length;

    /// <summary>
    /// Reconhece uma linha.
    /// </summary>
    public (string Text, double Confidence) RecognizeOne(Mat crop) => Recognize([crop])[0];

    /// <summary>
    /// Reconhece várias linhas, em lotes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que ordenar por proporcao antes de lotear.</b> O lote inteiro e
    /// redimensionado para a <b>mesma</b> largura (a do item mais largo). Juntar
    /// linhas de proporcoes parecidas nesse lote desperdica menos pixels de
    /// padding — e padding em excesso piora o reconhecimento, porque o modelo
    /// ve uma faixa de cinza medio onde nao ha texto. E a unica razao da
    /// ordenacao: a saida e recomposta na ordem de entrada.
    /// </para>
    /// </remarks>
    public IReadOnlyList<(string Text, double Confidence)> Recognize(IReadOnlyList<Mat> crops)
    {
        ArgumentNullException.ThrowIfNull(crops);
        if (crops.Count == 0)
        {
            return [];
        }

        var ordem = Enumerable.Range(0, crops.Count)
            .OrderBy(i => crops[i].Cols / (double)Math.Max(1, crops[i].Rows))
            .ToArray();
        var resultados = new (string Text, double Confidence)[crops.Count];
        var lote = Math.Max(1, _opcoes.RecognitionBatchSize);

        for (var inicio = 0; inicio < ordem.Length; inicio += lote)
        {
            var fim = Math.Min(inicio + lote, ordem.Length);
            var quantos = fim - inicio;

            // 320/48 e o piso: a largura nunca fica abaixo da forma nativa do modelo.
            var maxRazao = _opcoes.RecognitionImageWidth / (double)_opcoes.RecognitionImageHeight;
            for (var k = inicio; k < fim; k++)
            {
                var recorte = crops[ordem[k]];
                maxRazao = Math.Max(maxRazao, recorte.Cols / (double)Math.Max(1, recorte.Rows));
            }

            var larguraDoLote = (int)(_opcoes.RecognitionImageHeight * maxRazao);
            for (var k = 0; k < quantos; k++)
            {
                var crop = crops[ordem[inicio + k]];
                var altura = _opcoes.RecognitionImageHeight;
                // Keep a line-height of right context for final punctuation. Long runs of
                // empty padding from a different line need no inference on the CPU.
                int inkWidth = (int)Math.Ceiling((double)crop.Cols * altura / crop.Rows);
                int larguraAlvo = Math.Min(larguraDoLote, Math.Max(_opcoes.RecognitionImageWidth, inkWidth + altura));
                var entrada = new float[3 * altura * larguraAlvo];
                using var normalizado = Normalizar(crop, larguraAlvo);
                CopiarCanais(normalizado, entrada, 0, larguraAlvo);
                var saida = _modelo.Predict(entrada, [1, 3, _opcoes.RecognitionImageHeight, larguraAlvo]);
                var tempos = saida.Dimensions.Length == 3 ? saida.Dimensions[1] : larguraAlvo / 4;
                var (text, confidence) = CtcDecoder.Decode(saida.Data, tempos, saida.Dimensions[^1], _chaves);
                resultados[ordem[inicio + k]] = (_arabic ? CtcDecoder.ArabicReadingOrder(text) : text, confidence);
            }
        }

        return resultados;
    }

    /// <summary>
    /// Redimensiona para altura fixa preservando a proporcao e normaliza para
    /// CHW float: <c>(x/255 - 0.5) / 0.5</c>. O espaco a direita fica zero.
    /// </summary>
    private Mat Normalizar(Mat crop, int larguraAlvo)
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
            var razao = fonte.Cols / (double)Math.Max(1, fonte.Rows);
            var larguraRedimensionada =
                Math.Ceiling(_opcoes.RecognitionImageHeight * razao) > larguraAlvo
                    ? larguraAlvo
                    : (int)Math.Ceiling(_opcoes.RecognitionImageHeight * razao);
            larguraRedimensionada = Math.Max(1, larguraRedimensionada);

            var redimensionada = new Mat();
            Cv2.Resize(
                fonte,
                redimensionada,
                new Size(larguraRedimensionada, _opcoes.RecognitionImageHeight),
                0,
                0,
                InterpolationFlags.Linear);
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

    private void CopiarCanais(Mat bgr32f, float[] destino, int deslocamento, int larguraAlvo)
    {
        Cv2.Split(bgr32f, out var canais);
        try
        {
            var plano = _opcoes.RecognitionImageHeight * larguraAlvo;
            for (var c = 0; c < 3; c++)
            {
                var baseCanal = deslocamento + (c * plano);
                for (var y = 0; y < canais[c].Rows; y++)
                {
                    Marshal.Copy(canais[c].Ptr(y), destino, baseCanal + (y * larguraAlvo), canais[c].Cols);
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
