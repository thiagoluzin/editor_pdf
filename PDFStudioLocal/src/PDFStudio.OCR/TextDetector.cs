using System.Runtime.InteropServices;
using OpenCvSharp;

namespace PDFStudio.OCR;

/// <summary>Uma linha de texto encontrada pelo detector, na escala da imagem original.</summary>
/// <param name="Quad">Os quatro cantos em pixels, Y para baixo, na ordem [SE, SD, ID, IE].</param>
/// <param name="Score">Confianca do detector (media do mapa de probabilidade dentro do poligono).</param>
public sealed record DetectedLine(OcrQuad Quad, double Score);

/// <summary>
/// Onde ha texto na pagina (DBNet/PP-OCRv4).
/// </summary>
/// <remarks>
/// <para>
/// <b>Saida.</b> Quadrilateros na escala da imagem <b>original</b>, na ordem de
/// leitura (de cima para baixo, da esquerda para a direita dentro de cada
/// faixa). Quem reconhece recorta por esses quadrilateros.
/// </para>
/// <para>
/// <b>Por que a ordem de leitura sai daqui e nao do chamador.</b> O detector e
/// quem sabe que duas caixas pertencem a mesma faixa (o limiar de 10 px da
/// referencia). Reordenar fora significaria duplicar essa regra.
/// </para>
/// </remarks>
public sealed class TextDetector : IDisposable
{
    private readonly OrtModel _modelo;
    private readonly OcrEngineOptions _opcoes;

    public TextDetector(OcrModelSet models, OcrEngineOptions options)
    {
        ArgumentNullException.ThrowIfNull(models);
        ArgumentNullException.ThrowIfNull(options);
        _opcoes = options;
        _modelo = new OrtModel(models.DetectionPath, options);
    }

    /// <summary>
    /// Detecta as linhas de texto de uma imagem BGR.
    /// </summary>
    /// <returns>
    /// Lista possivelmente vazia. <b>Vazio nao e erro:</b> pagina em branco nao
    /// tem linha nenhuma, e o lote tem de continuar.
    /// </returns>
    public IReadOnlyList<DetectedLine> Detect(Mat image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.Empty())
        {
            throw new ArgumentException("A imagem de entrada esta vazia (0x0).", nameof(image));
        }

        var origH = image.Rows;
        var origW = image.Cols;

        using var redimensionada = Redimensionar(image, out var alt, out var larg);
        if (redimensionada is null)
        {
            return [];
        }

        using var white = new Mat();
        Cv2.InRange(redimensionada, Scalar.All(255), Scalar.All(255), white);
        Cv2.BitwiseNot(white, white);
        var ink = Cv2.BoundingRect(white);
        if (ink.Width == 0 || ink.Height == 0) return [];
        var area = new Rect(0, 0, larg, alt);
        if (Math.Min(origW, origH) >= _opcoes.DetectionLimitSideLen)
        {
            // Preserve scale, pyramid alignment and a surrounding margin. Short strips
            // enlarged by DBNet must retain the full canvas for line grouping.
            const int stride = 32, margin = 192;
            int x = Math.Max(0, ink.X - margin) / stride * stride;
            int y = Math.Max(0, ink.Y - margin) / stride * stride;
            int right = Math.Min(larg, (ink.Right + margin + stride - 1) / stride * stride);
            int bottom = Math.Min(alt, (ink.Bottom + margin + stride - 1) / stride * stride);
            if ((long)(right - x) * (bottom - y) * 2 < (long)larg * alt)
                area = new Rect(x, y, right - x, bottom - y);
        }
        using var region = new Mat(redimensionada, area);
        var entrada = ConstruirTensor(region);
        var saida = _modelo.Predict(entrada, [1, 3, area.Height, area.Width]);

        using var probabilidade = ParaMat(saida.Data, area.Height, area.Width);
        using var binaria = Binarizar(probabilidade);

        Cv2.FindContours(
            binaria,
            out Point[][] contornos,
            out _,
            RetrievalModes.List,
            ContourApproximationModes.ApproxSimple);

        var candidatos = Math.Min(contornos.Length, _opcoes.MaxCandidates);
        var linhas = new List<DetectedLine>(candidatos);

