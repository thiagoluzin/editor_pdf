using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.ScannedEdit;
using PDFStudio.Tests.Unit.OCR;
using SkiaSharp;

namespace PDFStudio.Tests.Unit.ScannedEdit;

/// <summary>
/// S20c — a sessão de edição: armazém do par (<see cref="OcrPage"/>, camada)
/// (R2 da revisão da S20b), recomposição determinística e <b>um</b> patch por
/// página.
/// </summary>
/// <remarks>
/// <para>
/// <b>O oráculo é o teste da S20.</b> O DoD pede que o patch montado pela
/// sessão seja igual ao montado pelos testes da S20
/// (<see cref="S20Support.Patch"/>): mesmo stream de imagem, byte a byte, e a
/// mesma camada. É o que impede a sessão de inventar uma segunda montagem.
/// </para>
/// <para>
/// <b>O scan é desenhado, não renderizado.</b> O mesmo apoio da S20
/// (<see cref="S20Support.Desenhar"/>) dá verdade conhecida: o resto da imagem
/// não mudou, o texto novo está lá, o texto antigo não sobrou fantasma.
/// </para>
/// </remarks>
public sealed class S20cSessaoTests
{
    [Theory]
    [InlineData("dispose")]
    [InlineData("discard")]
    [InlineData("undo")]
    public async Task CompletionCannotAdoptAfterMutationAtBarrier(string mutation)
    {
        var (sessao, region, _) = Sessao(S20Support.Desenhar([LinhaValor(), LinhaTotal()]));
        using (sessao)
        using (var calculated = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        {
            if (mutation == "undo") { sessao.Prever(region, "PRIMEIRO"); sessao.Aplicar(); }
            sessao.AntesAdocaoParaTeste = () =>
            {
                calculated.Set();
                Assert.True(release.Wait(TimeSpan.FromSeconds(15)));
            };
            var pending = sessao.PreverAsync(region, "SEGUNDO", null, CancellationToken.None);
            Assert.True(calculated.Wait(TimeSpan.FromSeconds(15)));
            if (mutation == "dispose") sessao.Dispose();
            if (mutation == "discard") sessao.DescartarCandidato();
            if (mutation == "undo") Assert.True(sessao.Desfazer());
            release.Set();
            var failure = await Record.ExceptionAsync(() => pending);
            if (mutation == "dispose") Assert.IsType<ObjectDisposedException>(failure);
            else Assert.IsType<InvalidOperationException>(failure);
            Assert.False(sessao.TemCandidato);
            Assert.Empty(sessao.Decisoes);
        }
    }

    private static TestPageFactory.Linha LinhaValor() => new("R$ 500,00", 60f, 330f, S20Support.Corpo);

    private static TestPageFactory.Linha LinhaTotal() => new("TOTAL 900,00", 60f, 560f, S20Support.Corpo);

    private static OCRObject LinhaDoValor(SKBitmap scan) =>
        S20Support.Linha(
            "p0/o0", "R$ 500,00", S20Support.TintaNaFaixa(scan, 285, 345), baseline: 330, corpo: S20Support.Corpo);

    private static OCRObject LinhaDoTotal(SKBitmap scan) =>
        S20Support.Linha(
            "p0/o1", "TOTAL 900,00", S20Support.TintaNaFaixa(scan, 515, 575), baseline: 560, corpo: S20Support.Corpo);

    /// <summary>As peças do OCR: página do reconhecimento, camada do builder e
    /// plano REAL do planejador (a sessão recebe o que a tela receberia).</summary>
    private static (OcrPage Ocr, SearchablePageText Camada, ScannedPagePlan Plano) Pecas(SKBitmap scan, params OCRObject[] linhas)
    {
        var ocr = S20Support.Pagina(linhas);
        var camada = SearchableTextLayerBuilder.FromOcr(
            ocr, S20Support.LarguraPaginaPt, S20Support.AlturaPaginaPt);
        var plano = ScannedEditPlanner.Plan(
            S20Support.Classificacao(PageKind.Scanned),
            ocr,
            [S20Support.Imagem()],
            pageRotation: 0);
        return (ocr, camada, plano);
    }

    /// <summary>Sessão pronta com as duas regiões do scan (valor e total).</summary>
    private static (ScannedEditSession Sessao, ScannedEditRegion RegiaoValor, ScannedEditRegion RegiaoTotal) Sessao(
        SKBitmap scan)
    {
        var (ocr, camada, plano) = Pecas(scan, LinhaDoValor(scan), LinhaDoTotal(scan));
        var sessao = new ScannedEditSession(
            ocr, camada, plano, scan, S20Support.LarguraPaginaPt, S20Support.AlturaPaginaPt);
        return (sessao, plano.Regions[0], plano.Regions[1]);
    }

    [Fact]
    public void RecusaBitmapForaDaGradeDoOcr_NaCriacao()
    {
        // Armadilha 2: o bitmap da sessão tem de vir da escala do plano raster.
        // Um render "de conta nova" com 1 px de diferença... passa na tolerância;
        // com mais que a tolerância, recusa NA CRIAÇÃO — não no primeiro Edit
        // com máscara deslocada e fantasma a 400%.
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var (ocr, camada, plano) = Pecas(scan, LinhaDoValor(scan));
        using var menor = new SKBitmap(S20Support.Largura, S20Support.Altura - 9, SKColorType.Bgra8888, SKAlphaType.Premul);

        var ex = Assert.Throws<ArgumentException>(() => new ScannedEditSession(
            ocr, camada, plano, menor, S20Support.LarguraPaginaPt, S20Support.AlturaPaginaPt));

        Assert.Contains("MESMA resolucao", ex.Message);
        Assert.Contains($"{S20Support.Largura}x{S20Support.Altura - 9}", ex.Message);
    }

    [Fact]
    public void GuardaOParOcrECamada_AArmazemUnificado()
    {
        // R2 da S20b: o OcrPage não pode morrer no outcome — é de onde nascem as
        // regiões do painel. A sessão é a dona do par.
        using var scan = S20Support.Desenhar([LinhaValor(), LinhaTotal()]);
        var (sessao, _, _) = Sessao(scan);

        Assert.Equal(2, sessao.Ocr.Objects.Count);
        Assert.NotEmpty(sessao.Camada.Lines);
        Assert.Equal(S20Support.Largura / S20Support.LarguraPaginaPt, sessao.Escala, 6);
        Assert.True(sessao.Plano.SupportsRegionEditing, sessao.Plano.Reason);
    }

    [Fact]
    public void Prever_NaoMudaEstado_EPreviewEQuatrocentosPorCento()
    {
        using var scan = S20Support.Desenhar([LinhaValor(), LinhaTotal()]);
        var (sessao, regiaoValor, _) = Sessao(scan);
        using var _sessao = sessao;

        var preview = sessao.Prever(regiaoValor, "R$ 750,00");

        // Nada pendente: o preview é composto sobre uma cópia (o Edit nunca
        // altera a entrada) — o estado da sessão segue com zero decisões.
        Assert.Empty(sessao.Decisoes);
        Assert.False(sessao.TemDecisoes);

        // 4× (DoD: zoom 400%) + a margem dos dois lados.
        Assert.Equal(
            (regiaoValor.Bounds.Height + 2 * ScannedTextRenderer.PreviewMargin) * (int)ScannedTextRenderer.PreviewZoom,
            preview.Antes.Height);

        // O "antes" tem a tinta do texto original; o "depois" tem a do novo.
        Assert.True(
            S20Support.PixelsEscuros(preview.Antes, (0, 0, preview.Antes.Width, preview.Antes.Height)) > 0,
            "o preview do antes deveria mostrar o texto original");
        Assert.True(
            S20Support.PixelsEscuros(preview.Depois, (0, 0, preview.Depois.Width, preview.Depois.Height)) > 0,
            "o preview do depois deveria mostrar o texto novo");
    }

    [Fact]
    public void Aplicar_AcumulaEPreviewAprovadoViraEstado()
    {
        using var scan = S20Support.Desenhar([LinhaValor(), LinhaTotal()]);
        var (sessao, regiaoValor, regiaoTotal) = Sessao(scan);
        using var _sessao = sessao;

        _ = sessao.Prever(regiaoValor, "R$ 750,00");
        sessao.Aplicar();
        _ = sessao.Prever(regiaoTotal, "TOTAL 950,00");
        sessao.Aplicar();

        Assert.Equal(2, sessao.Decisoes.Count);
        Assert.Equal("R$ 750,00", sessao.Decisoes[0].NewText);
        Assert.Equal("TOTAL 950,00", sessao.Decisoes[1].NewText);
        Assert.True(sessao.TemDecisoes);
    }

    [Fact]
    public void AplicarSemPrever_E_Recusado()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var (sessao, _, _) = Sessao(scan);
        using var _sessao = sessao;

        Assert.Throws<InvalidOperationException>(sessao.Aplicar);
    }

