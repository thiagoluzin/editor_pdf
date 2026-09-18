using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Analysis;
using SkiaSharp;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S11b — as duas promessas do DoD que <b>so se provam por pixel</b>: "a cor
/// muda de verdade" e "regioes nao tocadas continuam identicas".
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que nao basta ler o arquivo.</b> "O operador <c>rg</c> esta no
/// stream" e uma assercao sobre o que o writer <i>disse</i>. Um leitor que
/// ignore o operador (ou um <c>Tf</c> reemitido que apague a cor, ou um
/// <c>q</c>/<c>Q</c> desbalanceado) passa nessa assercao e mostra o texto
/// preto. A prova e a <b>tinta renderizada</b>.
/// </para>
/// <para>
/// <b>Sonda ancorada na tinta, nao no modelo.</b> A armadilha ja custou caro no
/// projeto: em <c>hard-09</c> a caixa do modelo termina em 407,86 pt e a tinta
/// vai ate 428 pt (20 pt de diferenca) porque a fonte nao esta embutida e nao
/// declara <c>/Widths</c>. Aqui a sonda e a caixa do objeto <b>dilatada</b> e o
/// primeiro passo e sempre conferir que ela pegou tinta antes — sonda que nao
/// pega nada nao mediu nada.
/// </para>
/// <para>
/// <b>Media nao serve nesta pagina.</b> <c>sample-01</c> tem fundo azul claro
/// (<c>0.75 0.85 0.95 rg</c>) cobrindo quase toda a pagina. A media da caixa
/// seria dominada pelo fundo: 15% de tinta vermelha sobre azul claro ainda da
/// um tom azulado. Por isso a prova <b>conta</b> pixels inequivocamente
/// vermelhos, em vez de tirar media — ver <c>EditPixelSupport.CountWhere</c>.
/// </para>
/// <para>
/// <b>O controle par.</b> "A tinta ficou vermelha" sozinho passaria com um
/// writer que pinta a pagina inteira de vermelho. Por isso todo caso tem o par:
/// fora da regiao editada, a imagem tem de estar <b>identica</b>.
/// </para>
/// </remarks>
public sealed class TextStylePixelTests
{
    private const string CorpusFile = "sample-01-texto-1pagina.pdf";

    /// <summary>Acima disto, a regiao intocada deixou de ser "a mesma imagem".</summary>
    private const double MaxDiffOutsideRegion = 0.001;

    private static readonly ModelColor Red = new(255, 255, 0, 0);

    /// <summary>Dilatacao da caixa da sonda, em pontos, para absorver a borda.</summary>
    private const double ProbeMargin = 3.0;

    private static TextEngine Engine() => new();

    private static ModelBounds Dilate(ModelBounds box, double margin) =>
        new(box.Left - margin, box.Bottom - margin, box.Width + (2 * margin), box.Height + (2 * margin));

    // ================================================= A. a cor ----

    [Fact]
    public void CorTrocada_ApareceVermelhaNaTintaRenderizada()
    {
        var (model, target) = FindRestylable();
        var probe = Dilate(target.BoundingBox, ProbeMargin);

        var beforePath = AnalysisTestSupport.CorpusPath(CorpusFile);
        using var before = EditPixelSupport.Render(beforePath, target.PageIndex);

        // Guarda de vacuidade, os dois lados: a sonda precisa pegar a tinta do
        // texto (escura) e a pagina precisa nao ter vermelho nenhum antes.
        var escuroAntes = EditPixelSupport.DarkCount(before, probe);
        var vermelhoAntes = EditPixelSupport.RedDominantCount(before, probe);
        Assert.True(escuroAntes > 20, $"a sonda nao pegou a tinta do texto ({escuroAntes} px escuros)");
        Assert.Equal(0, vermelhoAntes);

        var saved = ApplyColorChange(model, target);

        try
        {
            using var after = EditPixelSupport.Render(saved, target.PageIndex);

            var vermelhoDepois = EditPixelSupport.RedDominantCount(after, probe);
            Assert.True(
                vermelhoDepois > 20,
                $"a tinta nao ficou vermelha de verdade: {vermelhoDepois} px vermelhos " +
                $"(media da caixa {Describe(after, probe)})");

            // O par: o texto que era escuro deixou de ser. Sem isto, "apareceu
            // vermelho" passaria com um writer que pinta a caixa inteira.
            var escuroDepois = EditPixelSupport.DarkCount(after, probe);
            Assert.True(
                escuroDepois < escuroAntes * 0.5,
                $"o texto escuro continua la: {escuroAntes} px antes, {escuroDepois} depois");
        }
        finally
        {
            File.Delete(saved);
        }
    }

