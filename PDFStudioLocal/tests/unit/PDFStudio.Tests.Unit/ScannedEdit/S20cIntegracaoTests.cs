using System.Globalization;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.OCR;
using PDFStudio.Rendering;
using PDFStudio.ScannedEdit;
using PDFStudio.Tests.Unit.Analysis;
using PDFStudio.Tests.Unit.OCR;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.Unit.ScannedEdit;

/// <summary>
/// S20c — a cadeia da interface de ponta a ponta: render REAL do Pdfium,
/// armazém, sessão transitória, patch único e gravação incremental.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que este teste existe além dos da sessão e do armazém.</b> Os outros
/// comprovam as peças com bitmap desenhado pelo teste; aqui o bitmap nasce do
/// <b>render do arquivo</b> — o mesmo delegado que a VM passa ao OCR e ao
/// <see cref="ScannedEditStore.MontarPatches"/>. A armadilha 2 da spec (render
/// na escala errada → fantasma) só é capturável com render de verdade: a grade
/// do OCR tem de fechar com os pixels que o produto tem em mãos.
/// </para>
/// <para>
/// <b>Os oráculos, na ordem do DoD:</b> (1) o patch montado pela cadeia da
/// interface é igual ao caminho da S20 sobre o mesmo render (fluxos
/// byte-idênticos e camada tupla a tupla); (2) o arquivo salvo mantém o
/// prefixo byte-idêntico e os pixels fora da região intactos; (3) a busca
/// acha o texto novo e não acha mais o antigo; (4) duas regiões na mesma
/// página produzem UM patch com UM stream — nunca N streams do mesmo XObject.
/// </para>
/// </remarks>
[Collection(OcrCollection.Name)]
public sealed class S20cIntegracaoTests : IDisposable
{
    private const string ValorAntigo = "500,00";
    private const string ValorNovo = "750,00";

