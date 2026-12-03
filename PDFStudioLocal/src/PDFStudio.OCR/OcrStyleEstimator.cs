using OpenCvSharp;

namespace PDFStudio.OCR;

/// <summary>O que da para deduzir sobre o estilo do texto olhando so os pixels.</summary>
/// <param name="Ink">Cor dominante da tinta (media dos pixels claramente escuros).</param>
/// <param name="Background">Cor dominante do fundo (media dos pixels claramente claros).</param>
/// <param name="StrokeWidthPx">Espessura mediana do traco, em pixels.</param>
/// <param name="IsBold">Traco grosso para a altura da caixa.</param>
/// <param name="IsMonospace">Avanço dos glifos regular (largura fixa).</param>
/// <param name="FamilyEstimate">
/// <c>"monospace"</c>, <c>"serif"</c> ou <c>"sans-serif"</c>, com <c>" bold"</c>
/// quando <paramref name="IsBold"/>; <c>null</c> quando o recorte nao tem tinta
/// suficiente para decidir.
/// </param>
public sealed record OcrStyle(
    ModelColor Ink,
    ModelColor Background,
    double StrokeWidthPx,
    bool IsBold,
    bool IsMonospace,
    string? FamilyEstimate);

/// <summary>
/// Estima cor, espessura de traco e familia a partir do recorte da linha.
/// </summary>
/// <remarks>
/// <para>
/// <b>O OCR nao recupera a fonte, e isto nao finge recuperar.</b> O que se pode
/// medir de um bitmap e: a cor da tinta e do fundo, a espessura do traco, e se
/// o avanco dos glifos e regular. Tudo aqui vem de medida, nao de classificacao
/// — e por isso <see cref="OcrStyle.FamilyEstimate"/> devolve um <b>grupo</b>
/// ("serif", "sans-serif", "monospace"), nunca um nome de fonte.
/// </para>
/// <para>
/// <b>Por que mediana do comprimento do traco e nao media.</b> Um unico
/// componente largo (um "m", um acento) puxa a media e faria qualquer texto
/// parecer negrito. A mediana dos trechos horizontais de tinta e estavel.
/// </para>
/// </remarks>
public static class OcrStyleEstimator
{
    /// <summary>Abaixo disto (fracao da altura) o traco e considerado fino.</summary>
    public const double BoldStrokeRatio = 0.13;

    /// <summary>Coeficiente de variacao do avanco abaixo do qual a fonte e de largura fixa.</summary>
    public const double MonospaceCvThreshold = 0.12;

    /// <summary>
    /// Fracao de tinta nas faixas extremas acima da qual ha serifa.
    /// </summary>
    /// <remarks>
    /// Serifa e, geometricamente, um filete <b>horizontal</b> na cabeca e no pe
    /// da letra. Numa fonte serifada essas faixas concentram tinta que nao
    /// existe na sem-serifa, e e isso que esta medida captura. O limiar foi
    /// calibrado por medicao (ver testes) comparando a mesma string em fonte com
    /// e sem serifa.
    /// </remarks>
    public const double SerifBandRatio = 0.20;

    public static OcrStyle Estimate(Mat cropBgr)
    {
        ArgumentNullException.ThrowIfNull(cropBgr);
        if (cropBgr.Empty())
        {
            return new OcrStyle(ModelColor.Black, ModelColor.White, 0, false, false, null);
        }

        using var cinza = new Mat();
        if (cropBgr.Channels() == 3)
        {
            Cv2.CvtColor(cropBgr, cinza, ColorConversionCodes.BGR2GRAY);
        }
        else if (cropBgr.Channels() == 4)
        {
            Cv2.CvtColor(cropBgr, cinza, ColorConversionCodes.BGRA2GRAY);
        }
        else
        {
            cropBgr.CopyTo(cinza);
        }

        using var binaria = new Mat();
        Cv2.Threshold(cinza, binaria, 0, 255, ThresholdTypes.BinaryInv | ThresholdTypes.Otsu);

        var altura = binaria.Rows;
        var largura = binaria.Cols;
        var limiar = (double)Cv2.Mean(cinza).Val0;

        // Faixas "confiantes": exclui a borda antialiasing, que e cinza medio e
        // puxaria as duas medias para o meio.
        var (tinta, fundo) = Cores(cropBgr, cinza, limiar);

        var tracos = new List<int>();
        var colunasComTinta = new List<int>(largura);
        var tintaPorLinha = new int[altura];
        var totalTinta = 0;
        var pixelRow = new byte[largura];
        var inkColumns = new bool[largura];

        for (var y = 0; y < altura; y++)
        {
            System.Runtime.InteropServices.Marshal.Copy(binaria.Ptr(y), pixelRow, 0, largura);
            var trecho = 0;
            var temLinha = 0;
            for (var x = 0; x < largura; x++)
            {
                // Mat CX_8UC1: um byte por pixel.
                var aceso = pixelRow[x] != 0;
                if (aceso)
                {
                    inkColumns[x] = true;
                    trecho++;
                    temLinha++;
                    totalTinta++;
                }
                else if (trecho > 0)
                {
                    tracos.Add(trecho);
                    trecho = 0;
                }
            }

            if (trecho > 0)
            {
                tracos.Add(trecho);
            }

            tintaPorLinha[y] = temLinha;
        }

        for (var x = 0; x < largura; x++)
        {
            if (inkColumns[x])
            {
                colunasComTinta.Add(x);
            }
        }

        var espessura = Mediana(tracos);
        var negrito = altura > 0 && (espessura / (double)altura) >= BoldStrokeRatio;

        var faixa = Math.Max(1, (int)(altura * 0.15));
        var tintaExtremos = 0;
        for (var i = 0; i < faixa && i < altura; i++)
        {
            tintaExtremos += tintaPorLinha[i] + tintaPorLinha[altura - 1 - i];
        }

        var razaoSerifa = totalTinta > 0 ? tintaExtremos / (double)totalTinta : 0;
        var monoespacada = AvancoRegular(colunasComTinta, espessura);

        var familia = monoespacada ? "monospace" : razaoSerifa >= SerifBandRatio ? "serif" : "sans-serif";
        if (negrito)
        {
            familia += " bold";
        }

        return new OcrStyle(tinta, fundo, espessura, negrito, monoespacada, totalTinta > 0 ? familia : null);
    }