    [Fact]
    public void DuasRegioes_UmPatch_UmStreamDeImagem()
    {
        // Armadilha 3: N regiões NÃO viram N patches. Cada patch levaria um
        // stream inteiro do scan (~24 MB) e o gravador anexa um corpo por
        // entrada sem dedupe — o patch da sessão sai do tip da cadeia: UM
        // stream, com as duas trocas de texto na camada.
        using var scan = S20Support.Desenhar([LinhaValor(), LinhaTotal()]);
        var (sessao, regiaoValor, regiaoTotal) = Sessao(scan);
        using var _sessao = sessao;

        _ = sessao.Prever(regiaoValor, "R$ 750,00");
        sessao.Aplicar();
        _ = sessao.Prever(regiaoTotal, "TOTAL 950,00");
        sessao.Aplicar();

        var patch = sessao.MontarPatch();

        Assert.NotNull(patch);
        Assert.Single(patch.Images);
        // Um stream só, com as duas trocas de texto na camada:
        Assert.Contains("750,00", string.Join(' ', patch.Layer!.Select(l => l.Text)));
        Assert.Contains("950,00", string.Join(' ', patch.Layer!.Select(l => l.Text)));
    }

    [Fact]
    public void SemDecisoes_PatchENulo_OSaveSegueSoDeCamada()
    {
        // O save da S20b (só camada) não pode mudar de comportamento: sem
        // decisão, a sessão não oferece patch nenhum.
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var (sessao, _, _) = Sessao(scan);
        using var _sessao = sessao;

        Assert.Null(sessao.MontarPatch());
    }

