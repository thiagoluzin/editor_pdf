using System.Text;
using System.Text.RegularExpressions;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Analysis;
using UglyToad.PdfPig;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S11b tarefas 2 e 3 — <b>bloco de texto novo</b>: o plano de insercao, o
/// comando que o poe no modelo e a gravacao que o faz aparecer no PDF.
/// </summary>
/// <remarks>
/// <para>
/// <b>A promessa central do DoD esta aqui:</b> "inserir em pagina que ja tem
/// texto: o conteudo original continua intacto". Isso nao se prova lendo o texto
/// de volta — prova-se comparando <b>os bytes do content stream original</b>
/// antes e depois, e o <b>prefixo do arquivo</b> com o original. Um writer que
/// reescrevesse a pagina inteira passaria na leitura do texto e falharia aqui.
/// </para>
/// <para>
/// <b>Pagina sem texto.</b> Montada sinteticamente com content stream vazio: e
/// o caso "inserir numa pagina em branco" do DoD, e o unico jeito de garantir a
/// pre-condicao (nenhum PDF do corpus tem pagina realmente sem conteudo).
/// </para>
/// </remarks>
public sealed class TextInsertionTests
{
    private const string CorpusFile = "sample-01-texto-1pagina.pdf";

    private static readonly ModelColor Red = new(255, 255, 0, 0);
    private static readonly Encoding Latin1 = Encoding.Latin1;

    private static string LocateOrSkip(string family)
    {
        var path = new WindowsFontFileLocator().Locate(family);
        Assert.True(
            !string.IsNullOrEmpty(path),
            $"guarda de vacuidade: '{family}' nao esta instalada neste host");
        return path!;
    }

    private static TextInsertionRequest Request(
        string text,
        double boxWidthPt = 200,
        string family = "Arial",
        double fontSizePt = 12,
        TextAlignment alignment = TextAlignment.Left,
        double lineSpacingPt = 0,
        int pageIndex = 0,
        double baselineX = 72,
        double baselineY = 500) =>
        new(pageIndex, baselineX, baselineY, boxWidthPt, text, family, fontSizePt,
            ModelColor.Black, alignment, lineSpacingPt);

    // ======================================== A. o plano de insercao ----

    [Fact]
    public void Insercao_PlanejaComAFonteEmbutida()
    {
        var plan = new TextEngine().PlanInsertion(Request("Bloco novo"));

        Assert.True(plan.CanApply, plan.Warning);
        Assert.NotNull(plan.Insertion);

        var insertion = plan.Insertion!;
        Assert.Equal("Arial", insertion.Family);
        Assert.Equal(12, insertion.RawFontSize, 6);
        Assert.False(string.IsNullOrEmpty(insertion.FontFilePath));
        Assert.True(File.Exists(insertion.FontFilePath), "o arquivo a embutir tem de existir");

        var line = Assert.Single(insertion.Lines);
        Assert.Equal("Bloco novo", line.Text);
        Assert.Equal(0, line.XOffsetPt, 6);
        Assert.Equal(0, line.WordSpacingPt, 6);
    }

    [Fact]
    public void Insercao_EntrelinhaPadraoEh1Ponto2Em()
    {
        // A entrelinha declarada manda; sem ela, 1,2 em. O numero e assercao
        // literal de proposito: e ele que decide se duas linhas se sobrepoem.
        var plan = new TextEngine().PlanInsertion(Request("Bloco", fontSizePt: 10));

        Assert.True(plan.CanApply, plan.Warning);
        Assert.Equal(12, plan.Insertion!.LineStepPt, 6);
    }

    [Fact]
    public void Insercao_EntrelinhaDeclarada_EhRespeitada()
    {
        var plan = new TextEngine().PlanInsertion(
            Request("Bloco", fontSizePt: 10, lineSpacingPt: 20));

        Assert.True(plan.CanApply, plan.Warning);
        Assert.Equal(20, plan.Insertion!.LineStepPt, 6);
    }

    [Fact]
    public void Insercao_TextoLongo_QuebraEmLinhas()
    {
        var plan = new TextEngine().PlanInsertion(
            Request("Total de vendas do trimestre encerrado", boxWidthPt: 60));

        Assert.True(plan.CanApply, plan.Warning);
        Assert.True(plan.Insertion!.Lines.Count > 1, "o bloco nao quebrou em linhas");
    }

    [Fact]
    public void Insercao_QuebraExplicita_SeparaEmParagrafos()
    {
        var plan = new TextEngine().PlanInsertion(Request("Primeira\nSegunda"));

        Assert.True(plan.CanApply, plan.Warning);
        var lines = plan.Insertion!.Lines;
        Assert.Equal(2, lines.Count);
        Assert.Equal("Primeira", lines[0].Text);
        Assert.Equal("Segunda", lines[1].Text);
    }

    [Fact]
    public void Insercao_Centralizado_DeslocaALinha()
    {
        var engine = new TextEngine();

        var esquerda = engine.PlanInsertion(Request("Bloco")).Insertion!.Lines[0];
        var centro = engine.PlanInsertion(
            Request("Bloco", alignment: TextAlignment.Center)).Insertion!.Lines[0];

        // Caixa 200 pt, linha bem mais estreita: sobra espaco, e o centro fica
        // na metade dele.
        Assert.Equal(0, esquerda.XOffsetPt, 6);
        Assert.Equal((200 - centro.WidthPt) / 2, centro.XOffsetPt, 6);
    }

