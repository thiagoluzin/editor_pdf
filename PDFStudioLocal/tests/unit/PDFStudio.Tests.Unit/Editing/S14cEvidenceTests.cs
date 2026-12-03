using System.Globalization;
using System.Text;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Analysis;
using UglyToad.PdfPig;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// Gera a evidencia da S14c em <c>artifacts/analysis/s14c/</c>: o
/// <b>redimensionamento por gesto</b> rodado nos documentos reais do corpus, com
/// os PNGs antes/depois e o levantamento com os numeros.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que o redimensionamento, e nao o movimento nem a exclusao.</b> A S14b
/// ja mediu mover, apagar, trocar e inserir em documento real, com prova de
/// bytes e de tinta. O que ficou de fora foi <b>redimensionar</b> — e e
/// exatamente a operacao que a S14c acrescentou: ate agora o `cm` da imagem so
/// era reescrito com o tamanho de origem.
/// </para>
/// <para>
/// <b>O caminho do gesto entra inteiro no teste.</b> Nao se chama o comando com
/// uma caixa inventada: parte-se do quadrilatero exibido, converte-se o canto
/// para pixels de dispositivo, volta-se para pontos e <b>so entao</b> se pergunta
/// qual alca o ponteiro pegou. E o mesmo caminho que
/// <c>PdfViewerViewModel.BeginImageDrag</c> faz — se <c>ToPixels</c> e
/// <c>ToPoints</c> nao fossem inversos, a alca sairia errada aqui e o defeito
/// apareceria so na tela.
/// </para>
/// <para>
/// Como <c>artifacts/</c> esta no <c>.gitignore</c>, a evidencia <b>nao</b> e
/// versionada — ela e regenerada rodando este teste.
/// </para>
/// </remarks>
public sealed class S14cEvidenceTests
{
    private const string MixedFile = "hard-15-misto-imagem-texto.pdf";
    private const string TwoImagesFile = "hard-08-imagens-inline-xobject.pdf";

    /// <summary>A tolerancia de acerto da alca, em pontos, com zoom = 1.</summary>
    /// <remarks>
    /// <b>E <c>HandleHitPx / zoom</c>, e nao um numero escolhido.</b> A alca tem
    /// 8 px de lado na tela em qualquer zoom; com zoom 1, 8 px = 8 pt. O valor
    /// vem de <c>PdfViewerViewModel.HandleHitPx</c>, que o projeto de teste nao
    /// pode ler (nao referencia <c>PDFStudio.UI</c>) — por isso a constante esta
    /// repetida aqui, com o valor escrito.
    /// </remarks>
    private const double HandleTolPt = 8.0;

    private static string Directory =>
        Path.Combine(AnalysisTestSupport.ArtifactsDirectory, "s14c");

    // ========================= A. hard-15: gesto completo ================

