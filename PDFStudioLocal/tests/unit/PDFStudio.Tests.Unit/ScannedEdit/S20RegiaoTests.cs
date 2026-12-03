using PDFStudio.DocumentModel;
using PDFStudio.Imaging;
using PDFStudio.ScannedEdit;
using PDFStudio.Tests.Unit.OCR;
using SkiaSharp;

namespace PDFStudio.Tests.Unit.ScannedEdit;

/// <summary>
/// S20 — edição de região numa página escaneada: os cinco casos do DoD.
/// </summary>
/// <remarks>
/// <para>
/// <b>O que cada caso prova.</b> Papel branco é o caso comum; papel pautado prova
/// que a reconstrução não abre buraco na pauta; fundo cinza prova que a cor do
/// fundo vem do <i>papel</i> e não de um branco fixo; foto com sombra prova que o
/// caminho de inpainting é escolhido quando o fundo tem estrutura; negrito prova
/// que o peso estimado chega ao desenho. Os cinco juntos são o DoD; um só
/// passando não diria nada sobre os outros quatro.
/// </para>
/// <para>
/// <b>A geometria vem do teste, não do OCR.</b> A linha de OCR é construída com a
/// caixa de tinta <b>medida</b> no bitmap desenhado (<c>CaixaDaTinta</c>), então o
/// teste sabe exatamente onde estava o texto antigo. Isso mantém a S20 testável
/// sem depender do reconhecedor; a cadeia completa (OCR real → edição → busca) é
/// testada em <c>S20IntegracaoTests</c>.
/// </para>
/// </remarks>
public sealed class S20RegiaoTests
{
    private static readonly (double X, double Y, double Width, double Height) CaixaDaNota =
        (60, 300, 260, 44);

