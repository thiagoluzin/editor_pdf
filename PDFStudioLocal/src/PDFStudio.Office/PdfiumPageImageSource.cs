using PDFStudio.Rendering;
using SkiaSharp;

namespace PDFStudio.Office;

/// <summary>
/// Fonte de imagem de pagina para o modo Fidelidade: rasteriza pelo PDFium
/// (<see cref="PDFStudio.Rendering"/>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Esta e a fiacao que impede o modo Fidelidade de ser codigo morto.</b> O
/// <see cref="WordExporter"/> so conhece <see cref="IPageImageSource"/>; sem uma
/// implementacao de verdade, o modo Fidelidade existiria no papel e cairia
/// sempre no aviso "nao ha fonte de render ligada". Aqui o PDFium entra, e entra
/// <b>neste</b> projeto — nao no motor de layout — para que a leitura continue
/// testavel sem DLL nativa.
/// </para>
/// <para>
/// <b>Compor sobre branco nao e opcional.</b> O PDFium entrega BGRA com alfa; um
/// PNG transparente posto no Word aparece com o fundo do documento por baixo, e
/// o que era uma folha escaneada vira um borrao. O mesmo cuidado que o
/// <c>PageImageExporter</c> ja toma (S03).
/// </para>
/// <para>
/// <b>O tamanho declarado vem de <see cref="IPdfDocument.GetPageSize"/></b>, que
/// ja traz a rotacao aplicada — e e o tamanho do bitmap. Tirar a largura do
/// bitmap renderizado daria o mesmo numero com mais codigo; tirar do
/// <c>/MediaBox</c> daria o numero <b>errado</b> numa pagina com <c>/Rotate</c>.
/// </para>
/// <para>
/// <b>A falha nao e engolida.</b> <see cref="TryGetPageImage"/> devolve
/// <see langword="false"/> porque a interface nao tem canal de erro, mas o
/// motivo fica em <see cref="LastError"/> — o chamador que quiser relatar a
/// causa le dali, em vez de escrever "falhou" e perder a informacao.
/// </para>
/// </remarks>
public sealed class PdfiumPageImageSource : IPageImageSource
{
    /// <summary>Resolucao padrao: 150 dpi.</summary>
    /// <remarks>
    /// <b>150 e o ponto de equilibrio, nao um numero redondo.</b> A pagina de
    /// fundo e imagem <b>de leitura</b>: 96 dpi deixa o texto fino serrilhado em
    /// zoom, e 300 dpi multiplica o DOCX por ~4 sem ganho visivel na tela. A
    /// pagina A4 a 150 dpi da ~1240x1754 px, que e o que o Word exibe em 100 %.
    /// </remarks>
    public const int DefaultDpi = 150;

    private readonly IPdfDocument _document;
    private readonly int _dpi;

    /// <param name="document">Documento ja aberto pelo PDFium (o dono e quem chama).</param>
    /// <param name="dpi">Resolucao do fundo de pagina.</param>
    public PdfiumPageImageSource(IPdfDocument document, int dpi = DefaultDpi)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dpi);

        _document = document;
        _dpi = dpi;
    }

    /// <summary>Motivo da ultima falha, quando <see cref="TryGetPageImage"/> devolveu falso.</summary>
    public string? LastError { get; private set; }

    /// <inheritdoc />
    public bool TryGetPageImage(int pageIndex, out LayoutPageImage image)
    {
        image = null!;
        LastError = null;

        if (pageIndex < 0 || pageIndex >= _document.PageCount)
        {
            LastError = $"pagina {pageIndex + 1} nao existe no documento (total: {_document.PageCount}).";
            return false;
        }

        try
        {
            var scale = _dpi / PageImageExporter.PointsPerInch;
            using var rendered = _document.RenderPage(pageIndex, scale);

            if (rendered is null || rendered.Width <= 0 || rendered.Height <= 0)
            {
                LastError = $"o render da pagina {pageIndex + 1} nao devolveu imagem.";
                return false;
            }

            var size = _document.GetPageSize(pageIndex);
            image = new LayoutPageImage(Encode(rendered), size.Width, size.Height);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Render nativo falha por muitos motivos (fonte quebrada, imagem
            // corrompida, memoria). Nenhum deles justifica abortar o DOCX
            // inteiro: a pagina cai para texto e o relatorio diz o porque.
            LastError = $"falha ao rasterizar a pagina {pageIndex + 1}: {ex.Message}";
            return false;
        }
    }

    /// <summary>PNG opaco da pagina renderizada.</summary>
    private static byte[] Encode(SKBitmap rendered)
    {
        if (rendered.AlphaType == SKAlphaType.Opaque)
        {
            using var direct = rendered.Encode(SKEncodedImageFormat.Png, 100)
                ?? throw new IOException("nao foi possivel codificar a pagina em PNG.");

            return direct.ToArray();
        }

        var info = new SKImageInfo(rendered.Width, rendered.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var opaque = new SKBitmap(info);
        using var canvas = new SKCanvas(opaque);

        canvas.Clear(SKColors.White);

        // 1:1, sem reamostragem: o destino tem exatamente o tamanho do render.
        canvas.DrawBitmap(rendered, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
        canvas.Flush();

        using var data = opaque.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new IOException("nao foi possivel codificar a pagina em PNG.");

        return data.ToArray();
    }
}