    private readonly string _dir = Directory.CreateTempSubdirectory("s20c-integracao-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Temporario preso por handle de leitor: nao invalida o teste.
        }
    }

    [Fact]
    public void CadeiaCompleta_RenderReal_PatchUnicoIgualAoOrcaculo_SalvoEBusca()
    {
        var (documento, store, plano, saida) = Preparar();
        using var doc = documento;

        var regiao = Assert.Single(
            plano.Regions, r => r.CurrentText.Contains(ValorAntigo, StringComparison.Ordinal));

        // O painel decide (uma edicao) e o armazem registra — o caminho da VM.
        var decisao = new ScannedEditDecision(
            regiao,
            regiao.CurrentText.Replace(ValorAntigo, ValorNovo, StringComparison.Ordinal),
            ScannedEditOptions.Default);
        store.AdicionarDecisao(0, decisao);

        // O save monta os patches ANTES de fechar o viewer (o render precisa do
        // documento aberto) — o mesmo sequenciamento da MainViewModel.
        var patches = store.MontarPatches(RenderDe(documento));
        var patch = Assert.Single(patches);

        var salvo = Path.Combine(_dir, "editado.pdf");
        new IncrementalPatchWriter().ApplyScannedEdit(saida.Origem, salvo, [patch]);

        // ---- Oraculo 1: o patch da cadeia e o do caminho da S20, mesmo insumo ----
        // O oraculo executa o Edit sobre o MESMO render e monta pelo BuildPatch
        // classico com a pagina de uma linha so — o fluxo que a S20 gravou.
        var estado = store.Estado(0)!;
        using var renderOraculo = documento.RenderPage(0, estado.Escala, CancellationToken.None);
        using var edicaoOraculo = ScannedRegionEditor.Edit(
            renderOraculo, regiao, decisao.NewText, ScannedEditOptions.Default);
        var ocrDeUmaLinha = new OcrPage
        {
            PageIndex = 0,
            BitmapWidth = saida.Ocr!.BitmapWidth,
            BitmapHeight = saida.Ocr.BitmapHeight,
            Objects = [regiao.Text],
            MeanConfidence = regiao.Text.Confidence,
        };
        var patchOraculo = ScannedEditWriter.BuildPatch(
            regiao, edicaoOraculo, ocrDeUmaLinha,
            estado.PageWidthPt, estado.PageHeightPt);

        Assert.True(
            patch.Images[0].Stream.Data.SequenceEqual(patchOraculo.Images[0].Stream.Data),
            "o stream da cadeia da interface difere do oraculo da S20 sobre o MESMO render");
        Assert.Equal(
            patchOraculo.Layer!.Select(l => (l.X, l.BaselineY, l.Width, l.FontSize, l.Text)),
            patch.Layer!.Select(l => (l.X, l.BaselineY, l.Width, l.FontSize, l.Text)));

        // ---- Oraculo 2: prefixo byte-idêntico e pixels fora da regiao intactos ----
        var bytesOriginais = File.ReadAllBytes(saida.Origem);
        var bytesSalvos = File.ReadAllBytes(salvo);
        Assert.True(bytesSalvos.Length > bytesOriginais.Length);
        Assert.True(
            bytesSalvos.Take(bytesOriginais.Length).SequenceEqual(bytesOriginais),
            "O prefixo do arquivo mudou: a gravacao nao foi incremental.");

        using var antes = S20Support.LerImagem(saida.Origem);
        using var depois = S20Support.LerImagem(salvo);
        var area = regiao.Bounds;
        Assert.Equal(
            0,
            S20Support.DiferencasFora(
                antes, depois,
                (Math.Max(0, area.X - 2), Math.Max(0, area.Y - 2),
                 area.Width + 4, area.Height + 4)));

        // ---- Oraculo 3: a busca e o juiz ----
        using var leitor = PdfDocument.Open(salvo);
        var unidas = string.Join(' ', leitor.GetPage(1).GetWords().Select(w => w.Text));
        Assert.Contains(ValorNovo, unidas, StringComparison.Ordinal);
        Assert.DoesNotContain(ValorAntigo, unidas, StringComparison.Ordinal);
    }

    [Fact]
    public void DuasRegioes_NaMesmaPagina_UmPatchComUmStreamSo()
    {
        var (documento, store, plano, _) = PrepararComDuasLinhas();
        using var doc = documento;

        // Duas decisoes na MESMA pagina — o caso da armadilha 3.
        foreach (var regiao in plano.Regions.Where(r => r.IsEditable))
        {
            store.AdicionarDecisao(0, new ScannedEditDecision(
                regiao,
                regiao.CurrentText.Replace("Linha", "Troca", StringComparison.Ordinal),
                ScannedEditOptions.Default));
        }

        var patches = store.MontarPatches(RenderDe(documento));
        var patch = Assert.Single(patches);

        // A prova: UM stream — nunca um por regiao (o gravador anexa um corpo
        // por entrada sem dedupe; N-1 seriam bytes mortos no arquivo salvo).
        var imagem = Assert.Single(patch.Images);
        Assert.Equal(plano.Regions.First(r => r.IsEditable).Image.Id, imagem.Image.Id);

        // E a camada leva as DUAS trocas (uma camada so, com o estado final).
        var textos = string.Join(' ', patch.Layer!.Select(l => l.Text));
        Assert.Contains("Troca A", textos, StringComparison.Ordinal);
        Assert.Contains("Troca B", textos, StringComparison.Ordinal);
    }

    /// <summary>
    /// A cadeia de producao inteira, sem bitmap fabricado: PDF sintetico →
    /// <see cref="PdfiumDocumentService"/> → classificador → OCR na resolucao
    /// da imagem → armazem. Devolve o documento aberto (o chamador dispensa) e
    /// o que a sessao precisa decidir.
    /// </summary>
    private (PdfiumDocument Documento, ScannedEditStore Store, ScannedPagePlan Plano,
        (string Origem, OcrPage Ocr)) Preparar()
    {
        ExigirModelos();

        var scan = S20Support.Desenhar([new("R$ 500,00", 60f, 330f, S20Support.Corpo)]);
        return ExecutarCadeia(scan);
    }

    private (PdfiumDocument Documento, ScannedEditStore Store, ScannedPagePlan Plano,
        (string Origem, OcrPage Ocr)) PrepararComDuasLinhas()
    {
        ExigirModelos();

        var scan = S20Support.Desenhar(
        [
            new TestPageFactory.Linha("Linha A", 60f, 260f, S20Support.Corpo),
            new TestPageFactory.Linha("Linha B", 60f, 340f, S20Support.Corpo),
        ]);
        return ExecutarCadeia(scan);
    }

    /// <summary>
    /// Os modelos sao requisito: sem eles a cadeia nao pode ser provada, e
    /// passar em silencio diria que ela funciona numa maquina sem OCR (o mesmo
    /// padrao honesto da S20).
    /// </summary>
    private static void ExigirModelos() =>
        Assert.True(
            OcrTestSupport.ModelosPresentes,
            $"Os modelos de OCR nao estao em '{OcrTestSupport.ModelDirectory}': sem eles este " +
            "teste nao tem como rodar, e passar em silencio diria que a cadeia funciona numa " +
            "maquina sem OCR instalado.");

    private (PdfiumDocument Documento, ScannedEditStore Store, ScannedPagePlan Plano,
        (string Origem, OcrPage Ocr)) ExecutarCadeia(SKBitmap scan)
    {
        var origem = Path.Combine(_dir, $"scan-{Guid.NewGuid():N}.pdf");
        S20Support.EscreverPdf(scan, origem);

        // O caminho de producao: servico de render (Pdfium), nao o bitmap do teste.
        var documento = (PdfiumDocument)new PdfiumDocumentService().Open(origem);

        var modelo = new PdfAnalyzer().Analyze(origem);
        var pagina = modelo.Pages[0];
        var classificacao = new PageClassifier().Classify(pagina);
        Assert.Equal(PageKind.Scanned, classificacao.Kind);

        // O OCR da pagina: o MESMO servico que a VM chama, com o render REAL
        // como delegado (a mesma forma do RenderDelegate do PageOcrService).
        var servicoOcr = new PageOcrService(OcrTestSupport.MotorPadrao);
        var saida = servicoOcr.Executar(
            pagina,
            classificacao,
            (escala, ct) => documento.RenderPage(0, escala, ct),
            CancellationToken.None);

        Assert.True(saida.Ok, saida.Motivo);
        Assert.NotNull(saida.Plano);
        Assert.True(saida.Plano.SupportsRegionEditing, saida.Plano.Reason);

        // O armazem registra o par inteiro — o registro exato da VM (R2).
        var store = new ScannedEditStore();
        store.Registrar(
            saida.Ocr!,
            saida.Plano,
            saida.Camada!,
            pagina.WidthPt,
            pagina.HeightPt,
            1);

        return (documento, store, saida.Plano, (origem, saida.Ocr!));
    }

    /// <summary>O delegado de render que a VM passa ao armazem (documento aberto).</summary>
    private static Func<int, double, SKBitmap> RenderDe(PdfiumDocument documento) =>
        (indice, escala) => documento.RenderPage(indice, escala, CancellationToken.None);
}