    [Fact]
    public void Insercao_AlinhadoADireita_EncostaNoFimDaCaixa()
    {
        var line = new TextEngine()
            .PlanInsertion(Request("Bloco", alignment: TextAlignment.Right))
            .Insertion!.Lines[0];

        Assert.Equal(200 - line.WidthPt, line.XOffsetPt, 6);
    }

    [Fact]
    public void Insercao_Justificado_RecuaQuandoALinhaNaoTemEspaco()
    {
        // A ultima linha de um paragrafo nunca se justifica — isso e tipografia,
        // nao defeito, e nao ha o que avisar. O caso que precisa de aviso e a
        // linha do MEIO sem espaco: ela deveria ser justificada e nao tem onde
        // distribuir a sobra.
        //
        // Medidor fixo (0,5 em por caractere) para o caso nao depender da metrica
        // da fonte instalada: "Bloco" = 30 pt e "Bloco Bloco" = 66 pt, entao uma
        // caixa de 35 pt quebra em duas linhas de uma palavra so.
        var plan = new TextEngine().PlanInsertion(
            Request("Bloco Bloco", boxWidthPt: 35, alignment: TextAlignment.Justified),
            new FixedMeasurer(0.5));

        Assert.True(plan.CanApply, plan.Warning);
        Assert.Equal(2, plan.Insertion!.Lines.Count);
        Assert.True(plan.Insertion.JustificationFellBack);
        Assert.Equal(0, plan.Insertion.Lines[0].WordSpacingPt, 6);
        Assert.Contains("justificacao", plan.Warning);
    }

    [Fact]
    public void Insercao_Justificado_ComEspacoDistribuiTw()
    {
        // O controle do caso acima: mesma medicao fixa, caixa larga o bastante
        // para uma linha de duas palavras com sobra pequena. "Bloco Bloco" =
        // 66 pt numa caixa de 70 pt: sobra 4 pt num espaco (<= 0,5 em = 6 pt).
        var plan = new TextEngine().PlanInsertion(
            Request("Bloco Bloco", boxWidthPt: 70, alignment: TextAlignment.Justified),
            new FixedMeasurer(0.5));

        Assert.True(plan.CanApply, plan.Warning);

        // A linha e a ultima do paragrafo, logo nao se justifica: a sobra fica
        // toda a esquerda e nada e distribuido.
        Assert.False(plan.Insertion!.JustificationFellBack);
        Assert.Equal(0, plan.Insertion.Lines[0].WordSpacingPt, 6);

        // Com uma linha do meio de fato justificavel, o Tw sai.
        var meio = new TextEngine().PlanInsertion(
            Request("Bloco Bloco Bloco", boxWidthPt: 70, alignment: TextAlignment.Justified),
            new FixedMeasurer(0.5));

        Assert.True(meio.CanApply, meio.Warning);
        Assert.True(meio.Insertion!.Lines.Count > 1, "o caso nao quebrou em linhas");
        Assert.True(
            meio.Insertion.Lines[0].WordSpacingPt > 0,
            "a linha do meio nao recebeu Tw");
        Assert.False(meio.Insertion.JustificationFellBack);
    }

    [Fact]
    public void Insercao_TextoVazio_Recusa()
    {
        var plan = new TextEngine().PlanInsertion(Request("   "));

        Assert.False(plan.CanApply);
        Assert.Contains("Texto vazio", plan.Warning);
    }

    [Fact]
    public void Insercao_FamiliaSemArquivo_Recusa()
    {
        var plan = new TextEngine().PlanInsertion(Request("Bloco", family: "FonteQueNaoExiste"));

        Assert.False(plan.CanApply);
        Assert.Contains("nao esta instalada", plan.Warning);
    }

    [Fact]
    public void Insercao_CaixaLargaZero_Recusa()
    {
        var plan = new TextEngine().PlanInsertion(Request("Bloco", boxWidthPt: 0));

        Assert.False(plan.CanApply);
        Assert.Contains("largura zero", plan.Warning);
    }

    [Fact]
    public void Insercao_PalavraMaiorQueACaixa_Recusa()
    {
        var plan = new TextEngine().PlanInsertion(
            Request("Supercalifragilisticoespialidoso", boxWidthPt: 20));

        Assert.False(plan.CanApply);
        Assert.Contains("nao cabe", plan.Warning);
    }

    [Theory]
    [InlineData("Cambria Math", "CambriaMath", "Área π")]
    [InlineData("Cambria Math", "CambriaMath", "Área 𝑥 + 𝛑")]
    [InlineData("MS UI Gothic", "MS-UIGothic", "日本語")]
    [InlineData("MS UI Gothic", "MS-UIGothic", "日本  ABC  語")]
    public void InstalledCollectionFaceIsEmbeddedAndSearchableAfterSaving(string family, string postScript, string text)
    {
        var choice = Assert.IsType<FontChoice>(new WindowsFontCatalog().Find(family));
        Assert.EndsWith(".ttc", choice.FilePath, StringComparison.OrdinalIgnoreCase);
        var path = choice.GetEmbeddingPath();
        Assert.NotNull(path);
        using var expected = SkiaSharp.SKTypeface.FromFamilyName(family);
        using var face = SkiaSharp.SKTypeface.FromFile(path);
        Assert.Equal(postScript, face.PostScriptName);
        Assert.Equal(family, TextEngine.FamilyFromBaseFont("ABCDEF+" + postScript));
        Assert.Equal(expected.GetTableData(0x676c7966), face.GetTableData(0x676c7966));
        var plan = new TextEngine().PlanInsertion(Request(text, family: family));
        Assert.True(plan.CanApply, plan.Warning);
        var output = Path.GetTempFileName();
        try
        {
            new IncrementalPatchWriter().Apply(AnalysisTestSupport.CorpusPath(CorpusFile), output, [plan]);
            var block = Assert.Single(new PdfAnalyzer().Analyze(output).Pages[0].TextObjects, t => t.OriginalText == text);
            Assert.Equal(postScript, block.Font!.BaseFont);
            Assert.True(block.Font.IsEmbedded);
            var embedded = PdfEmbeddedTypeface.Read(output, block.Font);
            Assert.NotNull(embedded);
            var program = TrueTypeFontProgram.Load(embedded);
            Assert.True(program!.CoversAll(text));
            Assert.Equal(postScript, program.PostScriptName);
        }
        finally { File.Delete(output); }
    }

