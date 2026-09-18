using System.IO.Compression;
using PDFStudio.Core.Editing;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S14b — <see cref="ImageStreamBuilder"/>: o arquivo de imagem virando XObject.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que os JPEG de recusa sao montados byte a byte.</b> Um JPEG CMYK real
/// e um JPEG com EXIF <c>Orientation=6</c> nao saem do Skia: ele nao escreve
/// CMYK nem EXIF. Mas a decisao que a S14b toma nesses dois casos e lida
/// <b>so no cabecalho</b> (<see cref="JpegHeader.Parse"/>), antes de qualquer
/// decodificacao — entao um JPEG minimo (<c>SOI</c> + <c>APP1</c>/<c>SOF0</c> +
/// <c>EOI</c>) exercita exatamente o codigo sob teste. Um fixture decodificavel
/// aqui nao provaria nada a mais.
/// </para>
/// <para>
/// <b>Os PNG saem do Skia.</b> Ali o canal alfa e o espaco de cor vem do arquivo
/// de verdade, e a recusa depende de decodificar — um PNG forjado a mao nao
/// serviria.
/// </para>
/// <para>
/// <b>O contrato com os bytes.</b> O teste mais importante desta classe e
/// <see cref="Raster_OsCamposDeclaradosCasamComOsBytes"/>: as dimensoes
/// declaradas tem de bater com o tamanho do stream descomprimido. E o unico
/// teste que pega um <c>/Width</c> errado — e um <c>/Width</c> errado
/// <b>desalinha</b> a imagem, sem erro de sintaxe.
/// </para>
/// </remarks>
public sealed class ImageStreamBuilderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("s14b-builder-").FullName;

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

    // -------------------------------------------------------------------
    //  JPEG — os bytes crus entram, sem recodificar
    // -------------------------------------------------------------------

    [Fact]
    public void Jpeg_EntraCru_ComoDCTDecode()
    {
        var jpeg = SyntheticPdf.MakeJpeg(width: 8, height: 4);
        var path = Path.Combine(_dir, "logo.jpg");
        File.WriteAllBytes(path, jpeg);

        var stream = ImageStreamBuilder.Build(path);

        Assert.True(stream.CanApply, stream.Warning);
        Assert.Equal("DCTDecode", stream.FilterName);
        Assert.Equal("DeviceRGB", stream.ColorSpace);
        Assert.Equal(8, stream.Width);
        Assert.Equal(4, stream.Height);

        // Decodificar e recodificar perderia qualidade a cada edicao. Os bytes
        // do arquivo tem de ser exatamente os que vao para o stream.
        Assert.Equal(jpeg, stream.Data);
        Assert.Contains("/Filter /DCTDecode", stream.Dictionary, StringComparison.Ordinal);
    }

    [Fact]
    public void Jpeg_CMYK_e_recusado()
    {
        var path = Path.Combine(_dir, "cmyk.jpg");
        File.WriteAllBytes(path, MinimalJpeg(componentCount: 4, width: 8, height: 4));

        var stream = ImageStreamBuilder.Build(path);

        Assert.False(stream.CanApply);
        Assert.Contains("CMYK", stream.Warning, StringComparison.Ordinal);
        Assert.Empty(stream.Data);
    }

    [Fact]
    public void Jpeg_com_EXIF_orientado_e_recusado()
    {
        var path = Path.Combine(_dir, "girado.jpg");
        File.WriteAllBytes(path, JpegWithExifOrientation(6, width: 8, height: 4));

        // O PDF nao tem EXIF: embutir os bytes crus deixaria a imagem RETA no
        // documento e GIRADA no Explorer. O usuario veria uma coisa e o
        // documento mostraria outra.
        var stream = ImageStreamBuilder.Build(path);

        Assert.False(stream.CanApply);
        Assert.Contains("Orientation=6", stream.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Jpeg_com_EXIF_normal_e_aceito()
    {
        // Guarda contra o teste acima: Orientation=1 e "sem rotacao", nao pode
        // ser confundido com "orientado".
        var path = Path.Combine(_dir, "normal.jpg");
        File.WriteAllBytes(path, JpegWithExifOrientation(1, width: 8, height: 4));

        var stream = ImageStreamBuilder.Build(path);

        Assert.True(stream.CanApply, stream.Warning);
        Assert.Equal(8, stream.Width);
    }

    [Fact]
    public void Jpeg_CMYK_com_APP14_da_Adobe_tambem_e_recusado()
    {
        // O marcador Adobe inverte a interpretacao dos quatro canais — mais um
        // motivo para nao tentar adivinhar, e sim recusar.
        var path = Path.Combine(_dir, "cmyk-adobe.jpg");
        File.WriteAllBytes(path, MinimalJpeg(componentCount: 4, width: 8, height: 4, adobe: true));

        var stream = ImageStreamBuilder.Build(path);

        Assert.False(stream.CanApply);
        Assert.Contains("CMYK", stream.Warning, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------
    //  Raster — amostras cruas + FlateDecode
    // -------------------------------------------------------------------

    [Fact]
    public void Raster_OsCamposDeclaradosCasamComOsBytes()
    {
        var path = WriteOpaquePng("cores.png", width: 3, height: 5, new SKColor(200, 30, 60));

        var stream = ImageStreamBuilder.Build(path);

        Assert.True(stream.CanApply, stream.Warning);
        Assert.Equal("FlateDecode", stream.FilterName);
        Assert.Equal("DeviceRGB", stream.ColorSpace);
        Assert.Equal(3, stream.Width);
        Assert.Equal(5, stream.Height);

        // O contrato: esperado = ceil(Width x Componentes x BPC / 8) x Height.
        // Descomprimir e conferir e o que pega um /Width trocado — declarar
        // "3" para dados de 4 pixels desalinha a imagem sem erro de sintaxe.
        var raw = Inflate(stream.Data);
        Assert.Equal(3 * 3 * 5, raw.Length);

        Assert.Contains("/ColorSpace /DeviceRGB", stream.Dictionary, StringComparison.Ordinal);
        Assert.Contains("/BitsPerComponent 8", stream.Dictionary, StringComparison.Ordinal);
        Assert.Contains("/Filter /FlateDecode", stream.Dictionary, StringComparison.Ordinal);
    }

    [Fact]
    public void Raster_PreservaOsPixels()
    {
        // Vermelho puro: se a ordem dos canais escorregar (B,G,R do buffer do
        // Skia — armadilha de medicao da S11b), a imagem sai azul.
        var path = WriteOpaquePng("vermelho.png", width: 2, height: 2, new SKColor(255, 0, 0));

        var stream = ImageStreamBuilder.Build(path);
        Assert.True(stream.CanApply, stream.Warning);

        var raw = Inflate(stream.Data);
        Assert.Equal(new byte[] { 255, 0, 0 }, raw[..3]);
    }

    [Fact]
    public void Raster_com_alfa_e_recusado()
    {
        var path = WriteTranslucentPng("transparente.png", width: 4, height: 4);

        // PDF nao tem canal alfa numa imagem comum: transparencia exige um
        // SEGUNDO objeto /SMask em tons de cinza. Ignorar o alfa deixa as areas
        // transparentes PRETAS — o sintoma classico de "o logo veio com fundo
        // preto".
        var stream = ImageStreamBuilder.Build(path);

        Assert.False(stream.CanApply);
        Assert.Contains("alfa", stream.Warning, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------
    //  Recusas de entrada
    // -------------------------------------------------------------------

    [Fact]
    public void Arquivo_inexistente_e_recusado()
    {
        var stream = ImageStreamBuilder.Build(Path.Combine(_dir, "nao-existe.png"));

        Assert.False(stream.CanApply);
        Assert.Contains("nao existe", stream.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Arquivo_vazio_e_recusado()
    {
        var path = Path.Combine(_dir, "vazio.png");
        File.WriteAllBytes(path, []);

        var stream = ImageStreamBuilder.Build(path);

        Assert.False(stream.CanApply);
        Assert.Contains("vazio", stream.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Arquivo_que_nao_e_imagem_e_recusado()
    {
        var path = Path.Combine(_dir, "texto.png");
        File.WriteAllText(path, "isto nao e uma imagem");

        var stream = ImageStreamBuilder.Build(path);

        Assert.False(stream.CanApply);
        Assert.False(string.IsNullOrWhiteSpace(stream.Warning));
    }

    // -------------------------------------------------------------------
    //  Apoio — fixtures byte a byte
    // -------------------------------------------------------------------

    /// <summary>
    /// JPEG minimo com um <c>SOF0</c> de <paramref name="componentCount"/>
    /// componentes.
    /// </summary>
    /// <remarks>
    /// <b>Nao e um JPEG decodificavel, e nao precisa ser.</b> A recusa de CMYK e
    /// decidida no cabecalho, antes de decodificar: <c>ImageStreamBuilder</c>
    /// chama <c>JpegHeader.Parse</c> primeiro. Um arquivo com SOI + SOF0 + EOI e
    /// tudo o que essa decisao le.
    /// </remarks>
    private static byte[] MinimalJpeg(int componentCount, int width, int height, bool adobe = false)
    {
        var bytes = new List<byte> { 0xFF, 0xD8 };

        if (adobe)
        {
            // APP14 "Adobe" — 12 bytes de payload: "Adobe" + versao + flags + transform.
            var payload = new List<byte> { (byte)'A', (byte)'d', (byte)'o', (byte)'b', (byte)'e' };
            payload.AddRange(new byte[] { 0x00, 0x64, 0x00, 0x00, 0x00, 0x00, 0x00 });
            bytes.AddRange([0xFF, 0xEE]);
            bytes.AddRange(LengthBytes(payload.Count + 2));
            bytes.AddRange(payload);
        }

        // SOF0: length = 8 + 3 x componentes.
        var sof = new List<byte>();
        sof.Add(8);                                  // precisao
        sof.AddRange(LengthBytes(height));           // altura
        sof.AddRange(LengthBytes(width));            // largura
        sof.Add((byte)componentCount);
        for (var i = 0; i < componentCount; i++)
        {
            sof.AddRange([(byte)(i + 1), 0x11, 0x00]); // id, amostragem, tabela
        }

        bytes.AddRange([0xFF, 0xC0]);
        bytes.AddRange(LengthBytes(sof.Count + 2));
        bytes.AddRange(sof);
        bytes.AddRange([0xFF, 0xD9]);
        return [.. bytes];
    }

    /// <summary>JPEG minimo com um <c>APP1</c> de EXIF declarando <c>Orientation</c>.</summary>
    /// <remarks>
    /// O TIFF e big-endian (<c>MM</c>): <c>00 2A</c> + offset do IFD0 (8), uma
    /// entrada de 12 bytes com a tag <c>0x0112</c> do tipo SHORT, e o valor nos
    /// dois primeiros bytes do campo de valor — ler os quatro traria a tag
    /// seguinte junto.
    /// </remarks>
    private static byte[] JpegWithExifOrientation(int orientation, int width, int height)
    {
        var tiff = new List<byte>
        {
            (byte)'M', (byte)'M',              // big-endian
            0x00, 0x2A,                        // 42
            0x00, 0x00, 0x00, 0x08,            // IFD0 no offset 8
            0x00, 0x01,                        // uma entrada
            0x01, 0x12,                        // tag Orientation
            0x00, 0x03,                        // tipo SHORT
            0x00, 0x00, 0x00, 0x01,            // contagem 1
            (byte)(orientation >> 8), (byte)(orientation & 0xFF), 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,            // proximo IFD: nenhum
        };

        var payload = new List<byte> { (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0x00, 0x00 };
        payload.AddRange(tiff);

        var bytes = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE1 };
        bytes.AddRange(LengthBytes(payload.Count + 2));
        bytes.AddRange(payload);
        bytes.AddRange(MinimalJpeg(componentCount: 3, width, height)[2..]); // sem o SOI
        return [.. bytes];
    }

    private static byte[] LengthBytes(int value) =>
        [(byte)(value >> 8), (byte)(value & 0xFF)];

    private string WriteOpaquePng(string name, int width, int height, SKColor color)
    {
        // Rgb888x + Opaque: o PNG sai SEM canal alfa, e por isso decodifica de
        // volta como opaco. Um Bgra8888 "premul" com todos os alfas em 255 pode
        // voltar como Premul e cair na recusa de alfa sem ser transparente.
        var info = new SKImageInfo(width, height, SKColorType.Rgb888x, SKAlphaType.Opaque);
        using var bitmap = new SKBitmap(info);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                bitmap.SetPixel(x, y, color);
            }
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);

        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private string WriteTranslucentPng(string name, int width, int height)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                bitmap.SetPixel(x, y, new SKColor(0, 0, 0, 0)); // totalmente transparente
            }
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);

        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private static byte[] Inflate(byte[] data)
    {
        using var input = new MemoryStream(data);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        zlib.CopyTo(output);
        return output.ToArray();
    }
}
