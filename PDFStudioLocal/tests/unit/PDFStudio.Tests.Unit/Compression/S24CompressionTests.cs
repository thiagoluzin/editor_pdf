using PDFStudio.Compression;
using PDFStudio.DocumentModel;
using Xunit;

namespace PDFStudio.Tests.Unit.Compression;

/// <summary>
/// S24 — compressão: a regra de decisão (analyzer) e a reamostragem de pixels.
///
/// Cada teste de "não faz" carrega um controle positivo: provar ausência sem
/// provar que o caminho funciona é o erro que a S14c pagou (a mutação C04
/// sobreviveu porque o teste apontava para um ponto fora de tudo).
/// </summary>
public sealed class S24CompressionTests
{
    private readonly CompressionAnalyzer _analyzer = new();
    private readonly ImageResampler _resampler = new();

    // ---------------------------------------------------------------- analyzer

    [Fact]
    public void PerfilSemPerda_NuncaReamostra()
    {
        var pagina = PaginaCom(Foto(600, 400, dpi: 600));

        var plano = _analyzer.Analyze([pagina], CompressionProfile.Lossless);

        Assert.True(plano.ToResample.Count == 0,
            "perfil sem perda não deve reamostrar nenhuma imagem");
        // Controle positivo: a mesma imagem, num perfil com perda, reamostra.
        var comPerda = _analyzer.Analyze([pagina], CompressionProfile.Balanced);
        Assert.NotEmpty(comPerda.ToResample);
    }

    [Fact]
    public void DpiAbaixoDoAlvo_NaoAmpliaAImagem()
    {
        // 120 dpi num perfil de 300: reamostrar aqui significaria ampliar.
        var plano = _analyzer.Analyze([PaginaCom(Foto(600, 400, dpi: 120))], CompressionProfile.HighQuality);

        Assert.Empty(plano.ToResample);
        Assert.Contains("abaixo do alvo", plano.Decisions[0].Reason);
    }

    [Fact]
    public void DpiMuitoAcima_ReamostraParaOAlvo()
    {
        // 600 dpi, alvo 200 => escala 1/3: 600 -> 200 de largura.
        var plano = _analyzer.Analyze([PaginaCom(Foto(600, 400, dpi: 600))], CompressionProfile.Balanced);

        var decisao = Assert.Single(plano.ToResample);
        Assert.Equal(200d, decisao.TargetDpi);
        Assert.Equal(200, decisao.TargetWidth);
        Assert.Equal(133, decisao.TargetHeight); // 400/3 = 133,3 -> 133
    }

    [Theory]
    [InlineData(204d, false)] // dentro da folga de 5%: não vale recodificar
    [InlineData(215d, true)]  // fora da folga: reamostra
    public void FolgaDeCincoPorCento_DiscriminaQuemReamostra(double dpi, bool deveReamostrar)
    {
        var plano = _analyzer.Analyze([PaginaCom(Foto(600, 400, dpi))], CompressionProfile.Balanced);

        Assert.Equal(deveReamostrar, plano.ToResample.Count == 1);
    }

    [Fact]
    public void PretoEBranco_VaiParaCcitt()
    {
        var pagina = PaginaCom(Foto(600, 400, dpi: 600, bits: 1, colorSpace: "DeviceGray"));

        var plano = _analyzer.Analyze([pagina], CompressionProfile.Balanced);

        Assert.Equal(ImageCodecKind.Ccitt, Assert.Single(plano.ToResample).Codec);
    }

    [Fact]
    public void FotoRgb_VaiParaJpeg()
    {
        // FlateDecode de propósito: se a imagem já fosse DCTDecode o codec viraria
        // Keep (recodificar no mesmo codec só perde qualidade) e este teste não
        // mediria a escolha — é o que aconteceu na primeira versão dele.
        var imagem = Foto(600, 400, dpi: 600, filters: ["FlateDecode"]);

        var plano = _analyzer.Analyze([PaginaCom(imagem)], CompressionProfile.Balanced);

        Assert.Equal(ImageCodecKind.Jpeg, Assert.Single(plano.ToResample).Codec);
    }

    [Fact]
    public void ReamostrarNoMesmoCodec_ViraKeep()
    {
        // Já é JPEG e o codec escolhido é JPEG: recodificar só perde qualidade.
        var imagem = Foto(600, 400, dpi: 600);
        var pagina = PaginaCom(imagem);

        var plano = _analyzer.Analyze([pagina], CompressionProfile.Balanced);

        Assert.Equal(ImageCodecKind.Keep, Assert.Single(plano.ToResample).Codec);
    }

    [Fact]
    public void ImagemInline_NaoEhReamostrada()
    {
        var pagina = PaginaCom(Foto(600, 400, dpi: 600, inline: true));

        var plano = _analyzer.Analyze([pagina], CompressionProfile.Balanced);

        Assert.Empty(plano.ToResample);
        Assert.Contains("inline", plano.Decisions[0].Reason);
    }

