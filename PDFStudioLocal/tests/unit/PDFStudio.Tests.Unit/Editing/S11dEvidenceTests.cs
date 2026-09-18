using System.Globalization;
using System.Text;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Analysis;
using SkiaSharp;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// Evidencia da S11d em <c>artifacts/analysis/s11d/</c>: a cadeia inteira do
/// <b>arrasto</b> ate o <b>PDF gravado</b>, num documento real.
/// </summary>
/// <remarks>
/// <para>
/// <b>O que estes testes provam que os outros nao provam.</b>
/// <see cref="TextInsertionPlannerTests"/> mede a decisao isolada;
/// <see cref="S11bEvidenceTests"/> mede a gravacao a partir de uma caixa
/// <i>escolhida a mao</i> em pontos. Aqui a caixa nasce de um <b>gesto em pixels
/// de dispositivo</b>, convertido pela geometria da pagina real — que e o unico
/// caminho que a interface usa. Sem esta perna, um erro de conversao passaria
/// nos dois lados: os testes de planejador usariam pontos, os de gravacao
/// tambem, e a interface seria a unica a converter errado.
/// </para>
/// <para>
/// <b>Zoom diferente de 1 de proposito.</b> Com escala 1 a conversao
/// dispositivo↔ponto e identidade em X e um espelho em Y: um erro de escala
/// (multiplicar por zoom em vez de dividir) nao apareceria. Com 1,6 aparece.
/// </para>
/// <para>
/// <b><c>artifacts/</c> nao e versionado</b> — a evidencia e regenerada rodando
/// este teste. O que fica versionado e o proprio teste e as assercoes dele.
/// </para>
/// </remarks>
public sealed class S11dEvidenceTests
{
    /// <summary>Pagina real <b>sem texto nenhum</b> — o bloco novo nao disputa espaco.</summary>
    private const string Arquivo = "hard-12-vetorial-sem-texto.pdf";

    /// <summary>Faixa livre acima de tudo o que o arquivo desenha (ver S11b).</summary>
    private static readonly ModelBounds Alvo = new(60, 790, 240, 30);

    private static readonly ModelColor Red = new(255, 255, 0, 0);

    private const double Zoom = 1.6;

    private static readonly Encoding Latin1 = Encoding.Latin1;

    // ==================== A. do arrasto ao arquivo gravado ----

