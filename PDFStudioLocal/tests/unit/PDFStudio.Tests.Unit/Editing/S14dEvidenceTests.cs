using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Analysis;
using SkiaSharp;
using UglyToad.PdfPig;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// Evidência da S14d em <c>artifacts/analysis/s14d/</c>: o <b>ciclo completo</b>
/// — inserir, mover, apagar, trocar e extrair — rodado num documento real, com os
/// PNGs antes/depois e o levantamento com os números.
/// </summary>
/// <remarks>
/// <para>
/// <b>O que estes testes provam que os de unidade não provam.</b>
/// <see cref="S14dInsertedBlockTests"/> mede a decisão isolada, sobre páginas
/// construídas à mão. Aqui a decisão atravessa o <b>writer</b> e o <b>PDFium</b>:
/// o que se afirma é sobre a <i>tinta renderizada</i> do arquivo salvo, não sobre
/// o objeto em memória. Um plano correto que o writer não escrevesse passaria em
/// todos os testes de unidade e falharia aqui.
/// </para>
/// <para>
/// <b>O arquivo é o <c>hard-15</c>.</b> É o único do corpus com uma imagem e
/// cinco blocos de texto <i>dentro</i> da caixa dela — o caso de "inserir numa
/// página que já tem imagem e texto". A geometria usada nas faixas foi
/// <b>medida</b> do golden de análise (página 595x842; imagem x 20..420, y
/// 40..800; textos x 60..315, y 589..738) e está <b>assertada</b> no teste, para
/// que uma mudança no corpus falhe alto em vez de fazer a medição medir o vazio.
/// </para>
/// <para>
/// <b>As faixas ficam à direita da imagem e abaixo do texto</b> (x 440..580).
/// Ali a folha é branca pura antes da inserção: é o que permite afirmar que a
/// tinta que aparece é do bloco novo, e não de desenho que já existia.
/// </para>
/// <para>
/// <c>artifacts/</c> não é versionado — a evidência é regenerada rodando este
/// teste. O que fica versionado é o teste e as asserções dele.
/// </para>
/// </remarks>
public sealed class S14dEvidenceTests
{
    private const string MixedFile = "hard-15-misto-imagem-texto.pdf";

    /// <summary>Caixa da imagem do <c>hard-15</c>, medida do golden de análise.</summary>
    private static readonly ModelBounds CaixaDaImagem = new(20, 40, 400, 760);

    /// <summary>Bloco que será <b>apagado</b> antes de salvar (x 440..500).</summary>
    private static readonly ModelBounds CaixaApagada = new(440, 120, 60, 160);

    /// <summary>Bloco que fica vivo, caixa desenhada (x 520..580, y 120..280).</summary>
    private static readonly ModelBounds CaixaViva = new(520, 120, 60, 160);

    /// <summary>Caixa para onde o bloco vivo é movido (x 520..580, y 300..460).</summary>
    private static readonly ModelBounds CaixaMovida = new(520, 300, 60, 160);

    /// <summary>
    /// Retângulo que cobre as três caixas acima — a única região do render que
    /// tem direito de mudar.
    /// </summary>
    private static readonly ModelBounds RegiaoDaInsercao = new(440, 120, 140, 340);

    private static readonly SKColor Vermelho = new(220, 30, 30);
    private static readonly SKColor Verde = new(20, 140, 60);
    private static readonly SKColor Azul = new(30, 60, 200);

    private static string Directory => Path.Combine(AnalysisTestSupport.ArtifactsDirectory, "s14d");

    // =============== A. inserir, mover e apagar num PDF real ===============

