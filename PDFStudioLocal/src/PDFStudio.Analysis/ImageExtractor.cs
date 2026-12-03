using PDFStudio.Security;
using System.Buffers.Binary;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace PDFStudio.Analysis;

/// <summary>
/// Plano de extracao de uma imagem: os bytes que serao gravados e o formato.
/// </summary>
/// <remarks>
/// Mesma forma dos planos de edicao (S11/S11b): quem chama decide o que fazer
/// com <see cref="Warning"/>, e a gravacao em si nao revalida. Sem isso, a
/// regra "nao inventar pixel" viveria duplicada na UI e no teste.
/// </remarks>
public sealed record ImageExtractionPlan(
    ImageObject Image,
    bool CanApply,
    string? Warning,
    byte[] Bytes,
    string Format,
    string SuggestedExtension,
    int WidthSamples,
    int HeightSamples)
{
    /// <summary>Nome de arquivo sugerido, derivado do id do objeto.</summary>
    public string SuggestedFileName =>
        $"{Image.Id.Replace('/', '-')}.{SuggestedExtension}";
}

/// <summary>
/// Extrai a imagem de um PDF <b>na resolucao nativa</b>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que isto vive na Analysis e nao no Core.</b> Extrair e <b>ler</b> — a
/// divisao do contrato poe leitura no PdfPig, e o Core nao referencia o PdfPig
/// de proposito. Escrever bytes num arquivo nao torna isto uma edicao: o PDF de
/// origem nao e tocado.
/// </para>
/// <para>
/// <b>Nunca inventa pixel.</b> JPEG sai como os bytes originais
/// (<c>/DCTDecode</c> ja <i>e</i> um JPEG — decodificar e recodificar perderia
/// qualidade); o resto sai como PNG montado pelo proprio PdfPig, nas dimensoes
/// declaradas. E as dimensoes do arquivo gerado sao <b>conferidas contra o
/// modelo</b>: se o leitor entregar algo reamostrado, a extracao e recusada em
/// vez de gravar uma imagem que o usuario nao pediu.
/// </para>
/// </remarks>
public static class ImageExtractor
{
    /// <summary>Filtro de JPEG: os bytes crus do stream ja sao um arquivo JPEG.</summary>
    private const string DctFilter = "DCTDecode";

    /// <summary>JPEG 2000: suportado pelo PDF, mas nao tratado nesta sessao.</summary>
    private const string JpxFilter = "JPXDecode";

    public static ImageExtractionPlan Plan(string pdfPath, ImageObject image)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        ArgumentNullException.ThrowIfNull(image);

