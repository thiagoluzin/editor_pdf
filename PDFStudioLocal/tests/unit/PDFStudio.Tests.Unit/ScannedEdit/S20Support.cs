using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.ScannedEdit;
using PDFStudio.Tests.Unit.OCR;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;

namespace PDFStudio.Tests.Unit.ScannedEdit;

/// <summary>Fundo do "scan" sintético (S20).</summary>
internal enum FundoScan
{
    /// <summary>Papel branco liso — o caso mais comum.</summary>
    Branco,

    /// <summary>Papel cinza (fotocópia gasta, formulário).</summary>
    Cinza,

    /// <summary>Foto com sombra: o fundo atravessa a região mudando de tom.</summary>
    Sombra,
}

/// <summary>
/// Apoio dos testes da S20: o "scan" com verdade conhecida.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que desenhar o scan em vez de usar um real.</b> A sessão troca texto
/// dentro de uma imagem e precisa provar três coisas que só se medem com verdade
/// conhecida: que o resto da imagem não mudou, que não sobrou fantasma do texto
/// antigo, e que a fonte/cor ficaram parecidas com o original. Num scan real, "o
/// resto não mudou" vira comparação contra uma referência que ninguém tem.
/// </para>
/// <para>
/// <b>O PDF é montado com imagem <i>sem perda</i>.</b> O PNG entra por
/// <see cref="ImageStreamBuilder"/>, que o converte em <c>/FlateDecode</c> com os
/// mesmos bytes de amostra. Assim a comparação por pixel entre o PDF antes e o
/// depois é <b>exata</b> — com um JPEG no meio, a recompressão mudaria pixels
/// fora da região e a prova "resto intacto" teria de virar "quase intacto", que
/// não é o que o DoD pede.
/// </para>
/// </remarks>
internal static class S20Support
{
    public const int Largura = 600;
    public const int Altura = 800;

    /// <summary>A imagem cobre a página inteira: 300x400 pt para 600x800 px.</summary>
    public const double LarguraPaginaPt = 300;
    public const double AlturaPaginaPt = 400;

    /// <summary>Corpo usado nos textos de teste, em pixels.</summary>
    public const float Corpo = 34f;

    /// <summary>Desenha a página do scan.</summary>
    /// <param name="linhas">Linhas com posição e corpo conhecidos.</param>
    /// <param name="fundo">Cor/estrutura do fundo.</param>
    /// <param name="pauta">Desenha linhas de pauta (papel pautado).</param>
    /// <param name="negrito">Texto em negrito.</param>
    /// <param name="corTinta">Cor do texto.</param>
    public static SKBitmap Desenhar(
        IReadOnlyList<TestPageFactory.Linha> linhas,
        FundoScan fundo = FundoScan.Branco,
        bool pauta = false,
        bool negrito = false,
        SKColor? corTinta = null)
    {
        var bitmap = new SKBitmap(Largura, Altura, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bitmap);
        PintarFundo(canvas, fundo);

        if (pauta)
        {
            using var regua = new SKPaint
            {
                Color = new SKColor(120, 130, 160),
                StrokeWidth = 2,
                IsAntialias = false,
            };

            for (var y = 160; y < Altura - 40; y += 60)
            {
                canvas.DrawLine(40, y, Largura - 40, y, regua);
            }
        }

        var estilo = negrito
            ? new SKFontStyle(SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright)
            : SKFontStyle.Normal;

        using var tipo = SKTypeface.FromFamilyName("Segoe UI", estilo) ?? SKTypeface.Default;
        using var tinta = new SKPaint { Color = corTinta ?? SKColors.Black, IsAntialias = true };

        foreach (var linha in linhas)
        {
            using var fonte = new SKFont(tipo, linha.Corpo) { Subpixel = true };
            canvas.DrawText(linha.Texto, linha.X, linha.BaselineY, SKTextAlign.Left, fonte, tinta);
        }

        canvas.Flush();
        return bitmap;
    }

