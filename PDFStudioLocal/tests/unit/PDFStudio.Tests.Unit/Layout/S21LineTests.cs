using PDFStudio.Layout;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.Unit.Layout;

/// <summary>
/// S21 — reconstrucao de <b>linhas</b> a partir dos objetos do content stream.
/// </summary>
/// <remarks>
/// <para>
/// <b>O que esta em jogo.</b> <c>TextObject</c> tem granularidade de operador
/// (<c>Tj</c>/<c>TJ</c>) e o produtor escolhe essa granularidade. Exportar objeto
/// por objeto daria um paragrafo por letra nos PDFs do Chromium. Estes testes
/// fixam a juncao por linha de base e a insercao do espaco que o produtor
/// implicou mas nao escreveu.
/// </para>
/// <para>
/// <b>Testa o <c>LineBuilder</c> direto, nao o DOCX.</b> O <c>LayoutLine</c> nao
/// sobrevive ate o <c>LayoutDocument</c> — o bloco e a unidade exportada — e
/// medir a linha pelo texto do bloco confundiria "a linha foi montada certo" com
/// "o paragrafo foi agrupado certo". O projeto ja expoe os tipos internos ao
/// projeto de teste (<c>InternalsVisibleTo</c>), entao a unidade certa esta ao
/// alcance.
/// </para>
/// </remarks>
public class S21LineTests
{
    [Fact]
    public void UmObjetoPorLinha_TresBasesDiferentes_TresLinhas()
    {
        var linhas = Linhas(SyntheticPdf.BuildText(
        [
            new SyntheticPdf.TextLine(60, 700, "Linha um"),
            new SyntheticPdf.TextLine(60, 680, "Linha dois"),
            new SyntheticPdf.TextLine(60, 660, "Linha tres"),
        ]));

        Assert.Equal(3, linhas.Count);
        Assert.Equal(["Linha um", "Linha dois", "Linha tres"], linhas.Select(l => l.Text));
    }

    [Fact]
    public void UmTjPorGlifo_ReconstroiOMesmoTextoQueUmTjPorLinha()
    {
        // O caso do Chromium, que emite runs curtos (203 dos 219 objetos de
        // real-01 tem uma letra so). O texto tem de sair identico ao do caso em
        // que o produtor emitiu a linha inteira.
        //
        // Sem pontuacao isolada de proposito: ver a nota de /Widths em
        // SyntheticPdf.Text.cs e a pendencia registrada.
        SyntheticPdf.TextLine[] texto =
        [
            new(60, 700, "Texto com acentuacao acao coracao e publico"),
            new(60, 680, "Segunda linha do mesmo paragrafo com mais palavras"),
        ];

        var porLinha = Linhas(SyntheticPdf.BuildText(texto));
        var porGlifo = Linhas(SyntheticPdf.BuildText(texto, oneOperatorPerGlyph: true));

        Assert.Equal(porLinha.Select(l => l.Text), porGlifo.Select(l => l.Text));
        Assert.Equal(2, porGlifo.Count);
    }

    [Fact]
    public void UmTjPorGlifo_NaoInsereEspacoDentroDaPalavra()
    {
        // Se o avanco sintetico nao casar com a largura da caixa, o motor ve uma
        // lacuna entre dois caracteres e insere um espaco no meio da palavra —
        // "Parafuso" viraria "P a r a f u s o".
        var linha = Assert.Single(Linhas(SyntheticPdf.BuildText(
            [new SyntheticPdf.TextLine(60, 700, "Parafuso")],
            oneOperatorPerGlyph: true)));

        Assert.Equal("Parafuso", linha.Text);
        Assert.Equal(8, linha.SourceIds.Count); // um objeto por letra
    }

    [Fact]
    public void DoisObjetosComLacunaGrande_GanhamUmEspaco()
    {
        // O produtor pos os dois pedacos separados e nao escreveu o espaco: no
        // papel ha um espaco em branco, e o DOCX tem de ter um.
        var linha = Assert.Single(Linhas(SyntheticPdf.BuildText(
        [
            new SyntheticPdf.TextLine(60, 700, "Alfa"),
            new SyntheticPdf.TextLine(200, 700, "Beta"),
        ])));

        Assert.Equal("Alfa Beta", linha.Text);
        Assert.Equal(3, linha.Spans.Count); // "Alfa", o espaco sintetico, "Beta"
        Assert.Null(linha.Spans[1].SourceId); // o espaco nao existe no arquivo
    }

