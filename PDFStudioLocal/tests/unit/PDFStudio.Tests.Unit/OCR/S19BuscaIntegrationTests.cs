using PDFStudio.Core.Editing;
using PDFStudio.Analysis;
using OpenCvSharp;
using PDFStudio.Imaging;
using PDFStudio.Rendering;
using PDFStudio.ScannedEdit;
using PDFStudio.OCR;
using PDFStudio.Storage;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.Unit.OCR;

/// <summary>
/// Depois do OCR, a busca (S06) tem de achar o termo na pagina escaneada.
/// </summary>
/// <remarks>
/// <para>
/// <b>Este e o teste que fecha o circulo.</b> Reconhecer texto e escrever texto
/// invisivel nao servem de nada se a busca continuar sem achar. Aqui o PDF
/// escaneado passa pelo OCR, ganha a camada, e as palavras sao indexadas exatamente
/// pelo mesmo caminho de antes — sem nenhum codigo novo na busca.
/// </para>
/// <para>
/// <b>A busca nao precisou mudar.</b> Ela recebe palavras de quem as extrai
/// (PdfPig), e o PdfPig le <c>Tr 3</c> como texto normal. E a vantagem de ter
/// escolhido <c>Tr 3</c> em vez de truque visual: nenhuma camada do produto
/// precisa saber que o texto e invisivel.
/// </para>
/// </remarks>
[Collection(OcrCollection.Name)]
public sealed class S19BuscaIntegrationTests : IDisposable
{
    private const double LarguraPaginaPt = 300;
    private const double AlturaPaginaPt = 400;

    private readonly string _diretorio = Path.Combine(
        Path.GetTempPath(),
        "pdfstudio-s19busca-" + Guid.NewGuid().ToString("N")[..8]);