    [Fact]
    public void PatchDaSessao_E_ByteIdentico_AoOraculoDaS20()
    {
        // DoD: o patch montado pela sessao e igual ao montado pelos testes da
        // S20 - mesmo stream de imagem (byte a byte) e a mesma camada.
        using var scan = S20Support.Desenhar([LinhaValor()]);

        // Sessao de UMA linha: o oraculo da S20 onta a pagina do patch com a
        // linha unica (S20Support.Pagina(linha)) - a camada comparada parte
        // do MESMO ORR dos dois lados.
        var (ocr, camada, plano) = Pecas(scan, LinhaDoValor(scan));
        using var sessao = new ScannedEditSession(
            ocr, camada, plano, scan, S20Support.LarguraPaginaPt, S20Support.AlturaPaginaPt);
        var regiaoValor = plano.Regions[0];

        _ = sessao.Prever(regiaoValor, "R$ 750,00");
        sessao.Aplicar();
        var daSessao = sessao.MontarPatch()!;

        // O oraculo: caminho dos testes da S20, mesmo scan, mesma regiao,
        // mesmo texto - uma edicao so.
        using var oraculo = ScannedRegionEditor.Edit(scan, regiaoValor, "R$ 750,00");
        var doOraculo = S20Support.Patch(regiaoValor, oraculo, ocr.Objects[0]);

        Assert.True(
            daSessao.Images[0].Stream.Data.SequenceEqual(doOraculo.Images[0].Stream.Data),
            "o stream da imagem da sessao difere do oraculo da S20");
        Assert.Equal(
            doOraculo.Layer!.Select(l => (l.X, l.BaselineY, l.Width, l.FontSize, l.Text)),
            daSessao.Layer!.Select(l => (l.X, l.BaselineY, l.Width, l.FontSize, l.Text)));
    }

