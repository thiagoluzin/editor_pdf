using OpenCvSharp;
using PDFStudio.OCR;
using SkiaSharp;

namespace PDFStudio.Tests.Unit.OCR;

/// <summary>
/// Decodificador CTC: a parte que transforma a saida da rede em texto.
/// </summary>
/// <remarks>
/// Testado com tensores fabricados, sem modelo nenhum. O defeito tipico aqui e
/// silencioso (caracter trocado, branco virando letra), e so aparece assim.
/// </remarks>
[Collection(OcrCollection.Name)]
public sealed class S19CtcDecoderTests
{
    private static readonly string[] Chaves = ["blank", "A", "B"];

    [Fact]
    public void ColapsaRepeticoesERemoveBranco()
    {
        // 5 fatias de tempo, 3 classes. A = indice 1 (duas vezes seguidas),
        // B = indice 2.
        var saida = new float[]
        {
            1f, 0f, 0f,   // branco
            0f, 0.9f, 0f, // A
            0f, 0.8f, 0f, // A repetido: colapsa
            1f, 0f, 0f,   // branco
            0f, 0f, 0.6f, // B
        };

        var (texto, confianca) = CtcDecoder.Decode(saida, timeSteps: 5, classes: 3, Chaves);

        Assert.Equal("AB", texto);
        Assert.Equal(0.75, confianca, 5); // media de 0.9 e 0.6
    }

    [Fact]
    public void SoBranco_DevolveTextoVazioEConfiancaZero()
    {
        var saida = new float[] { 1, 0, 0, 1, 0, 0, 1, 0, 0 };

        var (texto, confianca) = CtcDecoder.Decode(saida, timeSteps: 3, classes: 3, Chaves);

        Assert.Equal(string.Empty, texto);
        Assert.Equal(0.0, confianca, 10);
    }

    [Fact]
    public void LetrasIguaisSeparadasPorBranco_NaoColapsam()
    {
        // "AA" de verdade exige um branco entre as duas fatias.
        var saida = new float[]
        {
            0f, 0.9f, 0f,
            1f, 0f, 0f,
            0f, 0.7f, 0f,
        };

        Assert.Equal("AA", CtcDecoder.Decode(saida, 3, 3, Chaves).Text);
    }

    [Fact]
    public void Dicionario_TemAsClassesDoModeloComBrancoNoComeco()
    {
        var chaves = CtcDecoder.LoadKeys(
            Path.Combine(OcrTestSupport.ModelDirectory, OcrModelSet.RecognitionKeysFileName));

        Assert.Equal(OcrModelSet.ExpectedRecognitionClasses, chaves.Length);
        Assert.Equal("blank", chaves[0]);
        Assert.Equal(" ", chaves[^1]);
        Assert.DoesNotContain("blank", chaves.Skip(1));
    }

    [Fact]
    public void Dicionario_CobreMinusculasAcentuadasDoPortugues()
    {
        var chaves = CtcDecoder.LoadKeys(
            Path.Combine(OcrTestSupport.ModelDirectory, OcrModelSet.RecognitionKeysFileName));
        var conjunto = chaves.ToHashSet();

        foreach (var c in "aáàâãeéêiíoóôõuúüç")
        {
            Assert.True(conjunto.Contains(c.ToString()), $"Falta a minuscula '{c}' no dicionario.");
        }
    }

    [Fact]
    public void Dicionario_CobreMaiusculasDoPortuguesMenosOTil()
    {
        var chaves = CtcDecoder.LoadKeys(
            Path.Combine(OcrTestSupport.ModelDirectory, OcrModelSet.RecognitionKeysFileName));
        var conjunto = chaves.ToHashSet();

        foreach (var c in "AÁÀÂEÉÊIÍOÓÔÕUÚÜÇ")
        {
            Assert.True(conjunto.Contains(c.ToString()), $"Falta a maiuscula '{c}' no dicionario.");
        }

        // LACUNA CONHECIDA DO MODELO (medida, nao deduzida): o dicionario
        // latino do PP-OCRv3 traz o 'a' com til minusculo e o 'O' com til
        // maiusculo, mas NAO o 'A' com til maiusculo. O reconhecedor devolve o
        // caractere mais parecido ('A' ou 'a') quando a pagina tem "ÃO" em
        // caixa alta. O teste fixa a lacuna de proposito: se um modelo futuro
        // cobrir o caractere, ele FALHA e obriga a revisar este comentario e a
        // documentacao — em vez de deixar o ganho passar batido.
        Assert.False(
            conjunto.Contains("Ã"),
            "O dicionario passou a ter 'A' com til maiusculo: remova esta lacuna da documentacao.");
    }
}