    private static (ModelColor Tinta, ModelColor Fundo) Cores(Mat bgr, Mat cinza, double limiar)
    {
        var margem = 20.0;
        long sr = 0, sg = 0, sb = 0, si = 0;
        long fr = 0, fg = 0, fb = 0, fi = 0;
        var channels = bgr.Channels();
        var gray = new byte[cinza.Cols];
        var colors = channels == 1 ? gray : new byte[checked(bgr.Cols * channels)];

        for (var y = 0; y < cinza.Rows; y++)
        {
            System.Runtime.InteropServices.Marshal.Copy(cinza.Ptr(y), gray, 0, gray.Length);
            if (channels != 1) System.Runtime.InteropServices.Marshal.Copy(bgr.Ptr(y), colors, 0, colors.Length);
            for (var x = 0; x < cinza.Cols; x++)
            {
                var v = gray[x];
                // OpenCV guarda B,G,R.
                var b = colors[x * channels];
                var g = channels == 1 ? b : colors[x * channels + 1];
                var r = channels == 1 ? b : colors[x * channels + 2];

                if (v < limiar - margem)
                {
                    sb += b; sg += g; sr += r; si++;
                }
                else if (v > limiar + margem)
                {
                    fb += b; fg += g; fr += r; fi++;
                }
            }
        }

        var tinta = si > 0
            ? new ModelColor(255, (byte)(sr / si), (byte)(sg / si), (byte)(sb / si))
            : ModelColor.Black;
        var fundo = fi > 0
            ? new ModelColor(255, (byte)(fr / fi), (byte)(fg / fi), (byte)(fb / fi))
            : ModelColor.White;
        return (tinta, fundo);
    }

    /// <summary>
    /// Largura fixa: os inicios de glifo caem numa grade regular.
    /// </summary>
    /// <remarks>
    /// Compara o coeficiente de variacao dos <b>intervalos</b> entre inicios de
    /// glifo, e nao das larguras dos glifos: em largura fixa o "i" e estreito
    /// mas o <b>avanco</b> e o mesmo do "W", entao comparar largura daria falso
    /// negativo.
    /// </remarks>
    private static bool AvancoRegular(List<int> colunasComTinta, double espessura)
    {
        if (colunasComTinta.Count < 3 || espessura <= 0)
        {
            return false;
        }

        // Agrupa colunas consecutivas em "inicios de glifo" (um glifo comeca
        // depois de uma lacuna de fundo).
        var inicios = new List<int> { colunasComTinta[0] };
        for (var i = 1; i < colunasComTinta.Count; i++)
        {
            if (colunasComTinta[i] - colunasComTinta[i - 1] > 1)
            {
                inicios.Add(colunasComTinta[i]);
            }
        }

        if (inicios.Count < 4)
        {
            return false;
        }

        var intervalos = new List<double>(inicios.Count - 1);
        for (var i = 1; i < inicios.Count; i++)
        {
            intervalos.Add(inicios[i] - inicios[i - 1]);
        }

        var media = intervalos.Average();
        if (media <= 0)
        {
            return false;
        }

        var variancia = intervalos.Sum(v => (v - media) * (v - media)) / intervalos.Count;
        var cv = Math.Sqrt(variancia) / media;
        return cv <= MonospaceCvThreshold;
    }

    private static double Mediana(List<int> valores)
    {
        if (valores.Count == 0)
        {
            return 0;
        }

        var ordenados = valores.OrderBy(v => v).ToArray();
        var meio = ordenados.Length / 2;
        return ordenados.Length % 2 == 0
            ? (ordenados[meio - 1] + ordenados[meio]) / 2.0
            : ordenados[meio];
    }
}