    [Fact]
    public void Desfazer_RecompoeBitmapELinhas_DoOriginal()
    {
        // Armadilha 5: o desfazer NÃO encadeia bitmaps — recompor de forma
        // determinística (original + decisões restantes) devolve o mesmo bitmap
        // e as mesmas linhas. Prova: desfazer a 2ª deixa o patch idêntico ao de
        // uma sessão que só aplicou a 1ª (duas sessões independentes).
        using var scan = S20Support.Desenhar([LinhaValor(), LinhaTotal()]);
        var (sessaoA, regiaoValorA, regiaoTotalA) = Sessao(scan);
        var (sessaoB, regiaoValorB, _) = Sessao(scan);
        using var _a = sessaoA;
        using var _b = sessaoB;

        _ = sessaoA.Prever(regiaoValorA, "R$ 750,00");
        sessaoA.Aplicar();
        _ = sessaoA.Prever(regiaoTotalA, "TOTAL 950,00");
        sessaoA.Aplicar();
        var comDuas = sessaoA.MontarPatch()!;

        Assert.True(sessaoA.Desfazer());
                Assert.Single(sessaoA.Decisoes);

        var comUma = sessaoA.MontarPatch()!;

        // Sessão B aplica só a primeira: o patch dela é o gabarito.
        _ = sessaoB.Prever(regiaoValorB, "R$ 750,00");
        sessaoB.Aplicar();
        var gabarito = sessaoB.MontarPatch()!;

        Assert.True(
            comUma.Images[0].Stream.Data.SequenceEqual(gabarito.Images[0].Stream.Data),
            "o bitmap recomposto após o desfazer difere da sessão equivalente");
        Assert.Equal(
            gabarito.Layer!.Select(l => l.Text),
            comUma.Layer!.Select(l => l.Text));

        // E o desfazer tirou o texto da 2ª região da camada — as linhas são
        // regeneradas junto com o bitmap, não herdadas do estado antigo.
        Assert.DoesNotContain(comUma.Layer!, l => l.Text.Contains("950,00"));
        Assert.Single(comDuas.Layer!, l => l.Text.Contains("950,00"));
    }

    [Fact]
    public void PrevisSubsequente_DescartaAPreviaAnterior_SemVazar()
    {
        // Armadilha 4 (observável na semântica): uma segunda prévia substitui a
        // primeira — nada dela sobrevive na sessão (o bitmap não é referenciado
        // por decisão nenhuma; o Aplicar seguinte promove a NOVA prévia).
        using var scan = S20Support.Desenhar([LinhaValor(), LinhaTotal()]);
        var (sessao, regiaoValor, regiaoTotal) = Sessao(scan);
        using var _sessao = sessao;

        var primeira = sessao.Prever(regiaoValor, "R$ 750,00");
        var segunda = sessao.Prever(regiaoTotal, "TOTAL 950,00");
        sessao.Aplicar();

        Assert.Single(sessao.Decisoes);
        Assert.Equal("TOTAL 950,00", sessao.Decisoes[0].NewText);
        Assert.NotSame(primeira.Depois, segunda.Depois);
    }