    [Fact]
    public void Gerar_Evidencia_Do_Arrasto_Ate_A_Gravacao()
    {
        var directory = Path.Combine(AnalysisTestSupport.ArtifactsDirectory, "s11d");
        Directory.CreateDirectory(directory);

        var model = new PdfAnalyzer().Analyze(AnalysisTestSupport.CorpusPath(Arquivo));
        var page = model.Pages[0];

        // Guarda de vacuidade: a prova depende de a pagina comecar vazia.
        Assert.Empty(page.TextObjects);

        var engine = new TextEngine();

        // --- 1. o gesto: dois cantos em pixels de dispositivo -> caixa em pontos
        var geometry = TextObjectHitTester.DisplayGeometry(page, Zoom);
        var c0 = geometry.ToPixels(Alvo.Left, Alvo.Bottom);
        var c1 = geometry.ToPixels(Alvo.Right, Alvo.Top);
        var caixa = TextInsertionPlanner.BoxFromDrag(geometry, c0.X, c0.Y, c1.X, c1.Y);

        // A conversao e a inversa do desenho: o que o usuario arrastou em tela
        // volta como a caixa exata, na escala que ele estiver usando.
        Assert.Equal(Alvo.Left, caixa.Left, 6);
        Assert.Equal(Alvo.Bottom, caixa.Bottom, 6);
        Assert.Equal(Alvo.Width, caixa.Width, 6);
        Assert.Equal(Alvo.Height, caixa.Height, 6);

        // --- 2. a previa: quem decide e o motor, com o motivo legivel
        var draft = new TextInsertionDraft("Bloco novo num PDF real", "Arial", 12, Red);
        var previa = TextInsertionPlanner.Preview(page, caixa, draft, engine);

        Assert.True(previa.CanApply, previa.Message);
        Assert.False(previa.IsRefused);
        Assert.NotNull(previa.Block);
        Assert.Equal("p0/new1", previa.Block!.Id);

        // A previa nao toca no modelo: nada entrou na lista de inseridos.
        Assert.Empty(page.InsertedTextObjects);

        // --- 3. o Aplicar: comando na pilha, bloco no modelo
        var stack = new CommandStack();
        var bloco = TextInsertionPlanner.BuildBlock(page, caixa, draft);
        stack.Push(new InsertTextCommand(page, bloco, engine));

        Assert.Single(page.InsertedTextObjects);
        Assert.Same(bloco, page.InsertedTextObjects[0]);
        Assert.Equal(bloco.Id, previa.Block.Id);

        // --- 4. o Salvar: o mesmo caminho que a UI usa
        var plans = EditPlanBuilder.CollectDirtyPlans(model.Pages, engine);
        Assert.Single(plans);
        Assert.NotNull(plans[0].Insertion);

        var original = AnalysisTestSupport.CorpusPath(Arquivo);
        var saved = Path.Combine(directory, "insercao-arrasto-hard-12.pdf");
        File.Copy(original, saved, overwrite: true);

        new IncrementalPatchWriter().Apply(saved, saved, plans);

        var originalBytes = File.ReadAllBytes(original);
        var savedBytes = File.ReadAllBytes(saved);

        // A regra de ouro. Falha aqui invalida toda a evidencia abaixo.
        Assert.True(
            savedBytes.Length > originalBytes.Length
            && savedBytes.AsSpan(0, originalBytes.Length).SequenceEqual(originalBytes),
            "o prefixo do salvo nao e byte-identico ao original");

        // O prefixo byte-identico sozinho NAO prova que o conteudo da pagina foi
        // preservado: um writer que reconstruisse a pagina tambem o manteria,
        // porque o delta e anexado no fim. A prova e o stream original voltar
        // byte a byte o mesmo — a insercao ANEXA um stream e vira /Contents em
        // array, sem tocar em operador nenhum do arquivo.
        Assert.Equal(
            AnalysisTestSupport.DecodePageContentStream(Arquivo, 0),
            AnalysisTestSupport.DecodePageContentStreamFromPath(saved, 0, streamIndex: 0));

        var streamNovo = Latin1.GetString(
            AnalysisTestSupport.DecodePageContentStreamFromPath(saved, 0, streamIndex: 1));
        Assert.Contains("Bloco novo num PDF real", streamNovo);

        // --- 5. a tinta: medida no que foi desenhado, nao na caixa do modelo
        using var before = Render(original);
        using var after = Render(saved);

        // A caixa estava VAZIA antes: e o que sustenta a afirmacao de que os
        // pixels escuros que aparecerem depois sao do bloco novo, e nao de
        // desenho que ja existia na folha.
        Assert.Equal(0, EditPixelSupport.DarkCount(before, caixa));
        Assert.Equal(0, EditPixelSupport.RedDominantCount(before, caixa));

        var vermelho = EditPixelSupport.RedDominantCount(after, caixa);
        Assert.True(vermelho > 20, $"o bloco nao apareceu na tinta ({vermelho} px vermelhos)");

        // E nada mudou fora da caixa do bloco.
        var region = EditPixelSupport.ToPixels(caixa, before.Height);
        var fora = EditPixelSupport.DiffRatio(before, after, region);
        Assert.True(fora <= 0.001, $"fora do bloco {fora:P2} dos pixels mudaram");

        SavePng(before, Path.Combine(directory, "arrasto-antes.png"));
        SavePng(after, Path.Combine(directory, "arrasto-depois.png"));

        File.WriteAllText(
            Path.Combine(directory, "arrasto-levantamento.md"),
            BuildReport(caixa, bloco, plans[0], originalBytes, savedBytes, streamNovo, vermelho),
            new UTF8Encoding(false));
    }

    // ============== B. dois blocos, dois ids, undo cirurgico ----