/// <summary>
/// Geometria do pos-processamento: contorno em retangulo, expansao, ordem.
/// </summary>
[Collection(OcrCollection.Name)]
public sealed class S19GeometriaTests
{
    private static Point[] Retangulo(int x, int y, int w, int h) =>
    [
        new Point(x, y),
        new Point(x + w, y),
        new Point(x + w, y + h),
        new Point(x, y + h),
    ];

    [Fact]
    public void MiniBoxes_DevolveQuatroCantosComMenorLadoCerto()
    {
        var caixa = OcrGeometry.MiniBoxes(Retangulo(10, 20, 100, 30), out var menorLado);

        Assert.Equal(4, caixa.Length);
        Assert.Equal(30, menorLado, 5);
    }

    [Fact]
    public void AreaEPerimetro_DeRetanguloConhecido()
    {
        var quad = new Point2f[]
        {
            new(0, 0), new(100, 0), new(100, 20), new(0, 20),
        };

        Assert.Equal(2000.0, OcrGeometry.Area(quad), 5);
        Assert.Equal(240.0, OcrGeometry.Perimeter(quad), 5);
    }

    [Fact]
    public void Unclip_ExpandePelaDistanciaAreaVezesRazaoSobrePerimetro()
    {
        var quad = new Point2f[]
        {
            new(0, 0), new(100, 0), new(100, 20), new(0, 20),
        };

        // d = area * razao / perimetro = 2000 * 1.6 / 240 = 13,33
        var expandido = OcrGeometry.Unclip(quad, 1.6);
        var rect = Cv2.MinAreaRect(expandido);
        var esperado = (2000.0 * 1.6) / 240.0;

        Assert.Equal(100 + (2 * esperado), Math.Max(rect.Size.Width, rect.Size.Height), 2);
        Assert.Equal(20 + (2 * esperado), Math.Min(rect.Size.Width, rect.Size.Height), 2);
    }

    [Fact]
    public void Unclip_ComZero_NaoMudaNada()
    {
        var quad = new Point2f[] { new(0, 0), new(50, 0), new(50, 10), new(0, 10) };
        var expandido = OcrGeometry.Unclip(quad, 0);

        // Razao zero => distancia zero => o retangulo volta igual (50x10 = 500).
        Assert.Equal(500.0, OcrGeometry.Area(expandido), 5);
    }

    [Fact]
    public void OrderClockwise_ColocaCantosNaOrdemDoPaddle()
    {
        // Fora de ordem de proposito.
        var pontos = new Point2f[]
        {
            new(10, 10), new(0, 0), new(10, 0), new(0, 10),
        };

        var ordenados = OcrGeometry.OrderClockwise(pontos);

        Assert.Equal(new Point2f(0, 0), ordenados[0]); // superior-esquerdo
        Assert.Equal(new Point2f(10, 0), ordenados[1]); // superior-direito
        Assert.Equal(new Point2f(10, 10), ordenados[2]); // inferior-direito
        Assert.Equal(new Point2f(0, 10), ordenados[3]); // inferior-esquerdo
    }

