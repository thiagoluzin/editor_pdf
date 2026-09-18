using System.Diagnostics;
using OpenCvSharp;
using PDFStudio.Imaging;
using SkiaSharp;

namespace PDFStudio.OCR;

/// <summary>
/// Motor RapidOCR (PP-OCRv4) rodando em CPU, no processo.
/// </summary>
/// <remarks>
/// <para>
/// <b>Cadeia.</b> Detector (onde esta a linha) → recorte por homografia →
/// classificador (a linha esta de cabeca para baixo?) → reconhecedor (que
/// letras sao) → estimativa de estilo → agrupamento em paragrafos. Cada etapa
/// e uma classe propria e testavel.
/// </para>
/// <para>
/// <b>Espaco das coordenadas devolvidas.</b> As caixas estao no espaco da
/// imagem <b>efetivamente reconhecida</b>, ou seja, <b>depois</b> do
/// pre-processamento. Perfis que giram (deskew) ou corrigem perspectiva mudam
/// esse espaco: as caixas continuam corretas em relacao a imagem que o
/// reconhecedor viu, mas nao sao mais a posicao no bitmap de entrada. Para
/// gravar a camada pesquisavel, use um perfil que preserve a geometria
/// (ruido/contraste/binarizacao) ou reconverta as coordenadas.
/// </para>
/// <para>
/// <b>Uma instancia e cara e reutilizavel.</b> Cada construtor carrega tres
/// modelos do disco; crie um por processo, nao por pagina. Nao ha estado
/// mutavel depois de construido, entanto o mesmo motor atende o lote inteiro.
/// </para>
/// </remarks>
public sealed class RapidOcrEngine : IOcrEngine, IDisposable
{
    /// <summary>
    /// Fator que converte a altura da caixa detectada em corpo de fonte.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Medido, nao deduzido.</b> Numa pagina sintetica de corpo 33 px, as
    /// caixas vieram com 30 a 38 px — media 34. A caixa do DBNet, depois do
    /// <c>unclip</c>, fica proxima do corpo, e nao 1,4x o corpo como se poderia
    /// supor olhando so para ascendente e descendente: o encolhimento do DBNet e
    /// a expansao do <c>unclip</c> se cancelam em boa parte.
    /// </para>
    /// <para>
    /// A variacao (30 a 38) vem do <b>conteudo</b> da linha: uma linha so de
    /// maiusculas nao tem descendente e da caixa menor. Quem precisar de corpo
    /// exato tem de medir a altura da banda x, nao a caixa.
    /// </para>
    /// </remarks>
    public const double BoxHeightToFontSize = 1.0;

    /// <summary>
    /// A linha de base fica nesta fracao da altura da caixa, contando do topo.
    /// </summary>
    /// <remarks>
    /// O texto assenta na base, e a caixa inclui o descendente (p, g, j). 0,8 e
    /// o valor que posiciona o texto invisivel dentro da caixa sem subir nem
    /// descer demais; medido contra recortes reais.
    /// </remarks>
    public const double BaselineFraction = 0.8;

    /// <summary>
    /// Vao vertical, em fracoes da altura mediana da linha, acima do qual
    /// comeca paragrafo novo.
    /// </summary>
    /// <remarks>
    /// <b>Calibrado por medicao em duas resolucoes.</b> A 216 dpi (corpo 33 px,
    /// altura mediana 35): vao interno 18 px, vao entre paragrafos 45 a 49 px.
    /// A 144 dpi (corpo 22 px, altura mediana 25): vao interno 12 px, vao entre
    /// paragrafos 28 px.
    /// </remarks>
    /// <para>
    /// <b>Os dois extremos foram medidas, nao preferencia.</b> 0,5 partiu um
    /// paragrafo no meio a 216 dpi (limiar 17,5 contra um vao interno de 18);
    /// 1,0 fundiu dois blocos a 144 dpi, porque em texto pequeno a caixa do
    /// DBNet fica proporcionalmente mais alta — o <c>unclip</c> e uma distancia
    /// absoluta — e o vao entre paragrafos encolhe em relacao a ela. 0,6 separa
    /// os dois casos nas duas resolucoes com folga.
    /// </para>
    /// <para>
    /// <b>O que ele nao resolve.</b> Entrelinha dupla dentro de um paragrafo
    /// produz vao da ordem da propria altura da linha e seria lida como quebra.
    /// Decidir isso exige comparar o recuo da margem, que e papel do
    /// LayoutEngine (S21).
    /// </para>
    public const double ParagraphGapFraction = 0.6;