    /// <summary>
    /// Escreve um PDF de uma página com o scan cobrindo a página inteira.
    /// </summary>
    /// <remarks>
    /// <para>
    /// O PNG é <b>sem perda</b>: os bytes de amostra do XObject são exatamente os
    /// do bitmap. É o que permite comparar o PDF antes e depois pixel a pixel.
    /// </para>
    /// <para>
    /// <b>A rotação é declarada no arquivo, não aplicada ao bitmap (S20a).</b> O
    /// <c>cm</c> continua sendo <c>300 0 0 400 0 0</c> — quem gira é o leitor, ao
    /// exibir. É assim que um scanner entrega a página que entrou virada no ADF, e
    /// é a única forma de o teste medir o que o produto vê.
    /// </para>
    /// </remarks>
    /// <param name="scan">A fotografia da página.</param>
    /// <param name="caminho">Onde gravar o PDF.</param>
    /// <param name="rotacao"><c>/Rotate</c> declarado (0, 90, 180 ou 270).</param>
    public static void EscreverPdf(SKBitmap scan, string caminho, int rotacao = 0)
    {
        using var imagem = SKImage.FromBitmap(scan);
        using var png = imagem.Encode(SKEncodedImageFormat.Png, 100);

        var stream = ImageStreamBuilder.BuildFromBytes(png.ToArray(), "scan.png");
        Assert.True(stream.CanApply, stream.Warning);

        var conteudo =
            "q 300 0 0 400 0 0 cm /Im1 Do Q";

        File.WriteAllBytes(
            caminho,
            SyntheticPdf.Build(stream.Data, stream.Dictionary, conteudo, rotacao));
    }

    /// <summary>Caixa de tinta do bitmap, como o teste a mediu.</summary>
    public static (double X, double Y, double Width, double Height) Tinta(SKBitmap bitmap) =>
        TestPageFactory.CaixaDaTinta(bitmap);

    /// <summary>
    /// Caixa de tinta <b>de uma faixa horizontal</b>, em coordenadas do bitmap
    /// inteiro.
    /// </summary>
    /// <remarks>
    /// Existe para páginas com mais de uma linha: medir a tinta da página toda
    /// devolveria a caixa que envolve as duas, e a região de uma delas sairia do
    /// tamanho errado — o teste estaria medindo outra coisa e passando.
    /// </remarks>
    /// <param name="bitmap">Página.</param>
    /// <param name="y0">Topo da faixa (inclusive).</param>
    /// <param name="y1">Base da faixa (exclusive).</param>
    public static (double X, double Y, double Width, double Height) TintaNaFaixa(
        SKBitmap bitmap, int y0, int y1)
    {
        var esquerda = int.MaxValue;
        var topo = int.MaxValue;
        var direita = -1;
        var baixo = -1;

        for (var y = Math.Max(0, y0); y < Math.Min(bitmap.Height, y1); y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                var cor = bitmap.GetPixel(x, y);
                if (cor.Red > 235 && cor.Green > 235 && cor.Blue > 235)
                {
                    continue;
                }

                esquerda = Math.Min(esquerda, x);
                direita = Math.Max(direita, x);
                topo = Math.Min(topo, y);
                baixo = Math.Max(baixo, y);
            }
        }

