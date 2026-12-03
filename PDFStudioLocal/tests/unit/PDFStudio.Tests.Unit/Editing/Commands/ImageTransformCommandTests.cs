using System.Text;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Analysis;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.Unit.Editing.Commands;

/// <summary>
/// S14b — <see cref="MoveImageCommand"/> e <see cref="ResizeImageCommand"/>:
/// mudar a caixa de uma imagem reescrevendo os operandos do <c>cm</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>A armadilha que estes testes existem para pegar e a nº 8.</b> O <c>cm</c>
/// vive no espaco da <b>CTM</b>, nao no da pagina: a matriz efetiva e
/// <c>cm x CTM</c>. Para assentar a imagem numa caixa de pagina, os operandos a
/// gravar sao <c>destino x inverso(CTM)</c>. Gravar a matriz de destino crua
/// <b>parece</b> certo e funciona em toda pagina cuja CTM e a identidade — e
/// move a imagem pelo valor errado em qualquer pagina com <c>cm</c> externo,
/// <c>/Rotate</c> ou Form XObject. Nenhum erro de sintaxe, so a imagem no lugar
/// errado.
/// </para>
/// <para>
/// Por isso <see cref="A_matriz_gravada_esta_no_espaco_da_CTM"/> monta uma
/// pagina com <b>CTM escalada</b> e confere o numero exato: com a CTM em 2x, um
/// deslocamento de 20 pt na pagina vira <c>e = 40</c> no <c>cm</c>, nao 60.
/// </para>
/// <para>
/// <b>A pagina de origem e montada byte a byte</b> (<see cref="SyntheticPdf"/>),
/// porque nenhum PDF do corpus tem uma imagem cuja caixa e CTM o teste controle.
/// </para>
/// </remarks>
public sealed class ImageTransformCommandTests : IDisposable
{
    private const string CorpusFile = "hard-15-misto-imagem-texto.pdf";

    /// <summary>Caixa do <c>cm</c> do PDF sintetico padrao: 100x50 em (20,30).</summary>
    private static readonly ModelBounds Box = new(20, 30, 100, 50);

    private readonly string _dir = Directory.CreateTempSubdirectory("s14b-transform-").FullName;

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

    // ======================================== A. o modelo ----

    [Fact]
    public void Mover_desloca_a_caixa()
    {
        var (_, image, _) = SourcePage();

        new MoveImageCommand(image, dx: 30, dy: -10).Execute();

        Assert.Equal(new ModelBounds(50, 20, 100, 50), image.CurrentBounds);
        Assert.Equal(Box, image.BoundingBox);
        Assert.True(image.IsMovedOrResized);
    }

    [Fact]
    public void Mover_nao_muda_o_tamanho_nem_o_dpi()
    {
        var (_, image, _) = SourcePage();
        var dpiAntes = image.EffectiveDpi;

        new MoveImageCommand(image, dx: 30, dy: -10).Execute();

        // Mover e translacao pura: a imagem nao e reamostrada nem esticada.
        Assert.Equal(Box.Width, image.CurrentBounds.Width, 6);
        Assert.Equal(Box.Height, image.CurrentBounds.Height, 6);
        Assert.Equal(dpiAntes, image.EffectiveDpi, 6);
    }

    [Fact]
    public void Undo_volta_a_caixa_original()
    {
        var (_, image, _) = SourcePage();
        var cmd = new MoveImageCommand(image, dx: 30, dy: -10);

        cmd.Execute();
        cmd.Undo();

        Assert.Equal(Box, image.CurrentBounds);
        Assert.False(image.IsMovedOrResized);
        Assert.False(image.IsModified);
    }

    [Fact]
    public void Par_execute_undo_volta_ao_estado_inicial()
    {
        var (_, image, _) = SourcePage();
        var cmd = new MoveImageCommand(image, dx: 30, dy: -10);

        cmd.Execute();
        cmd.Undo();
        cmd.Execute();
        Assert.Equal(new ModelBounds(50, 20, 100, 50), image.CurrentBounds);

        cmd.Undo();
        Assert.Equal(Box, image.CurrentBounds);
    }

