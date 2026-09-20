using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.ScannedEdit;
using PDFStudio.Tests.Unit.OCR;
using SkiaSharp;

namespace PDFStudio.Tests.Unit.ScannedEdit;

/// <summary>
/// S20c — o armazém unificado por página: a fonte única do save (tarefa 1 da
/// spec), sem bitmap vivendo em estado.
/// </summary>
/// <remarks>
/// <b>As provas aqui são as que o estado solto da S20b não dava:</b> pendência
/// de página A não vaza na página B (armadilha 6), re-OCR substitui e descarta
/// decisões, e o save monta um patch por página com decisões — cada um por uma
/// sessão transitória que morre no retorno (armadilha 4).
/// </remarks>
public sealed class S20cStoreTests
{
    private static TestPageFactory.Linha LinhaValor() => new("R$ 500,00", 60f, 330f, S20Support.Corpo);

    private static OCRObject LinhaDoValor(SKBitmap scan) =>
        S20Support.Linha(
            "p0/o0", "R$ 500,00", S20Support.TintaNaFaixa(scan, 285, 345), baseline: 330, corpo: S20Support.Corpo);

    /// <summary>Registra uma página no store com os dados padrão do scan e devolve
    /// o que o painel precisaria para decidir (plano + região).</summary>
    private static ScannedEditRegion RegistrarPagina(
        ScannedEditStore store, int pageIndex, SKBitmap scan, string idLinha, int sharedCount = 1)
    {
        var ocr = S20Support.Pagina(LinhaDoValor(scan));
        var ocrDaPagina = new OcrPage
        {
            PageIndex = pageIndex,
            BitmapWidth = ocr.BitmapWidth,
            BitmapHeight = ocr.BitmapHeight,
            Objects = ocr.Objects,
            MeanConfidence = ocr.MeanConfidence,
            Elapsed = ocr.Elapsed,
            Warning = ocr.Warning,
        };
        var camada = SearchableTextLayerBuilder.FromOcr(
            ocrDaPagina, S20Support.LarguraPaginaPt, S20Support.AlturaPaginaPt);
        var plano = ScannedEditPlanner.Plan(
            S20Support.Classificacao(PageKind.Scanned),
            ocrDaPagina,
            [S20Support.Imagem()],
            pageRotation: 0);
        store.Registrar(ocrDaPagina, plano, camada, S20Support.LarguraPaginaPt, S20Support.AlturaPaginaPt, sharedCount);
        return plano.Regions[0];
    }