    [Fact]
    public void A_fonte_escolhida_define_o_avanco_usado_no_desenho()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var region = RegiaoDoValor(scan);
        var style = ScannedTextStyle.FromOcr(region.Text) with { Family = "Courier New", Bold = false, FontSizePx = 38 };
        using var face = SKTypeface.FromFamilyName("Courier New");
        using var font = new SKFont(face, 38) { Subpixel = true };
        const string content = "iiiiWW 123";
        var report = ScannedTextRenderer.Draw(scan, region, content, style);
        Assert.Equal(font.MeasureText(content), report.MeasuredWidthPx, 3);
    }

    [Fact]
    public void PapelBranco_TrocaOValorDaNota_SemFantasma()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var regiao = RegiaoDoValor(scan);

        using var resultado = ScannedRegionEditor.Edit(scan, regiao, "R$ 750,00");
        using var depois = resultado.Image;

        var area = Area(regiao);
        var tinta = S20Support.Tinta(depois);

        // O texto novo existe, cabe na regiao e tem tamanho plausivel: nem um
        // risco de 3 px nem uma mancha cobrindo o papel.
        Assert.True(tinta.Width > 100, $"O texto novo ficou com {tinta.Width:0} px de largura.");
        Assert.InRange(tinta.Width, regiao.Bounds.Width * 0.5, regiao.Bounds.Width * 1.6);
        Assert.InRange(tinta.Height, 20, 60);

        // E nao ha tinta a mais do que havia: o fantasma do texto antigo entraria
        // aqui como tinta extra, e o texto antigo e o novo tem o mesmo numero de
        // caracteres. Comparar a contagem pega o fantasma sem depender de a fonte
        // nova ser igual a antiga.
        var antes = S20Support.PixelsEscuros(scan, area);
        var restante = S20Support.PixelsEscuros(depois, area);
        Assert.InRange(restante, antes * 0.6, antes * 1.5);

        Assert.Equal(BackgroundFill.DominantColor, resultado.Report.BackgroundFill);
        Assert.True(resultado.Report.MaskPixels > 0);
    }

    [Fact]
    public void TextoMaisCurto_NaoDeixaRastroDoAntigo()
    {
        // O teste decisivo do DoD ("sem fantasma"). Encurtando o texto, sobra
        // area dentro da regiao onde NAO pode haver tinta: se a mascara nao
        // pegou o texto antigo inteiro, ele aparece ali.
        //
        // O texto novo e BEM mais curto de proposito. O desenho estica o texto
        // ate 140% para preencher o espaco do antigo (ver ScannedEditOptions),
        // entao um texto um pouco mais curto ainda ocuparia a caixa inteira e
        // nao sobraria faixa nenhuma para medir.
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var regiao = RegiaoDoValor(scan);
        var antiga = S20Support.Tinta(scan);

        using var resultado = ScannedRegionEditor.Edit(scan, regiao, "R$ 5");
        using var depois = resultado.Image;
        var nova = S20Support.Tinta(depois);

        Assert.True(
            nova.Width < antiga.Width - 20,
            $"O texto novo ({nova.Width:0} px) nao e mais estreito que o antigo ({antiga.Width:0} px).");

        var area = Area(regiao);
        var sobra = (
            X: (int)nova.X + (int)nova.Width + 2,
            area.Y,
            Width: Math.Max(1, area.X + area.Width - ((int)nova.X + (int)nova.Width + 2)),
            area.Height);

        Assert.True(sobra.Width > 20, "A faixa de sobra ficou pequena demais para provar nada.");
        Assert.Equal(0, S20Support.PixelsEscuros(depois, sobra));
    }

    [Fact]
    public void FundoCinza_PreencheComACorDoPapel_NaoComBranco()
    {
        using var scan = S20Support.Desenhar([LinhaValor()], FundoScan.Cinza);

        // A região sai da tinta ESCURA da faixa, e não do "não-branco": num papel
        // cinza o papel inteiro é não-branco, e a região degenerava para a página
        // toda. Com a página toda como região, o preenchimento errado se perde na
        // contagem — o fundo de fora já é cinza e a proporção de cinzas continua
        // alta mesmo que a tinta antiga seja pintada de branco.
        var regiao = S20Support.Regiao(S20Support.Linha(
            "p0/o0",
            "R$ 500,00",
            S20Support.LetraNaFaixa(scan, 285, 345),
            baseline: 330,
            corpo: S20Support.Corpo));

        var area = Area(regiao);

        using var resultado = ScannedRegionEditor.Edit(scan, regiao, "R$ 750,00");

        var cor = resultado.Report.DominantColor;
        Assert.NotNull(cor);
        Assert.InRange(cor!.Value.R, 185, 210);

        // O fundo reconstruido e cinza em toda a regiao (menos onde a letra
        // nova esta): o unico jeito de sair branco aqui seria a cor estar fixa.
        var amostras = 0;
        var cinzas = 0;
        var brancos = 0;
        using var depois = resultado.Image;
        // Passo 1: com a região justa (a caixa da letra) e o halo descartado,
        // amostrar de 3 em 3 deixaria poucos pixels para afirmar qualquer coisa.
        for (var y = area.Y + 2; y < area.Y + area.Height - 2; y++)
        {
            for (var x = area.X + 2; x < area.X + area.Width - 2; x++)
            {
                var p = depois.GetPixel(x, y);
                if (p.Red < 100 && p.Green < 100 && p.Blue < 100)
                {
                    continue; // miolo da letra nova
                }

                // Branco e contado ANTES do descarte do halo: e exatamente o
                // pixel que um preenchimento com branco fixo produziria no lugar
                // da tinta antiga.
                if (p.Red > 240 && p.Green > 240 && p.Blue > 240)
                {
                    brancos++;
                    continue;
                }

                // O halo do antialiasing (preto sobre cinza) tem valores entre a
                // tinta e o papel e nao diz nada sobre a cor do preenchimento.
                if (PertoDaTinta(depois, x, y))
                {
                    continue;
                }

                amostras++;
                if (Math.Abs(p.Red - 198) < 12 && Math.Abs(p.Green - 198) < 12)
                {
                    cinzas++;
                }
            }
        }

        Assert.Equal(0, brancos);
        Assert.True(amostras > 200, $"Poucas amostras de fundo ({amostras}).");
        Assert.Equal(amostras, cinzas);
    }

    /// <summary>Verdadeiro quando há tinta num raio de 3 px (o halo da letra).</summary>
    private static bool PertoDaTinta(SKBitmap bitmap, int x, int y)
    {
        for (var dy = -3; dy <= 3; dy++)
        {
            for (var dx = -3; dx <= 3; dx++)
            {
                var px = x + dx;
                var py = y + dy;
                if (px < 0 || py < 0 || px >= bitmap.Width || py >= bitmap.Height)
                {
                    continue;
                }

                var c = bitmap.GetPixel(px, py);
                if (c.Red < 100 && c.Green < 100 && c.Blue < 100)
                {
                    return true;
                }
            }
        }

        return false;
    }

    [Fact]
    public void FotoComSombra_UsaInpaint_EMantemOGradiente()
    {
        using var scan = S20Support.Desenhar([LinhaValor()], FundoScan.Sombra);
        var regiao = RegiaoDoValor(scan);

        using var resultado = ScannedRegionEditor.Edit(scan, regiao, "R$ 750,00");

        Assert.Equal(BackgroundFill.Inpaint, resultado.Report.BackgroundFill);
        Assert.True(
            resultado.Report.BorderStdDev > BackgroundOptions.Default.FlatnessThreshold,
            $"O desvio medido ({resultado.Report.BorderStdDev:0.#}) nao justifica o inpaint.");
        Assert.Null(resultado.Report.DominantColor);

        // O gradiente atravessa a regiao: o fundo reconstruido a esquerda tem de
        // ser mais claro que o da direita. Uma cor unica (ou branco) achataria os
        // dois lados, e o remendo apareceria como uma faixa retangular na foto.
        var area = Area(regiao);
        var linha = area.Y + area.Height - 3;
        using var depois = resultado.Image;
        var esquerda = depois.GetPixel(area.X + 3, linha);
        var direita = depois.GetPixel(area.X + area.Width - 3, linha);

        Assert.True(
            esquerda.Red > direita.Red + 15,
            $"O fundo reconstruido perdeu o gradiente: {esquerda.Red} a esquerda, {direita.Red} a direita.");
    }

    [Fact]
    public void PapelPautado_PreservaAPauta()
    {
        using var scan = S20Support.Desenhar([LinhaValor()], pauta: true);
        var regiao = RegiaoDoValor(scan);

        using var resultado = ScannedRegionEditor.Edit(scan, regiao, "R$ 750,00");
        using var depois = resultado.Image;

        var area = Area(regiao);
        var pauta = S20Support.EncontrarPauta(scan, area);
        Assert.True(pauta >= 0, "Nao ha pauta dentro da regiao: o teste nao prova nada.");

        var iguais = 0;
        for (var x = area.X + 2; x < area.X + area.Width - 2; x++)
        {
            if (scan.GetPixel(x, pauta) == depois.GetPixel(x, pauta))
            {
                iguais++;
            }
        }

        var total = area.Width - 4;
        Assert.True(
            iguais > total * 0.95,
            $"A pauta (linha {pauta}) mudou em {total - iguais} de {total} pixels dentro da regiao.");
    }

    [Fact]
    public void Negrito_MantemAEspessuraDoTraco()
    {
        using var scan = S20Support.Desenhar([LinhaValor()], negrito: true);
        var regiao = RegiaoDoValor(scan, familia: "sans-serif bold");
        var area = Area(regiao);
        var densidadeAntes = Densidade(scan, area);

        using var resultado = ScannedRegionEditor.Edit(scan, regiao, "R$ 750,00");
        using var depois = resultado.Image;
        var densidadeDepois = Densidade(depois, area);

        Assert.True(resultado.Report.Bold, "O peso estimado (negrito) nao chegou ao desenho.");

        // Densidade = fracao de pixels de tinta na caixa. Comparar a densidade e
        // comparar espessura de traco sem depender de a fonte ser a mesma: o
        // desenho nao usa a fonte original (que ninguem tem), usa a do grupo.
        Assert.InRange(densidadeDepois, densidadeAntes * 0.6, densidadeAntes * 1.4);
    }

    [Fact]
    public void RestoDaImagemIntacto_E_BitmapDeEntradaNaoEAlterado()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        using var copia = scan.Copy();
        var regiao = RegiaoDoValor(scan);
        var area = Area(regiao);

        using var resultado = ScannedRegionEditor.Edit(scan, regiao, "R$ 750,00");

        // O bitmap de entrada e a referencia do "antes": se a edicao escrevesse
        // nele, o preview antes/depois mostraria os dois iguais e a prova
        // "resto intacto" compararia a imagem com ela mesma.
        Assert.Equal(0, S20Support.DiferencasFora(copia, scan, (0, 0, 0, 0)));

        // A margem de 3 px cobre o que a mascara pode alcancar fora da caixa do
        // OCR: o poligono e a caixa da tinta, e a dilatacao de 2 px passa disso.
        var comMargem = (area.X - 3, area.Y - 3, area.Width + 6, area.Height + 6);
        Assert.Equal(0, S20Support.DiferencasFora(copia, resultado.Image, comMargem));

        // E dentro da regiao mudou de verdade (o teste nao esta medindo uma
        // edicao que nao aconteceu).
        var mudados = 0;
        for (var y = area.Y; y < area.Y + area.Height; y++)
        {
            for (var x = area.X; x < area.X + area.Width; x++)
            {
                if (copia.GetPixel(x, y) != resultado.Image.GetPixel(x, y))
                {
                    mudados++;
                }
            }
        }

        Assert.True(mudados > 500, $"So {mudados} pixels mudaram dentro da regiao.");
    }

    [Fact]
    public void Preview_EhAmpliadoQuatroVezes_EComparaAntesComDepois()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var regiao = RegiaoDoValor(scan);

        using var resultado = ScannedRegionEditor.Edit(scan, regiao, "R$ 750,00");

        var esperadoLargura = (regiao.Bounds.Width + (2 * ScannedTextRenderer.PreviewMargin)) * 4;
        var esperadoAltura = (regiao.Bounds.Height + (2 * ScannedTextRenderer.PreviewMargin)) * 4;

        Assert.Equal(esperadoLargura, resultado.PreviewBefore.Width);
        Assert.Equal(esperadoAltura, resultado.PreviewBefore.Height);
        Assert.Equal(resultado.PreviewBefore.Width, resultado.PreviewAfter.Width);

        // Os dois recortes sao do mesmo lugar, entao a unica diferenca e a
        // edicao — que e o que o usuario precisa julgar antes de aplicar.
        Assert.True(
            S20Support.DiferencasFora(resultado.PreviewBefore, resultado.PreviewAfter, (0, 0, 0, 0)) > 0,
            "O preview antes e o depois sao iguais.");

        var juntos = resultado.PreviewComparison.Width;
        Assert.Equal((resultado.PreviewBefore.Width * 2) + 4, juntos);
    }

    [Fact]
    public void ApagarSemTextoNovo_SóLimpaARegiao()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var regiao = RegiaoDoValor(scan);
        var area = Area(regiao);

        using var resultado = ScannedRegionEditor.Edit(scan, regiao, string.Empty);

        Assert.Equal(0, S20Support.PixelsEscuros(resultado.Image, area));
        Assert.Equal(0, resultado.Report.HorizontalScale);

        // Sem texto novo nao ha o que buscar: a linha da camada sai vazia em vez
        // de guardar o texto antigo.
        Assert.Equal(string.Empty, resultado.UpdatedText.Text);
    }

    // -------------------------------------------------------------------
    //  Planejador — o portao
    // -------------------------------------------------------------------

    [Fact]
    public void Planejador_RecusaPaginaDigital()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var linha = LinhaOcrDoValor(scan);
        var plano = ScannedEditPlanner.Plan(
            S20Support.Classificacao(PageKind.Digital), S20Support.Pagina(linha), [S20Support.Imagem()],
            pageRotation: 0);

        Assert.False(plano.SupportsRegionEditing);
        Assert.Empty(plano.Regions);
        Assert.Contains("Digital", plano.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Planejador_RecusaOcrEmResolucaoDiferenteDaImagem()
    {
        // O OCR rodou a 600x800 e a imagem tem 1200x1600 amostras. Escalar a
        // mascara deixaria uma fatia do caractere antigo — o planejador tem de
        // recusar, e dizer qual e qual.
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var linha = LinhaOcrDoValor(scan);
        var plano = ScannedEditPlanner.Plan(
            S20Support.Classificacao(PageKind.Scanned),
            S20Support.Pagina(linha),
            [S20Support.Imagem(largura: 1200, altura: 1600)],
            pageRotation: 0);

        Assert.False(plano.SupportsRegionEditing);
        Assert.Contains("600x800", plano.Reason, StringComparison.Ordinal);
        Assert.Contains("1200x1600", plano.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Planejador_RecusaResolucaoDiferentePorPoucosPixels()
    {
        // O outro lado do portao: o erro de renderizar na resolucao nativa e de
        // ARREDONDAMENTO (no maximo 1 px), entao 4 px de diferenca ja e outra
        // escala — um OCR feito a 200 dpi sobre uma imagem de 300 dpi. Escalar a
        // mascara por esses 4 px deixa uma fatia do caractere antigo.
        //
        // Este teste fixa o LIMITE, e nao so o caso grosseiro: com tolerancia de
        // 100 px ele e o unico que fica vermelho (o caso 1200x1600 continua
        // recusado por qualquer tolerancia menor que 600).
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var plano = ScannedEditPlanner.Plan(
            S20Support.Classificacao(PageKind.Scanned),
            S20Support.Pagina(LinhaOcrDoValor(scan)),
            [S20Support.Imagem(largura: 604, altura: 800)],
            pageRotation: 0);

        Assert.False(plano.SupportsRegionEditing);
        Assert.Contains("604x800", plano.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Planejador_AceitaUmPixelDeDiferenca()
    {
        // O limite pelo lado de dentro: 1 px e o arredondamento de
        // `largura x dpi / 72` na renderizacao nativa, e nao pode custar a
        // edicao da pagina. Sem este teste, "recusar sempre" passaria.
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var plano = ScannedEditPlanner.Plan(
            S20Support.Classificacao(PageKind.Scanned),
            S20Support.Pagina(LinhaOcrDoValor(scan)),
            [S20Support.Imagem(largura: 601, altura: 800)],
            pageRotation: 0);

        Assert.True(plano.SupportsRegionEditing, plano.Reason);
        Assert.NotEmpty(plano.Regions);
    }

    [Fact]
    public void Planejador_PropagaConfiancaBaixa_ComoAviso()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var linha = ComConfianca(LinhaOcrDoValor(scan), 0.62);
        var regiao = S20Support.Regiao(linha);

        Assert.NotNull(regiao.Warning);
        Assert.Contains("0.62", regiao.Warning!, StringComparison.Ordinal);
        Assert.Equal(EditCapability.Ocr, regiao.Capability);
        Assert.True(regiao.IsEditable);

        // E o aviso chega ao relatorio da edicao, que e onde a interface o le.
        using var resultado = ScannedRegionEditor.Edit(scan, regiao, "R$ 750,00");
        Assert.Contains(resultado.Report.Warnings, w => w.Contains("0.62", StringComparison.Ordinal));
    }

    [Fact]
    public void Editor_RecusaBitmapEmResolucaoDiferente()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var regiao = RegiaoDoValor(scan);
        using var maior = new SKBitmap(1200, 1600, SKColorType.Bgra8888, SKAlphaType.Opaque);

        var erro = Assert.Throws<ArgumentException>(
            () => ScannedRegionEditor.Edit(maior, regiao, "R$ 750,00"));

        Assert.Contains("mesma resolucao", erro.Message, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------
    //  Apoio
    // -------------------------------------------------------------------

    private static TestPageFactory.Linha LinhaValor() =>
        new("R$ 500,00", (float)CaixaDaNota.X, 330f, S20Support.Corpo);

    private static OCRObject LinhaOcrDoValor(SKBitmap scan) =>
        S20Support.Linha("p0/o0", "R$ 500,00", S20Support.Tinta(scan), baseline: 330, corpo: S20Support.Corpo);

    private static ScannedEditRegion RegiaoDoValor(SKBitmap scan, string familia = "sans-serif")
    {
        var linha = S20Support.Linha(
            "p0/o0", "R$ 500,00", S20Support.Tinta(scan), baseline: 330, corpo: S20Support.Corpo, familia: familia);

        return S20Support.Regiao(linha);
    }

    private static OCRObject ComConfianca(OCRObject origem, double confianca) =>
        new()
        {
            Id = origem.Id,
            PageIndex = origem.PageIndex,
            Text = origem.Text,
            Confidence = confianca,
            X = origem.X,
            Y = origem.Y,
            Width = origem.Width,
            Height = origem.Height,
            Baseline = origem.Baseline,
            Quad = origem.Quad,
            FontEstimate = origem.FontEstimate,
            FontSizeEstimate = origem.FontSizeEstimate,
            Color = origem.Color,
            BackgroundColor = origem.BackgroundColor,
        };

    private static (int X, int Y, int Width, int Height) Area(ScannedEditRegion regiao) =>
        (regiao.Bounds.X, regiao.Bounds.Y, regiao.Bounds.Width, regiao.Bounds.Height);

    private static double Densidade(SKBitmap bitmap, (int X, int Y, int Width, int Height) area) =>
        (double)S20Support.PixelsEscuros(bitmap, area) / (area.Width * area.Height);
}
