using PDFStudio.Core.Editing;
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
