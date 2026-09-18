using PDFStudio.Analysis;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;

namespace PDFStudio.Tests.Unit.Analysis;

/// <summary>
/// S14b — extracao de imagem na resolucao nativa.
/// </summary>
/// <remarks>
/// <para>
/// <b>O corpus nao tem JPEG.</b> As tres imagens do corpus sao sinteticas e
/// <b>sem filtro</b> (bytes crus); nenhum PDF real do corpus tem imagem. O
/// caminho <c>/DCTDecode</c> — que e o caso real de "trocar o logo" — e
/// exercitado com um JPEG gerado dentro do teste e embutido num PDF montado
/// aqui. Isso <b>nao</b> substitui corpus real: a lacuna esta registrada em
/// <c>PENDENCIAS.md</c>.
/// </para>
/// <para>
/// <b>Guarda de vacuidade.</b> Todo teste confere que a imagem existe e que o
/// arquivo gerado tem conteudo — um PNG em branco passaria num teste que so
/// olhasse o tamanho.
/// </para>
/// </remarks>
public sealed class ImageExtractionTests : IDisposable
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private const string MixedFile = "hard-15-misto-imagem-texto.pdf";

    private readonly string _dir = Directory.CreateTempSubdirectory("s14b-extract-").FullName;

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
    //  Corpus (raw / sem filtro)
    // -------------------------------------------------------------------

    [Theory]
    [InlineData("hard-08-imagens-inline-xobject.pdf", 2, 2)]
    [InlineData("hard-11-scan-com-camada-ocr.pdf", 8, 8)]
    [InlineData("hard-15-misto-imagem-texto.pdf", 4, 4)]
    public void Extrai_no_tamanho_nativo_do_XObject(string file, int width, int height)
    {
        var image = SingleImage(file);

        var plan = ImageExtractor.Plan(AnalysisTestSupport.CorpusPath(file), image);

        Assert.True(plan.CanApply, plan.Warning);
        Assert.Equal("png", plan.Format);
        Assert.Equal(width, plan.WidthSamples);
        Assert.Equal(height, plan.HeightSamples);

        // O arquivo gerado tem de declarar as MESMAS dimensoes do modelo: e o
        // que prova "resolucao nativa, sem inventar pixel".
        var path = ImageExtractor.Write(plan, Path.Combine(_dir, "saida.png"));
        Assert.Equal(width, ReadPngWidth(path));
        Assert.Equal(height, ReadPngHeight(path));
    }

    [Fact]
    public void O_PNG_extraido_tem_os_pixels_da_imagem_original()
    {
        // hard-08: XObject RGB 2x2 com vermelho, verde, azul e branco. Sem esta
        // assercao, um PNG em branco do tamanho certo passaria.
        const string file = "hard-08-imagens-inline-xobject.pdf";
        var image = SingleImage(file);
        var plan = ImageExtractor.Plan(AnalysisTestSupport.CorpusPath(file), image);
        Assert.True(plan.CanApply, plan.Warning);

        var path = ImageExtractor.Write(plan, Path.Combine(_dir, "cores.png"));
        using var bitmap = SKBitmap.Decode(path);

        Assert.NotNull(bitmap);
        Assert.Equal(2, bitmap.Width);
        Assert.Equal(2, bitmap.Height);

        // Amostra do stream: linha 0 = vermelho, verde; linha 1 = azul, branco.
        // O PDF guarda a primeira amostra no canto SUPERIOR esquerdo, entao a
        // linha 0 do PNG e a linha 0 do stream (sem inversao).
        var cores = new[]
        {
            bitmap.GetPixel(0, 0), bitmap.GetPixel(1, 0),
            bitmap.GetPixel(0, 1), bitmap.GetPixel(1, 1),
        };

        Assert.Contains(cores, c => c.Red > 200 && c.Green < 60 && c.Blue < 60);
        Assert.Contains(cores, c => c.Green > 200 && c.Red < 60 && c.Blue < 60);
        Assert.Contains(cores, c => c.Blue > 200 && c.Red < 60 && c.Green < 60);
        Assert.Contains(cores, c => c.Red > 200 && c.Green > 200 && c.Blue > 200);
    }

    [Fact]
    public void Extrai_tambem_a_imagem_inline()
    {
        var image = AnalysisTestSupport.Analyze("hard-08-imagens-inline-xobject.pdf")
            .Pages[0].ImageObjects.Single(i => i.IsInline);

        var plan = ImageExtractor.Plan(AnalysisTestSupport.CorpusPath("hard-08-imagens-inline-xobject.pdf"), image);

        // Extrair inline e leitura pura: nao ha objeto a redefinir, mas os
        // bytes existem e nao ha razao para recusar.
        Assert.True(plan.CanApply, plan.Warning);
        Assert.Equal(2, plan.WidthSamples);
        Assert.Equal(2, plan.HeightSamples);
    }

    // -------------------------------------------------------------------
    //  JPEG (/DCTDecode) — sintetico, porque o corpus nao tem
    // -------------------------------------------------------------------

    [Fact]
    public void JPEG_sai_byte_a_byte_como_entrou()
    {
        var jpeg = SyntheticPdf.MakeJpeg(width: 8, height: 4);
        var pdf = Path.Combine(_dir, "com-jpeg.pdf");
        File.WriteAllBytes(
            pdf,
            SyntheticPdf.Build(
                jpeg, SyntheticPdf.JpegDict(8, 4), SyntheticPdf.DefaultPageContent));

        var image = new PdfAnalyzer().Analyze(pdf).Pages[0].ImageObjects.Single();

        Assert.Equal(8, image.WidthInSamples);
        Assert.Equal(4, image.HeightInSamples);
        Assert.Contains("DCTDecode", image.Filters);

        var plan = ImageExtractor.Plan(pdf, image);
        Assert.True(plan.CanApply, plan.Warning);
        Assert.Equal("jpeg", plan.Format);
        Assert.Equal("jpg", plan.SuggestedExtension);

        // Decodificar e recodificar perderia qualidade a cada extracao. Os bytes
        // tem de ser EXATAMENTE os que estavam no PDF.
        Assert.Equal(jpeg, plan.Bytes);

        var path = ImageExtractor.Write(plan, Path.Combine(_dir, "logo"));
        Assert.EndsWith(".jpg", path, StringComparison.Ordinal);
        Assert.Equal(jpeg, File.ReadAllBytes(path));
    }

    [Fact]
    public void JPEG_declarado_com_outra_dimensao_e_recusado()
    {
        var jpeg = SyntheticPdf.MakeJpeg(width: 8, height: 4);
        var pdf = Path.Combine(_dir, "mentiroso.pdf");

        // O dicionario diz 16x4 mas o JPEG tem 8x4: o leitor acredita no
        // dicionario e o modelo sai errado. A extracao tem de conferir contra o
        // cabecalho do proprio JPEG e recusar.
        File.WriteAllBytes(
            pdf,
            SyntheticPdf.Build(
                jpeg, SyntheticPdf.JpegDict(16, 4), SyntheticPdf.DefaultPageContent));

        var image = new PdfAnalyzer().Analyze(pdf).Pages[0].ImageObjects.Single();
        var plan = ImageExtractor.Plan(pdf, image);

        Assert.False(plan.CanApply);
        Assert.Contains("JPEG tem 8x4", plan.Warning, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------
    //  Recusas
    // -------------------------------------------------------------------

    [Fact]
    public void Imagem_que_nao_esta_mais_no_arquivo_e_recusada()
    {
        var image = SingleImage("hard-15-misto-imagem-texto.pdf");

        // ImageIndex fora da lista: o arquivo mudou desde a analise.
        var fantasma = ImageVariants.With(image, imageIndex: 7);
        var plan = ImageExtractor.Plan(AnalysisTestSupport.CorpusPath(MixedFile), fantasma);

        Assert.False(plan.CanApply);
        Assert.Contains("nao foi encontrada", plan.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Imagem_com_dimensao_divergente_do_modelo_e_recusada()
    {
        var image = SingleImage("hard-15-misto-imagem-texto.pdf");

        // Dimensoes que nao batem com a imagem da posicao: a correlacao
        // escorregou e extrair gravaria a imagem ERRADA.
        var trocada = ImageVariants.With(image, widthInSamples: 99);
        var plan = ImageExtractor.Plan(AnalysisTestSupport.CorpusPath(MixedFile), trocada);

        Assert.False(plan.CanApply);
        Assert.Contains("nao e a do modelo", plan.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Gravar_um_plano_recusado_lanca()
    {
        var image = SingleImage("hard-15-misto-imagem-texto.pdf");
        var plan = ImageExtractor.Plan(
            AnalysisTestSupport.CorpusPath(MixedFile), ImageVariants.With(image, imageIndex: 7));

        Assert.False(plan.CanApply);
        Assert.Throws<InvalidOperationException>(
            () => ImageExtractor.Write(plan, Path.Combine(_dir, "nada.png")));
    }

    [Fact]
    public void Pagina_inexistente_e_recusada()
    {
        var image = SingleImage("hard-15-misto-imagem-texto.pdf");
        var plan = ImageExtractor.Plan(
            AnalysisTestSupport.CorpusPath(MixedFile), ImageVariants.With(image, pageIndex: 9));

        Assert.False(plan.CanApply);
        Assert.Contains("nao existe", plan.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public void O_nome_sugerido_nao_tem_barra()
    {
        var image = SingleImage("hard-15-misto-imagem-texto.pdf");
        var plan = ImageExtractor.Plan(AnalysisTestSupport.CorpusPath(MixedFile), image);

        // "p0/i0" viraria um diretorio no disco.
        Assert.DoesNotContain('/', plan.SuggestedFileName);
        Assert.EndsWith(".png", plan.SuggestedFileName, StringComparison.Ordinal);
    }

    /// <summary>
    /// Um <b>bloco novo</b> é recusado <b>antes</b> de a correlação posicional
    /// acontecer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>O pior caso, montado de propósito.</b>
    /// <see cref="ImageObject.ImageIndex"/> de um bloco novo vale o padrão
    /// <c>0</c> — que é <i>a primeira imagem da página no arquivo</i> — e aqui as
    /// dimensões do bloco são as da imagem real. Sem a guarda, a extração
    /// acharia <c>images[0]</c>, conferiria as dimensões, elas bateriam, e os
    /// bytes da imagem do arquivo sairiam com o nome do bloco. Nada acusaria
    /// erro: é o defeito que a guarda existe para impedir.
    /// </para>
    /// <para>
    /// <b>Controle positivo na mesma página e no mesmo arquivo.</b> A imagem de
    /// verdade continua extraível — sem esta metade, um extrator quebrado
    /// passaria no teste de recusa.
    /// </para>
    /// </remarks>
    [Fact]
    public void Bloco_novo_e_recusado_antes_de_correlacionar_pelo_ImageIndex()
    {
        var image = SingleImage(MixedFile);

        var bloco = new ImageObject
        {
            Id = "p0/img1",
            PageIndex = 0,
            IsInserted = true,
            ImageIndex = 0,
            BoundingBox = image.BoundingBox,
            SourceFilePath = "origem.png",
            WidthInSamples = image.WidthInSamples,
            HeightInSamples = image.HeightInSamples,
            BitsPerComponent = 8,
            ColorSpace = "DeviceRGB",
        };

        // A armadilha esta armada: o indice aponta para a imagem do arquivo e as
        // dimensoes batem.
        Assert.Equal(0, bloco.ImageIndex);
        Assert.Equal(image.WidthInSamples, bloco.WidthInSamples);

        var recusado = ImageExtractor.Plan(AnalysisTestSupport.CorpusPath(MixedFile), bloco);

        Assert.False(recusado.CanApply);
        Assert.Contains("bloco novo", recusado.Warning, StringComparison.Ordinal);
        Assert.Empty(recusado.Bytes);

        var aceito = ImageExtractor.Plan(AnalysisTestSupport.CorpusPath(MixedFile), image);
        Assert.True(aceito.CanApply, aceito.Warning);
    }

    // -------------------------------------------------------------------
    //  Apoio
    // -------------------------------------------------------------------

    private static ImageObject SingleImage(string file)
    {
        var images = AnalysisTestSupport.Analyze(file).Pages[0].ImageObjects;
        Assert.True(images.Count > 0, $"{file} nao tem imagem.");
        return images[0];
    }

    private static int ReadPngWidth(string path)
    {
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(PngSignature, bytes.AsSpan(0, 8).ToArray());
        return (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
    }

    private static int ReadPngHeight(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
    }
}