    [Fact]
    public void BoxScore_MediaSoDentroDoPoligono()
    {
        using var mapa = new Mat(10, 10, MatType.CV_32FC1, Scalar.All(0));
        // Metade esquerda em 1,0; direita em 0,0.
        for (var y = 0; y < 10; y++)
        {
            for (var x = 0; x < 5; x++)
            {
                mapa.Set(y, x, 1.0f);
            }
        }

        var dentroDaEsquerda = new Point2f[]
        {
            new(0, 0), new(4, 0), new(4, 9), new(0, 9),
        };
        var dentroDaDireita = new Point2f[]
        {
            new(6, 0), new(9, 0), new(9, 9), new(6, 9),
        };

        Assert.Equal(1.0, OcrGeometry.BoxScore(mapa, dentroDaEsquerda), 5);
        Assert.Equal(0.0, OcrGeometry.BoxScore(mapa, dentroDaDireita), 5);

        // O caso que SEPARA "media dentro do poligono" de "media do AABB". As
        // duas caixas acima nao separam: sendo alinhadas ao eixo, o AABB e o
        // proprio poligono, e as duas implementacoes devolvem o mesmo numero.
        // Dai este triangulo, que cruza a metade clara e a escura: o AABB dele
        // (8x8) tem 40 celulas claras de 64 => media 0,625; dentro do triangulo
        // so entra a parte clara => media ~0,86. Sem o triangulo, a mutacao que
        // troca a media mascarada pela media do AABB sobrevivia.
        var triangulo = new Point2f[] { new(0, 0), new(8, 0), new(0, 8) };
        var media = OcrGeometry.BoxScore(mapa, triangulo);
        Assert.True(
            media > 0.75,
            $"Media dentro do triangulo: {media:F3}. Esperado acima de 0,75 " +
            "(a media sobre o AABB daria 0,625).");
    }

    [Fact]
    public void Escapar_NaoDeixaParenteseFecharAString()
    {
        Assert.Equal("\\(a\\)", PDFStudio.Core.Editing.SearchableTextLayerBuilder.Escapar("(a)"));
        Assert.Equal("a\\\\b", PDFStudio.Core.Editing.SearchableTextLayerBuilder.Escapar("a\\b"));
        Assert.Equal("caixa ?", PDFStudio.Core.Editing.SearchableTextLayerBuilder.Escapar("caixa 中"));
    }
}

/// <summary>
/// A ponte SkiaSharp -> OpenCV.
/// </summary>
/// <remarks>
/// <b>Por que testar a cor e nao so "nao estoura".</b> O bitmap do Skia e
/// <c>Bgra8888</c>: na memoria a ordem e B,G,R,A. Confundir com R,G,B,A troca
/// vermelho por azul — e num documento em preto e branco (o caso de todos os
/// outros testes) a troca e <b>invisivel</b>, porque R=G=B. So uma cor de
/// verdade denuncia.
/// </remarks>
[Collection(OcrCollection.Name)]
public sealed class S19SkiaInteropTests
{
    [Fact]
    public void ToBgr_VermelhoContinuaVermelho()
    {
        using var bitmap = new SKBitmap(4, 4, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Red);
            canvas.Flush();
        }

        using var bgr = SkiaInterop.ToBgr(bitmap);

        Assert.Equal(3, bgr.Channels());
        var pixel = bgr.At<Vec3b>(1, 1);

        // Vec3b do OpenCV e (azul, verde, vermelho).
        Assert.Equal(0, pixel.Item0);
        Assert.Equal(0, pixel.Item1);
        Assert.Equal(255, pixel.Item2);
    }

    [Fact]
    public void ToBgr_LinhaComRowBytesMaiorQueALarguraNaoDesalinha()
    {
        // Largura 3 em Bgra8888: 12 bytes por linha, e o Skia alinha a mais.
        using var bitmap = new SKBitmap(3, 2, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            canvas.Flush();
        }

        using var bgr = SkiaInterop.ToBgr(bitmap);

        // Se a copia usasse o passo do buffer em vez do da linha, a segunda
        // linha sairia deslocada e o canto inferior direito nao seria branco.
        Assert.Equal(3, bgr.Width);
        Assert.Equal(2, bgr.Height);
        for (var y = 0; y < bgr.Height; y++)
        {
            for (var x = 0; x < bgr.Width; x++)
            {
                var pixel = bgr.At<Vec3b>(y, x);
                Assert.Equal(255, pixel.Item0);
                Assert.Equal(255, pixel.Item2);
            }
        }
    }

    [Fact]
    public void ToBgr_BitmapVazio_RecusaComMotivo()
    {
        using var bitmap = new SKBitmap();

        var ex = Assert.Throws<ArgumentException>(() => SkiaInterop.ToBgr(bitmap));
        Assert.Contains("vazio", ex.Message, StringComparison.OrdinalIgnoreCase);
    }
}