    /// <summary>Cópia do render de teste (a sessão assume a posse — cada
    /// chamada tem de devolver um bitmap novo).</summary>
    private static SKBitmap Copiar(SKBitmap origem)
    {
        var copia = new SKBitmap(origem.Width, origem.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(copia);
        canvas.DrawBitmap(origem, 0f, 0f, SKSamplingOptions.Default);
        return copia;
    }

    [Fact]
    public void PendenciaDeUmaPagina_NaoVazaNaOutra()
    {
        // Armadilha 6: chave por PageIndex. A decisão da página 0 não aparece
        // na página 1 — nem nas camadas, nem nas decisões, nem nos patches.
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var store = new ScannedEditStore();
        var regiao0 = RegistrarPagina(store, 0, scan, "p0/o0");
        var regiao1 = RegistrarPagina(store, 1, scan, "p1/o0");

        store.AdicionarDecisao(0, new ScannedEditDecision(regiao0, "R$ 750,00", ScannedEditOptions.Default));

        Assert.Single(store.PaginasComDecisoes);
        Assert.Equal(0, store.PaginasComDecisoes.Single());
        Assert.Empty(store.Estado(1)!.Decisoes);
        Assert.True(store.TemDecisoes);
    }

    [Fact]
    public void ReOcr_SubstituiEDescartaAsDecisoesAnteriores()
    {
        // As decisões antigas referem-se ao par anterior: reaplicá-las sobre o
        // OCR novo seria editar por cima de uma verdade que já não é a mesma.
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var store = new ScannedEditStore();
        var regiao = RegistrarPagina(store, 0, scan, "p0/o0");
        store.AdicionarDecisao(0, new ScannedEditDecision(regiao, "R$ 750,00", ScannedEditOptions.Default));

        var regiaoNova = RegistrarPagina(store, 0, scan, "p0/o0");

        Assert.Empty(store.Estado(0)!.Decisoes);
        Assert.False(store.TemDecisoes);
    }

    [Fact]
    public void PaginaSemOcrRegistrado_RecusaDecisao()
    {
        // Armadilha 9: página sem estado não é "editável" nem "vazia" — não
        // existe. Um painel sobre ela não cria estado por trás.
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var store = new ScannedEditStore();
        var regiao = RegistrarPagina(store, 0, scan, "p0/o0");

        Assert.Throws<InvalidOperationException>(
            () => store.AdicionarDecisao(3, new ScannedEditDecision(regiao, "R$ 750,00", ScannedEditOptions.Default)));
        Assert.Null(store.Estado(3));
    }

    [Fact]
    public void Save_MontaUmPatchPorPagina_ComAsDecisoes()
    {
        // Tarefa 4 + armadilha 3: duas páginas com decisões → dois patches (um
        // por página), cada um com UM stream de imagem; página sem decisão não
        // gera patch (o save dela segue so-de-camada).
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var store = new ScannedEditStore();
        var regiao0 = RegistrarPagina(store, 0, scan, "p0/o0");
        var regiao1 = RegistrarPagina(store, 1, scan, "p1/o0");
        RegistrarPagina(store, 2, scan, "p2/o0"); // sem decisão

        store.AdicionarDecisao(0, new ScannedEditDecision(regiao0, "R$ 750,00", ScannedEditOptions.Default));
        store.AdicionarDecisao(1, new ScannedEditDecision(regiao1, "R$ 950,00", ScannedEditOptions.Default));

        var renders = 0;
        var patches = store.MontarPatches((_, _) => { renders++; return Copiar(scan); });

        Assert.Equal(2, patches.Count);
        Assert.Equal(2, renders); // uma sessão transitória por página COM decisões
        Assert.All(patches, p => Assert.Single(p.Images));
        Assert.Equal([0, 1], [.. patches.Select(p => p.PageIndex).OrderBy(i => i)]);
        Assert.Contains("750,00", string.Join(' ', patches[0].Layer!.Select(l => l.Text)));
    }

    [Fact]
    public void DesfazerNoPainel_SaiDoArmazem_ENaoHaSegundoDesfazer()
    {
        // O par sessao/armazem tem de concordar (marco 4): o Desfazer da tela
        // remove a decisao da FONTE do save — senao o salvar gravaria uma
        // regiao que o usuario ja desfez. E sai a ULTIMA decisao, nao a
        // primeira: desfazer e uma pilha.
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var store = new ScannedEditStore();
        var regiao = RegistrarPagina(store, 0, scan, "p0/o0");
        store.AdicionarDecisao(0, new ScannedEditDecision(regiao, "R$ 750,00", ScannedEditOptions.Default));
        store.AdicionarDecisao(0, new ScannedEditDecision(regiao, "R$ 850,00", ScannedEditOptions.Default));

        Assert.True(store.RemoverUltimaDecisao(0));

        var decisoes = store.Estado(0)!.Decisoes;
        Assert.Single(decisoes);
        Assert.Equal("R$ 750,00", decisoes[0].NewText);
        Assert.True(store.TemDecisoes);

        Assert.True(store.RemoverUltimaDecisao(0));
        Assert.False(store.TemDecisoes);
        Assert.False(store.RemoverUltimaDecisao(0)); // nada a desfazer
    }

    [Fact]
    public void Save_DuasPaginas_CadaPatchSoComAsLinhasDaPropriaPagina()
    {
        // Armadilha 6 no SAVE: a camada de cada patch vem da pagina DO patch —
        // as linhas da outra pagina (com a decisao dela) nao podem vazar.
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var store = new ScannedEditStore();
        var regiao0 = RegistrarPagina(store, 0, scan, "p0/o0");
        var regiao1 = RegistrarPagina(store, 1, scan, "p1/o0");

        store.AdicionarDecisao(0, new ScannedEditDecision(regiao0, "R$ 750,00", ScannedEditOptions.Default));
        store.AdicionarDecisao(1, new ScannedEditDecision(regiao1, "R$ 950,00", ScannedEditOptions.Default));

        var patches = store.MontarPatches((_, _) => Copiar(scan));

        var porPagina = patches.ToDictionary(p => p.PageIndex);
        var texto0 = string.Join(' ', porPagina[0].Layer!.Select(l => l.Text));
        var texto1 = string.Join(' ', porPagina[1].Layer!.Select(l => l.Text));
        Assert.Contains("750,00", texto0);
        Assert.DoesNotContain("950,00", texto0);
        Assert.Contains("950,00", texto1);
        Assert.DoesNotContain("750,00", texto1);
    }

    [Fact]
    public void Camadas_VemDoArmazemParaTodoOSave()
    {
        // O save so-de-camada da S20b continua funcionando — a camada agora
        // vem do dono único (e a instância é a mesma que a tela registrou).
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var store = new ScannedEditStore();
        RegistrarPagina(store, 0, scan, "p0/o0");
        RegistrarPagina(store, 1, scan, "p1/o0");

        var camadas = store.Camadas();

        Assert.Equal(2, camadas.Count);
        Assert.Equal([0, 1], [.. camadas.Select(c => c.PageIndex).OrderBy(i => i)]);
    }

    [Fact]
    public void LimparTudo_CristalaOSalvar()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var store = new ScannedEditStore();
        var regiao = RegistrarPagina(store, 0, scan, "p0/o0");
        store.AdicionarDecisao(0, new ScannedEditDecision(regiao, "R$ 750,00", ScannedEditOptions.Default));

        store.LimparTudo();

        Assert.Empty(store.Paginas);
        Assert.False(store.TemDecisoes);
    }

    [Fact]
    public void XObjectCompartilhado_ContagemNoPatch_EConfirmacaoPropagaAllowShared()
    {
        // Pendência 2 da S20c: a contagem de desenhos medida no registro tem de
        // chegar ao patch (é o que a UI consulta para perguntar) e a
        // confirmação propaga allowShared — sem ela, o writer recusa com
        // motivo (IncrementalPatchWriter); com ela, a troca vale para todas as
        // páginas que desenham a mesma imagem.
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var store = new ScannedEditStore();
        var regiao = RegistrarPagina(store, 0, scan, "p0/o0", sharedCount: 3);
        store.AdicionarDecisao(0, new ScannedEditDecision(regiao, "R$ 750,00", ScannedEditOptions.Default));

        var semConfirmacao = store.MontarPatches((_, _) => Copiar(scan));
        var patch = Assert.Single(semConfirmacao);
        Assert.Equal(3, patch.SharedReferenceCount);
        Assert.False(patch.AllowShared); // a UI pergunta antes de prosseguir

        var comConfirmacao = store.MontarPatches(
            (_, _) => Copiar(scan), allowShared: true);
        var confirmado = Assert.Single(comConfirmacao);
        Assert.True(confirmado.AllowShared);
    }
}