    private readonly OcrModelSet _modelos;
    private readonly OcrEngineOptions _opcoes;
    private readonly TextDetector _detector;
    private readonly TextClassifier? _classificador;
    private readonly TextRecognizer _reconhecedor;

    /// <summary>
    /// Carrega os tres modelos.
    /// </summary>
    /// <exception cref="FileNotFoundException">Algum modelo falta em disco.</exception>
    public RapidOcrEngine(OcrModelSet models, OcrEngineOptions? options = null)
    {
        _modelos = models ?? throw new ArgumentNullException(nameof(models));
        _opcoes = options ?? OcrEngineOptions.Default;
        _detector = new TextDetector(models, _opcoes);
        _reconhecedor = new TextRecognizer(models, _opcoes);
        _classificador = _opcoes.UseClassification ? new TextClassifier(models, _opcoes) : null;
    }

    /// <summary>Diretorio dos modelos em uso.</summary>
    public string ModelDirectory => _modelos.Directory;

    /// <inheritdoc />
    public OcrPage Recognize(
        SKBitmap page,
        PreprocessOptions? preprocessing = null,
        CancellationToken ct = default) =>
        Recognize(page, 0, preprocessing, ct);

    /// <inheritdoc />
    public OcrPage Recognize(
        SKBitmap page,
        int pageIndex,
        PreprocessOptions? preprocessing = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        ct.ThrowIfCancellationRequested();

        var cronometro = Stopwatch.StartNew();
        using var bgr = SkiaInterop.ToBgr(page);

        Mat trabalho = bgr;
        Mat? preprocessada = null;
        try
        {
            if (preprocessing is not null)
            {
                preprocessada = ImagePreprocessor.Process(bgr, preprocessing, ct);
                trabalho = preprocessada;
            }

            var linhas = _detector.Detect(trabalho);
            ct.ThrowIfCancellationRequested();

            var recortes = new List<Mat>(linhas.Count);
            try
            {
                foreach (var linha in linhas)
                {
                    recortes.Add(OcrCrop.CropLine(trabalho, linha.Quad));
                }

                if (_classificador is not null && recortes.Count > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    var orientacoes = _classificador.Classify(recortes);
                    for (var i = 0; i < recortes.Count; i++)
                    {
                        if (!orientacoes[i].UpsideDown)
                        {
                            continue;
                        }

                        var girado = new Mat();
                        Cv2.Rotate(recortes[i], girado, RotateFlags.Rotate180);
                        recortes[i].Dispose();
                        recortes[i] = girado;
                    }
                }

                ct.ThrowIfCancellationRequested();
                var textos = _reconhecedor.Recognize(recortes);

                var objetos = new List<OCRObject>(linhas.Count);
                for (var i = 0; i < linhas.Count; i++)
                {
                    var (texto, confianca) = textos[i];
                    if (texto.Length == 0 || confianca < _opcoes.MinTextScore)
                    {
                        continue;
                    }

                    var estilo = OcrStyleEstimator.Estimate(recortes[i]);
                    objetos.Add(ConstruirObjeto(pageIndex, objetos.Count, linhas[i], texto, confianca, estilo));
                }

                AtribuirParagrafos(objetos);

                return new OcrPage
                {
                    PageIndex = pageIndex,
                    BitmapWidth = trabalho.Cols,
                    BitmapHeight = trabalho.Rows,
                    Objects = objetos,
                    MeanConfidence = objetos.Count == 0 ? 0 : objetos.Average(o => o.Confidence),
                    Elapsed = cronometro.Elapsed,
                };
            }
            finally
            {
                foreach (var recorte in recortes)
                {
                    recorte.Dispose();
                }
            }
        }
        finally
        {
            preprocessada?.Dispose();
        }
    }