        for (var i = 0; i < candidatos; i++)
        {
            var caixa = OcrGeometry.MiniBoxes(contornos[i], out var menorLado);
            if (menorLado < 3)
            {
                continue;
            }

            var nota = OcrGeometry.BoxScore(probabilidade, caixa);
            if (_opcoes.BoxThreshold > nota)
            {
                continue;
            }

            var expandida = OcrGeometry.Unclip(caixa, _opcoes.UnclipRatio);
            var final = OcrGeometry.MiniBoxes(
                expandida.Select(p => new Point((int)Math.Round(p.X), (int)Math.Round(p.Y))),
                out var ladoExpandido);
            if (ladoExpandido < 5)
            {
                continue;
            }

            // Do grid da rede para a escala da imagem original.
            var escalados = final
                .Select(p => new Point2f(
                    (float)Math.Clamp(Math.Round(((p.X + area.X) / larg) * origW), 0, origW),
                    (float)Math.Clamp(Math.Round(((p.Y + area.Y) / alt) * origH), 0, origH)))
                .ToArray();

            var ordenada = OcrGeometry.OrderClockwise(escalados);
            var largura = Distancia(ordenada[0], ordenada[1]);
            var alturaCaixa = Distancia(ordenada[0], ordenada[3]);
            if (largura <= 3 || alturaCaixa <= 3)
            {
                continue;
            }

            linhas.Add(new DetectedLine(ParaQuad(ordenada), nota));
        }