    [Fact]
    public void Duas_Insersoes_ProduzemDoisIds_E_UndoDesfazSoAUltima()
    {
        // <b>A promessa central da sessao, medida no documento real.</b> Ate a
        // S11d nenhum chamador calculava a sequencia: os testes passavam 1 na
        // mao. Dois blocos com o mesmo id quebrariam a selecao (selecionar um
        // seleciona os dois) e tornariam o journal ambiguo.
        var model = new PdfAnalyzer().Analyze(AnalysisTestSupport.CorpusPath(Arquivo));
        var page = model.Pages[0];
        var engine = new TextEngine();
        var geometry = TextObjectHitTester.DisplayGeometry(page, Zoom);

        var draft = new TextInsertionDraft("Primeiro bloco", "Arial", 12, Red);

        var primeira = CaixaDoArrasto(geometry, new ModelBounds(60, 790, 240, 30));
        var segunda = CaixaDoArrasto(geometry, new ModelBounds(60, 700, 240, 30));

        var stack = new CommandStack();

        var c1 = new InsertTextCommand(page, TextInsertionPlanner.BuildBlock(page, primeira, draft), engine);
        stack.Push(c1);

        var c2 = new InsertTextCommand(
            page,
            TextInsertionPlanner.BuildBlock(page, segunda, draft with { Text = "Segundo bloco" }),
            engine);
        stack.Push(c2);

        Assert.Equal(2, page.InsertedTextObjects.Count);
        Assert.Equal("p0/new1", c1.Block.Id);
        Assert.Equal("p0/new2", c2.Block.Id);
        Assert.NotEqual(c1.Block.Id, c2.Block.Id);

        // Os dois blocos vao para o arquivo, com ids distintos.
        var plans = EditPlanBuilder.CollectDirtyPlans(model.Pages, engine);
        Assert.Equal(2, plans.Count);

        // Ctrl+Z tira o ultimo e nao encosta no primeiro.
        Assert.True(stack.Undo());
        Assert.Single(page.InsertedTextObjects);
        Assert.Same(c1.Block, page.InsertedTextObjects[0]);
    }

    // ============== C. recusa nao deixa nada para gravar ----

    [Fact]
    public void Recusa_NaoDeixaNadaParaGravar()
    {
        var model = new PdfAnalyzer().Analyze(AnalysisTestSupport.CorpusPath(Arquivo));
        var page = model.Pages[0];
        var engine = new TextEngine();
        var geometry = TextObjectHitTester.DisplayGeometry(page, Zoom);

        // Uma palavra indivisivel maior que a caixa: o InsertionLayout recusa em
        // vez de quebrar no meio da palavra (o texto que o usuario nao escreveu).
        var estreita = CaixaDoArrasto(geometry, new ModelBounds(60, 790, 30, 30));
        var previa = TextInsertionPlanner.Preview(
            page,
            estreita,
            new TextInsertionDraft("incompreensibilidade", "Arial", 12, Red),
            engine);

        Assert.True(previa.IsRefused);
        Assert.NotNull(previa.Message);
        Assert.Contains("incompreensibilidade", previa.Message, StringComparison.OrdinalIgnoreCase);

        // <b>Nada foi criado</b> — nem objeto, nem plano de gravacao. Sem esta
        // assercao o teste passaria com a recusa ignorada e o bloco inserido.
        Assert.Empty(page.InsertedTextObjects);
        Assert.Empty(EditPlanBuilder.CollectDirtyPlans(model.Pages, engine));
        Assert.False(EditPlanBuilder.HasUnsavedEdits(model.Pages));
    }

    [Fact]
    public void Clique_Sem_Arrasto_Nao_Cria_Bloco()
    {
        var model = new PdfAnalyzer().Analyze(AnalysisTestSupport.CorpusPath(Arquivo));
        var page = model.Pages[0];
        var engine = new TextEngine();
        var geometry = TextObjectHitTester.DisplayGeometry(page, Zoom);

        // O botao desceu e subiu no mesmo pixel: caixa sem area.
        var caixa = TextInsertionPlanner.BoxFromDrag(geometry, 200, 400, 200, 400);
        Assert.True(caixa.IsEmpty);

        var previa = TextInsertionPlanner.Preview(
            page, caixa, new TextInsertionDraft("Texto", "Arial", 12, Red), engine);

        Assert.True(previa.IsRefused);
        Assert.Contains("largura", previa.Message!, StringComparison.Ordinal);

        Assert.Empty(page.InsertedTextObjects);
        Assert.Empty(EditPlanBuilder.CollectDirtyPlans(model.Pages, engine));
    }