    [Fact]
    public void SupplementaryMathCharactersShareAFontAcrossPlansAndJustifyAtWholeGlyphs()
    {
        const string text = "𝑥 𝑦 𝑧 𝑥 𝑦 𝑧 𝑥 𝑦 𝑧 𝑥";
        var engine = new TextEngine();
        var a = engine.PlanInsertion(Request(text, family: "Cambria Math", boxWidthPt: 41, alignment: TextAlignment.Justified));
        var b = engine.PlanInsertion(Request("𝛑 + 𝑥", family: "Cambria Math", baselineY: 400));
        Assert.True(a.CanApply, a.Warning);
        Assert.True(b.CanApply, b.Warning);
        Assert.Contains(a.Insertion!.Lines, line => line.WordSpacingPt > 0);
        Assert.All(a.Insertion.Lines, line => Assert.Equal(2 * line.Text.EnumerateRunes().Count(), line.Encoded.Length));
        var output = Path.GetTempFileName();
        try
        {
            new IncrementalPatchWriter().Apply(AnalysisTestSupport.CorpusPath(CorpusFile), output, [a, b]);
            using var pdf = PdfDocument.Open(output);
            var expected = text.Replace(" ", "") + "𝛑+𝑥";
            var math = pdf.GetPage(1).Letters.Where(l => l.FontName?.Contains("CambriaMath", StringComparison.Ordinal) == true);
            Assert.Equal(expected, string.Concat(math.Select(l => l.Value)).Replace(" ", ""));
            var read = new PdfAnalyzer().Analyze(output).Pages[0].TextObjects.Where(t => t.Font?.BaseFont == "CambriaMath").ToArray();
            var font = Assert.Single(read.Select(t => t.Font).Distinct())!;
            var codes = font.UnicodeToCid!;
            Assert.Equal(4, new[] { "𝑥", "𝑦", "𝑧", "𝛑" }.Select(s => codes[char.ConvertToUtf32(s, 0)]).Distinct().Count());
            Assert.DoesNotContain(codes[' '], new[] { codes[0x1d465], codes[0x1d466], codes[0x1d467] });
            var sourceFace = TrueTypeFontProgram.Load(File.ReadAllBytes(a.Insertion.FontFilePath))!;
            var typingFace = TrueTypeFontProgram.Load(PdfEmbeddedTypeface.Read(output, font, forTyping: true)!)!;
            foreach (var symbol in expected.EnumerateRunes().Distinct())
            {
                int glyph = sourceFace.GetGlyphId(symbol.Value);
                Assert.True(glyph > 0);
                Assert.Equal(glyph, typingFace.GetGlyphId(symbol.Value));
            }
        }
        finally { File.Delete(output); }
    }

    [Fact]
    public void Insercao_UnicodeCompartilhaFonteEReabreComGlifosEPesquisa()
    {
        var engine = new TextEngine();
        var first = engine.PlanInsertion(Request("Bloco ЖИ"));
        var second = engine.PlanInsertion(Request("Ωμέγα", baselineY: 450));
        var western = engine.PlanInsertion(Request("Ação", baselineY: 400));
        Assert.True(first.CanApply && second.CanApply && western.CanApply);
        Assert.True(first.Insertion!.UsesUnicodeFont);
        var source = AnalysisTestSupport.CorpusPath(CorpusFile);
        var output = Path.GetTempFileName();
        try
        {
            new IncrementalPatchWriter().Apply(source, output, [first, second, western]);
            var blocks = new PdfAnalyzer().Analyze(output).Pages[0].TextObjects;
            var russian = Assert.Single(blocks, t => t.OriginalText == "Bloco ЖИ");
            var greek = Assert.Single(blocks, t => t.OriginalText == "Ωμέγα");
            Assert.Same(russian.Font, greek.Font);
            Assert.Equal("Identity-H", greek.Font!.Encoding);
            Assert.True(greek.Font.IsEmbedded);
            Assert.Contains(blocks, t => t.OriginalText == "Ação" && t.Font?.Encoding == "WinAnsiEncoding");
            Assert.True(greek.Quad.Bounds.Width > 20);
            var subsequent = engine.Edit(greek, "μέγα");
            Assert.True(subsequent.CanApply, subsequent.Warning);
            new IncrementalPatchWriter().Apply(output, output, [subsequent]);
            Assert.Contains(new PdfAnalyzer().Analyze(output).Pages[0].TextObjects, t => t.OriginalText == "μέγα");
        }
        finally { File.Delete(output); }
    }

    [Fact]
    public void Insercao_RecusaCaractereQueExigeComposicaoNaoDisponivel()
    {
        var plan = new TextEngine().PlanInsertion(Request("مرحبا"));
        Assert.False(plan.CanApply);
        Assert.Contains("composição", plan.Warning);
    }