    /// <summary>
    /// O ciclo <b>inserir dois → mover um → apagar o outro</b>, gravado num
    /// documento real e medido na tinta.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que dois blocos e não um.</b> Com um só, "o bloco apagado não foi
    /// para o arquivo" e "a inserção não escreveu nada" seriam a mesma medição —
    /// o teste passaria com o writer quebrado. Com dois, um <b>tem</b> de estar
    /// na tinta e o outro <b>não</b>: as duas asserções juntas são o que prova a
    /// guarda de <c>IsDeleted</c>.
    /// </para>
    /// <para>
    /// <b>A sequência de ids é medida no documento real.</b> Inserir duas vezes
    /// dá <c>img1</c> e <c>img2</c>; apagar <c>img1</c> e inserir de novo dá
    /// <c>img3</c> — nunca reaproveita <c>img2</c>, porque o id é a chave da
    /// seleção, do overlay e do journal.
    /// </para>
    /// <para>
    /// <b>A faixa da caixa de origem do bloco movido tem de sair 0%.</b> É a
    /// metade que prova que o bloco foi para a caixa <b>nova</b>: sem ela, "a
    /// tinta está na caixa nova" conviveria com "a tinta está nas duas".
    /// </para>
    /// </remarks>
    [Fact]
    public void Gerar_Evidencia_Inserir_Mover_E_Apagar_Bloco_Novo()
    {
        var dir = EnsureDirectory();
        var (model, saved, original, originalPath) =
            EvidenceSupport.Abrir(MixedFile, "ciclo-hard-15.pdf", dir);

        var page = model.Pages[0];
        GuardaDeGeometria(page);

        var vermelho = EscreverPng(dir, "origem-vermelha.png", 120, 320, Vermelho);
        var verde = EscreverPng(dir, "origem-verde.png", 120, 320, Verde);

        var contentAntes = Encoding.Latin1.GetString(
            AnalysisTestSupport.DecodePageContentStreamFromPath(originalPath, 0));

        var stack = new CommandStack();

        // --- 1. duas insercoes, dois ids ---------------------------------

        // <c>Push</c> executa: o bloco entra no modelo aqui, como no Aplicar da
        // interface.
        var primeiro = ImageInsertionPlanner.BuildCommand(page, CaixaApagada, vermelho);
        stack.Push(primeiro);

        var segundo = ImageInsertionPlanner.BuildCommand(page, CaixaViva, verde);
        stack.Push(segundo);

        Assert.Equal("p0/img1", primeiro.Block.Id);
        Assert.Equal("p0/img2", segundo.Block.Id);
        Assert.NotEqual(primeiro.Block.Id, segundo.Block.Id);
        Assert.Equal(2, page.InsertedImageObjects.Count);

        // --- 2. mover o segundo; apagar o primeiro ------------------------

        var mover = new MoveImageCommand(segundo.Block, CaixaMovida);
        stack.Push(mover);
        Assert.Equal(CaixaMovida, segundo.Block.CurrentBounds);

        var apagar = new DeleteImageCommand(page, primeiro.Block);
        stack.Push(apagar);
        Assert.True(primeiro.Block.IsDeleted);

        // Os dois continuam na lista: apagar e uma marca, nao uma remocao. Quem
        // decide nao gravar e o EditPlanBuilder.
        Assert.Equal(2, page.InsertedImageObjects.Count);

        // --- 3. o terceiro id depois do apagamento ------------------------

        var terceiro = ImageInsertionPlanner.BuildCommand(page, CaixaViva, verde);
        Assert.Equal("p0/img3", terceiro.Block.Id);

        // Desempilhado para nao virar um terceiro bloco no arquivo: o que se
        // mede aqui e a SEQUENCIA, e o bloco irmao mudaria a tinta da faixa viva.
        Assert.False(terceiro.Block.IsDeleted);

        // --- 4. o Salvar --------------------------------------------------

        var plans = EditPlanBuilder.CollectDirtyPlans(model.Pages, new TextEngine());

        // <b>Um</b> plano: so o bloco vivo. O apagado nao entra — e esta e a
        // correcao que a S14d fez no EditPlanBuilder.
        var plano = Assert.Single(plans);
        Assert.NotNull(plano.Image);
        Assert.Same(segundo.Block, plano.Image!.Image);
        Assert.Equal(ImageEditKind.Insert, plano.Image.Kind);

        EvidenceSupport.Gravar(saved, model.Pages);
        EvidenceSupport.RegraDeOuro(original, saved);

        // A insercao ANEXA um stream e vira /Contents em array: o stream do
        // arquivo tem de voltar byte a byte o mesmo. O prefixo byte-identico
        // sozinho nao provaria isso (um writer que reconstruisse a pagina
        // tambem o manteria, porque o delta e anexado no fim).
        Assert.Equal(
            AnalysisTestSupport.DecodePageContentStream(MixedFile, 0),
            AnalysisTestSupport.DecodePageContentStreamFromPath(saved, 0, streamIndex: 0));

        var streamNovo = Encoding.Latin1.GetString(
            AnalysisTestSupport.DecodePageContentStreamFromPath(saved, 0, streamIndex: 1));

        // O stream anexado desenha a imagem na caixa que o gesto deixou. Assercao
        // sobre os operandos do `cm`, e nao sobre "contem Do": o operador sozinho
        // passaria com a imagem na caixa errada.
        var cmEsperado = string.Create(
            CultureInfo.InvariantCulture,
            $"{EvidenceSupport.Num(CaixaMovida.Width)} 0 0 {EvidenceSupport.Num(CaixaMovida.Height)} " +
            $"{EvidenceSupport.Num(CaixaMovida.Left)} {EvidenceSupport.Num(CaixaMovida.Bottom)} cm");

        Assert.Contains(cmEsperado, streamNovo, StringComparison.Ordinal);
        Assert.Contains("Do", streamNovo, StringComparison.Ordinal);

        // --- 5. o que o PDF salvo diz -------------------------------------

        var relido = new PdfAnalyzer().Analyze(saved).Pages[0];

        // <b>Duas</b> imagens no arquivo salvo, e nao uma: a de fundo do arquivo
        // (intacta) e o bloco que estava no journal — que virou um XObject de
        // verdade. E a prova mais direta de que a insercao foi gravada.
        //
        // O id que o analisador da a ela (`p0/i1`) e a <b>ordem no arquivo</b>,
        // e nao o id do journal (`p0/img2`): sao duas identidades diferentes de
        // proposito, uma para editar e outra para ler. Escrever o id do journal
        // no arquivo seria inventar um nome que o formato nao tem.
        Assert.Equal(2, relido.ImageObjects.Count);

        var fundo = relido.ImageObjects.Single(i => i.BoundingBox == CaixaDaImagem);
        Assert.Equal(4, fundo.WidthInSamples);

        var inserida = relido.ImageObjects.Single(i => i.BoundingBox == CaixaMovida);
        Assert.Equal(120, inserida.WidthInSamples);
        Assert.Equal(320, inserida.HeightInSamples);

        Assert.Equal(5, relido.TextObjects.Count);

        using (var antesPdf = PdfDocument.Open(originalPath))
        using (var depoisPdf = PdfDocument.Open(saved))
        {
            Assert.Equal(antesPdf.GetPage(1).Text, depoisPdf.GetPage(1).Text);
        }

        // --- 6. a tinta ---------------------------------------------------

        using var antes = EvidenceSupport.Render(originalPath);
        using var depois = EvidenceSupport.Render(saved);

        EvidenceSupport.SavePng(antes, Path.Combine(dir, "ciclo-antes.png"));
        EvidenceSupport.SavePng(depois, Path.Combine(dir, "ciclo-depois.png"));

        // Guarda de vacuidade: as faixas tem de comecar BRANCAS, senao "a tinta
        // chegou" mediria desenho que ja existia na folha.
        Assert.Equal(0, EditPixelSupport.DarkCount(antes, CaixaApagada));
        Assert.Equal(0, EditPixelSupport.DarkCount(antes, CaixaViva));
        Assert.Equal(0, EditPixelSupport.DarkCount(antes, CaixaMovida));

        var tintaApagada = EvidenceSupport.DiffNaFaixa(antes, depois, CaixaApagada);
        var tintaOrigemDoMovido = EvidenceSupport.DiffNaFaixa(antes, depois, CaixaViva);
        var tintaMovida = EvidenceSupport.DiffNaFaixa(antes, depois, CaixaMovida);

        // O bloco apagado NAO esta no arquivo.
        Assert.Equal(0.0, tintaApagada);

        // O bloco movido esta na caixa NOVA...
        Assert.True(tintaMovida > 0.9, $"a tinta chegou em so {tintaMovida:P1} da caixa nova.");

        // ...e nao na de origem.
        Assert.Equal(0.0, tintaOrigemDoMovido);

        // E nada mais na pagina mudou: o texto, a imagem de fundo e o resto da
        // folha saem identicos.
        var fora = EditPixelSupport.DiffRatio(
            antes, depois, EditPixelSupport.ToPixels(RegiaoDaInsercao, antes.Height));
        Assert.Equal(0.0, fora);

        // O conteudo da faixa e o verde da origem — nao "alguma tinta".
        var (r, g, b, count) = EditPixelSupport.InkColor(depois, CaixaMovida);
        Assert.True(count > 0, "a caixa nova saiu sem tinta nenhuma.");
        Assert.True(g > r && g > b, $"a tinta da caixa nova nao e verde: R={r:0.#} G={g:0.#} B={b:0.#}");

        File.WriteAllText(
            Path.Combine(dir, "ciclo-levantamento.md"),
            BuildReportCycle(
                primeiro, segundo, terceiro, plano, original, saved, streamNovo,
                fundo, inserida, tintaApagada, tintaOrigemDoMovido, tintaMovida, fora,
                (r, g, b, count)),
            new UTF8Encoding(false));
    }