    // ================================================== apoio ----

    private static ModelBounds CaixaDoArrasto(PageGeometry geometry, ModelBounds alvo)
    {
        var a = geometry.ToPixels(alvo.Left, alvo.Bottom);
        var b = geometry.ToPixels(alvo.Right, alvo.Top);
        return TextInsertionPlanner.BoxFromDrag(geometry, a.X, a.Y, b.X, b.Y);
    }

    private static string BuildReport(
        ModelBounds caixa,
        TextObject bloco,
        TextEditPlan plan,
        byte[] originalBytes,
        byte[] savedBytes,
        string newStream,
        int vermelho)
    {
        var insertion = plan.Insertion!;
        var report = new StringBuilder();

        report.AppendLine("# S11d — evidencia do arrasto ate a gravacao (documento real)");
        report.AppendLine();
        report.AppendLine("Gerado por `S11dEvidenceTests`. Nao versionado.");
        report.AppendLine();
        report.AppendLine("| Medida | Valor |");
        report.AppendLine("| --- | --- |");
        report.AppendLine($"| Arquivo de origem | `{Arquivo}` |");
        report.AppendLine("| Texto do arquivo | nenhum (40 retangulos + 8 linhas) |");
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Zoom do gesto | {Zoom:0.##} (diferente de 1 de proposito) |"));
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Caixa recuperada do arrasto | ({caixa.Left}, {caixa.Bottom}) {caixa.Width}x{caixa.Height} pt |"));
        report.AppendLine($"| Id do bloco | `{bloco.Id}` |");
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Linha de base | ({insertion.BaselineX}, {insertion.BaselineY:0.##}) pt |"));
        report.AppendLine($"| Familia embutida | `{insertion.Family}` |");
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Linhas | {insertion.Lines.Count} |"));
        report.AppendLine($"| Original | {originalBytes.Length} bytes |");
        report.AppendLine($"| Salvo | {savedBytes.Length} bytes |");
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Acrescimo | {savedBytes.Length - originalBytes.Length} bytes (fonte inteira + stream novo) |"));
        report.AppendLine("| Prefixo byte-identico | sim |");
        report.AppendLine("| Content stream original | byte a byte o mesmo (verificado) |");
        report.AppendLine($"| Tinta vermelha na caixa | {vermelho} px |");
        report.AppendLine("| Tinta escura na caixa ANTES | 0 px |");
        report.AppendLine();
        report.AppendLine("## Trecho anexado");
        report.AppendLine();
        report.AppendLine("```");
        report.AppendLine(newStream.TrimEnd());
        report.AppendLine("```");
        report.AppendLine();
        report.AppendLine("## O que conferir nos PNGs");
        report.AppendLine();
        report.AppendLine("`arrasto-antes.png` / `arrasto-depois.png`: os retangulos coloridos e as");
        report.AppendLine("linhas horizontais ficam **identicos**; o texto novo aparece em vermelho");
        report.AppendLine("dentro da caixa, na faixa livre acima de tudo. Os dois lados da prova sao");
        report.AppendLine("necessarios: sem o lado \"identico\", um writer que redesenhasse a pagina");
        report.AppendLine("passaria.");
        report.AppendLine();
        report.AppendLine("## Conferencia estrutural");
        report.AppendLine();
        report.AppendLine("```bash");
        report.AppendLine("tools/check-pdf-invariants.py artifacts/analysis/s11d/insercao-arrasto-hard-12.pdf");
        report.AppendLine("native/qpdf/qpdf.exe --check artifacts/analysis/s11d/insercao-arrasto-hard-12.pdf");
        report.AppendLine("```");

        return report.ToString();
    }

    private static SKBitmap Render(string path)
    {
        using var document = new PdfiumDocumentService().Open(path);
        return document.RenderPage(0, EditPixelSupport.Scale);
    }

    private static void SavePng(SKBitmap bitmap, string path)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.OpenWrite(path);
        data.SaveTo(file);
    }
}
