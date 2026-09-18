using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Analysis;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S14d — o <b>bloco de imagem novo</b> como objeto de primeira classe: aceita
/// gesto, ganha id sem colisão, é encontrado pelo hit-test e não vai para o
/// arquivo quando apagado.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que isto virou uma classe de teste.</b> O bloco novo não tem
/// <c>Ctm</c>, não tem <c>Range</c>, não tem <c>ImageIndex</c> e não tem
/// <c>cm</c> — e toda função escrita para "imagem do arquivo" mente para ele
/// <b>em silêncio</b>, porque identidade, zero e <c>Range.Empty</c> são valores
/// plausíveis. Medido antes de escrever qualquer linha: o quadrilátero saía do
/// <c>Ctm</c> identidade (o quadrado unitário, um ponto no canto da folha), a
/// extração correlacionava por <c>ImageIndex = 0</c> (a primeira imagem da
/// página), o plano de transformação recusava com o motivo <i>"a posição vem da
/// CTM"</i> e a gravação escrevia um bloco apagado.
/// </para>
/// <para>
/// <b>Cada teste de recusa tem o controle positivo ao lado.</b> "Não vai para o
/// arquivo" só vale se o mesmo caminho, com o bloco vivo, <b>for</b> para o
/// arquivo — senão um writer quebrado passaria no teste de exclusão. É a mesma
/// disciplina que a S14c aprendeu com o teste do losango.
/// </para>
/// </remarks>
public sealed class S14dInsertedBlockTests : IDisposable
{
    /// <summary>Caixa desenhada dentro da página em branco (400x600 pt).</summary>
    private static readonly ModelBounds Box = new(100, 200, 120, 80);

    private static readonly SKColor Red = new(255, 0, 0);

    private readonly string _dir = Directory.CreateTempSubdirectory("s14d-bloco-").FullName;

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

    // ========================= A. o bloco novo aceita gesto ==================

    [Fact]
    public void Bloco_Novo_Aceita_Mover_E_Redimensionar()
    {
        var bloco = Block();

        // Nao ha `cm` no arquivo para reescrever — a caixa dele vive so no
        // modelo, e e ela que a gravacao le. Exigir `MatrixRange` de um bloco
        // que ainda nao foi gravado e exigir o impossivel.
        Assert.True(bloco.CanTransform);
        Assert.False(bloco.IsInline);
        Assert.False(bloco.MatrixRange.IsValid);
    }

    [Fact]
    public void PlanTransform_De_Bloco_Novo_Aplica_Sem_Operador_No_Arquivo()
    {
        var bloco = Block();
        var destino = new ModelBounds(250, 320, 150, 90);

        var plan = ImageEngine.PlanTransform(bloco, destino);

        Assert.True(plan.CanApply, plan.Warning);
        Assert.Equal(ImageEditKind.Transform, plan.Kind);

        // Nao ha range para substituir: o bloco nao esta no content stream.
        Assert.False(plan.ReplaceRange.IsValid);
        Assert.Empty(plan.ReplacementOperator);
    }

    [Fact]
    public void PlanTransform_Nao_Recusa_Bloco_Novo_Com_O_Motivo_Da_CTM()
    {
        var bloco = Block();

        var plan = ImageEngine.PlanTransform(bloco, new ModelBounds(0, 0, 50, 50));

        // A recusa antiga dizia "a posicao vem da CTM". Para um bloco que NAO
        // esta no arquivo isso e falso: a posicao vem do modelo. Este teste
        // existe para a mensagem nao voltar.
        Assert.DoesNotContain("CTM", plan.Warning ?? string.Empty, StringComparison.Ordinal);
        Assert.True(plan.CanApply);
    }