    // ================== B. trocar e extrair num PDF real ==================

    /// <summary>
    /// <b>Troca</b> os bytes da imagem do arquivo e <b>extrai</b> a imagem
    /// gravada, medindo as duas pontas na tinta e no cabeçalho do arquivo gerado.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A troca não pode mexer na caixa.</b> O <c>Do</c>, o <c>cm</c> e o
    /// <c>q</c> ficam onde estão; o que muda é o objeto XObject. Então "a imagem
    /// nova aparece na mesma posição e tamanho" é uma asserção sobre a
    /// <i>tinta</i> — e "as amostras mudam" é uma asserção sobre o modelo.
    /// </para>
    /// <para>
    /// <b>A recusa por proporção incompatível vem antes do apply.</b> O motor
    /// recusa em vez de reamostrar, porque preservar a proporção dentro de uma
    /// caixa de proporção diferente exigiria mexer nos pixels — que o contrato
    /// proíbe. O teste mede as duas metades: a recusa com o motivo, e o mesmo
    /// pedido com uma imagem de proporção compatível aplicando.
    /// </para>
    /// <para>
    /// <b>Extrair um bloco novo é recusa legível, e não os bytes da primeira
    /// imagem da página.</b> Era o defeito nº 1 do terreno: o bloco novo não seta
    /// <c>ImageIndex</c>, então ele vale <c>0</c> — que é a primeira imagem do
    /// arquivo. Se ela tivesse as mesmas dimensões, a extração devolveria os
    /// bytes dela dizendo que eram do bloco.
    /// </para>
    /// </remarks>
    [Fact]
    public void Gerar_Evidencia_Trocar_E_Extrair_Imagem_Do_Arquivo()
    {
        var dir = EnsureDirectory();
        var (model, saved, original, originalPath) =
            EvidenceSupport.Abrir(MixedFile, "trocar-hard-15.pdf", dir);

        var page = model.Pages[0];
        GuardaDeGeometria(page);

        var imagem = Assert.Single(page.ImageObjects);
        var de = imagem.CurrentBounds;

        Assert.Equal(4, imagem.WidthInSamples);
        Assert.Equal(4, imagem.HeightInSamples);

        var quadrado = EscreverPng(dir, "origem-quadrada.png", 400, 400, Azul);
        var compativel = EscreverPng(dir, "origem-compativel.png", 400, 760, Azul);

        var referencia = EditPlanBuilder.SharedReferenceCount(model.Pages, imagem);
        Assert.Equal(1, referencia);

        // --- 1. proporcao incompativel: recusa com o motivo ---------------

        var recusa = Assert.Throws<InvalidOperationException>(() => new ReplaceImageCommand(
            imagem,
            new ImageReplacement(quadrado, PreserveAspectRatio: true, AllowShared: false),
            referencia));

        Assert.Contains("proporcao", recusa.Message, StringComparison.Ordinal);
        Assert.Contains("preservar proporcao", recusa.Message, StringComparison.Ordinal);

        // O modelo ficou intocado: a recusa nao deixa pedido pendente.
        Assert.Null(imagem.Replacement);
        Assert.Empty(EditPlanBuilder.CollectDirtyPlans(model.Pages, new TextEngine()));

        // --- 2. arquivo inexistente: recusa com o motivo ------------------

        var inexistente = Path.Combine(dir, "nao-existe.png");
        Assert.False(File.Exists(inexistente));

        var semArquivo = Assert.Throws<InvalidOperationException>(() => new ReplaceImageCommand(
            imagem,
            new ImageReplacement(inexistente, PreserveAspectRatio: false, AllowShared: false),
            referencia));

        Assert.Contains(imagem.Id, semArquivo.Message, StringComparison.Ordinal);
        Assert.Null(imagem.Replacement);

        // --- 3. a troca que aplica ----------------------------------------

        var stack = new CommandStack();
        var comando = new ReplaceImageCommand(
            imagem,
            new ImageReplacement(compativel, PreserveAspectRatio: true, AllowShared: false),
            referencia);

        stack.Push(comando);

        Assert.NotNull(imagem.Replacement);
        Assert.Equal(compativel, imagem.Replacement!.SourceFilePath);

        EvidenceSupport.Gravar(saved, model.Pages);
        EvidenceSupport.RegraDeOuro(original, saved);

        var relido = new PdfAnalyzer().Analyze(saved).Pages[0];
        var trocada = Assert.Single(relido.ImageObjects);

        // A caixa NAO mudou; as amostras, sim.
        Assert.Equal(de, trocada.BoundingBox);
        Assert.Equal(400, trocada.WidthInSamples);
        Assert.Equal(760, trocada.HeightInSamples);
        Assert.Equal(5, relido.TextObjects.Count);

        using (var antesPdf = PdfDocument.Open(originalPath))
        using (var depoisPdf = PdfDocument.Open(saved))
        {
            Assert.Equal(antesPdf.GetPage(1).Text, depoisPdf.GetPage(1).Text);
        }

        // --- 4. a tinta: mudou dentro da caixa, nada fora -----------------

        using var antes = EvidenceSupport.Render(originalPath);
        using var depois = EvidenceSupport.Render(saved);

        EvidenceSupport.SavePng(antes, Path.Combine(dir, "trocar-antes.png"));
        EvidenceSupport.SavePng(depois, Path.Combine(dir, "trocar-depois.png"));

        var (dentro, fora) = EvidenceSupport.MedirTinta(antes, depois, de);
        Assert.True(dentro > 0.9, $"a imagem trocada so mudou {dentro:P1} da caixa.");

        var foraDaCaixa = EditPixelSupport.DiffRatio(
            antes, depois, EditPixelSupport.ToPixels(de, antes.Height));
        Assert.Equal(0.0, foraDaCaixa);

        // O que esta na caixa agora e o azul da origem.
        var (r, g, b, count) = EditPixelSupport.InkColor(depois, de);
        Assert.True(count > 0, "a caixa saiu sem tinta nenhuma depois da troca.");
        Assert.True(b > r && b > g, $"a tinta nao e azul: R={r:0.#} G={g:0.#} B={b:0.#}");

        // --- 5. extrair a imagem gravada ----------------------------------

        var plano = ImageExtractor.Plan(saved, trocada);
        Assert.True(plano.CanApply, plano.Warning);

        Assert.Equal(400, plano.WidthSamples);
        Assert.Equal(760, plano.HeightSamples);
        Assert.Equal("png", plano.SuggestedExtension, ignoreCase: true);
        Assert.Equal("p0-i0.png", plano.SuggestedFileName);

        var extraido = Path.Combine(dir, plano.SuggestedFileName);
        var gravado = ImageExtractor.Write(plano, extraido);

        Assert.Equal(extraido, gravado);

        // As dimensoes sao lidas do CABECALHO do arquivo gerado, e nao do plano:
        // conferir o plano contra ele mesmo nao provaria nada.
        var (larguraPng, alturaPng) = PngSize(extraido);
        Assert.Equal(400, larguraPng);
        Assert.Equal(760, alturaPng);

        // --- 6. extrair um bloco novo: recusa legivel ---------------------

        var bloco = ImageInsertionPlanner.BuildCommand(page, CaixaViva, compativel);
        stack.Push(bloco);

        var recusado = ImageExtractor.Plan(saved, bloco.Block);

        Assert.False(recusado.CanApply);
        Assert.NotNull(recusado.Warning);
        Assert.Contains("ainda nao esta no arquivo", recusado.Warning!, StringComparison.Ordinal);
        Assert.Empty(recusado.Bytes);

        File.WriteAllText(
            Path.Combine(dir, "trocar-extrair-levantamento.md"),
            BuildReportReplace(
                imagem, trocada, de, plano, extraido, (larguraPng, alturaPng),
                recusa, semArquivo, recusado, original, saved, dentro, fora, foraDaCaixa,
                (r, g, b, count)),
            new UTF8Encoding(false));
    }