    [Fact]
    public void PreverAposAplicar_TrocaOParPromovido_SemVazar()
    {
        // R1 da revisao: o par promovido pelo Aplicar e ESTADO corrente. O
        // Prever seguinte o substitui sem passar pelo descarte do candidato
        // (nulo apos o Aplicar) — sobrescrever sem Dispose vazaria os 3
        // previews de cada decisao aplicada (armadilha 4).
        using var scan = S20Support.Desenhar([LinhaValor(), LinhaTotal()]);
        var (sessao, regiaoValor, regiaoTotal) = Sessao(scan);
        using var _sessao = sessao;

        _ = sessao.Prever(regiaoValor, "R$ 750,00");
        sessao.Aplicar();

        _ = sessao.Prever(regiaoTotal, "TOTAL 950,00");
        sessao.Aplicar();

        Assert.Equal(2, sessao.Decisoes.Count);
    }

    [Fact]
    public void Prever_ComAjusteManual_OTextoSaiDiferenteDoPadrao()
    {
        // S20d: a sessão encaminha as opções ao Edit — um offset muda os pixels
        // do "depois". É o teste que mata a mutação que descarta as opções na
        // fronteira painel → sessão (aí o ajuste manual viraria decoração).
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var (ocr, camada, plano) = Pecas(scan, LinhaDoValor(scan));
        using var sessao = new ScannedEditSession(
            ocr, camada, plano, scan, S20Support.LarguraPaginaPt, S20Support.AlturaPaginaPt);
        var regiao = plano.Regions[0];

        var comAjuste = sessao.Prever(
            regiao, "R$ 750,00", ScannedEditOptions.Default with { OffsetY = 6 });

        // Leitura ANTES do descarte: o registro é "sem posse" (válido até o
        // próximo Prever/Descartar — medido: usar depois é 0xC0000005). A
        // comparação é por METADES: deslocar o texto para baixo move tinta
        // do topo para a base (a contagem total é invariante a translação —
        // não prova nada).
        var largura = comAjuste.Depois.Width;
        var metade = comAjuste.Depois.Height / 2;
        var topoAjuste = S20Support.PixelsEscuros(comAjuste.Depois, (0, 0, largura, metade));
        var baseAjuste = S20Support.PixelsEscuros(comAjuste.Depois, (0, metade, largura, metade));

        sessao.DescartarCandidato();
        var padrao = sessao.Prever(regiao, "R$ 750,00");
        var topoPadrao = S20Support.PixelsEscuros(padrao.Depois, (0, 0, largura, metade));
        var basePadrao = S20Support.PixelsEscuros(padrao.Depois, (0, metade, largura, metade));

        Assert.True(
            topoAjuste < topoPadrao,
            $"o topo nao perdeu tinta ({topoAjuste} vs {topoPadrao}): as opcoes nao chegaram ao Edit");
        Assert.True(
            baseAjuste > basePadrao,
            $"a base nao ganhou tinta ({baseAjuste} vs {basePadrao}): as opcoes nao chegaram ao Edit");
    }

    [Fact]
    public void DescartarASessao_DispoeOriginalECorrente()
    {
        // A sessão é dona do bitmap passado e do estado — fechar o painel não
        // pode deixar ~130 MB pendurados (armadilha 4).
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var (sessao, regiaoValor, _) = Sessao(scan);

        _ = sessao.Prever(regiaoValor, "R$ 750,00");
        sessao.Dispose();

        // Depois do Dispose, qualquer uso é recusa GERENCIADA — o Skia sobre
        // bitmap disposto derruba o host (0xC0000005, medido).
        Assert.Throws<ObjectDisposedException>(() => sessao.Prever(regiaoValor, "outra coisa"));
    }

    // --------------------------------------------------------------- S20e ---