    [Fact]
    public void Redimensionar_muda_a_caixa_e_o_dpi()
    {
        var (_, image, _) = SourcePage();
        var dpiAntes = image.EffectiveDpi;

        // A imagem tem 20x10 amostras. Dobrar a caixa para 200x100 derruba o dpi
        // pela metade — e e o que a interface tem de avisar antes de aplicar.
        var cmd = new ResizeImageCommand(image, new ModelBounds(20, 30, 200, 100));
        cmd.Execute();

        Assert.Equal(new ModelBounds(20, 30, 200, 100), image.CurrentBounds);
        Assert.Equal(dpiAntes / 2, image.EffectiveDpi, 6);
    }

    [Fact]
    public void Aviso_de_resolucao_baixa_acompanha_o_redimensionamento()
    {
        var (_, image, _) = SourcePage();

        // 20x10 amostras numa caixa de 100x50 = 14,4 dpi: ja esta abaixo do piso.
        var cmd = new ResizeImageCommand(image, new ModelBounds(20, 30, 400, 200));

        Assert.NotNull(cmd.Warning);
        Assert.Contains("dpi", cmd.Warning, StringComparison.Ordinal);
    }

    // ======================================== B. o que a gravacao recebe ----

    [Fact]
    public void A_gravacao_gera_um_plano_de_transformacao()
    {
        var (page, image, _) = SourcePage();

        new MoveImageCommand(image, dx: 30, dy: 0).Execute();

        var plans = EditPlanBuilder.CollectDirtyPlans([page], new TextEngine());

        var plano = Assert.Single(plans);
        Assert.NotNull(plano.Image);
        Assert.Equal(ImageEditKind.Transform, plano.Image!.Kind);
        Assert.True(plano.Image.CanApply, plano.Image.Warning);

        // Mover reescreve SO os operandos do cm — nunca o Do.
        Assert.Equal(image.MatrixRange, plano.Image.ReplaceRange);
        Assert.NotEqual(image.Range, plano.Image.ReplaceRange);
        Assert.NotEmpty(plano.Image.ReplacementOperator);
    }

    [Fact]
    public void Antes_de_mover_nao_ha_plano_nenhum()
    {
        var (page, _, _) = SourcePage();

        // Guarda de vacuidade do teste acima.
        Assert.Empty(EditPlanBuilder.CollectDirtyPlans([page], new TextEngine()));
    }

    [Fact]
    public void A_matriz_gravada_esta_no_espaco_da_CTM()
    {
        // CTM externa de 2x em volta do desenho. A caixa da imagem na PAGINA
        // passa a ser (40,60,200,100) e o cm dela continua sendo 100 0 0 50 20 30.
        var (page, image, _) = SourcePage("q 2 0 0 2 0 0 cm\nq 100 0 0 50 20 30 cm /Im1 Do Q\nQ");

        // Armadilha nº 8, na forma exata em que ela morde: em PDF o `cm`
        // CONCATENA na CTM, entao a CTM capturada no Do JA CONTEM o cm desta
        // imagem. `Ctm` e `DrawMatrix` nao sao duas metades independentes —
        // `Ctm = DrawMatrix x CTM_externa`, e por isso dividir so por `Ctm`
        // deixaria a matriz pela metade.
        Assert.Equal(new ModelMatrix(100, 0, 0, 50, 20, 30), image.DrawMatrix);
        Assert.Equal(new ModelMatrix(200, 0, 0, 100, 40, 60), image.Ctm);
        Assert.Equal(new ModelBounds(40, 60, 200, 100), image.BoundingBox);

        // Deslocar 20 pt na pagina: a CTM externa esta dobrada, entao o `e` do cm
        // sobe 10, nao 20. A formula ingenua (`destino x inverso(Ctm)`) daria
        // "1 0 0 1 0.1 0" — a imagem viraria um quadrado de 1 ponto no canto.
        new MoveImageCommand(image, dx: 20, dy: 0).Execute();

        var plans = EditPlanBuilder.CollectDirtyPlans([page], new TextEngine());
        var operador = Encoding.Latin1.GetString(Assert.Single(plans).Image!.ReplacementOperator);

        Assert.Equal("100 0 0 50 30 30 cm", operador);
    }