    [Fact]
    public void CorTrocada_NaoAlteraNadaForaDaRegiaoEditada()
    {
        // Se a restauracao do operador de cor nao voltar depois do trecho, o
        // texto seguinte do mesmo content stream herda o vermelho — e este
        // teste e o unico que ve isso.
        var (model, target) = FindRestylable();

        var beforePath = AnalysisTestSupport.CorpusPath(CorpusFile);
        var saved = ApplyColorChange(model, target);

        try
        {
            using var before = EditPixelSupport.Render(beforePath, target.PageIndex);
            using var after = EditPixelSupport.Render(saved, target.PageIndex);

            var region = EditPixelSupport.ToPixels(Dilate(target.BoundingBox, ProbeMargin), before.Height);
            var diff = EditPixelSupport.DiffRatio(before, after, region);

            Assert.True(
                diff <= MaxDiffOutsideRegion,
                $"fora da regiao editada {diff:P2} dos pixels mudaram " +
                $"(limite {MaxDiffOutsideRegion:P2}) — a edicao vazou para o resto da pagina");
        }
        finally
        {
            File.Delete(saved);
        }
    }

    [Fact]
    public void CorTrocada_AlteraAPropriaRegiao()
    {
        // O outro lado do par: se a regiao editada NAO mudasse, o teste de
        // "nada mudou fora" passaria com um writer que nao grava nada.
        var (model, target) = FindRestylable();

        var beforePath = AnalysisTestSupport.CorpusPath(CorpusFile);
        var saved = ApplyColorChange(model, target);

        try
        {
            using var before = EditPixelSupport.Render(beforePath, target.PageIndex);
            using var after = EditPixelSupport.Render(saved, target.PageIndex);

            var region = EditPixelSupport.ToPixels(Dilate(target.BoundingBox, ProbeMargin), before.Height);
            var inside = EditPixelSupport.DiffRatioInside(before, after, region);

            Assert.True(
                inside > 0.05,
                $"so {inside:P2} dos pixels da regiao editada mudaram — a cor nao chegou ao desenho");
        }
        finally
        {
            File.Delete(saved);
        }
    }

    [Fact]
    public void CorTrocada_TextoContinuaLegivelParaOPdfPigEOPdfium()
    {
        // R3 da revisao da S11b: na insercao, "abre em outro leitor" era provado
        // por PdfPig **e** PDFium (`Writer_Insercao_TextoApareceParaOPdfPigEOPdfium`);
        // na troca de estilo a unica prova era o par de PNGs do proprio
        // renderizador do projeto. Este e o mesmo par de leitores, sobre o PDF
        // que o writer gravou.
        //
        // A cor nao e legivel por texto — nenhum extrator devolve "vermelho". O
        // que se afirma aqui e o que um leitor independente consegue ver: o
        // texto continua la, na mesma quantidade, e o arquivo continua abrindo.
        // A cor em si e o objeto dos dois testes de pixel acima.
        var (model, target) = FindRestylable();
        var saved = ApplyColorChange(model, target);

        try
        {
            var antes = Palavras(AnalysisTestSupport.CorpusPath(CorpusFile));
            var depois = Palavras(saved);

            Assert.NotEmpty(antes);

            // Trocar a cor nao pode mudar QUANTAS palavras o leitor ve: um
            // operador reemitido errado (Tf apagado, Tj truncado) faria palavras
            // sumirem ou se partirem em duas.
            Assert.Equal(antes.Count, depois.Count);

            var sumiram = string.Join(", ", antes.Where(w => !depois.Contains(w)));
            Assert.True(
                sumiram.Length == 0,
                $"palavras que o PdfPig deixou de ver depois da troca de estilo: {sumiram}");

            using var pdfium = new PdfiumDocumentService().Open(saved);
            Assert.True(pdfium.PageCount > 0);
        }
        finally
        {
            File.Delete(saved);
        }
    }

    // ============================================= B. a insercao ----