        return direita < 0
            ? (0, 0, 0, 0)
            : (esquerda, topo, direita - esquerda + 1, baixo - topo + 1);
    }

    /// <summary>
    /// Caixa da tinta <b>escura</b> de uma faixa, com limiar explícito.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que o <see cref="TintaNaFaixa"/> não serve fora do papel branco.</b>
    /// Ele chama de tinta todo pixel que não é branco — o que funciona num papel
    /// branco e <i>mente</i> em qualquer outro: num papel cinza (198) ou numa foto
    /// com sombra, o <b>papel inteiro</b> conta como tinta e a caixa medida é a
    /// faixa toda. Aí a região sai do tamanho da faixa, o texto novo é esticado
    /// para preenchê-la e o teste deixa de medir o que diz medir — foi assim que
    /// a mutação que fixa o branco no preenchimento sobreviveu ao harness.
    /// </para>
    /// <para>
    /// Aqui o critério é o mesmo dos outros testes da sessão: <b>pixel escuro</b>.
    /// O texto é preto; o papel cinza e a sombra, não.
    /// </para>
    /// </remarks>
    /// <param name="bitmap">Página.</param>
    /// <param name="y0">Topo da faixa (inclusive).</param>
    /// <param name="y1">Base da faixa (exclusive).</param>
    /// <param name="limiar">Canal abaixo do qual o pixel conta como tinta.</param>
    public static (double X, double Y, double Width, double Height) LetraNaFaixa(
        SKBitmap bitmap, int y0, int y1, int limiar = 128)
    {
        var esquerda = int.MaxValue;
        var topo = int.MaxValue;
        var direita = -1;
        var baixo = -1;

        for (var y = Math.Max(0, y0); y < Math.Min(bitmap.Height, y1); y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                var cor = bitmap.GetPixel(x, y);
                if (cor.Red >= limiar || cor.Green >= limiar || cor.Blue >= limiar)
                {
                    continue;
                }

                esquerda = Math.Min(esquerda, x);
                direita = Math.Max(direita, x);
                topo = Math.Min(topo, y);
                baixo = Math.Max(baixo, y);
            }
        }

        return direita < 0
            ? (0, 0, 0, 0)
            : (esquerda, topo, direita - esquerda + 1, baixo - topo + 1);
    }

    /// <summary>
    /// Uma linha de OCR com a geometria que o teste <b>sabe</b> estar no bitmap.
    /// </summary>
    /// <param name="id">Identificador estável (<c>p0/o0</c>).</param>
    /// <param name="texto">O que o OCR teria lido.</param>
    /// <param name="caixa">Caixa da linha, em pixels (a tinta medida).</param>
    /// <param name="baseline">Linha de base desenhada, em pixels.</param>
    /// <param name="corpo">Corpo em pixels.</param>
    /// <param name="confianca">Confiança do OCR.</param>
    /// <param name="familia">Grupo estimado.</param>
    /// <param name="cor">Cor da tinta estimada.</param>
    public static OCRObject Linha(
        string id,
        string texto,
        (double X, double Y, double Width, double Height) caixa,
        double baseline,
        double corpo = Corpo,
        double confianca = 0.99,
        string familia = "sans-serif",
        ModelColor? cor = null)
    {
        var x = caixa.X;
        var y = caixa.Y;
        var largura = caixa.Width;
        var altura = caixa.Height;

        return new OCRObject
        {
            Id = id,
            PageIndex = 0,
            Text = texto,
            Confidence = confianca,
            X = x,
            Y = y,
            Width = largura,
            Height = altura,
            Baseline = baseline,
            Quad = new OcrQuad(
                new OcrPoint(x, y),
                new OcrPoint(x + largura, y),
                new OcrPoint(x + largura, y + altura),
                new OcrPoint(x, y + altura)),
            FontEstimate = familia,
            FontSizeEstimate = corpo,
            Color = cor ?? ModelColor.Black,
            BackgroundColor = ModelColor.White,
        };
    }

    /// <summary>Imagem do documento com as dimensões do bitmap reconhecido.</summary>
    public static ImageObject Imagem(int largura = Largura, int altura = Altura) =>
        new()
        {
            Id = "p0/i0",
            PageIndex = 0,
            ImageIndex = 0,
            WidthInSamples = largura,
            HeightInSamples = altura,
            BitsPerComponent = 8,
            XObjectObjectNumber = 5,
            BoundingBox = ModelBounds.FromEdges(0, 0, LarguraPaginaPt, AlturaPaginaPt),
        };

    /// <summary>
    /// Região montada à mão, <b>sem</b> passar pelo planejador.
    /// </summary>
    /// <remarks>
    /// Existe para os testes de recusa do gravador: o planejador já barra imagem
    /// inline e Form XObject, e para provar que o gravador <b>também</b> barra é
    /// preciso entregar a ele uma região que o planejador nunca produziria. Sem
    /// isso, o portão do gravador ficaria sem teste — e portão sem teste é
    /// indistinguível de portão que não existe.
    /// </remarks>
    public static ScannedEditRegion RegiaoCrua(OCRObject linha, ImageObject imagem) =>
        new(
            linha,
            imagem,
            [
                new OpenCvSharp.Point((int)linha.X, (int)linha.Y),
                new OpenCvSharp.Point((int)(linha.X + linha.Width), (int)linha.Y),
                new OpenCvSharp.Point((int)(linha.X + linha.Width), (int)(linha.Y + linha.Height)),
                new OpenCvSharp.Point((int)linha.X, (int)(linha.Y + linha.Height)),
            ],
            new OpenCvSharp.Rect(
                (int)linha.X, (int)linha.Y, (int)linha.Width, (int)linha.Height),
            EditCapability.Ocr,
            linha.Confidence,
            null);

    /// <summary>Classificação de página, para o portão do planejador.</summary>
    public static PageClassification Classificacao(PageKind kind) =>
        new() { PageIndex = 0, Kind = kind, Confidence = 0.9 };

    /// <summary>Patch de gravação de uma região, no caminho normal.</summary>
    public static ScannedEditPatch Patch(
        ScannedEditRegion regiao,
        ScannedRegionEdit edicao,
        OCRObject linha,
        bool updateLayer = true,
        int sharedReferenceCount = 1,
        bool allowShared = false) =>
        ScannedEditWriter.BuildPatch(
            regiao,
            edicao,
            Pagina(linha),
            LarguraPaginaPt,
            AlturaPaginaPt,
            updateLayer,
            sharedReferenceCount,
            allowShared);

    /// <summary>Página do OCR com as linhas dadas.</summary>
    public static OcrPage Pagina(params OCRObject[] objetos) => Pagina(Largura, Altura, objetos);

    /// <summary>
    /// Página do OCR com as linhas dadas e um bitmap de <b>tamanho explícito</b>.
    /// </summary>
    /// <remarks>
    /// <b>Existe para a página quadrada (S20a).</b> Numa página quadrada com
    /// <c>/Rotate 90</c> o bitmap exibido tem a <i>mesma</i> dimensão da imagem, e
    /// é justamente esse caso que o portão por dimensão aceita e corrompe. Medir
    /// isso exige um bitmap de 600×600, que a página padrão (600×800) não dá.
    /// </remarks>
    public static OcrPage Pagina(int largura, int altura, params OCRObject[] objetos) =>
        new()
        {
            PageIndex = 0,
            BitmapWidth = largura,
            BitmapHeight = altura,
            Objects = objetos,
            MeanConfidence = objetos.Length == 0 ? 0 : objetos.Average(o => o.Confidence),
        };

    /// <summary>
    /// Planeja e devolve a primeira região editável da linha.
    /// </summary>
    /// <remarks>
    /// Passa pelo planejador de verdade em vez de montar a região à mão: se o
    /// planejador recusar a página, o teste tem de falhar <b>aqui</b>, com o
    /// motivo dele, e não lá na frente com um índice fora do intervalo.
    /// </remarks>
    public static ScannedEditRegion Regiao(
        OCRObject linha,
        ImageObject? imagem = null,
        PageKind kind = PageKind.Scanned)
    {
        var pagina = Pagina(linha);
        var plano = ScannedEditPlanner.Plan(
            Classificacao(kind), pagina, [imagem ?? Imagem()], pageRotation: 0);

        Assert.True(plano.SupportsRegionEditing, plano.Reason);
        Assert.NotEmpty(plano.Regions);
        return plano.Regions[0];
    }

    /// <summary>Lê de volta as amostras da imagem de um PDF de uma página.</summary>
    /// <remarks>
    /// O mesmo caminho para o "antes" e para o "depois": os dois passam por
    /// <c>TryGetPng</c> do leitor, então uma diferença medida entre eles é
    /// diferença de conteúdo, não de decodificação.
    /// </remarks>
    public static SKBitmap LerImagem(string caminhoPdf, int pagina = 1)
    {
        using var documento = UglyToad.PdfPig.PdfDocument.Open(caminhoPdf);
        var imagem = documento.GetPage(pagina).GetImages().First();
        Assert.True(imagem.TryGetPng(out var png) && png.Length > 0, "O leitor nao montou PNG da imagem.");

        var bitmap = SKBitmap.Decode(png);
        Assert.NotNull(bitmap);
        Assert.Equal(Largura, bitmap!.Width);
        Assert.Equal(Altura, bitmap.Height);
        return bitmap;
    }

    /// <summary>Bytes do arquivo, para as provas de prefixo e de tamanho.</summary>
    public static byte[] Bytes(string caminho) => File.ReadAllBytes(caminho);

    /// <summary>Pixels diferentes entre dois bitmaps, fora do retângulo dado.</summary>
    public static int DiferencasFora(
        SKBitmap antes, SKBitmap depois, (int X, int Y, int Width, int Height) fora)
    {
        var diferentes = 0;
        for (var y = 0; y < antes.Height; y++)
        {
            for (var x = 0; x < antes.Width; x++)
            {
                if (x >= fora.X && x < fora.X + fora.Width && y >= fora.Y && y < fora.Y + fora.Height)
                {
                    continue;
                }

                if (antes.GetPixel(x, y) != depois.GetPixel(x, y))
                {
                    diferentes++;
                }
            }
        }

        return diferentes;
    }

    /// <summary>
    /// Quantos pixels escuros existem num retângulo.
    /// </summary>
    /// <remarks>
    /// <b>É assim que se mede "fantasma".</b> O fantasma do texto antigo é tinta
    /// que sobrou onde o texto novo não chegou: contando os pixels escuros de uma
    /// faixa onde <i>não</i> deveria haver nada, o número tem de ser zero. "Parece
    /// limpo" não é verificável; a contagem é.
    /// </remarks>
    public static int PixelsEscuros(SKBitmap bitmap, (int X, int Y, int Width, int Height) area, int limiar = 128)
    {
        var escuros = 0;
        for (var y = area.Y; y < area.Y + area.Height && y < bitmap.Height; y++)
        {
            for (var x = area.X; x < area.X + area.Width && x < bitmap.Width; x++)
            {
                var cor = bitmap.GetPixel(x, y);
                if (cor.Red < limiar && cor.Green < limiar && cor.Blue < limiar)
                {
                    escuros++;
                }
            }
        }

        return escuros;
    }

    /// <summary>
    /// Acha a linha de pauta dentro de uma área: a linha com o maior traço
    /// contínuo de pixels não-brancos.
    /// </summary>
    /// <remarks>
    /// Procurada, e não calculada, de propósito: se o teste usasse a coordenada em
    /// que desenhou, ele estaria verificando a própria conta em vez de verificar a
    /// imagem. O critério é o mesmo da sessão (traço contínuo longo), então a
    /// linha achada aqui é a que a máscara tinha de poupar.
    /// </remarks>
    /// <returns>A ordenada da pauta, ou <c>-1</c> quando não há nenhuma.</returns>
    public static int EncontrarPauta(SKBitmap bitmap, (int X, int Y, int Width, int Height) area)
    {
        var melhorLinha = -1;
        var melhorTraco = 0;

        for (var y = area.Y; y < area.Y + area.Height && y < bitmap.Height; y++)
        {
            var traco = 0;
            var atual = 0;
            for (var x = area.X; x < area.X + area.Width && x < bitmap.Width; x++)
            {
                var cor = bitmap.GetPixel(x, y);
                if (cor.Red < 200 && cor.Green < 200 && cor.Blue < 200)
                {
                    atual++;
                    traco = Math.Max(traco, atual);
                }
                else
                {
                    atual = 0;
                }
            }

            if (traco > melhorTraco)
            {
                melhorTraco = traco;
                melhorLinha = y;
            }
        }

        return melhorTraco > area.Width * 0.8 ? melhorLinha : -1;
    }

    private static void PintarFundo(SKCanvas canvas, FundoScan fundo)
    {
        switch (fundo)
        {
            case FundoScan.Branco:
                canvas.Clear(SKColors.White);
                break;

            case FundoScan.Cinza:
                canvas.Clear(new SKColor(198, 198, 198));
                break;

            case FundoScan.Sombra:
                using (var pincel = new SKPaint())
                {
                    pincel.Shader = SKShader.CreateLinearGradient(
                        new SKPoint(0, 0),
                        new SKPoint(Largura, 0),
                        [SKColors.White, new SKColor(140, 140, 140)],
                        null,
                        SKShaderTileMode.Clamp);
                    canvas.DrawRect(new SKRect(0, 0, Largura, Altura), pincel);
                }

                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(fundo), fundo, "Fundo desconhecido.");
        }
    }
}