    [Fact]
    public void Insercao_CedilhaEAcento_Passam()
    {
        // O caminho feliz do portugues: acento e cedilha estao no WinAnsi.
        var plan = new TextEngine().PlanInsertion(Request("Orçamento: ação"));

        Assert.True(plan.CanApply, plan.Warning);
        Assert.Equal("Orçamento: ação", plan.Insertion!.Lines[0].Text);
    }

    [Fact]
    public void Insercao_ComMedidorInjetado_NaoAbreArquivoDeFonte()
    {
        // O motor aceita um medidor de fora (a UI ja tem um). Com ele o plano
        // nao depende de abrir o arquivo para medir.
        var plan = new TextEngine().PlanInsertion(
            Request("Bloco", boxWidthPt: 200), new FixedMeasurer(0.5));

        Assert.True(plan.CanApply, plan.Warning);
        Assert.NotNull(plan.Insertion);
    }

    // ============================================= B. o comando ----

    [Fact]
    public void BlocoNovo_TemAsMarcasDeBlocoInserido()
    {
        var block = InsertTextCommand.NewBlock(
            2, new ModelBounds(100, 400, 200, 40), "Novo", "Arial", 14, Red, sequence: 3);

        Assert.Equal("p2/new3", block.Id);
        Assert.Equal(2, block.PageIndex);
        Assert.True(block.IsInserted);

        // Nao veio do arquivo: sem texto original, sem stream de origem, sem
        // recurso de fonte — e a matriz e identidade porque o bloco nasce no
        // espaco da pagina.
        Assert.Empty(block.OriginalText);
        Assert.Empty(block.SourceStreamId);
        Assert.Null(block.ResourceName);
        Assert.Equal(ModelMatrix.Identity, block.TransformMatrix);

        Assert.Equal("Novo", block.CurrentText);
        Assert.Equal("Arial", block.CurrentFontFamily);
        Assert.Equal(14, block.CurrentFontSize);
        Assert.Equal(Red, block.CurrentFillColor);
        Assert.True(block.IsModified);
    }

    [Fact]
    public void Comando_InserirEDesfazer_AdicionaERemoveDoModelo()
    {
        var page = new PageModel { PageIndex = 0 };
        var block = InsertTextCommand.NewBlock(
            0, new ModelBounds(72, 400, 200, 40), "Novo", "Arial", 12, ModelColor.Black);

        var cmd = new InsertTextCommand(page, block, new TextEngine());

        cmd.Execute();
        Assert.Same(block, Assert.Single(page.InsertedTextObjects));
        Assert.Same(block, cmd.Block);

        cmd.Undo();
        Assert.Empty(page.InsertedTextObjects);

        // Refazer recoloca o MESMO objeto: recriar um equivalente perderia
        // qualquer edicao que o usuario tivesse feito depois de inserir.
        cmd.Execute();
        Assert.Same(block, Assert.Single(page.InsertedTextObjects));
    }

    [Fact]
    public void Comando_PaginaDiferenteDoBloco_Recusa()
    {
        var page = new PageModel { PageIndex = 0 };
        var block = InsertTextCommand.NewBlock(
            1, new ModelBounds(72, 400, 200, 40), "Novo", "Arial", 12, ModelColor.Black);

        Assert.Throws<ArgumentException>(
            () => new InsertTextCommand(page, block, new TextEngine()));
    }

    [Fact]
    public void Comando_BlocoVazio_NaoEhComando()
    {
        var page = new PageModel { PageIndex = 0 };
        var block = InsertTextCommand.NewBlock(
            0, new ModelBounds(72, 400, 200, 40), "   ", "Arial", 12, ModelColor.Black);

        var error = Assert.Throws<InvalidOperationException>(
            () => new InsertTextCommand(page, block, new TextEngine()));

        Assert.Contains("Texto vazio", error.Message);
        Assert.Empty(page.InsertedTextObjects);
    }

    [Fact]
    public void Comando_DescreveEDescreveNoJournal()
    {
        var page = new PageModel { PageIndex = 0 };
        var block = InsertTextCommand.NewBlock(
            0, new ModelBounds(72, 400, 200, 40), "Novo bloco", "Arial", 12, ModelColor.Black);
        var cmd = new InsertTextCommand(page, block, new TextEngine());

        Assert.Contains("Inserir", cmd.Description);
        Assert.Contains("Novo bloco", cmd.Description);

        var record = cmd.Serialize();
        Assert.Equal("p0/new1", record.ObjectHash);
        Assert.Contains("InsertTextCommand", record.Type);
        Assert.Contains("\"pageIndex\":0", record.Payload);
    }

    [Fact]
    public void Comando_NaoCoalesce()
    {
        var page = new PageModel { PageIndex = 0 };
        var engine = new TextEngine();
        var primeiro = new InsertTextCommand(
            page, InsertTextCommand.NewBlock(0, new ModelBounds(72, 400, 200, 20), "A", "Arial", 12, ModelColor.Black, sequence: 1), engine);
        var segundo = new InsertTextCommand(
            page, InsertTextCommand.NewBlock(0, new ModelBounds(72, 300, 200, 20), "B", "Arial", 12, ModelColor.Black, sequence: 2), engine);

        Assert.False(segundo.TryCoalesce(primeiro));
    }

    // ===================================== C. a coleta para o Save ----