    [Fact]
    public void BlocoInserido_ApareceNaTintaSemMexerNoResto()
    {
        var temp = Path.GetTempFileName();
        File.Copy(AnalysisTestSupport.CorpusPath(CorpusFile), temp, overwrite: true);

        try
        {
            using var before = EditPixelSupport.Render(temp, 0);

            // Faixa sem tinta escura, encontrada por medida — nao por chute. Se
            // o bloco entrasse sobre texto existente, "apareceu vermelho" seria
            // indistinguivel de "mudou de cor".
            var box = FindQuietBand(before);
            var region = EditPixelSupport.ToPixels(Dilate(box, ProbeMargin), before.Height);

            Assert.Equal(0, EditPixelSupport.DarkCount(before, box));
            Assert.Equal(0, EditPixelSupport.RedDominantCount(before, box));

            var block = InsertTextCommand.NewBlock(0, box, "Texto inserido", "Arial", 12, Red);
            var plan = Engine().PlanInsertion(EditPlanBuilder.InsertionRequestOf(block));
            Assert.True(plan.CanApply, plan.Warning);

            new IncrementalPatchWriter().Apply(temp, temp, [plan]);

            using var after = EditPixelSupport.Render(temp, 0);

            var vermelho = EditPixelSupport.RedDominantCount(after, box);
            Assert.True(
                vermelho > 20,
                $"o bloco inserido nao deixou tinta vermelha ({vermelho} px, media {Describe(after, box)})");

            var outside = EditPixelSupport.DiffRatio(before, after, region);
            Assert.True(
                outside <= MaxDiffOutsideRegion,
                $"fora do bloco {outside:P2} dos pixels mudaram (limite {MaxDiffOutsideRegion:P2})");

            var inside = EditPixelSupport.DiffRatioInside(before, after, region);
            Assert.True(inside > 0.01, $"dentro do bloco so {inside:P2} mudou");
        }
        finally
        {
            File.Delete(temp);
        }
    }

    [Fact]
    public void BlocoInserido_EmPaginaSemTexto_ApareceNaTinta()
    {
        // O DoD literal numa pagina sem nada: sintetica, para a pre-condicao
        // ("nao havia texto") ser verificavel.
        var temp = Path.GetTempFileName();
        File.WriteAllBytes(temp, BuildBlankPdf());

        try
        {
            using var before = EditPixelSupport.Render(temp, 0);
            var box = new ModelBounds(80, 300, 220, 24);
            Assert.Equal(0, EditPixelSupport.DarkCount(before, box));

            var block = InsertTextCommand.NewBlock(0, box, "Primeiro texto", "Arial", 14, Red);
            var plan = Engine().PlanInsertion(EditPlanBuilder.InsertionRequestOf(block));
            Assert.True(plan.CanApply, plan.Warning);

            new IncrementalPatchWriter().Apply(temp, temp, [plan]);

            using var after = EditPixelSupport.Render(temp, 0);
            var vermelho = EditPixelSupport.RedDominantCount(after, box);

            Assert.True(vermelho > 20, $"o texto novo nao apareceu ({vermelho} px vermelhos)");
        }
        finally
        {
            File.Delete(temp);
        }
    }

    // ================================================== apoio ----

    /// <summary>
    /// Analisa o corpus e devolve o primeiro bloco que aceita troca de cor.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Analise propria, sem o cache de <c>AnalysisTestSupport.Analyze</c>.</b>
    /// Estes testes <b>mudam o modelo</b> (o comando escreve
    /// <c>CurrentFillColor</c>). O cache devolve a mesma instancia para toda a
    /// suite, e xUnit roda classes diferentes em paralelo: a mutacao de um teste
    /// apareceria no meio do teste de outro arquivo. Analisar de novo custa
    /// milissegundos e elimina a classe inteira de falhas intermitentes.
    /// </para>
    /// <para>
    /// Guarda de vacuidade: sem um bloco reestilizavel o teste <b>falha</b> em
    /// vez de passar sem medir.
    /// </para>
    /// </remarks>
    private static (PdfDocumentModel Model, TextObject Target) FindRestylable()
    {
        var model = new PdfAnalyzer().Analyze(AnalysisTestSupport.CorpusPath(CorpusFile));
        var engine = Engine();

        foreach (var page in model.Pages)
        {
            foreach (var obj in page.TextObjects)
            {
                if (obj.CurrentText.Length == 0)
                {
                    continue;
                }

                if (engine.EditWithStyle(obj, obj.CurrentText, new TextStyleRequest(FillColor: Red), null).CanApply)
                {
                    return (model, obj);
                }
            }
        }

        throw new InvalidOperationException(
            $"guarda de vacuidade: '{CorpusFile}' nao tem bloco que aceite troca de cor");
    }

