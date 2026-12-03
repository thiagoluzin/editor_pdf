using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Analysis;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S14b — <b>bloco de imagem novo</b>: o comando, o plano e a gravacao que faz a
/// imagem aparecer no PDF.
/// </summary>
/// <remarks>
/// <para>
/// <b>A promessa central do DoD esta aqui:</b> "inserir imagem em pagina sem
/// imagem funciona e nao altera o texto existente". Isso nao se prova lendo o
/// texto de volta — prova-se comparando <b>os bytes do content stream
/// original</b> antes e depois e o <b>prefixo do arquivo</b> com o original. Um
/// writer que reescrevesse a pagina inteira passaria na leitura do texto e
/// falharia aqui.
/// </para>
/// <para>
/// <b>A medicao de tinta usa pagina em branco.</b> "A imagem apareceu na caixa"
/// so e conclusivo se nada mais na pagina puder cair dentro da sonda — num
/// arquivo do corpus ha texto e vetores em posicao desconhecida, e um vermelho
/// medido dentro da caixa poderia vir deles. Nenhum PDF do corpus tem pagina
/// realmente sem conteudo, entao ela e montada em <c>SyntheticPdf</c>.
/// </para>
/// <para>
/// <b>Nunca usar <c>AnalysisTestSupport.Analyze</c> no que muta.</b> Ele devolve
/// um modelo do cache compartilhado, e o xUnit roda classes em paralelo.
/// </para>
/// </remarks>
public sealed class ImageInsertionTests : IDisposable
{
    private const string CorpusFile = "sample-01-texto-1pagina.pdf";

    /// <summary>Caixa desenhada dentro da pagina em branco (400x600 pt).</summary>
    private static readonly ModelBounds Box = new(100, 200, 120, 80);

    private static readonly SKColor Red = new(255, 0, 0);

    private readonly string _dir = Directory.CreateTempSubdirectory("s14b-insert-").FullName;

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

    // ======================================== A. o comando ----

    [Fact]
    public void Execute_adiciona_o_bloco_a_pagina()
    {
        var (page, _) = BlankPage();
        var origem = Logo();
        var cmd = new InsertImageCommand(page, Box, origem);

        cmd.Execute();

        var bloco = Assert.Single(page.InsertedImageObjects);
        Assert.Same(cmd.Block, bloco);
        Assert.True(bloco.IsInserted);
        Assert.Equal(Box, bloco.BoundingBox);
        Assert.Equal(origem, bloco.SourceFilePath);
    }

    [Fact]
    public void Undo_remove_o_bloco()
    {
        var (page, _) = BlankPage();
        var cmd = new InsertImageCommand(page, Box, Logo());

        cmd.Execute();
        cmd.Undo();

        Assert.Empty(page.InsertedImageObjects);
    }

    [Fact]
    public void Par_execute_undo_mantem_a_identidade_do_bloco()
    {
        var (page, _) = BlankPage();
        var cmd = new InsertImageCommand(page, Box, Logo());

        cmd.Execute();
        var referencia = page.InsertedImageObjects.Single();

        cmd.Undo();
        cmd.Execute();

        // O bloco NAO e recriado: a identidade sobrevive ao desfazer/refazer.
        // Recriar um bloco equivalente perderia qualquer arrasto que o usuario
        // tivesse feito depois — foi a escolha que a S11b documentou.
        Assert.Same(referencia, page.InsertedImageObjects.Single());
    }

    [Fact]
    public void Inserir_nao_mexe_no_texto_nem_nas_imagens_do_arquivo()
    {
        var model = new PdfAnalyzer().Analyze(AnalysisTestSupport.CorpusPath(CorpusFile));
        var page = model.Pages[0];

        var textoAntes = page.TextObjects.ToArray();
        Assert.True(textoAntes.Length > 0, "o arquivo do corpus precisa ter texto para a guarda valer");

        new InsertImageCommand(page, Box, WriteSolidPng("caixa.png", 40, 30, Red)).Execute();

        // O bloco novo entra numa lista SEPARADA: o texto do arquivo continua
        // exatamente o mesmo, objeto por objeto.
        Assert.Equal(textoAntes.Length, page.TextObjects.Count);
        for (var i = 0; i < textoAntes.Length; i++)
        {
            Assert.Same(textoAntes[i], page.TextObjects[i]);
        }

        Assert.Empty(page.ImageObjects);
    }