    [Fact]
    public void Coleta_BlocoInserido_GeraPlanoDeInsercao()
    {
        var page = new PageModel { PageIndex = 0 };
        page.InsertedTextObjects.Add(InsertTextCommand.NewBlock(
            0, new ModelBounds(72, 400, 200, 40), "Novo", "Arial", 12, ModelColor.Black));

        var plans = EditPlanBuilder.CollectDirtyPlans([page], new TextEngine());

        var plan = Assert.Single(plans);
        Assert.NotNull(plan.Insertion);
        Assert.True(plan.CanApply, plan.Warning);
        Assert.True(EditPlanBuilder.HasUnsavedEdits([page]));
    }

    [Fact]
    public void Coleta_BlocoEsvaziado_NaoGeraPlano()
    {
        // O usuario apagou o que tinha digitado: nao ha o que gravar, e um plano
        // recusado aqui travaria o Save inteiro por causa de um bloco vazio.
        var page = new PageModel { PageIndex = 0 };
        var block = InsertTextCommand.NewBlock(
            0, new ModelBounds(72, 400, 200, 40), "Novo", "Arial", 12, ModelColor.Black);
        block.CurrentText = "   ";
        page.InsertedTextObjects.Add(block);

        Assert.Empty(EditPlanBuilder.CollectDirtyPlans([page], new TextEngine()));
        Assert.False(EditPlanBuilder.HasUnsavedEdits([page]));
    }

    [Fact]
    public void Coleta_BlocoNovoSemEdicaoDeTexto_GeraPlano()
    {
        // Um bloco novo ja e uma edicao pendente por si: ele nao esta no arquivo.
        var page = new PageModel { PageIndex = 0 };
        page.InsertedTextObjects.Add(InsertTextCommand.NewBlock(
            0, new ModelBounds(72, 400, 200, 40), "Novo", "Arial", 12, ModelColor.Black));

        Assert.True(EditPlanBuilder.HasUnsavedEdits([page]));
    }

    [Fact]
    public void InsertionRequestOf_SaiDoTopoDaCaixa()
    {
        var block = InsertTextCommand.NewBlock(
            0, new ModelBounds(100, 400, 200, 40), "Novo", "Arial", 10, ModelColor.Black);

        var request = EditPlanBuilder.InsertionRequestOf(block);

        Assert.Equal(0, request.PageIndex);
        Assert.Equal(100, request.BaselineX, 6);
        Assert.Equal(200, request.BoxWidthPt, 6);
        Assert.Equal(10, request.FontSizePt, 6);
        Assert.Equal("Novo", request.Text);
        Assert.Equal("Arial", request.Family);

        // Topo da caixa (440) menos a fracao de ascendente do LayoutEngine:
        // usar o fundo colocaria o texto dentro da caixa em vez de sobre a
        // primeira linha dela.
        Assert.Equal(440 - (10 * LayoutEngine.AscentFactor), request.BaselineY, 6);
    }

    // ======================================== D. a gravacao (writer) ----