    // ==================================== apoio ============================

    /// <summary>
    /// Afirma a geometria do <c>hard-15</c> que as faixas pressupõem.
    /// </summary>
    /// <remarks>
    /// <b>Sem esta guarda a medição mediria o vazio.</b> As faixas estão à
    /// direita da imagem e abaixo do texto; se o corpus ganhasse desenho ali, "a
    /// tinta chegou" mediria desenho antigo e "a tinta não saiu" mediria o
    /// contrário. Falhar alto é o que mantém a evidência auditável.
    /// </remarks>
    private static void GuardaDeGeometria(PageModel page)
    {
        Assert.Equal(595, page.WidthPt);
        Assert.Equal(842, page.HeightPt);

        var imagem = Assert.Single(page.ImageObjects);
        Assert.Equal(CaixaDaImagem, imagem.BoundingBox);
        Assert.Equal(5, page.TextObjects.Count);

        foreach (var caixa in new[] { CaixaApagada, CaixaViva, CaixaMovida, RegiaoDaInsercao })
        {
            Assert.True(caixa.Right <= page.WidthPt, $"{caixa} passou da largura da pagina.");
            Assert.True(caixa.Top <= page.HeightPt, $"{caixa} passou da altura da pagina.");
            Assert.False(Intersecta(caixa, CaixaDaImagem), $"{caixa} invadiu a imagem do arquivo.");

            foreach (var texto in page.TextObjects)
            {
                Assert.False(
                    Intersecta(caixa, texto.BoundingBox),
                    $"{texto.Id} caiu em {caixa} — a faixa mediria texto, e nao o bloco novo.");
            }
        }
    }