    [Fact]
    public void O_bloco_novo_tem_as_dimensoes_da_origem()
    {
        var (page, _) = BlankPage();
        var png = WriteSolidPng("medida.png", 40, 30, Red);

        var cmd = new InsertImageCommand(page, Box, png);

        // As dimensoes saem de decodificar o arquivo, nao da caixa: e o que
        // permite o aviso de resolucao baixa e o que o inspetor mostra.
        Assert.Equal(40, cmd.Block.WidthInSamples);
        Assert.Equal(30, cmd.Block.HeightInSamples);

        // 40 amostras em 120 pt = 24 dpi no eixo X; 30 em 80 pt = 27 no eixo Y.
        Assert.Equal(40 * 72.0 / 120.0, cmd.Block.EffectiveDpi, 6);
    }

    [Fact]
    public void A_gravacao_gera_um_plano_de_insercao()
    {
        var (page, _) = BlankPage();
        var cmd = new InsertImageCommand(page, Box, Logo());
        cmd.Execute();

        var plans = EditPlanBuilder.CollectDirtyPlans([page], new TextEngine());

        var plano = Assert.Single(plans);
        Assert.NotNull(plano.Image);
        Assert.Equal(ImageEditKind.Insert, plano.Image!.Kind);
        Assert.True(plano.Image.CanApply, plano.Image.Warning);
        Assert.NotNull(plano.Image.Stream);
        Assert.Same(cmd.Block, plano.Image.Image);
    }

    [Fact]
    public void Antes_de_inserir_nao_ha_plano_nenhum()
    {
        var (page, _) = BlankPage();

        // Guarda de vacuidade do teste acima: o plano so aparece por causa da
        // insercao. Sem isto, um plano vindo de outro lugar faria o
        // Assert.Single passar pelo motivo errado.
        Assert.Empty(EditPlanBuilder.CollectDirtyPlans([page], new TextEngine()));
    }

    // ======================================== B. avisos e recusas ----