    public S19BuscaIntegrationTests() => Directory.CreateDirectory(_diretorio);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_diretorio, recursive: true);
        }
        catch (IOException)
        {
            // Temporario preso por handle: nao invalida o teste.
        }
    }

    [Theory]
    [InlineData(90)]
    [InlineData(270)]
    [InlineData(0)]
    public void BuscaAcompanhaATintaNoScanOriginal(int giro)
    {
        bool foto = giro == 0;
        int w = foto ? 500 : 800, h = foto ? 650 : 600;
        using var folha = TestPageFactory.Renderizar(w, h, [new("Contrato", 84, 186, 48)],
            tinta: new SkiaSharp.SKColor(18, 45, 145));
        var tinta = TestPageFactory.CaixaDaTinta(folha);
        using var bgr = SkiaInterop.ToBgr(folha);
        Point2f[] cantos = [new(0, 0), new(w - 1, 0), new(w - 1, h - 1), new(0, h - 1)];
        Point2f[] destino = giro switch
        {
            90 => [new(599, 0), new(599, 799), new(0, 799), new(0, 0)],
            270 => [new(0, 799), new(0, 0), new(599, 0), new(599, 799)],
            _ => [new(53, 88), new(547, 38), new(575, 724), new(28, 760)]
        };
        using var transform = Cv2.GetPerspectiveTransform(cantos, destino);
        using var captura = new Mat();
        Cv2.WarpPerspective(bgr, captura, transform, new Size(600, 800), borderValue: Scalar.All(45));
        using var bitmap = SkiaSharp.SKBitmap.Decode(captura.ImEncode(".png"));
        var perfil = PreprocessOptions.FromProfile(foto ? PreprocessProfile.PhonePhoto : PreprocessProfile.Scanner);
        if (foto)
        {
            var (tratada, relatorio) = ImagePreprocessor.ProcessWithReport(captura, perfil);
            using (tratada)
            {
                Assert.True(relatorio.PerspectiveCorrected);
                Assert.InRange(tratada.Total(), captura.Total() / 3, captura.Total() * 9 / 10);
            }
        }
        var ocr = OcrTestSupport.MotorPadrao.Recognize(bitmap, 0, perfil);
        Assert.Equal((600, 800), (ocr.BitmapWidth, ocr.BitmapHeight));
        var linha = Assert.Single(ocr.Objects);
        Assert.True(linha.Color.B - linha.Color.R > 70);
        Assert.InRange(linha.FontSizeEstimate, 24, 65);

        using var imagem = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var jpeg = imagem.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 95);
        var original = Path.Combine(_diretorio, "scan.pdf");
        var salvo = Path.Combine(_diretorio, "pesquisavel.pdf");
        File.WriteAllBytes(original, SyntheticPdf.Build(jpeg.ToArray(), SyntheticPdf.JpegDict(600, 800),
            "q 300 0 0 400 0 0 cm /Im1 Do Q"));
        new IncrementalPatchWriter().ApplySearchableLayer(original, salvo,
            [SearchableTextLayerBuilder.FromOcr(ocr, 300, 400)]);
        using var pdf = PdfDocument.Open(salvo);
        var pagina = pdf.GetPage(1);
        using var extrator = new PdfPigTextExtractor(salvo);
        var palavra = Assert.Single(extrator.Extract(0).Words, p => p.Text.Equals("Contrato", StringComparison.OrdinalIgnoreCase));
        Assert.False(palavra.Bounds.IsEmpty);
        Assert.Single(PdfTextRegionSearch.Find(salvo, "Contrato", 0, false, default));
        var letras = pagina.Letters;
        Assert.Equal("Contrato", string.Concat(letras.Select(l => l.Value)), ignoreCase: true);
        Point2f[] extremos = [new((float)tinta.X, 186), new((float)(tinta.X + tinta.Width), 186)];
        var esperados = Cv2.PerspectiveTransform(extremos, transform);
        var centroX = (esperados[0].X + esperados[1].X) / 4.0;
        var centroY = 400 - (esperados[0].Y + esperados[1].Y) / 4.0;
        Assert.InRange(centroX, palavra.Bounds.Left - 3, palavra.Bounds.Right + 3);
        Assert.InRange(centroY, palavra.Bounds.Top - 3, palavra.Bounds.Bottom + 3);
        var lidos = new[] { letras[0].StartBaseLine, letras[^1].EndBaseLine };
        for (int i = 0; i < 2; i++)
        {
            double erro = Math.Sqrt(Math.Pow(lidos[i].X * 2 - esperados[i].X, 2)
                + Math.Pow(800 - lidos[i].Y * 2 - esperados[i].Y, 2));
            Assert.True(erro < 22, $"Giro {giro}, extremo {i}, erro de {erro:F1} pixels.");
        }

        var modelo = new PdfAnalyzer().Analyze(original).Pages[0];
        var plano = ScannedEditPlanner.Plan(new PageClassifier().Classify(modelo), ocr, modelo.ImageObjects, 0);
        var regiao = Assert.Single(plano.Regions);
        using var editado = ScannedRegionEditor.Edit(bitmap, regiao, "Acordo");
        var alterado = Path.Combine(_diretorio, "editado.pdf");
        var patch = ScannedEditWriter.BuildPatch(regiao, editado, ocr, 300, 400);
        new IncrementalPatchWriter().ApplyScannedEdit(salvo, alterado, [patch]);
        Assert.Empty(PdfTextRegionSearch.Find(alterado, "Contrato", 0, false, default));
        Assert.Single(PdfTextRegionSearch.Find(alterado, "Acordo", 0, false, default));
        using var reaberto = new PdfiumDocumentService().Open(alterado);
        using var render = reaberto.RenderPage(0, 2);
        var impresso = Assert.Single(OcrTestSupport.MotorPadrao.Recognize(render, 0, perfil).Objects);
        Assert.Equal("Acordo", impresso.Text, ignoreCase: true);
        Assert.True(impresso.Color.B - impresso.Color.R > 60);
        Assert.InRange(Math.Abs(impresso.X - linha.X), 0, 18);
        Assert.InRange(Math.Abs(impresso.Y - linha.Y), 0, 18);
    }

    [Fact]
    public void BuscaAchaTermoEmPaginaEscaneadaDepoisDoOcr()
    {
        using var bitmap = TestPageFactory.Renderizar(
            600,
            800,
            [
                new TestPageFactory.Linha("RELATORIO DE AUDITORIA", 60f, 150f, 34f),
                new TestPageFactory.Linha("As demonstracoes foram revisadas", 60f, 230f, 30f),
            ]);

        using var imagem = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var jpeg = imagem.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 92);
        var pdf = SyntheticPdf.Build(
            jpeg.ToArray(),
            SyntheticPdf.JpegDict(600, 800),
            $"q {LarguraPaginaPt.ToString(System.Globalization.CultureInfo.InvariantCulture)} 0 0 " +
            $"{AlturaPaginaPt.ToString(System.Globalization.CultureInfo.InvariantCulture)} 0 0 cm /Im1 Do Q");

        var original = Path.Combine(_diretorio, "scan.pdf");
        File.WriteAllBytes(original, pdf);

        var motor = OcrTestSupport.MotorPadrao;
        var ocr = motor.Recognize(bitmap, pageIndex: 0);
        Assert.True(ocr.HasText);

        var salvo = Path.Combine(_diretorio, "com-camada.pdf");
        new IncrementalPatchWriter().ApplySearchableLayer(
            original,
            salvo,
            [SearchableTextLayerBuilder.FromOcr(ocr, LarguraPaginaPt, AlturaPaginaPt)]);

        using var indice = SearchIndex.OpenOrCreate("s19-busca", _diretorio);
        using (var documento = PdfDocument.Open(salvo))
        {
            var pagina = 0;
            foreach (var pdfPagina in documento.GetPages())
            {
                indice.InsertPage(pagina, [.. pdfPagina.GetWords().Select(w => w.Text)]);
                pagina++;
            }
        }

        var achou = indice.Query("demonstracoes");
        Assert.NotEmpty(achou);
        Assert.Contains(achou, h => h.PageIndex == 0);

        // E o termo tem de vir da camada: antes dela, o mesmo PDF nao tinha
        // palavra nenhuma.
        using var indiceAntes = SearchIndex.OpenOrCreate("s19-sem-camada", _diretorio);
        using (var documento = PdfDocument.Open(original))
        {
            var pagina = 0;
            foreach (var pdfPagina in documento.GetPages())
            {
                var palavras = pdfPagina.GetWords().Select(w => w.Text).ToArray();
                Assert.Empty(palavras);
                indiceAntes.InsertPage(pagina, palavras);
                pagina++;
            }
        }

        Assert.Empty(indiceAntes.Query("demonstracoes"));
    }
}