    /// <summary>
    /// Redimensiona a imagem do <c>hard-15</c> pelo canto de baixo-direita, com a
    /// alca escolhida pelo caminho do gesto.
    /// </summary>
    /// <remarks>
    /// <b>O arquivo e o certo para isto.</b> Ele tem uma imagem e <b>cinco</b>
    /// blocos de texto, todos <i>dentro</i> da caixa da imagem — e o unico em que
    /// "a imagem mudou de tamanho" pode vir junto de "o texto continua la".
    /// </remarks>
    [Fact]
    public void Gerar_Evidencia_Redimensionar_Por_Gesto_Em_Documento_Real()
    {
        var dir = EnsureDirectory();
        var (model, saved, original, originalPath) = EvidenceSupport.Abrir(MixedFile, "redimensionar-hard-15.pdf", dir);
        var page = model.Pages[0];

        var image = Assert.Single(page.ImageObjects);
        Assert.True(image.CanTransform, "a imagem do hard-15 deveria ter cm proprio dentro de um q.");

        var textoAntes = page.TextObjects.Count;
        Assert.Equal(5, textoAntes);

        var de = image.CurrentBounds;
        Assert.Equal(new ModelBounds(20, 40, 400, 760), de);

        // Medido ANTES do gesto: depois da execucao do comando o modelo ja esta
        // na caixa nova, e imprimir "dpi inicial" com o numero de depois seria um
        // numero errado num relatorio que alguem audita.
        var dpiAntes = image.EffectiveDpi;

        var contentBefore = Encoding.Latin1.GetString(
            AnalysisTestSupport.DecodePageContentStreamFromPath(originalPath, 0));

        // --- o gesto, do quadrilatero ate a alca -------------------------

        var quad = ImageObjectHitTester.DisplayQuad(image);

        // P2 e o canto de baixo-direita na ordem do DisplayQuad, que e a ordem em
        // que o overlay desenha as alcas.
        var geometry = TextObjectHitTester.DisplayGeometry(page, scale: 1.0);
        var cantos = ImageObjectHitTester.DeviceCorners(geometry, quad);
        var ponteiro = geometry.ToPoints(cantos[2].X, cantos[2].Y);

        // O canto foi para pixels de dispositivo e voltou: se as duas conversoes
        // nao fossem inversas, a alca sairia de outro canto.
        Assert.Equal(quad.P2.X, ponteiro.X, 3);
        Assert.Equal(quad.P2.Y, ponteiro.Y, 3);

        var alca = ImageDragPlanner.HandleAt(quad, ponteiro.X, ponteiro.Y, HandleTolPt);
        Assert.Equal(ImageResizeHandle.BottomRight, alca);

        // --- a caixa que o arrasto produz --------------------------------

        // Puxar o canto de baixo-direita para a direita e para CIMA do plano da
        // pagina: cresce 150 pt para a direita e encolhe 500 pt pela base.
        var destino = ImageDragPlanner.BoundsFromDrag(de, alca, dxPt: 150, dyPt: 500);

        Assert.Null(ImageDragPlanner.Problem(de, destino));
        Assert.Equal(new ModelBounds(20, 540, 550, 260), destino);

        // A caixa tem de caber na pagina, senao a faixa nova nao existiria no
        // render e a medicao de tinta abaixo mediria o vazio.
        Assert.True(destino.Right <= page.WidthPt, $"{destino.Right} passou da largura da pagina.");
        Assert.True(destino.Top <= page.HeightPt, $"{destino.Top} passou da altura da pagina.");

        // --- grava -------------------------------------------------------

        new ResizeImageCommand(image, destino).Execute();
        EvidenceSupport.Gravar(saved, model.Pages);
        EvidenceSupport.RegraDeOuro(original, saved);

        var contentAfter = Encoding.Latin1.GetString(
            AnalysisTestSupport.DecodePageContentStreamFromPath(saved, 0));

        // A edicao ficou confinada ao cm: devolver os operandos antigos ao stream
        // novo tem de reconstruir o stream original BYTE A BYTE. E o que prova
        // que redimensionar nao tocou no texto que estava por cima da imagem.
        var operandosAntes = Cm(de);
        var operandosDepois = Cm(destino);
        Assert.NotEqual(contentBefore, contentAfter);
        Assert.Equal(contentBefore, contentAfter.Replace(operandosDepois, operandosAntes, StringComparison.Ordinal));

        var relido = new PdfAnalyzer().Analyze(saved).Pages[0];
        var imagem = Assert.Single(relido.ImageObjects);

        Assert.Equal(destino, imagem.BoundingBox);
        Assert.Equal(5, relido.TextObjects.Count);

        using (var antesPdf = PdfDocument.Open(originalPath))
        using (var depoisPdf = PdfDocument.Open(saved))
        {
            Assert.Equal(antesPdf.GetPage(1).Text, depoisPdf.GetPage(1).Text);
        }

        // --- medicao de tinta --------------------------------------------

        using var antes = EvidenceSupport.Render(originalPath);
        using var depois = EvidenceSupport.Render(saved);

        EvidenceSupport.SavePng(antes, Path.Combine(dir, "redimensionar-hard-15-antes.png"));
        EvidenceSupport.SavePng(depois, Path.Combine(dir, "redimensionar-hard-15-depois.png"));

        // As duas faixas que cada imagem ocupa SOZINHA. Nao se mede a uniao: o
        // hard-15 e um degrade de 4x4 esticado, e esticar de novo reescala o
        // degrade inteiro — a area sobreposta muda por um motivo que nao
        // distingue "a caixa mudou" de "o degrade foi reescalado".
        //
        // O gesto e do canto de baixo-direita: a esquerda e o topo ficam, a
        // direita cresce e a base sobe. As duas faixas saem dessa relacao — e a
        // relacao e ASSERTADA abaixo, senao uma troca de alca no teste deixaria
        // as faixas vazias e as medicoes mediriam o nada.
        Assert.Equal(de.Left, destino.Left, 6);
        Assert.Equal(de.Top, destino.Top, 6);
        Assert.True(destino.Right > de.Right, "o gesto deveria ter alargado a imagem.");
        Assert.True(destino.Bottom > de.Bottom, "o gesto deveria ter subido a base da imagem.");

        var faixaDeixada = ModelBounds.FromEdges(de.Left, de.Bottom, de.Right, destino.Bottom);
        var faixaNova = ModelBounds.FromEdges(de.Right, destino.Bottom, destino.Right, destino.Top);

        // Guarda de vacuidade: sem as duas faixas, as duas medicoes abaixo nao
        // mediriam nada.
        Assert.False(faixaDeixada.IsEmpty, "o redimensionamento nao deixou faixa desocupada na origem.");
        Assert.False(faixaNova.IsEmpty, "o redimensionamento nao deixou faixa nova no destino.");

        // Nenhum dos dois blocos de texto pode cair numa faixa: se cair, a
        // assercao de 90% mediria "o texto continua aqui" como "a imagem nao
        // saiu". A geometria do hard-15 (texto todo acima de y=589) e o que
        // permite este gesto.
        foreach (var texto in page.TextObjects)
        {
            Assert.False(Intersecta(faixaDeixada, texto.BoundingBox), $"{texto.Id} caiu na faixa deixada.");
            Assert.False(Intersecta(faixaNova, texto.BoundingBox), $"{texto.Id} caiu na faixa nova.");
        }

        var saiuDe = EvidenceSupport.DiffNaFaixa(antes, depois, faixaDeixada);
        var chegouEm = EvidenceSupport.DiffNaFaixa(antes, depois, faixaNova);
        var (dentro, fora) = EvidenceSupport.MedirTinta(antes, depois, de.Union(destino));

        Assert.True(saiuDe > 0.9, $"a tinta saiu de so {saiuDe:P1} da faixa que a imagem deixou.");
        Assert.True(chegouEm > 0.9, $"a tinta chegou em so {chegouEm:P1} da faixa nova.");
        Assert.Equal(0.0, fora);

        var report = new StringBuilder();
        report.AppendLine("S14c — redimensionar por gesto em documento real (gerado por S14cEvidenceTests)");
        report.AppendLine();
        report.AppendLine($"arquivo          : {MixedFile}");
        report.AppendLine($"pagina           : {page.WidthPt} x {page.HeightPt} pt");
        report.AppendLine($"imagem           : {image.Id}, {image.WidthInSamples}x{image.HeightInSamples} px," +
            $" cs={image.ColorSpace}");
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"dpi efetivo      : {dpiAntes:0.##} na caixa de origem, {imagem.EffectiveDpi:0.##} na de destino"));
        report.AppendLine($"quadrilatero     : {quad}");
        report.AppendLine($"alca pega        : {alca} (ponto {ponteiro} pt, tolerancia {HandleTolPt} pt)");
        report.AppendLine($"caixa de origem  : {de}");
        report.AppendLine($"caixa de destino : {destino}");
        report.AppendLine($"aviso do motor   : {ImageEngine.LowResolutionWarning(imagem) ?? "sem aviso"}");
        report.AppendLine($"cm de origem     : {operandosAntes}");
        report.AppendLine($"cm gravado       : {operandosDepois}");
        report.AppendLine($"original         : {original.Length} bytes");
        report.AppendLine($"salvo            : {EvidenceSupport.TamanhoDe(saved)} bytes");
        report.AppendLine("prefixo byte-identico: sim");
        report.AppendLine("stream, fora do cm: byte a byte o mesmo (verificado)");
        report.AppendLine($"blocos de texto  : {textoAntes} antes, {relido.TextObjects.Count} depois (texto identico no PdfPig)");
        report.AppendLine();
        report.AppendLine("medicao de tinta (faixas que cada imagem ocupa sozinha):");
        report.AppendLine($"  faixa deixada na origem : {faixaDeixada}");
        report.AppendLine($"  faixa nova no destino   : {faixaNova}");
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"  tinta que SAIU da faixa deixada  : {saiuDe:P1}"));
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"  tinta que CHEGOU na faixa nova   : {chegouEm:P1}"));
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"  uniao das duas caixas (degrade)  : {dentro:P1}"));
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"  FORA das duas caixas (+{EvidenceSupport.BleedPixels}px de folga): {fora:P1}"));
        File.WriteAllText(Path.Combine(dir, "redimensionar-hard-15.txt"), report.ToString(), new UTF8Encoding(false));
    }

    // ============ B. hard-08: redimensionar uma, nao a outra =============

    /// <summary>
    /// Redimensiona a imagem <b>XObject</b> do <c>hard-08</c> e prova que a
    /// imagem <b>inline</b> da mesma pagina ficou intacta.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>E o arquivo em que "uma imagem" pode ser confundida com a outra.</b> As
    /// duas tem o mesmo tamanho (200x80) e ficam na mesma coluna, 140 pt
    /// distantes: um <c>cm</c> reescrito no lugar errado passaria despercebido em
    /// qualquer outro arquivo do corpus.
    /// </para>
    /// <para>
    /// <b>A prova e o stream inteiro, e nao so a caixa.</b> A imagem inline e
    /// escrita por <c>BI..EI</c> no mesmo content stream; comparar o stream
    /// reconstruido byte a byte cobre tambem os bytes dela.
    /// </para>
    /// <para>
    /// <b>Por que o gesto cresce para a ESQUERDA e para CIMA.</b> Medido na
    /// amostragem do render: a imagem do <c>hard-08</c> e 2x2 e o seu quadrante
    /// <i>de baixo-direita e branco puro</i> — e o fundo da pagina tambem e
    /// branco. Crescer para a direita poe justamente a coluna branca na faixa
    /// nova, e "a tinta chegou" mediria <b>50%</b> por construcao (medido: foi
    /// exatamente o que aconteceu, e a assercao falhou por isso, nao por defeito
    /// no redimensionamento). Puxando o canto de cima-esquerda, as duas faixas
    /// caem em conteudo <b>colorido</b> da origem: a faixa deixada na coluna da
    /// esquerda (vermelho em cima, azul embaixo) e a faixa nova na linha de cima
    /// (vermelho e verde).
    /// </para>
    /// </remarks>
    [Fact]
    public void Gerar_Evidencia_Redimensionar_Nao_Toca_Na_Imagem_Vizinha()
    {
        var dir = EnsureDirectory();
        var (model, saved, original, originalPath) = EvidenceSupport.Abrir(TwoImagesFile, "redimensionar-hard-08.pdf", dir);
        var page = model.Pages[0];

        Assert.Equal(2, page.ImageObjects.Count);

        var xobject = page.ImageObjects.Single(i => !i.IsInline);
        var inline = page.ImageObjects.Single(i => i.IsInline);

        Assert.True(xobject.CanTransform, "a XObject do hard-08 deveria ter cm proprio dentro de um q.");
        Assert.True(inline.CanTransform, "o trecho BI/ID/EI permite mover a imagem inline em um estado gráfico isolado.");

        var caixaInlineAntes = inline.CurrentBounds;
        var textoAntes = page.TextObjects.Count;
        var de = xobject.CurrentBounds;

        var contentBefore = Encoding.Latin1.GetString(
            AnalysisTestSupport.DecodePageContentStreamFromPath(originalPath, 0));

        // --- o gesto, pelo canto de cima-esquerda ------------------------

        var quad = ImageObjectHitTester.DisplayQuad(xobject);
        var geometry = TextObjectHitTester.DisplayGeometry(page, scale: 1.0);
        var cantos = ImageObjectHitTester.DeviceCorners(geometry, quad);
        var ponteiro = geometry.ToPoints(cantos[0].X, cantos[0].Y);

        var alca = ImageDragPlanner.HandleAt(quad, ponteiro.X, ponteiro.Y, HandleTolPt);
        Assert.Equal(ImageResizeHandle.TopLeft, alca);

        // Encolhe 40 pt pela esquerda e cresce 40 pt por cima: as duas faixas
        // ficam longe da inline (y 560..640) e do texto (y 497..512).
        var destino = ImageDragPlanner.BoundsFromDrag(de, alca, dxPt: 40, dyPt: 40);

        Assert.Null(ImageDragPlanner.Problem(de, destino));
        Assert.Equal(new ModelBounds(100, 700, 160, 120), destino);

        new ResizeImageCommand(xobject, destino).Execute();
        EvidenceSupport.Gravar(saved, model.Pages);
        EvidenceSupport.RegraDeOuro(original, saved);

        var contentAfter = Encoding.Latin1.GetString(
            AnalysisTestSupport.DecodePageContentStreamFromPath(saved, 0));

        Assert.Equal(contentBefore, contentAfter.Replace(Cm(destino), Cm(de), StringComparison.Ordinal));

        var relido = new PdfAnalyzer().Analyze(saved).Pages[0];
        Assert.Equal(2, relido.ImageObjects.Count);

        var xobjectRelido = relido.ImageObjects.Single(i => !i.IsInline);
        var inlineRelido = relido.ImageObjects.Single(i => i.IsInline);

        Assert.Equal(destino, xobjectRelido.BoundingBox);

        // A inline continua exatamente onde estava, com o mesmo tamanho — e o
        // texto tambem.
        Assert.Equal(caixaInlineAntes, inlineRelido.BoundingBox);
        Assert.Equal(textoAntes, relido.TextObjects.Count);

        using (var antesPdf = PdfDocument.Open(originalPath))
        using (var depoisPdf = PdfDocument.Open(saved))
        {
            Assert.Equal(antesPdf.GetPage(1).Text, depoisPdf.GetPage(1).Text);
        }

        // --- medicao de tinta --------------------------------------------

        using var antes = EvidenceSupport.Render(originalPath);
        using var depois = EvidenceSupport.Render(saved);

        EvidenceSupport.SavePng(antes, Path.Combine(dir, "redimensionar-hard-08-antes.png"));
        EvidenceSupport.SavePng(depois, Path.Combine(dir, "redimensionar-hard-08-depois.png"));

        // O gesto e do canto de cima-esquerda: a direita e a base ficam, a
        // esquerda encolhe e o topo cresce. A relacao e assertada pelo mesmo
        // motivo do hard-15 — sem ela as faixas poderiam sair vazias.
        Assert.Equal(de.Right, destino.Right, 6);
        Assert.Equal(de.Bottom, destino.Bottom, 6);
        Assert.True(destino.Left > de.Left, "o gesto deveria ter encolhido a imagem pela esquerda.");
        Assert.True(destino.Top > de.Top, "o gesto deveria ter crescido a imagem por cima.");

        // A faixa deixada e a coluna que a imagem abandonou; a faixa nova e a
        // linha que ela ganhou por cima. As duas sao um retangulo so porque a
        // caixa nova esta contida na antiga em x e a contem em y.
        var faixaDeixada = ModelBounds.FromEdges(de.Left, de.Bottom, destino.Left, de.Top);
        var faixaNova = ModelBounds.FromEdges(destino.Left, de.Top, destino.Right, destino.Top);

        Assert.False(faixaDeixada.IsEmpty, "o redimensionamento nao deixou faixa desocupada na origem.");
        Assert.False(faixaNova.IsEmpty, "o redimensionamento nao deixou faixa nova no destino.");

        var saiuDe = EvidenceSupport.DiffNaFaixa(antes, depois, faixaDeixada);
        var chegouEm = EvidenceSupport.DiffNaFaixa(antes, depois, faixaNova);
        var (dentro, fora) = EvidenceSupport.MedirTinta(antes, depois, de.Union(destino));

        Assert.True(saiuDe > 0.9, $"a tinta saiu de so {saiuDe:P1} da faixa que a imagem deixou.");
        Assert.True(chegouEm > 0.9, $"a tinta chegou em so {chegouEm:P1} da faixa nova.");

        // Fora das duas caixas da XObject nao mudou UM pixel. A caixa da inline
        // esta fora dessa uniao: e por isso que este numero prova o que o teste
        // promete.
        Assert.Equal(0.0, fora);

        var report = new StringBuilder();
        report.AppendLine("S14c — redimensionar uma imagem sem tocar na vizinha (gerado por S14cEvidenceTests)");
        report.AppendLine();
        report.AppendLine($"arquivo          : {TwoImagesFile}");
        report.AppendLine($"imagem ajustada  : {xobject.Id} (XObject, {xobject.ResourceName})");
        report.AppendLine($"imagem vizinha   : {inline.Id} (inline, CanTransform = {inline.CanTransform})");
        report.AppendLine($"caixa de origem  : {de}");
        report.AppendLine($"caixa de destino : {destino}");
        report.AppendLine($"alca pega        : {alca} (ponto {ponteiro} pt)");
        report.AppendLine($"cm de origem     : {Cm(de)}");
        report.AppendLine($"cm gravado       : {Cm(destino)}");
        report.AppendLine($"original         : {original.Length} bytes");
        report.AppendLine($"salvo            : {EvidenceSupport.TamanhoDe(saved)} bytes");
        report.AppendLine("prefixo byte-identico: sim");
        report.AppendLine("stream, fora do cm: byte a byte o mesmo (a inline e o texto intactos)");
        report.AppendLine($"caixa da inline  : {caixaInlineAntes} antes, {inlineRelido.BoundingBox} depois (inalterada)");
        report.AppendLine();
        report.AppendLine("conteudo da imagem (medido no render, 4 quadrantes):");
        report.AppendLine("  cima-esquerda vermelho, cima-direita verde,");
        report.AppendLine("  baixo-esquerda azul,    baixo-direita BRANCO (igual ao fundo da pagina)");
        report.AppendLine("  -> o gesto cresce para a esquerda e para cima de proposito: crescer para");
        report.AppendLine("     a direita poria a coluna branca na faixa nova e a medicao daria 50%.");
        report.AppendLine();
        report.AppendLine("medicao de tinta:");
        report.AppendLine($"  faixa deixada na origem : {faixaDeixada}");
        report.AppendLine($"  faixa nova no destino   : {faixaNova}");
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"  tinta que SAIU da faixa deixada  : {saiuDe:P1}"));
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"  tinta que CHEGOU na faixa nova   : {chegouEm:P1}"));
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"  FORA das duas caixas (+{EvidenceSupport.BleedPixels}px de folga): {fora:P1}"));
        File.WriteAllText(Path.Combine(dir, "redimensionar-hard-08.txt"), report.ToString(), new UTF8Encoding(false));
    }

    // ================================================== apoio ----

    /// <summary>Os seis operandos do <c>cm</c>, como o motor os escreve.</summary>
    private static string Cm(ModelBounds box) => string.Create(
        CultureInfo.InvariantCulture,
        $"{EvidenceSupport.Num(box.Width)} 0 0 {EvidenceSupport.Num(box.Height)} " +
        $"{EvidenceSupport.Num(box.Left)} {EvidenceSupport.Num(box.Bottom)} cm");

    /// <summary>Duas caixas se sobrepoem em area?</summary>
    private static bool Intersecta(ModelBounds a, ModelBounds b) =>
        a.Left < b.Right && b.Left < a.Right && a.Bottom < b.Top && b.Bottom < a.Top;

    private static string EnsureDirectory()
    {
        var dir = Directory;
        System.IO.Directory.CreateDirectory(dir);
        return dir;
    }
}