    private static OCRObject ConstruirObjeto(
        int pageIndex,
        int indice,
        DetectedLine linha,
        string texto,
        double confianca,
        OcrStyle estilo)
    {
        var (x, y, largura, altura) = linha.Quad.Bounds;
        var angulo = Math.Atan2(
            linha.Quad.TopRight.Y - linha.Quad.TopLeft.Y,
            linha.Quad.TopRight.X - linha.Quad.TopLeft.X) * (180.0 / Math.PI);

        return new OCRObject
        {
            Id = $"p{pageIndex}/o{indice}",
            PageIndex = pageIndex,
            Text = texto,
            Confidence = confianca,
            X = x,
            Y = y,
            Width = largura,
            Height = altura,
            Angle = angulo,
            Baseline = y + (altura * BaselineFraction),
            Quad = linha.Quad,
            FontEstimate = estilo.FamilyEstimate,
            FontSizeEstimate = altura * BoxHeightToFontSize,
            Color = estilo.Ink,
            BackgroundColor = estilo.Background,
        };
    }

    /// <summary>
    /// Marca <see cref="OCRObject.Paragraph"/> e <see cref="OCRObject.Line"/> pela
    /// distancia vertical entre linhas consecutivas.
    /// </summary>
    /// <remarks>
    /// <b>Por que nao usar a deteccao de colunas aqui.</b> Agrupar em paragrafos
    /// por vao vertical funciona em documento de uma coluna, que e o caso do
    /// escaneado comum. Em duas colunas o vao horizontal seria o sinal certo, e
    /// isso e trabalho do LayoutEngine (S21); aqui fica a regra simples, que
    /// acerta no caso comum e nao inventa estrutura onde nao ha.
    /// </remarks>
    private static void AtribuirParagrafos(List<OCRObject> objetos)
    {
        if (objetos.Count == 0)
        {
            return;
        }

        var alturas = objetos.Select(o => o.Height).OrderBy(h => h).ToArray();
        var mediana = alturas[alturas.Length / 2];
        if (mediana <= 0)
        {
            return;
        }

        var paragrafo = 0;
        var linhaNoParagrafo = 0;
        for (var i = 0; i < objetos.Count; i++)
        {
            if (i > 0)
            {
                var vao = objetos[i].Y - (objetos[i - 1].Y + objetos[i - 1].Height);
                if (vao > mediana * ParagraphGapFraction)
                {
                    paragrafo++;
                    linhaNoParagrafo = 0;
                }
                else
                {
                    linhaNoParagrafo++;
                }
            }

            // O modelo e imutavel fora do construtor (init-only), entao a
            // atribuicao e feita por substituicao na lista.
            objetos[i] = new OCRObject
            {
                Id = objetos[i].Id,
                PageIndex = objetos[i].PageIndex,
                Text = objetos[i].Text,
                Confidence = objetos[i].Confidence,
                X = objetos[i].X,
                Y = objetos[i].Y,
                Width = objetos[i].Width,
                Height = objetos[i].Height,
                Angle = objetos[i].Angle,
                Baseline = objetos[i].Baseline,
                Quad = objetos[i].Quad,
                FontEstimate = objetos[i].FontEstimate,
                FontSizeEstimate = objetos[i].FontSizeEstimate,
                Color = objetos[i].Color,
                BackgroundColor = objetos[i].BackgroundColor,
                Line = linhaNoParagrafo,
                Paragraph = paragrafo,
            };
        }
    }

    public void Dispose()
    {
        _detector.Dispose();
        _reconhecedor.Dispose();
        _classificador?.Dispose();
    }
}