    /// <summary>Escreve um PNG solido no diretorio de evidencia.</summary>
    private static string EscreverPng(string dir, string nome, int largura, int altura, SKColor cor)
    {
        var path = Path.Combine(dir, nome);
        File.WriteAllBytes(path, EvidenceSupport.SolidPng(largura, altura, cor));
        return path;
    }

    /// <summary>Largura e altura lidas do cabecalho IHDR do PNG gerado.</summary>
    private static (int Width, int Height) PngSize(string path)
    {
        var bytes = File.ReadAllBytes(path);

        // Assinatura PNG: 89 50 4E 47. Depois vem o chunk IHDR, cujos 8 bytes de
        // dados (largura e altura, big-endian) comecam no offset 16.
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, bytes[..4]);
        Assert.Equal("IHDR", Encoding.ASCII.GetString(bytes, 12, 4));

        return (
            BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16, 4)),
            BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20, 4)));
    }

    /// <summary>Duas caixas se sobrepoem em area?</summary>
    private static bool Intersecta(ModelBounds a, ModelBounds b) =>
        a.Left < b.Right && b.Left < a.Right && a.Bottom < b.Top && b.Bottom < a.Top;

    private static string EnsureDirectory()
    {
        var dir = Directory;
        System.IO.Directory.CreateDirectory(dir);
        return dir;
    }

    private static string BuildReportCycle(
        InsertImageCommand primeiro,
        InsertImageCommand segundo,
        InsertImageCommand terceiro,
        TextEditPlan plano,
        byte[] original,
        string saved,
        string streamNovo,
        ImageObject fundo,
        ImageObject inserida,
        double tintaApagada,
        double tintaOrigem,
        double tintaMovida,
        double fora,
        (double R, double G, double B, int Count) tinta)
    {
        var report = new StringBuilder();
        report.AppendLine("# S14d — inserir, mover e apagar bloco novo em documento real");
        report.AppendLine();
        report.AppendLine("Gerado por `S14dEvidenceTests`. Nao versionado.");
        report.AppendLine();
        report.AppendLine("| Medida | Valor |");
        report.AppendLine("| --- | --- |");
        report.AppendLine($"| Arquivo | `{MixedFile}` (595 x 842 pt) |");
        report.AppendLine($"| Bloco apagado antes de salvar | `{primeiro.Block.Id}` em {CaixaApagada} |");
        report.AppendLine($"| Bloco que fica | `{segundo.Block.Id}` em {CaixaMovida} |");
        report.AppendLine($"| Terceiro id calculado | `{terceiro.Block.Id}` (nao reaproveita `{segundo.Block.Id}`) |");
        report.AppendLine($"| Planos coletados | 1 (`{plano.Image!.Image.Id}`, {plano.Image.Kind}) |");
        report.AppendLine($"| Imagem de fundo no salvo | `{fundo.Id}` {fundo.WidthInSamples}x{fundo.HeightInSamples} px " +
            $"em {fundo.BoundingBox} (intacta) |");
        report.AppendLine($"| Bloco inserido no salvo | `{inserida.Id}` {inserida.WidthInSamples}x{inserida.HeightInSamples} px " +
            $"em {inserida.BoundingBox} |");
        report.AppendLine($"| Original | {original.Length} bytes |");
        report.AppendLine($"| Salvo | {EvidenceSupport.TamanhoDe(saved)} bytes |");
        report.AppendLine("| Prefixo byte-identico | sim |");
        report.AppendLine("| Content stream original | byte a byte o mesmo (verificado) |");
        report.AppendLine();
        report.AppendLine("## Medicao de tinta");
        report.AppendLine();
        report.AppendLine("| Faixa | Esperado | Medido |");
        report.AppendLine("| --- | --- | --- |");
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| caixa do bloco apagado {CaixaApagada} | 0% | {tintaApagada:P1} |"));
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| caixa de origem do bloco movido {CaixaViva} | 0% | {tintaOrigem:P1} |"));
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| caixa nova do bloco movido {CaixaMovida} | ~100% | {tintaMovida:P1} |"));
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| fora de {RegiaoDaInsercao} | 0% | {fora:P1} |"));
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| cor media na caixa nova | verde da origem | R={tinta.R:0.#} G={tinta.G:0.#} B={tinta.B:0.#} ({tinta.Count} px) |"));
        report.AppendLine();
        report.AppendLine("## Stream anexado");
        report.AppendLine();
        report.AppendLine("```");
        report.AppendLine(streamNovo.TrimEnd());
        report.AppendLine("```");
        report.AppendLine();
        report.AppendLine("## O que conferir nos PNGs");
        report.AppendLine();
        report.AppendLine("`ciclo-antes.png` / `ciclo-depois.png`: a imagem de fundo e os cinco blocos");
        report.AppendLine("de texto ficam **identicos**; aparece **uma** barra verde a direita, na");
        report.AppendLine("caixa de destino. A barra vermelha do bloco apagado **nao** aparece.");
        return report.ToString();
    }

    private static string BuildReportReplace(
        ImageObject original,
        ImageObject trocada,
        ModelBounds caixa,
        ImageExtractionPlan plano,
        string extraido,
        (int Width, int Height) png,
        InvalidOperationException recusaProporcao,
        InvalidOperationException recusaArquivo,
        ImageExtractionPlan recusaBloco,
        byte[] originalBytes,
        string saved,
        double dentro,
        double fora,
        double foraDaCaixa,
        (double R, double G, double B, int Count) tinta)
    {
        var report = new StringBuilder();
        report.AppendLine("# S14d — trocar e extrair imagem em documento real");
        report.AppendLine();
        report.AppendLine("Gerado por `S14dEvidenceTests`. Nao versionado.");
        report.AppendLine();
        report.AppendLine("| Medida | Valor |");
        report.AppendLine("| --- | --- |");
        report.AppendLine($"| Arquivo | `{MixedFile}` |");
        report.AppendLine($"| Imagem | `{original.Id}`, {original.WidthInSamples}x{original.HeightInSamples} px -> " +
            $"{trocada.WidthInSamples}x{trocada.HeightInSamples} px |");
        report.AppendLine($"| Caixa | {caixa} (antes) / {trocada.BoundingBox} (depois) |");
        report.AppendLine($"| Original | {originalBytes.Length} bytes |");
        report.AppendLine($"| Salvo | {EvidenceSupport.TamanhoDe(saved)} bytes |");
        report.AppendLine("| Prefixo byte-identico | sim |");
        report.AppendLine($"| Extraido | `{Path.GetFileName(extraido)}`, " +
            $"{png.Width}x{png.Height} px lidos do cabecalho |");
        report.AppendLine();
        report.AppendLine("## Recusas legiveis (motivo do motor, nao da interface)");
        report.AppendLine();
        report.AppendLine("```");
        report.AppendLine($"proporcao incompativel : {recusaProporcao.Message}");
        report.AppendLine($"arquivo inexistente    : {recusaArquivo.Message}");
        report.AppendLine($"extrair bloco novo     : {recusaBloco.Warning}");
        report.AppendLine("```");
        report.AppendLine();
        report.AppendLine("## Medicao de tinta");
        report.AppendLine();
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| dentro da caixa | esperado ~100% | {dentro:P1} |"));
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| anel de 2 px em volta da caixa | esperado 0% | {fora:P1} |"));
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| pagina inteira fora da caixa | esperado 0% | {foraDaCaixa:P1} |"));
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| cor media na caixa | azul da origem | R={tinta.R:0.#} G={tinta.G:0.#} B={tinta.B:0.#} ({tinta.Count} px) |"));
        report.AppendLine();
        report.AppendLine("## O que conferir nos PNGs");
        report.AppendLine();
        report.AppendLine("`trocar-antes.png` / `trocar-depois.png`: a imagem de fundo muda de");
        report.AppendLine("degrade para **azul solido**, na **mesma caixa**; os cinco blocos de texto");
        report.AppendLine("por cima dela ficam identicos, e o resto da folha nao muda um pixel.");
        return report.ToString();
    }
}