        return OrdenarLeitura(linhas);
    }

    // ------------------------------------------------------------ preprocesso --

    /// <summary>
    /// Redimensiona para multiplo de 32 (exigencia do DBNet), preservando a
    /// proporcao dentro do limite configurado.
    /// </summary>
    /// <remarks>
    /// <b>Por que multiplo de 32.</b> A rede tem cinco niveis de piramide; uma
    /// entrada que nao seja multiplo de 32 faz os mapas de caracteristica de
    /// baixa resolucao nao fecharem conta e o mapa de saida sai desalinhado —
    /// sem erro nenhum, apenas caixas tortas.
    /// </remarks>
    private Mat? Redimensionar(Mat image, out int altura, out int largura)
    {
        var h = image.Rows;
        var w = image.Cols;
        double razao;

        if (_opcoes.DetectionLimitType == OcrLimitType.Min)
        {
            var menor = Math.Min(h, w);
            razao = menor < _opcoes.DetectionLimitSideLen
                ? (double)_opcoes.DetectionLimitSideLen / menor
                : 1.0;
        }
        else
        {
            var maior = Math.Max(h, w);
            razao = maior > _opcoes.DetectionLimitSideLen
                ? (double)_opcoes.DetectionLimitSideLen / maior
                : 1.0;
        }

        var novoH = (int)(h * razao);
        var novoW = (int)(w * razao);
        novoH = (int)(Math.Round(novoH / 32.0) * 32);
        novoW = (int)(Math.Round(novoW / 32.0) * 32);
        if (novoH <= 0 || novoW <= 0)
        {
            altura = 0;
            largura = 0;
            return null;
        }

        altura = novoH;
        largura = novoW;
        var destino = new Mat();
        Cv2.Resize(image, destino, new Size(novoW, novoH), 0, 0, InterpolationFlags.Linear);
        return destino;
    }

    /// <summary>
    /// Normaliza para NCHW float: <c>(x/255 - 0.5) / 0.5</c>.
    /// </summary>
    /// <remarks>
    /// Feito numa unica chamada <c>ConvertTo</c> com escala e deslocamento em
    /// vez de tres operacoes intermediarias: para uma pagina A4 a 200 dpi sao
    /// 11 milhoes de floats, e criar dois <c>Mat</c> temporarios por canal
    /// custa mais que a propria rede.
    /// </remarks>
    private static float[] ConstruirTensor(Mat bgr)
    {
        using var flutuante = new Mat();
        bgr.ConvertTo(flutuante, MatType.CV_32FC3, 2.0 / 255.0, -1.0);

        Cv2.Split(flutuante, out var canais);
        try
        {
            var altura = flutuante.Rows;
            var largura = flutuante.Cols;
            var plano = altura * largura;
            var dados = new float[3 * plano];

            if (canais.Length == 1)
            {
                CopiarCanal(canais[0], dados, 0);
                Array.Copy(dados, 0, dados, plano, plano);
                Array.Copy(dados, 0, dados, 2 * plano, plano);
                return dados;
            }

            for (var c = 0; c < 3; c++)
            {
                CopiarCanal(canais[c], dados, c * plano);
            }

            return dados;
        }
        finally
        {
            foreach (var canal in canais)
            {
                canal.Dispose();
            }
        }
    }

    private static void CopiarCanal(Mat canal, float[] destino, int deslocamento)
    {
        for (var y = 0; y < canal.Rows; y++)
        {
            Marshal.Copy(canal.Ptr(y), destino, deslocamento + (y * canal.Cols), canal.Cols);
        }
    }

    private static Mat ParaMat(float[] dados, int altura, int largura)
    {
        var mat = new Mat(altura, largura, MatType.CV_32FC1);
        for (var y = 0; y < altura; y++)
        {
            Marshal.Copy(dados, y * largura, mat.Ptr(y), largura);
        }

        return mat;
    }

    private Mat Binarizar(Mat probabilidade)
    {
        using var binaria32 = new Mat();
        Cv2.Threshold(probabilidade, binaria32, _opcoes.DetectionThreshold, 1.0, ThresholdTypes.Binary);
        var binaria8 = new Mat();
        binaria32.ConvertTo(binaria8, MatType.CV_8UC1, 255.0);
        if (!_opcoes.UseDilation)
        {
            return binaria8;
        }

        // Kernel 2x2 de uns, como na referencia: costura letras separadas por
        // um pixel de fundo (comum em fonte fina renderizada) sem colar linhas.
        using var kernel = new Mat(2, 2, MatType.CV_8UC1, Scalar.All(1));
        var dilatada = new Mat();
        Cv2.Dilate(binaria8, dilatada, kernel);
        binaria8.Dispose();
        return dilatada;
    }

    // ----------------------------------------------------------- pos-processo --

    private static double Distancia(Point2f a, Point2f b) =>
        Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));

    private static OcrQuad ParaQuad(IReadOnlyList<Point2f> ordenada) => new(
        new OcrPoint(ordenada[0].X, ordenada[0].Y),
        new OcrPoint(ordenada[1].X, ordenada[1].Y),
        new OcrPoint(ordenada[2].X, ordenada[2].Y),
        new OcrPoint(ordenada[3].X, ordenada[3].Y));

    /// <summary>
    /// Ordem de leitura: agrupa por faixa horizontal (limiar de 10 px) e ordena
    /// cada faixa da esquerda para a direita.
    /// </summary>
    /// <remarks>
    /// O limiar de 10 px e o da referencia e nao e arbitrario: duas linhas de
    /// texto do mesmo corpo tem baselines separadas por mais de 10 px, enquanto
    /// o <b>topo</b> de duas caixas da mesma linha (com ascendentes de tamanhos
    /// diferentes) pode variar menos que isso. Ordenar por Y puro embaralha
    /// colunas; ordenar por faixa nao.
    /// </remarks>
    private static IReadOnlyList<DetectedLine> OrdenarLeitura(List<DetectedLine> linhas)
    {
        if (linhas.Count <= 1)
        {
            return linhas;
        }

        const int LimiarFaixa = 10;
        var porY = linhas
            .Select((linha, indice) => (linha, indice))
            .OrderBy(t => t.linha.Quad.TopLeft.Y)
            .ToArray();

        var faixa = 0;
        var classificadas = new List<(int Faixa, double X, DetectedLine Linha)>(porY.Length);
        for (var i = 0; i < porY.Length; i++)
        {
            if (i > 0 && porY[i].linha.Quad.TopLeft.Y - porY[i - 1].linha.Quad.TopLeft.Y >= LimiarFaixa)
            {
                faixa++;
            }

            classificadas.Add((faixa, porY[i].linha.Quad.TopLeft.X, porY[i].linha));
        }

        return classificadas
            .OrderBy(t => t.Faixa)
            .ThenBy(t => t.X)
            .Select(t => t.Linha)
            .ToArray();
    }

    public void Dispose() => _modelo.Dispose();
}
