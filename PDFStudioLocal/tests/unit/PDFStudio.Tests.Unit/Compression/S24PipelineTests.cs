using PDFStudio.Analysis;
using PDFStudio.Compression;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Support;
using Xunit;

namespace PDFStudio.Tests.Unit.Compression;

/// <summary>
/// S24 — o pipeline que prepara a reamostragem, em PDF gerado no teste.
/// </summary>
/// <remarks>
/// <b>Por que um PDF gerado aqui e não o corpus:</b> as imagens do corpus são
/// 2x2, 4x4 e 8x8 esticadas em caixas grandes — o dpi efetivo delas é de
/// poucas unidades, portanto <b>nenhuma</b> seria reamostrada e todo teste de
/// reamostragem seria vácuo. A caixa é o que controla o dpi, então o teste
/// monta um JPEG de 400x300 desenhado em 100x75 pt (288 dpi).
/// </remarks>
public sealed class S24PipelineTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("s24-pipeline-").FullName;
    private readonly CompressionPipeline _pipeline = new();

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Temporario de teste: nao vale derrubar a suite por isso.
        }
    }

    [Fact]
    public void Prepara_a_substituicao_da_imagem_de_dpi_alto()
    {
        var pdf = CriarPdf(larguraCaixa: 100, alturaCaixa: 75); // 288 dpi

        var staging = _pipeline.Stage(pdf, Modelo(pdf).Pages, CompressionProfile.Balanced, _dir);

        var imagem = Assert.Single(staging.Staged);
        Assert.True(File.Exists(imagem.TempPath), "o temporário da imagem reamostrada não existe");
        Assert.Equal(400, imagem.WidthBefore);
        Assert.Equal(300, imagem.HeightBefore);

        // Alvo 200 dpi a partir de 288: escala 200/288 = 0,694.
        Assert.Equal(278, imagem.WidthAfter);
        Assert.Equal(208, imagem.HeightAfter);
        Assert.True(imagem.BytesBefore > 0, "o tamanho original do stream não foi medido");
    }

    [Fact]
    public void O_perfil_sem_perda_nao_prepara_nada()
    {
        var pdf = CriarPdf(larguraCaixa: 100, alturaCaixa: 75);

        var staging = _pipeline.Stage(pdf, Modelo(pdf).Pages, CompressionProfile.Lossless, _dir);

        Assert.Empty(staging.Staged);
    }

    /// <summary>
    /// A folga de 5% existe para não recodificar à toa. Sem este teste, a
    /// mutação do <c>ResampleTolerance</c> sobrevive: nada mede a fronteira.
    /// </summary>
    [Fact]
    public void Folga_de_5_por_cento_evita_reamostragem_inutil()
    {
        // 400x300 na caixa 140x105 = 205,7 dpi: ACIMA do alvo 200, mas dentro
        // da folga (200 * 1,05 = 210). Reamostrar aqui não paga a recodificação.
        var pdf = CriarPdf(larguraCaixa: 140, alturaCaixa: 105);

        var staging = _pipeline.Stage(pdf, Modelo(pdf).Pages, CompressionProfile.Balanced, _dir);

        Assert.Empty(staging.Staged);
    }

    [Fact]
    public void Imagem_de_dpi_baixo_nao_e_reamostrada()
    {
        // 400x300 desenhado em 400x300 pt = 72 dpi: abaixo de qualquer alvo.
        var pdf = CriarPdf(larguraCaixa: 400, alturaCaixa: 300);

        var staging = _pipeline.Stage(pdf, Modelo(pdf).Pages, CompressionProfile.Balanced, _dir);

        Assert.Empty(staging.Staged);
    }

    // ------------------------------------------------------------------ apoio

    private static PdfDocumentModel Modelo(string pdfPath) =>
        new PdfAnalyzer().Analyze(pdfPath);

    /// <summary>
    /// Monta um PDF de uma página com um JPEG 400x300 desenhado na caixa dada.
    /// O dpi efetivo sai de <c>amostras * 72 / caixa</c> — é a mesma conta do
    /// <c>ImageObject.EffectiveDpi</c>, então o número é consequência, não chute.
    /// </summary>
    private string CriarPdf(int larguraCaixa, int alturaCaixa)
    {
        const int amostrasW = 400;
        const int amostrasH = 300;

        var jpeg = SyntheticPdf.MakeJpeg(amostrasW, amostrasH);
        var conteudo = $"q {larguraCaixa} 0 0 {alturaCaixa} 20 30 cm /Im1 Do Q";
        var bytes = SyntheticPdf.BuildWithImageAndText(
            jpeg,
            SyntheticPdf.JpegDict(amostrasW, amostrasH),
            conteudo);

        var caminho = Path.Combine(_dir, $"alto-{larguraCaixa}x{alturaCaixa}.pdf");
        File.WriteAllBytes(caminho, bytes);
        return caminho;
    }
}