    [Fact]
    public void Resolucao_baixa_gera_aviso()
    {
        var (page, _) = BlankPage();
        var cmd = new InsertImageCommand(page, Box, WriteSolidPng("minuscula.png", 4, 4, Red));

        // 4 amostras em 120 pt = 2,4 dpi: vai aparecer borrada, e o usuario tem
        // de saber ANTES de aplicar — "ficou borrado depois de salvar" nao
        // aponta sozinho para a resolucao.
        Assert.NotNull(cmd.Warning);
        Assert.Contains("dpi", cmd.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Imagem_com_amostras_de_sobra_nao_gera_aviso()
    {
        var (page, _) = BlankPage();
        var cmd = new InsertImageCommand(page, Box, WriteSolidPng("grande.png", 400, 400, Red));

        // 400 amostras em 120 pt = 240 dpi: ha amostra de sobra. Um aviso aqui
        // seria ruido, e ruido ensina o usuario a ignorar o aviso.
        Assert.Null(cmd.Warning);
    }

    [Fact]
    public void Arquivo_inexistente_e_recusado()
    {
        var (page, _) = BlankPage();

        var ex = Assert.Throws<InvalidOperationException>(
            () => new InsertImageCommand(page, Box, Path.Combine(_dir, "nao-existe.png")));

        Assert.Contains("nao existe", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Caixa_sem_area_e_recusada()
    {
        var (page, _) = BlankPage();

        var ex = Assert.Throws<InvalidOperationException>(
            () => new InsertImageCommand(page, new ModelBounds(10, 10, 0, 50), Logo()));

        Assert.Contains("nao tem area", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Imagem_com_alfa_preserva_o_fundo_e_compoe_os_pixels_ao_reabrir()
    {
        var (page, pdfPath) = BlankPage();
        var path = Path.Combine(_dir, "transparente.png");

        var info = new SKImageInfo(4, 4, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using (var bitmap = new SKBitmap(info))
        {
            bitmap.Erase(SKColors.Transparent);
            for (int y = 0; y < bitmap.Height; y++)
            {
                bitmap.SetPixel(1, y, new SKColor(255, 0, 0, 128));
                bitmap.SetPixel(2, y, SKColors.Red);
            }
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, data.ToArray());
        }

        new InsertImageCommand(page, Box, WriteSolidPng("fundo.png", 4, 4, SKColors.Blue)).Execute();
        new InsertImageCommand(page, Box, path).Execute();
        var plans = EditPlanBuilder.CollectDirtyPlans([page], new TextEngine());
        new IncrementalPatchWriter().Apply(pdfPath, pdfPath, plans);
        using var reopened = new PDFStudio.Rendering.PdfiumDocumentService().Open(pdfPath);
        using var rendered = reopened.RenderPage(0, 1);
        int row = rendered.Height - (int)(Box.Bottom + Box.Height / 2);
        Assert.Equal(SKColors.Blue, rendered.GetPixel(115, row));
        var blend = rendered.GetPixel(145, row);
        Assert.InRange(blend.Red, (byte)126, (byte)130);
        Assert.InRange(blend.Blue, (byte)125, (byte)129);
        Assert.Equal((byte)0, blend.Green);
        Assert.Equal(SKColors.Red, rendered.GetPixel(175, row));
    }

    // ======================================== C. a gravacao ----

    [Fact]
    public void Writer_Insercao_NaoTocaNoConteudoOriginalDoArquivo()
    {
        var original = AnalysisTestSupport.CorpusPath(CorpusFile);
        var before = AnalysisTestSupport.DecodePageContentStream(CorpusFile, 0);

        var temp = Path.Combine(_dir, "com-imagem.pdf");
        File.Copy(original, temp, overwrite: true);

        var model = new PdfAnalyzer().Analyze(temp);
        var page = model.Pages[0];
        var cmd = new InsertImageCommand(page, Box, WriteSolidPng("logo.png", 40, 30, Red));
        cmd.Execute();

        var plans = EditPlanBuilder.CollectDirtyPlans(model.Pages, new TextEngine());
        Assert.True(plans.Count > 0, "nenhum plano foi gerado: a gravacao nao teria o que escrever.");

        new IncrementalPatchWriter().Apply(temp, temp, plans);

        // 1. A regra de ouro: o original e prefixo byte-identico do salvo.
        var originalBytes = File.ReadAllBytes(original);
        var savedBytes = File.ReadAllBytes(temp);
        Assert.True(savedBytes.Length > originalBytes.Length, "o writer nao anexou nada");
        Assert.True(
            savedBytes.AsSpan(0, originalBytes.Length).SequenceEqual(originalBytes),
            "o prefixo do salvo nao e byte-identico ao original");

        // 2. O conteudo original da pagina esta intacto, byte a byte. E o DoD
        //    "nao altera o texto existente": um writer que reescrevesse o stream
        //    passaria na leitura do texto e falharia aqui.
        var after = AnalysisTestSupport.DecodePageContentStreamFromPath(temp, 0, streamIndex: 0);
        Assert.Equal(before, after);

        // 3. O bloco novo esta num stream PROPRIO, anexado depois do original.
        var inserted = AnalysisTestSupport.DecodePageContentStreamFromPath(temp, 0, streamIndex: 1);
        var desenho = System.Text.Encoding.Latin1.GetString(inserted);
        Assert.Contains("cm", desenho, StringComparison.Ordinal);
        Assert.Contains(" Do", desenho, StringComparison.Ordinal);
        Assert.Contains("/PSI", desenho, StringComparison.Ordinal);

        // 4. O texto do arquivo continua legivel para o leitor, e igual ao de
        //    antes. Comparar com o texto lido do ORIGINAL evita fixar o
        //    conteudo do corpus neste teste — o corpus pode ser regerado.
        using (var antes = PdfDocument.Open(original))
        {
            var textoOriginal = antes.GetPage(1).Text;
            Assert.False(string.IsNullOrWhiteSpace(textoOriginal), "o arquivo precisa ter texto extraivel");

            using var depois = PdfDocument.Open(temp);
            Assert.Equal(model.Pages.Count, depois.NumberOfPages);
            Assert.Equal(textoOriginal, depois.GetPage(1).Text);
        }
    }

    [Fact]
    public void Writer_Insercao_ImagemApareceNoPdfSalvo()
    {
        var (page, pdf) = BlankPage();
        var cmd = new InsertImageCommand(page, Box, WriteSolidPng("logo.png", 40, 30, Red));
        cmd.Execute();

        var plans = EditPlanBuilder.CollectDirtyPlans([page], new TextEngine());
        new IncrementalPatchWriter().Apply(pdf, pdf, plans);

        using var reopened = PdfDocument.Open(pdf);
        var imagens = reopened.GetPage(1).GetImages().ToList();

        var imagem = Assert.Single(imagens);
        Assert.Equal(40, imagem.WidthInSamples);
        Assert.Equal(30, imagem.HeightInSamples);

        // A imagem e desenhada no quadrado unitario esticado pelo cm: a caixa
        // que o leitor calcula tem de ser a caixa desenhada. Se o cm nao
        // estivesse la, ela teria 1 ponto de lado.
        Assert.Equal(Box.Left, imagem.BoundingBox.Left, 1);
        Assert.Equal(Box.Bottom, imagem.BoundingBox.Bottom, 1);
        Assert.Equal(Box.Right, imagem.BoundingBox.Right, 1);
        Assert.Equal(Box.Top, imagem.BoundingBox.Top, 1);
    }

    [Fact]
    public void Writer_Insercao_RespeitaACaixaDesenhada()
    {
        var (page, pdf) = BlankPage();

        // Guarda de vacuidade: a pagina em branco tem de estar mesmo em branco
        // ANTES de a tinta provar qualquer coisa. Medida depois do save, ela
        // estaria a olhar para a propria imagem que o teste quer detectar — e
        // um writer que nao desenhasse nada ainda "provaria" o desenho.
        using (var limpo = EditPixelSupport.Render(pdf))
        {
            Assert.Equal(0, EditPixelSupport.RedDominantCount(limpo, new ModelBounds(0, 0, 400, 600)));
        }

        var cmd = new InsertImageCommand(page, Box, WriteSolidPng("solido.png", 40, 30, Red));
        cmd.Execute();

        var plans = EditPlanBuilder.CollectDirtyPlans([page], new TextEngine());
        new IncrementalPatchWriter().Apply(pdf, pdf, plans);

        using var bitmap = EditPixelSupport.Render(pdf);

        var dentro = EditPixelSupport.RedDominantCount(bitmap, Box);

        // O PNG e vermelho solido e preenche a caixa: a tinta tem de cobrir
        // praticamente toda a caixa, nao so aparecer. Uma imagem de 1 ponto de
        // lado, ou deslocada, daria um numero proximo de zero.
        const double escala = EditPixelSupport.Scale;
        var areaEsperada = (int)(Box.Width * escala * Box.Height * escala);
        Assert.True(
            dentro >= 0.95 * areaEsperada,
            $"a tinta cobriu {dentro} de {areaEsperada} pixels da caixa desenhada.");

        // E nao ha vermelho fora dela: o cm nao vazou nem deslocou o desenho.
        Assert.Equal(0, EditPixelSupport.RedDominantCount(bitmap, Box.Offset(0, 200)));
        Assert.Equal(0, EditPixelSupport.RedDominantCount(bitmap, Box.Offset(200, 0)));
    }

    [Fact]
    public void Writer_Insercao_DeixaOPdfReabrivel()
    {
        var (page, pdf) = BlankPage();
        var cmd = new InsertImageCommand(page, Box, WriteSolidPng("logo.png", 40, 30, Red));
        cmd.Execute();

        var plans = EditPlanBuilder.CollectDirtyPlans([page], new TextEngine());
        new IncrementalPatchWriter().Apply(pdf, pdf, plans);

        // Reabrir com o mesmo leitor que a aplicacao usa e a prova de que a
        // estrutura continua valida: xref novo, /Size cobrindo os objetos
        // novos, /Length presente nos streams anexados.
        var model = new PdfAnalyzer().Analyze(pdf);

        Assert.Single(model.Pages);
        Assert.Single(model.Pages[0].ImageObjects);

        var imagem = model.Pages[0].ImageObjects[0];
        Assert.Equal(40, imagem.WidthInSamples);
        Assert.Equal(30, imagem.HeightInSamples);
        Assert.False(imagem.IsInline);
    }

    // ======================================== Apoio ----

    [Theory]
    [InlineData(1, "RGBY", false)]
    [InlineData(2, "GRYB", false)]
    [InlineData(3, "YBGR", false)]
    [InlineData(4, "BYRG", false)]
    [InlineData(5, "RBGY", false)]
    [InlineData(6, "BRYG", false)]
    [InlineData(7, "YGBR", false)]
    [InlineData(8, "GYRB", false)]
    [InlineData(6, "BRYG", true)]
    [InlineData(7, "YGBR", true)]
    public void PhonePhotoKeepsItsDisplayedOrientationInTheSavedPdf(int orientation, string corners, bool replace)
    {
        var (page, pdf) = BlankPage();
        var colors = new Dictionary<char, SKColor>
            { ['R'] = SKColors.Red, ['G'] = SKColors.Lime, ['B'] = SKColors.Blue, ['Y'] = SKColors.Yellow };
        using var pixels = new SKBitmap(64, 32);
        for (int y = 0; y < pixels.Height; y++)
            for (int x = 0; x < pixels.Width; x++)
                pixels.SetPixel(x, y, colors["RGBY"[(x < 32 ? 0 : 1) + (y < 16 ? 0 : 2)]]);
        using var input = SKImage.FromBitmap(pixels);
        using var encoded = input.Encode(SKEncodedImageFormat.Jpeg, 100);
        string photo = Path.Combine(_dir, "foto.jpg");
        File.WriteAllBytes(photo, Merge.S16Fixtures.WithExif(encoded.ToArray(), orientation));
        if (replace)
        {
            new InsertImageCommand(page, Box, Logo()).Execute();
            new IncrementalPatchWriter().Apply(pdf, pdf, EditPlanBuilder.CollectDirtyPlans([page], new TextEngine()));
            page = new PdfAnalyzer().Analyze(pdf).Pages[0];
            new ReplaceImageCommand(Assert.Single(page.ImageObjects), new ImageReplacement(photo)).Execute();
        }
        else new InsertImageCommand(page, Box, photo).Execute();
        File.Delete(photo);
        var plans = EditPlanBuilder.CollectDirtyPlans([page], new TextEngine());
        new IncrementalPatchWriter().Apply(pdf, pdf, plans);
        var saved = Assert.Single(new PdfAnalyzer().Analyze(pdf).Pages[0].ImageObjects);
        Assert.Equal(orientation < 5 ? (64, 32) : (32, 64), (saved.WidthInSamples, saved.HeightInSamples));
        Assert.Equal(Box, saved.BoundingBox);
        using var rendered = EditPixelSupport.Render(pdf);
        for (int i = 0; i < 4; i++)
        {
            var x = Box.Left + Box.Width * (i % 2 == 0 ? 0.25 : 0.75);
            var y = page.HeightPt - Box.Top + Box.Height * (i < 2 ? 0.25 : 0.75);
            var pixel = rendered.GetPixel((int)(x * EditPixelSupport.Scale), (int)(y * EditPixelSupport.Scale));
            var expected = colors[corners[i]];
            Assert.InRange(Math.Abs(pixel.Red - expected.Red), 0, 5);
            Assert.InRange(Math.Abs(pixel.Green - expected.Green), 0, 5);
            Assert.InRange(Math.Abs(pixel.Blue - expected.Blue), 0, 5);
        }
    }

    /// <summary>Pagina em branco analisada na hora, com o arquivo em disco.</summary>
    private (PageModel Page, string PdfPath) BlankPage()
    {
        var path = Path.Combine(_dir, $"branco-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, SyntheticPdf.BuildBlankPage(400, 600));

        var page = new PdfAnalyzer().Analyze(path).Pages[0];
        return (page, path);
    }

    /// <summary>
    /// PNG solido pequeno e valido, para os testes que nao medem pixel nenhum.
    /// O comando exige um <b>arquivo de imagem</b>; passar um PDF aqui falha na
    /// decodificacao, nao na regra que o teste quer exercitar.
    /// </summary>
    private string Logo() => WriteSolidPng("logo-comum.png", 40, 30, Red);

    private string WriteSolidPng(string name, int width, int height, SKColor color)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, SyntheticPdf.MakeSolidPng(width, height, color));
        return path;
    }
}