    /// <summary>Aplica a troca de cor no modelo e grava; devolve o caminho salvo.</summary>
    /// <summary>Palavras que o <b>PdfPig</b> ve, em ordem de leitura.</summary>
    private static List<string> Palavras(string path)
    {
        using var doc = UglyToad.PdfPig.PdfDocument.Open(path);
        return doc.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text).ToList();
    }

    private static string ApplyColorChange(PdfDocumentModel model, TextObject target)
    {
        var engine = Engine();
        new ChangeTextStyleCommand(target, new TextStyleRequest(FillColor: Red), engine).Execute();

        var plans = EditPlanBuilder.CollectDirtyPlans(model.Pages, engine);
        Assert.Single(plans);

        var saved = Path.GetTempFileName();
        File.Copy(AnalysisTestSupport.CorpusPath(CorpusFile), saved, overwrite: true);
        new IncrementalPatchWriter().Apply(saved, saved, plans);
        return saved;
    }

    /// <summary>
    /// Faixa horizontal da pagina sem tinta escura, varrida de baixo para cima.
    /// </summary>
    /// <remarks>
    /// <b>Encontrar a faixa, nao chutar.</b> Escolher uma coordenada fixa
    /// ("embaixo deve estar vazio") funciona ate o dia em que o corpus muda de
    /// leiaute, e o teste passaria a medir uma regiao que ja tinha tinta. O
    /// criterio e "sem tinta <b>escura</b>", e nao "sem tinta": a pagina tem
    /// fundo azul claro, que nao e texto nem desenho.
    /// </remarks>
    private static ModelBounds FindQuietBand(SKBitmap page, double widthPt = 200, double heightPt = 20)
    {
        var pageHeightPt = page.Height / EditPixelSupport.Scale;

        for (var bottom = 40.0; bottom < pageHeightPt - 60; bottom += 10)
        {
            var candidate = new ModelBounds(72, bottom, widthPt, heightPt);
            if (EditPixelSupport.DarkCount(page, candidate) == 0)
            {
                return candidate;
            }
        }

        throw new InvalidOperationException(
            "guarda de vacuidade: nenhuma faixa sem tinta escura encontrada na pagina");
    }

    private static string Describe(SKBitmap bitmap, ModelBounds box)
    {
        var (r, g, b, n) = EditPixelSupport.InkColor(bitmap, box);
        return $"R={r:0.#} G={g:0.#} B={b:0.#} em {n} px";
    }

    /// <summary>Uma pagina A4 sem conteudo nenhum.</summary>
    private static byte[] BuildBlankPdf()
    {
        const string page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595.276 841.89] " +
                            "/Resources << >> /Contents 4 0 R >>";

        var bodies = new (int Num, string Body)[]
        {
            (1, "<< /Type /Catalog /Pages 2 0 R >>"),
            (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            (3, page),
            (4, "<< /Length 0 >>\nstream\n\nendstream"),
        };

        var output = new List<byte>();
        output.AddRange(System.Text.Encoding.ASCII.GetBytes("%PDF-1.7\n"));

        var offsets = new List<long>();
        foreach (var (num, body) in bodies)
        {
            offsets.Add(output.Count);
            output.AddRange(System.Text.Encoding.Latin1.GetBytes($"{num} 0 obj\n{body}\nendobj\n"));
        }

        var xrefOffset = output.Count;
        var xref = new System.Text.StringBuilder();
        xref.Append("xref\n0 ").Append(bodies.Length + 1).Append('\n');
        xref.Append("0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            xref.Append($"{offset:D10} 00000 n \n");
        }

        xref.Append("trailer\n<< /Size ").Append(bodies.Length + 1)
            .Append(" /Root 1 0 R >>\nstartxref\n").Append(xrefOffset).Append("\n%%EOF\n");
        output.AddRange(System.Text.Encoding.ASCII.GetBytes(xref.ToString()));

        return [.. output];
    }
}