    [Fact]
    public void ImagensIguais_VirarGrupoDeDuplicatas()
    {
        var pagina = PaginaCom(
            Foto(600, 400, dpi: 600, id: "p0/i0"),
            Foto(600, 400, dpi: 600, id: "p0/i1"));

        var plano = _analyzer.Analyze([pagina], CompressionProfile.Lossless);

        var grupo = Assert.Single(plano.DuplicateGroups);
        Assert.Equal(2, grupo.MemberIds.Count);
    }

    [Fact]
    public void PerfilExtremo_AvisaQueDegrada()
    {
        var pagina = PaginaCom(Foto(600, 400, dpi: 600));

        var plano = _analyzer.Analyze([pagina], CompressionProfile.Extreme);

        Assert.Contains(plano.Warnings, w => w.Contains("qualidade", StringComparison.OrdinalIgnoreCase));

        // O aviso NÃO nomeia o perfil: o nome do enum é código ("Extreme") e a
        // tela mostra o rótulo em pt-BR ("Extremo"). Este assert é o que
        // impede o nome de código de voltar para dentro do texto do usuário.
        Assert.DoesNotContain(plano.Warnings, w => w.Contains("Extreme", StringComparison.Ordinal));

        // Controle positivo do outro lado: perfil que não degrada não avisa.
        Assert.Empty(_analyzer.Analyze([pagina], CompressionProfile.Balanced).Warnings);
    }

    [Fact]
    public void ImagemApagada_NaoEntraNoPlano()
    {
        var imagem = Foto(600, 400, dpi: 600);
        imagem.IsDeleted = true;

        var plano = _analyzer.Analyze([PaginaCom(imagem)], CompressionProfile.Balanced);

        Assert.Empty(plano.Decisions);
    }

    // -------------------------------------------------------------- resampler

    [Fact]
    public void Resampler_ReduzParaAsDimensoesPedidas()
    {
        var rgb = new byte[100 * 100 * 3];
        Preencher(rgb, 17);

        var saida = _resampler.ResampleToRgb(rgb, 100, 100, 50, 50);

        Assert.Equal(50 * 50 * 3, saida.Length);
    }

    [Fact]
    public void Resampler_RecusaBufferMenorQueOAnunciado()
    {
        var curto = new byte[10];

        Assert.Throws<ArgumentException>(() => _resampler.ResampleToRgb(curto, 100, 100, 50, 50));
    }

    [Fact]
    public void Resampler_JpegSaiMenorQueOsPixelsCru()
    {
        var rgb = new byte[200 * 200 * 3];
        Preencher(rgb, 200);

        var jpeg = _resampler.ResampleToJpeg(rgb, 200, 200, 100, 100, ImageResampler.DefaultJpegQuality);
        var cru = _resampler.ResampleToRgb(rgb, 200, 200, 100, 100);

        Assert.NotNull(jpeg);
        Assert.True(jpeg!.Length < cru.Length,
            $"JPEG ({jpeg.Length}) deve ser menor que RGB cru ({cru.Length})");
    }

    [Fact]
    public void Resampler_MantemCorUniforme()
    {
        // Uma imagem inteira vermelha continua vermelha depois de reduzida.
        // É a guarda contra troca de canais: com R=G=B nada se veria (a S19
        // e a S20 pagaram por isso).
        var rgb = new byte[64 * 64 * 3];
        for (var i = 0; i < 64 * 64; i++)
        {
            rgb[i * 3 + 0] = 200; // R
            rgb[i * 3 + 1] = 30;  // G
            rgb[i * 3 + 2] = 30;  // B
        }

        var saida = _resampler.ResampleToRgb(rgb, 64, 64, 32, 32);

        Assert.Equal(200, saida[0]);
        Assert.Equal(30, saida[1]);
        Assert.Equal(30, saida[2]);
    }

    // ------------------------------------------------------------------ apoio

    private static void Preencher(byte[] rgb, byte valor)
    {
        for (var i = 0; i < rgb.Length; i++)
            rgb[i] = (byte)(valor + (i % 7));
    }

    private static PageModel PaginaCom(params ImageObject[] imagens) =>
        new() { PageIndex = 0, ImageObjects = imagens };

    /// <summary>
    /// Monta uma imagem cujo dpi efetivo é exatamente o pedido: a caixa na
    /// página é derivada das amostras por <c>samples * 72 / dpi</c>, que é a
    /// própria fórmula de <see cref="ImageObject.EffectiveDpi"/>. Um fixture que
    /// chutasse a caixa mediria outro dpi e o teste passaria por acidente.
    /// </summary>
    private static ImageObject Foto(
        int samplesW,
        int samplesH,
        double dpi,
        string id = "p0/i0",
        int bits = 8,
        string? colorSpace = "DeviceRGB",
        bool inline = false,
        string[]? filters = null) =>
        new()
        {
            Id = id,
            PageIndex = 0,
            WidthInSamples = samplesW,
            HeightInSamples = samplesH,
            BitsPerComponent = bits,
            ColorSpace = colorSpace,
            IsInline = inline,
            XObjectObjectNumber = inline ? 0 : 10,
            BoundingBox = new ModelBounds(0, 0, samplesW * 72.0 / dpi, samplesH * 72.0 / dpi),
            Filters = filters ?? ["DCTDecode"],
        };
}