    [Fact]
    public void EspacoJaExistente_NaoEDuplicado()
    {
        // O objeto anterior ja termina em espaco. Inserir outro daria dois
        // espacos no meio da frase — medido em real-02, onde o titulo tem um
        // objeto que so contem espaco.
        var linha = Assert.Single(Linhas(SyntheticPdf.BuildText(
        [
            new SyntheticPdf.TextLine(60, 700, "Alfa "),
            new SyntheticPdf.TextLine(200, 700, "Beta"),
        ])));

        Assert.Equal("Alfa Beta", linha.Text);
    }

    [Fact]
    public void ObjetosNaMesmaBase_SaoUmaLinhaSo()
    {
        var linha = Assert.Single(Linhas(SyntheticPdf.BuildText(
        [
            new SyntheticPdf.TextLine(60, 700, "Primeiro"),
            new SyntheticPdf.TextLine(130, 700, "Segundo"),
            new SyntheticPdf.TextLine(200, 700, "Terceiro"),
        ])));

        Assert.Equal(3, linha.SourceIds.Count);
        Assert.Equal("Primeiro Segundo Terceiro", linha.Text);
    }

    [Fact]
    public void BasesDentroDaTolerancia_SaoALinhaMesma()
    {
        // 0,6 pt de tolerancia: o produtor arredonda a base e dois objetos da
        // mesma linha visual podem diferir em decimos.
        var linhas = Linhas(SyntheticPdf.BuildText(
        [
            new SyntheticPdf.TextLine(60, 700, "Alfa"),
            new SyntheticPdf.TextLine(200, 700.4, "Beta"),
        ]));

        Assert.Single(linhas);
    }

    [Fact]
    public void BasesAlemDaTolerancia_SaoLinhasDiferentes()
    {
        var linhas = Linhas(SyntheticPdf.BuildText(
        [
            new SyntheticPdf.TextLine(60, 700, "Alfa"),
            new SyntheticPdf.TextLine(200, 699, "Beta"),
        ]));

        Assert.Equal(2, linhas.Count);
    }

    [Fact]
    public void EstiloDominante_EODoTrechoComMaisCaracteres()
    {
        // Por caracteres, nao por numero de objetos: contar objetos daria o mesmo
        // peso a uma letra e a uma palavra inteira.
        var linha = Assert.Single(Linhas(SyntheticPdf.BuildText(
        [
            new SyntheticPdf.TextLine(60, 700, "corpo do texto em peso normal", 11),
            new SyntheticPdf.TextLine(240, 700, "!", 11, Bold: true),
        ])));

        Assert.False(linha.DominantStyle.Bold);
        Assert.Equal(11, linha.DominantStyle.FontSizePt);
    }

    [Fact]
    public void EstiloDominante_NaoEDoPrimeiroTrechoNemDoMaiorNumeroDeObjetos()
    {
        // <b>A ordem importa, e o teste acima nao a prende.</b> Ele poe o trecho
        // LONGO primeiro, e nessa ordem tres regras dao a mesma resposta — "o do
        // trecho com mais caracteres", "o do primeiro trecho" e "o do primeiro
        // objeto". Aqui as tres se separam: o negrito vem <i>primeiro</i> e em
        // <i>tres</i> objetos, que e como o Chromium emite (um objeto por
        // glifo), enquanto o corpo e um objeto so de 28 caracteres.
        //
        // Medido: com o mutante que congela o primeiro trecho
        // (`span.Text.Length > bestLength + 1000`), o teste acima continua
        // verde e este fica vermelho — era o unico buraco do conjunto.
        var linha = Assert.Single(Linhas(SyntheticPdf.BuildText(
        [
            new SyntheticPdf.TextLine(60, 700, "A", 11, Bold: true),
            new SyntheticPdf.TextLine(75, 700, "B", 11, Bold: true),
            new SyntheticPdf.TextLine(90, 700, "C", 11, Bold: true),
            new SyntheticPdf.TextLine(110, 700, "corpo do texto em peso normal", 11),
        ])));

        Assert.Equal(4, linha.SourceIds.Count); // tres objetos em negrito + um de corpo
        Assert.False(linha.DominantStyle.Bold);
        Assert.Equal(11, linha.DominantStyle.FontSizePt);
    }

    /// <summary>Linhas da primeira pagina do PDF sintetico, em ordem de leitura.</summary>
    private static IReadOnlyList<LayoutLine> Linhas(byte[] pdf)
    {
        var page = Assert.Single(S21.Analyze(pdf).Pages);

        return LineBuilder.Build(page, LayoutOptions.Default);
    }
}
