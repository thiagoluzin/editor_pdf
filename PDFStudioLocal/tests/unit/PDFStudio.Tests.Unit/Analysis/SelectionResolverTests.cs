using PDFStudio.Analysis;
using PDFStudio.Core.Pdf;

namespace PDFStudio.Tests.Unit.Analysis;

/// <summary>
/// A regra de selecao — ordem de leitura, quebra de linha, retangulos —
/// testada sem WPF e sem PDF: so um provedor de texto falso.
/// </summary>
public sealed class SelectionResolverTests
{
    /// <summary>Provedor falso: duas paginas, tres palavras cada, duas linhas.</summary>
    private sealed class FakeProvider : IPageTextProvider
    {
        private readonly List<PageText> _pages;

        public FakeProvider(List<PageText> pages) => _pages = pages;

        public int PageCount => _pages.Count;

        public PageText GetPageText(int pageIndex) => _pages[pageIndex];
    }

    private static PageText Page(int index, params (string Text, double X, double Y, double W, double H)[] words)
    {
        var boxes = new List<WordBox>(words.Length);
        foreach (var word in words)
        {
            boxes.Add(new WordBox(word.Text, new PdfRect(word.X, word.Y, word.W, word.H)));
        }

        return new PageText(index, boxes);
    }

    private static FakeProvider TwoPages()
    {
        // Duas linhas de 10 pontos de altura; a segunda linha em Y menor.
        return new FakeProvider(new List<PageText>
        {
            Page(0,
                ("Alfa", 10, 100, 30, 10),
                ("Beta", 45, 100, 30, 10),
                ("Gama", 10, 80, 30, 10)),
            Page(1,
                ("Delta", 10, 100, 30, 10),
                ("Epsilon", 45, 100, 30, 10)),
        });
    }

    private static PageGeometry Geometry(int pageIndex) =>
        new(200, 200, 0, 1.0);

    [Fact]
    public void SelecaoDeUmaPalavra_DeveTrazerUmRetanguloEOTexto()
    {
        var provider = TwoPages();
        var result = SelectionResolver.Resolve(
            provider, Geometry, new TextAnchor(0, 1), new TextAnchor(0, 1));

        Assert.Single(result.Highlights);
        Assert.Equal("Beta", result.Text);
        Assert.Equal(0, result.Highlights[0].Page);
    }

    [Fact]
    public void SelecaoForaDeOrdem_DeveSerNormalizada()
    {
        var provider = TwoPages();

        var forward = SelectionResolver.Resolve(
            provider, Geometry, new TextAnchor(0, 0), new TextAnchor(0, 2));
        var backward = SelectionResolver.Resolve(
            provider, Geometry, new TextAnchor(0, 2), new TextAnchor(0, 0));

        Assert.Equal(forward.Text, backward.Text);
        Assert.Equal(forward.Highlights.Count, backward.Highlights.Count);
    }

    /// <summary>
    /// O Ctrl+C tem que sair com quebra de linha: colar "Alfa Beta Gama"
    /// numa linha so e o defeito classico de quem junta palavras por indice.
    /// </summary>
    [Fact]
    public void TextoDeveTerQuebraDeLinha_QuandoALinhaDeBaseMuda()
    {
        var provider = TwoPages();
        var result = SelectionResolver.Resolve(
            provider, Geometry, new TextAnchor(0, 0), new TextAnchor(0, 2));

        var lines = result.Text.Split(Environment.NewLine);
        Assert.Equal(2, lines.Length);
        Assert.Equal("Alfa Beta", lines[0]);
        Assert.Equal("Gama", lines[1]);
    }

    [Fact]
    public void SelecaoEntrePaginas_DeveIncluirAsDuas()
    {
        var provider = TwoPages();
        var result = SelectionResolver.Resolve(
            provider, Geometry, new TextAnchor(0, 2), new TextAnchor(1, 1));

        Assert.Equal(3, result.Highlights.Count);
        Assert.Equal(0, result.Highlights[0].Page);
        Assert.Equal(1, result.Highlights[1].Page);
        Assert.Equal(1, result.Highlights[2].Page);

        // Fim de pagina tambem quebra linha ao colar.
        Assert.Contains(Environment.NewLine, result.Text);
        Assert.Equal($"Gama{Environment.NewLine}Delta Epsilon", result.Text);
    }

    [Fact]
    public void RetangulosDevemVirNoEspacoDaPagina_ComEscala()
    {
        var provider = TwoPages();
        var result = SelectionResolver.Resolve(
            provider, _ => new PageGeometry(200, 200, 0, 2.0),
            new TextAnchor(0, 0), new TextAnchor(0, 0));

        // Palavra em (10, 100) de 30x10 pontos. Escala 2, Y invertido:
        // topo do bitmap = (200 - 100 - 10) * 2 = 180.
        var rect = result.Highlights[0].Rect;
        Assert.Equal(20, rect.X, 6);
        Assert.Equal(180, rect.Y, 6);
        Assert.Equal(60, rect.Width, 6);
        Assert.Equal(20, rect.Height, 6);
    }

    [Fact]
    public void PalavraSobOPonto_DeveSerEncontrada()
    {
        var provider = TwoPages();
        var pageText = provider.GetPageText(0);
        var geometry = new PageGeometry(200, 200, 0, 1.0);

        // "Beta" ocupa x de 45 a 75, y (pontos) de 100 a 110.
        // Em pixels: x = 45, y = (200 - 110) = 90.
        var index = SelectionResolver.FindWordAt(pageText, geometry, 50, 95);

        Assert.Equal(1, index);
    }

    [Fact]
    public void CliqueNoEspacoBranco_DeveCairNaPalavraMaisProxima()
    {
        var provider = TwoPages();
        var pageText = provider.GetPageText(0);
        var geometry = new PageGeometry(200, 200, 0, 1.0);

        // Bem longe de tudo, no canto superior esquerdo: tem que escolher algo
        // em vez de devolver -1 e nao selecionar nada.
        var index = SelectionResolver.FindWordAt(pageText, geometry, 2, 2);

        Assert.True(index >= 0, "Nenhuma palavra foi escolhida.");
    }

    [Fact]
    public void PaginaSemTexto_DeveResolverVazio()
    {
        var provider = new FakeProvider(new List<PageText> { Page(0) });
        var result = SelectionResolver.Resolve(
            provider, Geometry, new TextAnchor(0, 0), new TextAnchor(0, 5));

        Assert.True(result.IsEmpty);
        Assert.Equal(string.Empty, result.Text);
    }
}