    [Fact]
    public void PlanTransform_De_Bloco_Novo_Com_Caixa_Vazia_Recusa()
    {
        var bloco = Block();

        var plan = ImageEngine.PlanTransform(bloco, new ModelBounds(10, 10, 0, 40));

        Assert.False(plan.CanApply);
        Assert.Contains("nao tem area", plan.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Mover_Um_Bloco_Novo_Muda_A_Caixa_E_O_Undo_Volta()
    {
        var bloco = Block();
        var original = bloco.CurrentBounds;
        var destino = new ModelBounds(300, 400, 120, 80);

        var cmd = new MoveImageCommand(bloco, destino);
        cmd.Execute();

        Assert.Equal(destino, bloco.CurrentBounds);

        cmd.Undo();
        Assert.Equal(original, bloco.CurrentBounds);
    }

    [Fact]
    public void PlanDeletion_De_Bloco_Novo_Aplica()
    {
        var bloco = Block();

        var plan = ImageEngine.PlanDeletion(bloco);

        // A recusa antiga era "a imagem nao foi localizada no content stream",
        // que descreve um defeito de analise onde nao ha defeito nenhum.
        Assert.True(plan.CanApply, plan.Warning);
        Assert.DoesNotContain("content stream", plan.Warning ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>
    /// Apagar um bloco novo <b>antes de salvar</b> tira a imagem do arquivo
    /// salvo — e não tira a outra.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>O defeito que este teste fecha era invisível na tela.</b> O overlay
    /// filtra <c>IsDeleted</c> e escondia o bloco; a gravação percorria
    /// <c>InsertedImageObjects</c> sem olhar o campo e o escrevia. O usuário
    /// apagava, salvava, e a imagem reaparecia no PDF — o único jeito de ver o
    /// defeito era medir a tinta do arquivo salvo.
    /// </para>
    /// <para>
    /// <b>Dois blocos, um salve.</b> Se o teste tivesse um bloco só, apagá-lo
    /// deixaria a lista de planos vazia e o <c>Apply</c> recusaria a gravação —
    /// o teste passaria por <i>não ter acontecido gravação nenhuma</i>, que é o
    /// motivo errado. Com dois blocos, a gravação acontece de verdade e a tinta
    /// prova as duas metades: a que ficou está lá, a apagada não está.
    /// </para>
    /// </remarks>
    [Fact]
    public void Apagar_Um_Bloco_Novo_Nao_Grava_Ele_Mas_Grava_O_Outro()
    {
        var (page, pdf) = BlankPage();
        var saiBox = new ModelBounds(250, 400, 100, 60);

        var fica = ImageInsertionPlanner.BuildCommand(page, Box, WriteSolidPng("fica.png", 40, 30, Red));
        fica.Execute();

        var sai = ImageInsertionPlanner.BuildCommand(page, saiBox, WriteSolidPng("sai.png", 40, 30, Red));
        sai.Execute();

        // Controle positivo antes de apagar: os dois blocos vivos geram plano.
        Assert.Equal(2, EditPlanBuilder.CollectDirtyPlans([page], new TextEngine()).Count);

        new DeleteImageCommand(page, sai.Block).Execute();
        Assert.True(sai.Block.IsDeleted);

        var plans = EditPlanBuilder.CollectDirtyPlans([page], new TextEngine());
        Assert.Same(fica.Block, Assert.Single(plans).Image!.Image);

        new IncrementalPatchWriter().Apply(pdf, pdf, plans);

        using var bitmap = EditPixelSupport.Render(pdf);

        Assert.True(
            EditPixelSupport.RedDominantCount(bitmap, Box) > 0,
            "o bloco que ficou tem de estar no arquivo salvo");
        Assert.Equal(0, EditPixelSupport.RedDominantCount(bitmap, saiBox));
    }

    [Fact]
    public void Apagar_Bloco_Novo_Nao_Gera_Aviso_De_Gravacao()
    {
        var (page, _) = BlankPage();
        var cmd = new InsertImageCommand(page, Box, WriteSolidPng("logo.png", 40, 30, Red));
        cmd.Execute();

        new DeleteImageCommand(page, cmd.Block).Execute();

        // Um aviso sobre um bloco que nao vai ser gravado e ruido — e ruido
        // ensina o usuario a ignorar o aviso.
        Assert.Empty(EditPlanBuilder.CollectImageWarnings([page]));
        Assert.Empty(EditPlanBuilder.CollectDirtyPlans([page], new TextEngine()));
    }

    // ========================= B. a sequencia do id =========================

    [Fact]
    public void Primeira_Insercao_Da_Pagina_E_Img1()
    {
        var (page, _) = BlankPage();

        Assert.Equal(1, ImageInsertionPlanner.NextSequence(page));
        Assert.Equal("p0/img1", ImageInsertionPlanner.NextId(page));
    }

    [Fact]
    public void Duas_Insercoes_Seguidas_Nao_Repetem_O_Id()
    {
        var (page, _) = BlankPage();

        var primeira = ImageInsertionPlanner.BuildCommand(page, Box, Logo());
        primeira.Execute();

        var segunda = ImageInsertionPlanner.BuildCommand(page, new ModelBounds(250, 320, 60, 60), Logo());
        segunda.Execute();

        Assert.Equal(["p0/img1", "p0/img2"], page.InsertedImageObjects.Select(i => i.Id));
    }

    /// <summary>
    /// Apagar o primeiro bloco <b>não</b> faz o próximo reaproveitar o id do
    /// segundo.
    /// </summary>
    /// <remarks>
    /// <b>É a diferença entre "maior + 1" e "quantos existem + 1".</b> Com a
    /// contagem, inserir <c>img1</c>, inserir <c>img2</c>, apagar <c>img1</c> e
    /// inserir de novo daria <c>Count + 1 = 2</c> — o id de um bloco que já
    /// existe, e a partir dali selecionar um seleciona os dois.
    /// </remarks>
    [Fact]
    public void Apagar_O_Primeiro_Nao_Faz_O_Proximo_Reusar_O_Id_Do_Segundo()
    {
        var (page, _) = BlankPage();

        ImageInsertionPlanner.BuildCommand(page, Box, Logo()).Execute();
        ImageInsertionPlanner.BuildCommand(page, new ModelBounds(250, 320, 60, 60), Logo()).Execute();

        var primeiro = page.InsertedImageObjects[0];
        new DeleteImageCommand(page, primeiro).Execute();

        Assert.Equal(3, ImageInsertionPlanner.NextSequence(page));
        Assert.Equal("p0/img3", ImageInsertionPlanner.NextId(page));
    }

    [Fact]
    public void Id_De_Imagem_Do_Arquivo_Nao_Conta_Como_Sequencia_De_Bloco_Novo()
    {
        var page = PageWithFileImage("p0/i3");

        // O prefixo `i` das imagens do arquivo nao casa com `img`: contar
        // `p0/i3` como sequencia 3 pularia dois numeros sem motivo.
        Assert.Equal(1, ImageInsertionPlanner.NextSequence(page));
    }

    [Fact]
    public void Id_De_Bloco_Novo_De_Outra_Pagina_Nao_Conta()
    {
        var page = new PageModel { PageIndex = 0, WidthPt = 400, HeightPt = 600 };
        page.InsertedImageObjects.Add(OddIdBlock("p1/img4"));

        Assert.Equal(1, ImageInsertionPlanner.NextSequence(page));
    }

    [Fact]
    public void Id_De_Bloco_Novo_No_Modelo_Do_Arquivo_Conta()
    {
        // A varredura passa pelas DUAS listas: um arquivo estranho (ou um golden
        // futuro) com id `p0/img7` nao pode colidir com uma insercao nova.
        var page = PageWithFileImage("p0/img7");

        Assert.Equal(8, ImageInsertionPlanner.NextSequence(page));
    }

    [Fact]
    public void BuildCommand_Usa_A_Sequencia_Calculada()
    {
        var (page, _) = BlankPage();

        var cmd = ImageInsertionPlanner.BuildCommand(page, Box, Logo());

        Assert.Equal("p0/img1", cmd.Block.Id);
        Assert.Equal(Box, cmd.Block.BoundingBox);
        Assert.True(cmd.Block.IsInserted);
    }

    [Fact]
    public void BuildCommand_Com_Arquivo_Inexistente_Lanca_Com_Motivo()
    {
        var (page, _) = BlankPage();

        var ex = Assert.Throws<InvalidOperationException>(
            () => ImageInsertionPlanner.BuildCommand(page, Box, Path.Combine(_dir, "nao-existe.png")));

        Assert.Contains("nao existe", ex.Message, StringComparison.Ordinal);
        Assert.Empty(page.InsertedImageObjects);
    }

    // ================= C. o bloco novo no hit-test e no picker ==============

    [Fact]
    public void Quad_De_Bloco_Novo_Sai_Da_Caixa_E_Nao_Do_Quadrado_Unitario()
    {
        var bloco = Block();
        var quad = ImageObjectHitTester.DisplayQuad(bloco);

        Assert.Equal(Box, quad.Bounds);

        // O defeito medido: sem o ramo do bloco novo, o quadrilatero vinha do
        // `Ctm` identidade — `(0,0)-(1,1)`, um ponto no canto da folha.
        Assert.NotEqual(new ModelBounds(0, 0, 1, 1), quad.Bounds);
        Assert.Equal(new ModelPoint(Box.Left, Box.Top), quad.P0);
        Assert.Equal(new ModelPoint(Box.Right, Box.Bottom), quad.P2);
    }

    [Fact]
    public void HitTest_Acha_O_Bloco_Novo()
    {
        var page = new PageModel { PageIndex = 0, WidthPt = 400, HeightPt = 600 };
        var bloco = Block();
        page.InsertedImageObjects.Add(bloco);

        var geometry = TextObjectHitTester.DisplayGeometry(page, scale: 1);
        var (x, y) = Px(geometry, 160, 240);

        Assert.Same(bloco, ImageObjectHitTester.HitTest(page, geometry, x, y));
    }

    [Fact]
    public void HitTest_Bloco_Novo_Apagado_Nao_Seleciona()
    {
        var page = new PageModel { PageIndex = 0, WidthPt = 400, HeightPt = 600 };
        var bloco = Block();
        page.InsertedImageObjects.Add(bloco);

        var geometry = TextObjectHitTester.DisplayGeometry(page, scale: 1);
        var (x, y) = Px(geometry, 160, 240);

        // Controle positivo: vivo, o mesmo ponto acha o bloco.
        Assert.NotNull(ImageObjectHitTester.HitTest(page, geometry, x, y));

        bloco.IsDeleted = true;

        Assert.Null(ImageObjectHitTester.HitTest(page, geometry, x, y));
    }

    [Fact]
    public void HitTest_Bloco_Novo_Ganha_Da_Imagem_Do_Arquivo_Quando_Se_Cobrem()
    {
        // A imagem do arquivo e desenhada primeiro; o bloco novo e anexado ao
        // /Contents no Save, entao e pintado por ultimo. No ponto em que os dois
        // se cobrem, quem responde e o bloco.
        var arquivo = FileImage("p0/i0", new ModelBounds(50, 100, 300, 300));
        var page = new PageModel
        {
            PageIndex = 0,
            WidthPt = 400,
            HeightPt = 600,
            ImageObjects = [arquivo],
        };

        var bloco = Block();
        page.InsertedImageObjects.Add(bloco);

        var geometry = TextObjectHitTester.DisplayGeometry(page, scale: 1);
        var (x, y) = Px(geometry, 160, 240);

        Assert.True(
            ImageObjectHitTester.DisplayQuad(arquivo).Contains(160, 240),
            "o ponto tem de estar DENTRO da imagem do arquivo, senao o teste nao prova a ordem");

        Assert.Same(bloco, ImageObjectHitTester.HitTest(page, geometry, x, y));
    }

    /// <summary>
    /// O bloco novo ganha do <b>texto</b> que está na mesma caixa.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>É a exceção declarada do picker.</b> A regra geral é "sem range
    /// válido, vence o texto" — e o bloco novo não tem range. Mas ele é pintado
    /// por último, então perder para o texto faria o usuário inserir uma imagem
    /// sobre um parágrafo e, ao clicar nela, selecionar o parágrafo. O cenário
    /// usa o <c>hard-15</c> de verdade, onde os cinco blocos de texto caem
    /// <b>dentro</b> da imagem: sem a exceção, este ponto devolveria texto.
    /// </para>
    /// <para>
    /// <b>O <c>hard-15</c> é analisado na hora, e NÃO pelo
    /// <see cref="AnalysisTestSupport.Analyze"/>.</b> O helper devolve um modelo
    /// <b>compartilhado e cacheado</b> pela suíte inteira, e este teste
    /// <b>acrescenta</b> um bloco à página — mutar o cache fazia o
    /// <c>PageObjectHitTesterTests</c>, que analisa o mesmo arquivo, encontrar
    /// <c>p0/img1</c> onde esperava <c>p0/t1</c>. Medido: 2 falhas intermitentes
    /// em 712, dependendo da ordem em que o xUnit paralelizou as classes. Uma
    /// análise própria custa uma leitura de arquivo e é a única forma de o teste
    /// ser dono do que muta.
    /// </para>
    /// </remarks>
    [Fact]
    public void Pick_Bloco_Novo_Ganha_Do_Texto_Na_Mesma_Caixa()
    {
        var page = new PdfAnalyzer()
            .Analyze(AnalysisTestSupport.CorpusPath("hard-15-misto-imagem-texto.pdf"))
            .Pages[0];

        Assert.Equal(5, page.TextObjects.Count);

        var texto = page.TextObjects[0];
        var centro = (
            X: texto.BoundingBox.Left + (texto.BoundingBox.Width / 2),
            Y: texto.BoundingBox.Bottom + (texto.BoundingBox.Height / 2));

        var geometry = TextObjectHitTester.DisplayGeometry(page, scale: 1);
        var (x, y) = Px(geometry, centro.X, centro.Y);

        // Antes de inserir: o texto vence (comportamento da S14c, preservado).
        Assert.Equal(texto.Id, PageObjectHitTester.Pick(page, geometry, x, y).ObjectId);

        var bloco = Block(box: texto.BoundingBox);
        page.InsertedImageObjects.Add(bloco);

        var achado = PageObjectHitTester.Pick(page, geometry, x, y);

        Assert.NotNull(achado.Image);
        Assert.Null(achado.Text);
        Assert.Same(bloco, achado.Image);
    }

    // ============================== Apoio ==================================

    /// <summary>Página em branco analisada na hora, com o arquivo em disco.</summary>
    private (PageModel Page, string PdfPath) BlankPage()
    {
        var path = Path.Combine(_dir, $"branco-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, SyntheticPdf.BuildBlankPage(400, 600));

        var page = new PdfAnalyzer().Analyze(path).Pages[0];
        return (page, path);
    }

    /// <summary>Bloco novo como o comando o cria — sem passar por arquivo.</summary>
    private static ImageObject Block(int sequence = 1, ModelBounds? box = null) =>
        InsertImageCommand.NewBlock(0, box ?? Box, "origem.png", sequence, 40, 30);

    /// <summary>
    /// Bloco novo com id e pagina <b>discordantes</b>, para a varredura de id.
    /// </summary>
    /// <remarks>
    /// Construido a mao de proposito: <see cref="InsertImageCommand.NewBlock"/>
    /// deriva o id da pagina, e aqui o teste precisa justamente de um id que nao
    /// corresponde a ela.
    /// </remarks>
    private static ImageObject OddIdBlock(string id) =>
        new()
        {
            Id = id,
            PageIndex = 0,
            IsInserted = true,
            BoundingBox = Box,
            SourceFilePath = "origem.png",
            WidthInSamples = 40,
            HeightInSamples = 30,
            BitsPerComponent = 8,
            ColorSpace = "DeviceRGB",
            IsInline = false,
            SourceStreamId = string.Empty,
        };

    /// <summary>Página com uma imagem "do arquivo" (com `cm` e `Range`).</summary>
    private static PageModel PageWithFileImage(string id) =>
        new()
        {
            PageIndex = 0,
            WidthPt = 400,
            HeightPt = 600,
            ImageObjects = [FileImage(id, Box)],
        };

    private static ImageObject FileImage(string id, ModelBounds box)
    {
        var ctm = ModelMatrix.FromBounds(box);
        return new ImageObject
        {
            Id = id,
            PageIndex = 0,
            ImageIndex = 0,
            BoundingBox = box,
            Ctm = ctm,
            DrawMatrix = ctm,
            MatrixRange = new OperatorRange(2, 23),
            Range = new OperatorRange(23, 31),
            GraphicsStateDepth = 1,
            WidthInSamples = 40,
            HeightInSamples = 30,
            BitsPerComponent = 8,
            ColorSpace = "DeviceRGB",
            SourceStreamId = "p0/c0",
            ResourceName = "Im1",
        };
    }

    private static (double X, double Y) Px(PageGeometry geometry, double xPt, double yPt)
    {
        var p = geometry.ToPixels(xPt, yPt);
        return (p.X, p.Y);
    }

    private string Logo() => WriteSolidPng("logo-comum.png", 40, 30, Red);

    private string WriteSolidPng(string name, int width, int height, SKColor color)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, SyntheticPdf.MakeSolidPng(width, height, color));
        return path;
    }
}