    [Fact]
    public void Writer_Insercao_NaoTocaNoConteudoOriginalDoArquivo()
    {
        var original = AnalysisTestSupport.CorpusPath(CorpusFile);
        var before = AnalysisTestSupport.DecodePageContentStream(CorpusFile, 0);

        var temp = Path.GetTempFileName();
        File.Copy(original, temp, overwrite: true);

        try
        {
            var engine = new TextEngine();
            var block = InsertTextCommand.NewBlock(
                0, new ModelBounds(72, 200, 260, 40), "Bloco novo inserido", "Arial", 14, Red);
            var plan = engine.PlanInsertion(EditPlanBuilder.InsertionRequestOf(block));

            Assert.True(plan.CanApply, plan.Warning);

            new IncrementalPatchWriter().Apply(temp, temp, [plan]);

            // 1. A regra de ouro: o original e prefixo byte-identico do salvo.
            var originalBytes = File.ReadAllBytes(original);
            var savedBytes = File.ReadAllBytes(temp);
            Assert.True(savedBytes.Length > originalBytes.Length, "o writer nao anexou nada");
            Assert.True(
                savedBytes.AsSpan(0, originalBytes.Length).SequenceEqual(originalBytes),
                "o prefixo do salvo nao e byte-identico ao original");

            // 2. O conteudo original da pagina esta intacto — byte a byte. Este
            //    e o DoD "o conteudo original continua intacto": um writer que
            //    reescrevesse o stream passaria na leitura do texto e falharia
            //    aqui.
            var after = AnalysisTestSupport.DecodePageContentStreamFromPath(temp, 0, streamIndex: 0);
            Assert.Equal(before, after);

            // 3. O bloco novo esta num stream PROPRIO, anexado depois do
            //    original no array de /Contents.
            var inserted = AnalysisTestSupport.DecodePageContentStreamFromPath(temp, 0, streamIndex: 1);
            var insertedText = Latin1.GetString(inserted);
            Assert.Contains("Bloco novo inserido", insertedText);
            Assert.Contains("Tf", insertedText);
            Assert.Contains("1 0 0 rg", insertedText);
            Assert.Contains("Tj", insertedText);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    [Fact]
    public void Writer_Insercao_TextoApareceParaOPdfPigEOPdfium()
    {
        var temp = Path.GetTempFileName();
        File.Copy(AnalysisTestSupport.CorpusPath(CorpusFile), temp, overwrite: true);

        try
        {
            var before = ExtractText(temp);
            Assert.DoesNotContain("XYZ Bloco Novo", before);

            var block = InsertTextCommand.NewBlock(
                0, new ModelBounds(72, 200, 260, 40), "XYZ Bloco Novo", "Arial", 14, Red);
            var plan = new TextEngine().PlanInsertion(EditPlanBuilder.InsertionRequestOf(block));
            Assert.True(plan.CanApply, plan.Warning);

            new IncrementalPatchWriter().Apply(temp, temp, [plan]);

            var after = ExtractText(temp);
            Assert.Contains("XYZ Bloco Novo", after);

            // O texto do arquivo continua la — inserir nao substitui.
            foreach (var word in before.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct())
            {
                Assert.Contains(word, after);
            }

            using var pdfium = new PdfiumDocumentService().Open(temp);
            Assert.True(pdfium.PageCount > 0);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    [Fact]
    public void Writer_InsercaoEmPaginaSemTexto_ApareceNoArquivoSalvo()
    {
        // O DoD literal: pagina sem texto nenhum. Sintetica de proposito — e o
        // unico jeito de garantir a pre-condicao.
        var source = Path.Combine(Path.GetTempPath(), $"s11b-vazia-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(source, BuildSyntheticPdf(pageContent: string.Empty));

        try
        {
            Assert.Empty(ExtractText(source));

            var block = InsertTextCommand.NewBlock(
                0, new ModelBounds(40, 300, 200, 30), "Primeiro texto da pagina", "Arial", 12,
                ModelColor.Black);
            var plan = new TextEngine().PlanInsertion(EditPlanBuilder.InsertionRequestOf(block));
            Assert.True(plan.CanApply, plan.Warning);

            new IncrementalPatchWriter().Apply(source, source, [plan]);

            Assert.Contains("Primeiro texto da pagina", ExtractText(source));

            var inserted = Latin1.GetString(
                AnalysisTestSupport.DecodePageContentStreamFromPath(source, 0, streamIndex: 1));
            Assert.Contains("Primeiro texto da pagina", inserted);
        }
        finally
        {
            File.Delete(source);
        }
    }

    [Fact]
    public void Writer_InsercaoEmPaginaSemTextoDoCorpus_ApareceNoArquivoSalvo()
    {
        // hard-12 e uma pagina REAL do corpus sem nenhum texto: 40 retangulos e
        // 8 linhas, e nada mais. E o caso do DoD "inserir texto novo em pagina
        // que nao tinha texto" com um arquivo que o teste nao montou.
        const string file = "hard-12-vetorial-sem-texto.pdf";

        var model = AnalysisTestSupport.Analyze(file);
        Assert.Empty(model.Pages[0].TextObjects);

        var temp = Path.GetTempFileName();
        File.Copy(AnalysisTestSupport.CorpusPath(file), temp, overwrite: true);

        try
        {
            Assert.Empty(ExtractText(temp));

            var block = InsertTextCommand.NewBlock(
                0, new ModelBounds(60, 790, 240, 30), "Texto em pagina sem texto", "Arial", 12,
                ModelColor.Black);
            var plan = new TextEngine().PlanInsertion(EditPlanBuilder.InsertionRequestOf(block));
            Assert.True(plan.CanApply, plan.Warning);

            new IncrementalPatchWriter().Apply(temp, temp, [plan]);

            var after = ExtractText(temp);
            Assert.Contains("Texto", after);
            Assert.Contains("pagina", after);

            var originalBytes = File.ReadAllBytes(AnalysisTestSupport.CorpusPath(file));
            var savedBytes = File.ReadAllBytes(temp);
            Assert.True(
                savedBytes.AsSpan(0, originalBytes.Length).SequenceEqual(originalBytes),
                "o prefixo do salvo nao e byte-identico ao original");

            // O conteudo vetorial continua intacto: o writer nao reescreveu o
            // stream, so anexou um novo.
            var before = AnalysisTestSupport.DecodePageContentStream(file, 0);
            var afterStream = AnalysisTestSupport.DecodePageContentStreamFromPath(temp, 0, streamIndex: 0);
            Assert.Equal(before, afterStream);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Writer_Insercao_IsolaEscalaRecorteEEstadoAberto(bool separateStreams)
    {
        var source = Path.Combine(Path.GetTempPath(), $"s11b-q-{Guid.NewGuid():N}.pdf");
        var control = Path.ChangeExtension(source, ".control.pdf");
        const string transform = "q 1.5 0 0 1.5 30 30 cm 0 0 120 45 re W n ";
        const string title = "BT /F1 12 Tf 4 14 Td (Original) Tj ET";
        var original = separateStreams ? BuildSyntheticPdf(transform, nextStream: title) : BuildSyntheticPdf(transform + title);
        File.WriteAllBytes(source, original);
        File.WriteAllBytes(control, BuildSyntheticPdf(transform + title + " Q"));

        try
        {
            var block = InsertTextCommand.NewBlock(
                0, new ModelBounds(40, 300, 200, 30), "Novo", "Arial", 12, ModelColor.Black);
            var plan = new TextEngine().PlanInsertion(EditPlanBuilder.InsertionRequestOf(block));
            Assert.True(plan.CanApply, plan.Warning);

            var writer = new IncrementalPatchWriter();
            writer.Apply(source, source, [plan]);
            writer.Apply(control, control, [plan]);
            Assert.True(File.ReadAllBytes(source).AsSpan().StartsWith(original));
            Assert.Contains("Original", ExtractText(source));
            Assert.Contains("Novo", ExtractText(source));
            var service = new PdfiumDocumentService();
            using var expectedDoc = service.Open(control);
            using var actualDoc = service.Open(source);
            using var expected = expectedDoc.RenderPage(0, 1);
            using var actual = actualDoc.RenderPage(0, 1);
            Assert.True(actual.GetPixelSpan().SequenceEqual(expected.GetPixelSpan()));
            Assert.Contains(Enumerable.Range(65, 42), y => Enumerable.Range(38, 48).Any(x => actual.GetPixel(x, y).Red < 160));
        }
        finally
        {
            File.Delete(source);
            File.Delete(control);
        }
    }

    [Fact]
    public void Writer_Insercao_EstadoNeutro_ComQBalanceado_Passa()
    {
        // O controle do caso acima: mesma pagina, mas com o q fechado. Sem este
        // par, o teste anterior passaria com um writer que recusa tudo.
        var source = Path.Combine(Path.GetTempPath(), $"s11b-qok-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(
            source,
            BuildSyntheticPdf("q 1 0 0 1 30 30 cm BT /F1 12 Tf 0 0 Td (Original) Tj ET Q"));

        try
        {
            var block = InsertTextCommand.NewBlock(
                0, new ModelBounds(40, 300, 200, 30), "Novo", "Arial", 12, ModelColor.Black);
            var plan = new TextEngine().PlanInsertion(EditPlanBuilder.InsertionRequestOf(block));

            new IncrementalPatchWriter().Apply(source, source, [plan]);

            Assert.Contains("Novo", ExtractText(source));
            Assert.Contains("Original", ExtractText(source));
        }
        finally
        {
            File.Delete(source);
        }
    }

    [Fact]
    public void Writer_Insercao_TrechoNovoVemEntreQeQ()
    {
        // O bloco novo e anexado ao fim do content stream e emite `0 Tr`,
        // `100 Tz`, `0 Ts`, `0 Tc 0 Tw`, `Tf`, cor e `Tm`. Sem `q`/`Q` em volta,
        // tudo isso VAZARIA para o que viesse depois — e o estado grafico da
        // pagina deixaria de ser neutro para a proxima edicao.
        //
        // Nenhum teste de extracao de texto pega isso: o bloco e o ultimo do
        // stream, entao "o texto aparece" continua verdadeiro com o vazamento.
        // A prova e a tinta do arquivo — o stream que o writer acrescentou.
        var temp = Path.GetTempFileName();
        File.Copy(AnalysisTestSupport.CorpusPath(CorpusFile), temp, overwrite: true);

        try
        {
            var block = InsertTextCommand.NewBlock(
                0, new ModelBounds(72, 200, 260, 40), "XYZ Bloco Novo", "Arial", 14, Red);
            var plan = new TextEngine().PlanInsertion(EditPlanBuilder.InsertionRequestOf(block));
            Assert.True(plan.CanApply, plan.Warning);

            new IncrementalPatchWriter().Apply(temp, temp, [plan]);

            // O stream 0 continua sendo o do arquivo (o writer nao reescreve o
            // original; veja
            // `Writer_Insercao_NaoTocaNoConteudoOriginalDoArquivo`). O trecho
            // novo e um stream seguinte — se nao houver indice 1, nao ha trecho
            // novo e a assercao abaixo nao teria o que medir.
            var novo = Encoding.Latin1.GetString(
                AnalysisTestSupport.DecodePageContentStreamFromPath(temp, 0, streamIndex: 1))
                .TrimEnd() + "\n";

            Assert.StartsWith("q\n", novo, StringComparison.Ordinal);
            Assert.EndsWith("Q\n", novo, StringComparison.Ordinal);

            // E o proprio bloco, nao um `q`/`Q` vazio: o texto esta dentro.
            Assert.Contains("(XYZ Bloco Novo) Tj", novo, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    [Fact]
    public void Writer_Insercao_NaoConfundeQDeStringLiteral()
    {
        // "Q" e "q" aparecem dentro de strings literais e de nomes. Uma busca
        // por texto solto acusaria esta pagina saudavel (falso positivo que
        // desligaria a insercao).
        var source = Path.Combine(Path.GetTempPath(), $"s11b-lit-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(
            source,
            BuildSyntheticPdf("BT /F1 12 Tf 20 100 Td (qcmQ) Tj ET"));

        try
        {
            var block = InsertTextCommand.NewBlock(
                0, new ModelBounds(40, 300, 200, 30), "Novo", "Arial", 12, ModelColor.Black);
            var plan = new TextEngine().PlanInsertion(EditPlanBuilder.InsertionRequestOf(block));

            new IncrementalPatchWriter().Apply(source, source, [plan]);

            Assert.Contains("Novo", ExtractText(source));
        }
        finally
        {
            File.Delete(source);
        }
    }

    [Fact]
    public void Writer_Insercao_RecursosDaPagina_SaoAcrescentadosSemApagarOsExistentes()
    {
        // A pagina do corpus ja tem /Resources com fontes. O bloco novo precisa
        // entrar no MESMO dicionario — sem apagar o que estava la.
        var temp = Path.GetTempFileName();
        File.Copy(AnalysisTestSupport.CorpusPath(CorpusFile), temp, overwrite: true);

        try
        {
            var block = InsertTextCommand.NewBlock(
                0, new ModelBounds(72, 200, 260, 40), "Bloco novo", "Arial", 14, Red);
            var plan = new TextEngine().PlanInsertion(EditPlanBuilder.InsertionRequestOf(block));

            new IncrementalPatchWriter().Apply(temp, temp, [plan]);

            var raw = Latin1.GetString(File.ReadAllBytes(temp));

            // O bloco novo usa um recurso com o prefixo do writer...
            var appended = Regex.Matches(raw, @"/PSF\d+\s+[\d.]+\s+Tf");
            Assert.True(appended.Count > 0, "o trecho inserido nao declara a fonte nova");

            // ...e o texto do arquivo continua sendo desenhado (nao perdemos as
            // fontes originais ao redefinir /Resources).
            Assert.Contains("Amostra 01", ExtractText(temp));
        }
        finally
        {
            File.Delete(temp);
        }
    }

    [Fact]
    public void Writer_Insercao_ComRotacao_UsaOMesmoTrechoNeutro()
    {
        // A pagina com /Rotate 90 sobre MediaBox [0 0 300 400] tem dimensao exibida 400x300.
        // O writer transforma o quadro exibido via matriz cm para o espaco nativo antes
        // de desenhar no mesmo fluxo neutro (BT ... ET).
        var source = Path.Combine(Path.GetTempPath(), $"s11b-rot-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(source, BuildSyntheticPdf("BT /F1 12 Tf 20 100 Td (Original) Tj ET", rotate: 90));

        try
        {
            using var before = EditPixelSupport.Render(source);

            var block = InsertTextCommand.NewBlock(
                0, new ModelBounds(40, 200, 200, 30), "Novo", "Arial", 12, ModelColor.Black);
            var plan = new TextEngine().PlanInsertion(EditPlanBuilder.InsertionRequestOf(block));
            Assert.True(plan.CanApply, plan.Warning);

            new IncrementalPatchWriter().Apply(source, source, [plan]);

            // O trecho novo existe e desenha o texto pedido.
            var inserted = Latin1.GetString(
                AnalysisTestSupport.DecodePageContentStreamFromPath(source, 0, streamIndex: 1));
            Assert.Contains("Novo", inserted);

            // E a pagina renderiza diferente do que renderizava.
            using var after = EditPixelSupport.Render(source);
            var diff = EditPixelSupport.DiffRatio(before, after, exclude: null);
            Assert.True(diff > 0.0005, $"a pagina renderizou identica ({diff:P4})");

            using var pdfium = new PdfiumDocumentService().Open(source);
            Assert.Equal(1, pdfium.PageCount);
        }
        finally
        {
            File.Delete(source);
        }
    }

    // ==================================================== apoio ----

    private static string ExtractText(string path)
    {
        using var doc = PdfDocument.Open(path);
        return string.Join(" ", doc.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text));
    }

    /// <summary>
    /// PDF sintetico de uma pagina, com o content stream que o teste quiser.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que sintetico e nao do corpus.</b> Os dois casos que faltam no
    /// corpus sao exatamente os que a S11b precisa exercitar: pagina
    /// <b>sem texto</b> e pagina com <b>estado grafico nao neutro</b>. Montar o
    /// arquivo aqui deixa a pre-condicao explicita em vez de depender de um PDF
    /// externo que pode mudar.
    /// </para>
    /// <para>
    /// A pagina declara <c>/Helvetica</c> (Standard 14) para o texto que o
    /// proprio teste escreve ser legivel de volta — sem uma fonte em
    /// <c>/Resources</c> o PdfPig nao decodifica o <c>Tj</c> e o controle
    /// "o texto original continua la" passaria sem medir nada.
    /// </para>
    /// </remarks>
    private static byte[] BuildSyntheticPdf(string pageContent, int rotate = 0, string? nextStream = null)
    {
        var rotateEntry = rotate == 0 ? string.Empty : $" /Rotate {rotate}";

        var bodies = new List<(int num, string body)>
        {
            (1, "<< /Type /Catalog /Pages 2 0 R >>"),
            (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            (3, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400]{rotateEntry} " +
                $"/Resources << /Font << /F1 5 0 R >> >> /Contents {(nextStream is null ? 4 : 7)} 0 R >>"),
            (4, $"<< /Length {pageContent.Length} >>\nstream\n{pageContent}\nendstream"),
            (5, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica " +
                "/Encoding /WinAnsiEncoding >>"),
        };
        if (nextStream is not null)
        {
            bodies.Add((6, $"<< /Length {nextStream.Length} >>\nstream\n{nextStream}\nendstream"));
            bodies.Add((7, "[4 0 R 6 0 R]"));
        }

        var count = bodies.Max(b => b.num) + 1;

        using var ms = new MemoryStream();
        ms.Write(Latin1.GetBytes("%PDF-1.7\n"));

        var offsets = new List<(int num, long off)>();
        foreach (var (num, body) in bodies.OrderBy(b => b.num))
        {
            offsets.Add((num, ms.Position));
            ms.Write(Latin1.GetBytes($"{num} 0 obj\n{body}\nendobj\n"));
        }

        var xrefOffset = ms.Position;
        var xref = new StringBuilder();
        xref.Append("xref\n0 ").Append(count).Append('\n');
        xref.Append("0000000000 65535 f \n");

        for (var i = 1; i < count; i++)
        {
            var match = offsets.FirstOrDefault(o => o.num == i);
            xref.Append(match.num == 0 ? "0000000000 65535 f \n" : $"{match.off:D10} 00000 n \n");
        }

        xref.Append("trailer\n<< /Size ").Append(count).Append(" /Root 1 0 R >>\nstartxref\n")
            .Append(xrefOffset).Append("\n%%EOF\n");
        ms.Write(Latin1.GetBytes(xref.ToString()));
        return ms.ToArray();
    }

    /// <summary>Medidor deterministico: 0,5 em por caractere.</summary>
    private sealed class FixedMeasurer(double emPerChar) : IGlyphMeasurer
    {
        public double MeasureEm(string text) => (text?.Length ?? 0) * emPerChar;
    }
}