        using var input = File.OpenRead(pdfPath);
        using var document = PdfDocument.Open(input, PdfReadOptions.Create());
        return Plan(document, image);
    }

    public static ImageExtractionPlan Plan(PdfDocument document, ImageObject image)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(image);

        // Bloco novo (S14d): os bytes estao no arquivo de origem, nao no PDF.
        // Esta guarda e o que impede extrair A IMAGEM ERRADA: a correlacao abaixo
        // e posicional (`images[image.ImageIndex]`) e o bloco novo nao seta
        // `ImageIndex` — vale o padrao 0, que e a PRIMEIRA imagem da pagina no
        // arquivo. Sem a guarda, um bloco 2x2 numa pagina cuja primeira imagem
        // tambem fosse 2x2 devolveria os bytes dela, com o nome do bloco.
        if (image.IsInserted)
        {
            return Refuse(
                image,
                "o bloco novo ainda nao esta no arquivo — os bytes dele estao na imagem de origem. " +
                "Salve o documento e extraia a imagem ja gravada.");
        }

        if (image.PageIndex < 0 || image.PageIndex >= document.NumberOfPages)
        {
            return Refuse(image, $"pagina {image.PageIndex} nao existe no documento.");
        }

        var page = document.GetPage(image.PageIndex + 1);
        var images = page.GetImages().ToList();

        if (image.ImageIndex < 0 || image.ImageIndex >= images.Count)
        {
            return Refuse(image, "a imagem nao foi encontrada na pagina (o arquivo mudou desde a analise?).");
        }

        var source = images[image.ImageIndex];

        // A ordem da lista e do leitor, nao nossa: conferir as dimensoes antes
        // de usar e o que impede extrair a imagem ERRADA quando a correlacao
        // posicional escorrega.
        if (source.WidthInSamples != image.WidthInSamples
            || source.HeightInSamples != image.HeightInSamples)
        {
            return Refuse(
                image,
                $"a imagem na pagina ({source.WidthInSamples}x{source.HeightInSamples}) " +
                $"nao e a do modelo ({image.WidthInSamples}x{image.HeightInSamples}).");
        }

        if (image.Filters.Any(f => string.Equals(f, JpxFilter, StringComparison.OrdinalIgnoreCase)))
        {
            return Refuse(image, "JPEG 2000 (/JPXDecode) nao e extraido nesta versao.");
        }

        var isJpeg = image.Filters.Any(f => string.Equals(f, DctFilter, StringComparison.OrdinalIgnoreCase));
        return isJpeg ? PlanJpeg(image, source) : PlanPng(image, source);
    }

    /// <summary>
    /// Grava os bytes do plano no caminho informado.
    /// </summary>
    /// <remarks>
    /// Quando o caminho nao tem extensao, ela e acrescentada conforme o formato
    /// real — o usuario que digitar "logo" recebe <c>logo.jpg</c>, e nao um
    /// arquivo sem extensao que o visualizador nao abre.
    /// </remarks>
    public static string Write(ImageExtractionPlan plan, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        if (!plan.CanApply)
        {
            throw new InvalidOperationException(plan.Warning ?? "A extracao foi recusada.");
        }

        var path = Path.HasExtension(outputPath)
            ? outputPath
            : outputPath + "." + plan.SuggestedExtension;

        File.WriteAllBytes(path, plan.Bytes);
        return path;
    }

    private static ImageExtractionPlan PlanJpeg(ImageObject image, IPdfImage source)
    {
        // Os bytes crus do stream SAO o arquivo JPEG. Decodificar e recodificar
        // perderia qualidade a cada extracao, e "nunca inventar pixel" proibe.
        var bytes = source.RawMemory.ToArray();
        var header = JpegHeader.Parse(bytes);

        if (!header.IsValid)
        {
            return Refuse(image, "o stream declarado como /DCTDecode nao e um JPEG legivel.");
        }

        if (header.Width != image.WidthInSamples || header.Height != image.HeightInSamples)
        {
            return Refuse(
                image,
                $"o JPEG tem {header.Width}x{header.Height} e o modelo declara " +
                $"{image.WidthInSamples}x{image.HeightInSamples}.");
        }

        return new ImageExtractionPlan(
            image,
            CanApply: true,
            Warning: null,
            Bytes: bytes,
            Format: "jpeg",
            SuggestedExtension: "jpg",
            WidthSamples: header.Width,
            HeightSamples: header.Height);
    }

    private static ImageExtractionPlan PlanPng(ImageObject image, IPdfImage source)
    {
        if (!source.TryGetPng(out var png) || png.Length == 0)
        {
            return Refuse(
                image,
                $"o leitor nao conseguiu montar um PNG desta imagem " +
                $"(filtros: {Describe(image.Filters)}).");
        }

        if (!TryReadPngSize(png, out var width, out var height))
        {
            return Refuse(image, "o PNG gerado nao tem cabecalho legivel.");
        }

        if (width != image.WidthInSamples || height != image.HeightInSamples)
        {
            return Refuse(
                image,
                $"o leitor entregou {width}x{height} para uma imagem de " +
                $"{image.WidthInSamples}x{image.HeightInSamples}: extrair assim inventaria pixel.");
        }

        return new ImageExtractionPlan(
            image,
            CanApply: true,
            Warning: null,
            Bytes: png,
            Format: "png",
            SuggestedExtension: "png",
            WidthSamples: width,
            HeightSamples: height);
    }

    /// <summary>
    /// Le largura e altura do <c>IHDR</c> de um PNG.
    /// </summary>
    /// <remarks>
    /// Assinatura de 8 bytes, depois o bloco <c>IHDR</c>: tamanho (4, sempre 13),
    /// tipo (4, "IHDR"), largura (4), altura (4). Ler os dois numeros direto do
    /// arquivo gerado e o que prova a resolucao nativa sem depender do leitor.
    /// </remarks>
    private static bool TryReadPngSize(byte[] png, out int width, out int height)
    {
        width = 0;
        height = 0;

        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        if (png.Length < 24 || !png.AsSpan(0, 8).SequenceEqual(signature))
        {
            return false;
        }

        if (png[12] != 'I' || png[13] != 'H' || png[14] != 'D' || png[15] != 'R')
        {
            return false;
        }

        width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16));
        height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20));
        return width > 0 && height > 0;
    }

    private static string Describe(IReadOnlyList<string> filters) =>
        filters.Count == 0 ? "nenhum" : string.Join("+", filters);

    private static ImageExtractionPlan Refuse(ImageObject image, string reason) => new(
        image,
        CanApply: false,
        Warning: $"Nao foi possivel extrair {image.Id}: {reason}",
        Bytes: [],
        Format: string.Empty,
        SuggestedExtension: string.Empty,
        WidthSamples: image.WidthInSamples,
        HeightSamples: image.HeightInSamples);
}