    [Fact]
    public async Task PreverAsync_InstalaCandidatoIgualAoSincrono()
    {
        // O async é um transporte, não outra semântica: mesmo par (região,
        // texto) deixa a sessão no MESMO estado que o sincrono — comparados
        // pelos bitmaps de preview (sem posse: nada de using aqui).
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var (sessao, regiaoValor, _) = Sessao(scan);

        var sync = sessao.Prever(regiaoValor, "R$ 750,00");
        // Captura TUDO antes do descarte: o DescartarCandidato dispõe os
        // bitmaps do preview (contrato "sem posse") — ler depois derruba o
        // host de teste (0xC0000005, medido).
        var larguraSync = sync.Depois.Width;
        var alturaSync = sync.Depois.Height;
        var escurosSync = S20Support.PixelsEscuros(sync.Depois, (0, 0, sync.Depois.Width, sync.Depois.Height));
        sessao.DescartarCandidato();

        var previaAsync = await sessao.PreverAsync(regiaoValor, "R$ 750,00", null, CancellationToken.None);

        Assert.True(sessao.TemCandidato);
        Assert.Equal(larguraSync, previaAsync.Depois.Width);
        Assert.Equal(alturaSync, previaAsync.Depois.Height);
        Assert.Equal(
            escurosSync,
            S20Support.PixelsEscuros(previaAsync.Depois, (0, 0, previaAsync.Depois.Width, previaAsync.Depois.Height)));
    }

    [Fact]
    public async Task PreverAsync_Cancelamento_DevolveOperacaoCancelada_SemCandidato()
    {
        // O token é cooperativo: um cancelamento ANTES do worker iniciar não
        // instala candidato nem vaza a cópia do worker (finally do PreverAsync).
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var (sessao, regiaoValor, _) = Sessao(scan);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => sessao.PreverAsync(regiaoValor, "R$ 750,00", null, cts.Token));

        Assert.False(sessao.TemCandidato);
    }

    [Fact]
    public async Task PreverAsync_ComPreverSincronoNoMeio_RecusaENaoSobrescreveOCandidato()
    {
        // R1 da revisão: o guarda antigo comparava só o bitmap CORRENTE — cego
        // para o Prever sincrono, que troca o CANDIDATO sem tocar o corrente.
        // Dois previews concorrentes deixavam o VENCIDO adotar por último na
        // sessão enquanto a tela mostrava o outro: o Aplicar gravaria a decisão
        // da região da tela com o bitmap editado de outra. A ÉPOCA pega: o
        // Prever sincrono passa pelo DescartarCandidato, que incrementa.
        // Sincronização por costura (PosCopiaParaTeste, acionada depois da
        // cópia e antes do Edit): determinismo por CONSTRUÇÃO — a versão que
        // dependia de timing provou o próprio R1 ao falhar intermitente.
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var (sessao, regiaoValor, _) = Sessao(scan);

        sessao.PosCopiaParaTeste = () => sessao.Prever(regiaoValor, "outro texto");
        var ex = await Record.ExceptionAsync(
            () => sessao.PreverAsync(regiaoValor, "R$ 750,00", null, CancellationToken.None));

        Assert.IsType<InvalidOperationException>(ex);
        Assert.True(sessao.TemCandidato); // o candidato do sincrono sobrevive intacto
        sessao.DescartarCandidato();
    }

    [Fact]
    public async Task PreverAsync_AposAplicar_RecusaComEstadoAndado()
    {
        // Corrida com Aplicar: entre a cópia e o Edit, a UI aplica a prévia
        // anterior — troca o corrente (e incrementa a época). Adotar seria
        // instalar um preview de um passado da página. Mesma costura, mesma
        // determinância por construção.
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var (sessao, regiaoValor, _) = Sessao(scan);

        _ = sessao.Prever(regiaoValor, "outro"); // candidato para poder aplicar
        sessao.PosCopiaParaTeste = () => sessao.Aplicar();

        var ex = await Record.ExceptionAsync(
            () => sessao.PreverAsync(regiaoValor, "R$ 750,00", null, CancellationToken.None));

        Assert.IsType<InvalidOperationException>(ex);

        // A sessão segue utilizável: a recusa não corrompe nada.
        var deNovo = await sessao.PreverAsync(regiaoValor, "R$ 750,00", null, CancellationToken.None);
        Assert.True(sessao.TemCandidato);
        sessao.DescartarCandidato();
    }
}
