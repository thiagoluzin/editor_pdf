using SkiaSharp;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Merge;

/// <summary>
/// Quais formatos de imagem o SkiaSharp desta versão decodifica.
/// </summary>
/// <remarks>
/// <para>
/// A tela CRIAR PDF promete aceitar JPG/PNG/WEBP/TIFF/BMP. Prometer e
/// entregar "arquivo corrompido" para um formato que a biblioteca nem lê é o
/// tipo de erro que só aparece na mão do usuário — por isso a promessa é
/// verificada aqui, e não presumida.
/// </para>
/// <para>
/// <b>Medido em 2026-09-16:</b> PNG, JPEG e WEBP decodificam.
/// <b>TIFF não</b> (<c>SKCodec.Create</c> devolve null). O TIFF continua na
/// lista de extensões aceitas, mas falha com o motivo específico
/// (<c>ExplainUnsupported</c>) em vez de "corrompido". Se uma atualização do
/// SkiaSharp passar a decodificar TIFF, este teste avisa — e aí o motivo
/// específico vira mentira e precisa sair.
/// </para>
/// </remarks>
public class S16ProbeTests(ITestOutputHelper output)
{
    [Fact]
    public void Formatos_suportados_decodificam_e_os_nao_suportados_falham()
    {
        var png = Abrir("PNG opaco", S16Fixtures.SolidPng(64, 64, SKColors.Red));
        var transparente = Abrir("PNG transparente", S16Fixtures.TransparentPng(64, 64));
        var jpeg = Abrir("JPEG", S16Fixtures.Jpeg(64, 64, SKColors.Green));
        var exif = Abrir("JPEG + EXIF 6", S16Fixtures.JpegWithExif(6, 64, 32));
        var webp = Abrir("WEBP", Codificar(SKEncodedImageFormat.Webp));
        var tiff = Abrir("TIFF 3 paginas", S16Fixtures.MultiPageTiff(3, 64, 64));

        Assert.True(png is not null, "PNG deveria decodificar");
        Assert.True(transparente is not null, "PNG transparente deveria decodificar");
        Assert.True(jpeg is not null, "JPEG deveria decodificar");
        Assert.True(exif is not null, "JPEG com EXIF deveria decodificar");
        Assert.True(webp is not null, "WEBP deveria decodificar");

        // A orientação tem de chegar ao codec: é o que faz a foto de celular
        // não sair deitada.
        Assert.Equal(SKEncodedOrigin.RightTop, exif!.EncodedOrigin);

        // Limitacao medida, nao presumida.
        Assert.Null(tiff);
    }

    private SKCodec? Abrir(string nome, byte[]? bytes)
    {
        if (bytes is null)
        {
            output.WriteLine($"{nome,-20} -> NAO FOI POSSIVEL GERAR (encode nao suportado)");
            return null;
        }

        // Sem `using`: o codec é devolvido vivo para o teste inspecionar.
        var codec = SKCodec.Create(new MemoryStream(bytes, writable: false));
        output.WriteLine(codec is null
            ? $"{nome,-20} -> SKCodec.Create devolveu null ({bytes.Length} bytes)"
            : $"{nome,-20} -> OK {codec.Info.Width}x{codec.Info.Height} " +
              $"quadros={codec.FrameCount} alfa={codec.Info.AlphaType} origem={codec.EncodedOrigin}");

        return codec;
    }

    private static byte[]? Codificar(SKEncodedImageFormat formato)
    {
        var info = new SKImageInfo(64, 64, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var bitmap = new SKBitmap(info);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Blue);
        canvas.Flush();

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(formato, 90);
        return data?.ToArray();
    }
}