    // ======================================== C. recusas ----

    [Fact]
    public void Mover_sem_cm_proprio_isola_o_desenho()
    {
        // Imagem desenhada no quadrado unitario: a posicao vem da CTM, nao ha cm
        // proprio para reescrever.
        var (page, image, pdf) = SourcePage("/Im1 Do");
        new MoveImageCommand(image, dx: 10, dy: 0).Execute();
        new IncrementalPatchWriter().Apply(pdf, pdf, EditPlanBuilder.CollectDirtyPlans([page], new TextEngine()));
        var saved = new PdfAnalyzer().Analyze(pdf).Pages[0].ImageObjects.Single();
        Assert.Equal(image.BoundingBox.Left + 10, saved.BoundingBox.Left, 4);
        Assert.Equal(image.BoundingBox.Width, saved.BoundingBox.Width, 4);
    }

    [Fact]
    public void Mover_com_o_cm_fora_de_q_preserva_a_matriz_dos_desenhos_seguintes()
    {
        // cm solto: ele vaza para o que vem depois na pagina, entao reescrever
        // aqui mudaria tambem o desenho seguinte.
        var (page, image, pdf) = SourcePage("100 0 0 50 20 30 cm /Im1 Do 0 0 1 1 re S");

        Assert.Equal(0, image.GraphicsStateDepth);

        new MoveImageCommand(image, dx: 10, dy: 0).Execute();
        new IncrementalPatchWriter().Apply(pdf, pdf, EditPlanBuilder.CollectDirtyPlans([page], new TextEngine()));
        var saved = new PdfAnalyzer().Analyze(pdf).Pages[0].ImageObjects.Single();
        Assert.Equal(image.BoundingBox.Left + 10, saved.BoundingBox.Left, 4);
        var content = Encoding.Latin1.GetString(AnalysisTestSupport.DecodePageContentStreamFromPath(pdf, 0));
        Assert.Contains("100 0 0 50 20 30 cm q", content);
        Assert.Matches(@"Do\s+Q\s+0 0 1 1 re S", content);
    }

    [Fact]
    public void Mover_para_a_mesma_caixa_e_recusado()
    {
        var (_, image, _) = SourcePage();

        // Um arrasto que termina onde comecou nao e uma edicao: empilhar isso
        // enche a pilha de undo de entradas que nao fazem nada.
        var ex = Assert.Throws<InvalidOperationException>(
            () => new MoveImageCommand(image, dx: 0, dy: 0));

        Assert.Contains("mesma de origem", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Redimensionar_para_caixa_sem_area_e_recusado()
    {
        var (_, image, _) = SourcePage();

        var ex = Assert.Throws<InvalidOperationException>(
            () => new ResizeImageCommand(image, new ModelBounds(20, 30, 0, 50)));

        Assert.Contains("nao tem area", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Mover_inline_preserva_o_bloco_BI_ID_EI_e_o_XObject_vizinho()
    {
        var pdf = Path.Combine(_dir, "inline.pdf");
        File.Copy(AnalysisTestSupport.CorpusPath("hard-08-imagens-inline-xobject.pdf"), pdf);
        var model = new PdfAnalyzer().Analyze(pdf);
        var inline = model.Pages[0].ImageObjects.FirstOrDefault(i => i.IsInline);

        Assert.True(inline is not null, "hard-08 deveria ter uma imagem inline (BI/ID/EI).");

        var original = AnalysisTestSupport.DecodePageContentStreamFromPath(pdf, 0);
        var chunk = original.AsSpan((int)inline!.Range.Start, (int)(inline.Range.End - inline.Range.Start)).ToArray();
        var other = model.Pages[0].ImageObjects.Single(i => !i.IsInline);
        new MoveImageCommand(inline, dx: 10, dy: 0).Execute();
        new IncrementalPatchWriter().Apply(pdf, pdf, EditPlanBuilder.CollectDirtyPlans(model.Pages, new TextEngine()));
        var saved = new PdfAnalyzer().Analyze(pdf).Pages[0].ImageObjects;
        Assert.Equal(inline.BoundingBox.Left + 10, saved.Single(i => i.IsInline).BoundingBox.Left, 4);
        Assert.Equal(other.BoundingBox, saved.Single(i => !i.IsInline).BoundingBox);
        Assert.True(AnalysisTestSupport.DecodePageContentStreamFromPath(pdf, 0).AsSpan().IndexOf(chunk) >= 0);
    }

    [Fact]
    public void Imagem_do_corpus_com_cm_proprio_pode_ser_movida()
    {
        // Guarda contra a suspeita de que "so o PDF sintetico funciona": a imagem
        // do hard-15 tem cm proprio dentro de um q, e o motor tem de aceitar.
        var model = new PdfAnalyzer().Analyze(AnalysisTestSupport.CorpusPath(CorpusFile));
        var image = model.Pages[0].ImageObjects.FirstOrDefault();

        Assert.True(image is not null, $"{CorpusFile} nao tem imagem.");
        Assert.True(image!.CanTransform, "a imagem do hard-15 deveria ter cm proprio dentro de um q.");

        var cmd = new MoveImageCommand(image, dx: 5, dy: 5);
        cmd.Execute();

        Assert.Equal(image.BoundingBox.Offset(5, 5), image.CurrentBounds);
    }

    // ======================================== D. coalescing ----

    [Fact]
    public void Coalescing_junta_os_passos_de_um_arrasto()
    {
        var (_, image, _) = SourcePage();
        var pilha = new CommandStack();

        // Um arrasto de 40 pt chega como 4 eventos de 10 pt. Sem coalescing a
        // pilha teria 4 entradas e desfazer o arrasto exigiria 4 Ctrl+Z.
        for (var i = 0; i < 4; i++)
        {
            pilha.Push(new MoveImageCommand(image, dx: 10, dy: 0));
        }

        Assert.Equal(1, pilha.UndoCount);
        Assert.Equal(new ModelBounds(60, 30, 100, 50), image.CurrentBounds);

        // E um unico Ctrl+Z volta para onde o arrasto comecou — nao para o meio.
        pilha.Undo();
        Assert.Equal(Box, image.CurrentBounds);
        Assert.False(image.IsMovedOrResized);
    }

    [Fact]
    public void Coalescing_nao_junta_mover_com_redimensionar()
    {
        var (_, image, _) = SourcePage();
        var pilha = new CommandStack();

        pilha.Push(new MoveImageCommand(image, dx: 10, dy: 0));
        pilha.Push(new ResizeImageCommand(image, new ModelBounds(30, 30, 200, 100)));

        // Duas intencoes do usuario: um Ctrl+Z tem de desfazer so a ultima.
        Assert.Equal(2, pilha.UndoCount);

        pilha.Undo();
        Assert.Equal(new ModelBounds(30, 30, 100, 50), image.CurrentBounds);

        pilha.Undo();
        Assert.Equal(Box, image.CurrentBounds);
    }

    [Fact]
    public void Coalescing_nao_junta_imagens_diferentes()
    {
        var (page, image, _) = SourcePage();
        var outra = new ImageObject
        {
            Id = "p0/i9",
            PageIndex = 0,
            BoundingBox = new ModelBounds(150, 30, 100, 50),
            WidthInSamples = 20,
            HeightInSamples = 10,
            BitsPerComponent = 8,
            ColorSpace = "DeviceRGB",
            Range = image.Range,
            MatrixRange = image.MatrixRange,
            DrawMatrix = image.DrawMatrix,
            Ctm = image.Ctm,
            GraphicsStateDepth = image.GraphicsStateDepth,
            XObjectObjectNumber = image.XObjectObjectNumber,
            SourceStreamId = image.SourceStreamId,
        };

        // Guarda de vacuidade: a pagina tem uma imagem so, e a segunda e a que
        // este teste inventa para provar que o coalescing as separa.
        Assert.Single(page.ImageObjects);

        var pilha = new CommandStack();
        pilha.Push(new MoveImageCommand(image, dx: 10, dy: 0));
        pilha.Push(new MoveImageCommand(outra, dx: 10, dy: 0));

        // Mover A e depois mover B sao duas edicoes: juntar as duas faria um
        // Ctrl+Z desfazer o movimento das duas imagens.
        Assert.Equal(2, pilha.UndoCount);
    }

    // ======================================== E. a gravacao de verdade ----

    [Fact]
    public void Writer_Mover_SoMudaOsOperandosDoCm()
    {
        var (page, image, pdf) = SourcePage();
        var original = File.ReadAllBytes(pdf);
        var contentBefore = AnalysisTestSupport.DecodePageContentStreamFromPath(pdf, 0);

        new MoveImageCommand(image, dx: 20, dy: 0).Execute();

        var plans = EditPlanBuilder.CollectDirtyPlans([page], new TextEngine());
        new IncrementalPatchWriter().Apply(pdf, pdf, plans);

        var saved = File.ReadAllBytes(pdf);

        // 1. A regra de ouro.
        Assert.True(saved.Length > original.Length, "o writer nao anexou nada");
        Assert.True(
            saved.AsSpan(0, original.Length).SequenceEqual(original),
            "o prefixo do salvo nao e byte-identico ao original");

        // 2. A edicao ficou confinada ao cm: devolver os operandos antigos ao
        //    stream novo tem de reconstruir o stream original BYTE A BYTE. Se o
        //    writer tivesse mexido em qualquer outro operador, isto falharia.
        var contentAfter = Encoding.Latin1.GetString(
            AnalysisTestSupport.DecodePageContentStreamFromPath(pdf, 0));

        var antes = Encoding.Latin1.GetString(contentBefore);
        Assert.NotEqual(antes, contentAfter);
        Assert.Equal(antes, contentAfter.Replace("100 0 0 50 40 30 cm", "100 0 0 50 20 30 cm", StringComparison.Ordinal));
    }

    [Fact]
    public void Writer_Mover_LevaATintaJunto()
    {
        var (page, image, pdf) = SourcePage();

        // Guarda de vacuidade: a caixa tem de estar com tinta ANTES, senao
        // "a tinta esta na caixa nova" nao prova que ela se moveu.
        using (var antes = EditPixelSupport.Render(pdf))
        {
            Assert.Equal(0, EditPixelSupport.RedDominantCount(antes, Box));
            Assert.Equal(0, EditPixelSupport.BlueDominantCount(antes, Box.Offset(150, 0)));
        }

        new MoveImageCommand(image, dx: 150, dy: 0).Execute();
        new IncrementalPatchWriter().Apply(
            pdf, pdf, EditPlanBuilder.CollectDirtyPlans([page], new TextEngine()));

        using var depois = EditPixelSupport.Render(pdf);

        var destino = Box.Offset(150, 0);
        var area = (int)(destino.Width * EditPixelSupport.Scale * destino.Height * EditPixelSupport.Scale);

        var azul = EditPixelSupport.BlueDominantCount(depois, destino);
        Assert.True(azul >= 0.95 * area, $"a tinta cobriu {azul} de {area} pixels da caixa nova.");

        // E a caixa antiga ficou vazia: a imagem saiu de la, nao foi duplicada.
        Assert.Equal(0, EditPixelSupport.BlueDominantCount(depois, Box));
    }

    [Fact]
    public void Writer_Redimensionar_EsticaATintaSemReamostrar()
    {
        var (page, image, pdf) = SourcePage();

        new ResizeImageCommand(image, new ModelBounds(20, 30, 200, 100)).Execute();
        new IncrementalPatchWriter().Apply(
            pdf, pdf, EditPlanBuilder.CollectDirtyPlans([page], new TextEngine()));

        using var bitmap = EditPixelSupport.Render(pdf);

        var area = (int)(200 * EditPixelSupport.Scale * 100 * EditPixelSupport.Scale);
        var azul = EditPixelSupport.BlueDominantCount(bitmap, new ModelBounds(20, 30, 200, 100));

        Assert.True(azul >= 0.95 * area, $"a tinta cobriu {azul} de {area} pixels da caixa dobrada.");
    }

    [Fact]
    public void Writer_Mover_DeixaOPdfReabrivel()
    {
        var (page, image, pdf) = SourcePage();

        new MoveImageCommand(image, dx: 20, dy: 10).Execute();
        new IncrementalPatchWriter().Apply(
            pdf, pdf, EditPlanBuilder.CollectDirtyPlans([page], new TextEngine()));

        var model = new PdfAnalyzer().Analyze(pdf);
        var relida = Assert.Single(model.Pages[0].ImageObjects);

        // A caixa relida e a de destino: o cm foi mesmo reescrito, e o Do
        // continua apontando para o mesmo recurso.
        Assert.Equal(new ModelBounds(40, 40, 100, 50), relida.BoundingBox);
        Assert.Equal(image.ResourceName, relida.ResourceName);
        Assert.Equal(20, relida.WidthInSamples);
    }

    [Fact]
    public void Writer_Mover_Salvar_Reabrir_E_MoverDeVolta()
    {
        var (page, image, pdf) = SourcePage();
        var contentBefore = AnalysisTestSupport.DecodePageContentStreamFromPath(pdf, 0);

        // 1. Move e grava.
        new MoveImageCommand(image, dx: 20, dy: 0).Execute();
        new IncrementalPatchWriter().Apply(
            pdf, pdf, EditPlanBuilder.CollectDirtyPlans([page], new TextEngine()));

        // 2. REABRE o arquivo salvo. E o que a aplicacao faz depois de gravar, e e
        //    onde os offsets mudam: o content stream e outro objeto, com outro
        //    tamanho, e um byte range guardado da analise anterior apontaria para
        //    o lugar errado (a licao da S12b).
        var reaberto = new PdfAnalyzer().Analyze(pdf).Pages[0];
        var movida = Assert.Single(reaberto.ImageObjects);
        Assert.Equal(new ModelBounds(40, 30, 100, 50), movida.BoundingBox);

        // 3. Move de volta e grava. O cm tem de voltar aos operandos originais.
        new MoveImageCommand(movida, dx: -20, dy: 0).Execute();
        new IncrementalPatchWriter().Apply(
            pdf, pdf, EditPlanBuilder.CollectDirtyPlans([reaberto], new TextEngine()));

        // Os dois operandos tem o mesmo comprimento, entao o stream volta a ser
        // byte a byte o original — e "o cm voltou" deixa de ser uma afirmacao
        // sobre substrings.
        Assert.Equal(
            contentBefore,
            AnalysisTestSupport.DecodePageContentStreamFromPath(pdf, 0));
    }

    // ======================================== Apoio ----

    /// <summary>
    /// Pagina sintetica com uma imagem crua 20x10 <b>azul</b> e o <c>cm</c>
    /// indicado.
    /// </summary>
    /// <param name="pageContent">
    /// Content stream da pagina. O padrao e
    /// <c>q 100 0 0 50 20 30 cm /Im1 Do Q</c> — caixa 100x50 em (20,30), CTM
    /// identidade.
    /// </param>
    private (PageModel Page, ImageObject Image, string PdfPath) SourcePage(
        string pageContent = SyntheticPdf.DefaultPageContent)
    {
        var pixels = new byte[20 * 10 * 3];
        for (var i = 0; i < pixels.Length; i += 3)
        {
            pixels[i + 2] = 255;
        }

        var pdf = Path.Combine(_dir, $"origem-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(pdf, SyntheticPdf.Build(pixels, SyntheticPdf.RawRgbDict(20, 10), pageContent));

        var model = new PdfAnalyzer().Analyze(pdf);
        var page = model.Pages[0];
        var image = page.ImageObjects.FirstOrDefault();

        Assert.True(image is not null, "a pagina sintetica nao tem imagem: o teste nao mediria nada.");
        return (page, image!, pdf);
    }
}
