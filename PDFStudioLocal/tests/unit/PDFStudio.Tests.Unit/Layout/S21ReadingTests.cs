using PDFStudio.Layout;
using PDFStudio.Tests.Unit.Analysis;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.Unit.Layout;

/// <summary>
/// S21 — <b>ordem de leitura</b>: colunas, paragrafos, titulos e
/// cabecalho/rodape.
/// </summary>
/// <remarks>
/// <b>O que o DoD cobra aqui.</b> "PDF multicoluna vira secoes/colunas, nao texto
/// embolado" e o unico item do DoD que nao se resolve sozinho por geometria: sem
/// deteccao de coluna, uma pagina de duas colunas sai intercalada (linha 1 da
/// esquerda, linha 1 da direita, linha 2 da esquerda...) — que e exatamente o
/// "texto embolado".
/// </remarks>
public class S21ColumnTests
{
    [Fact]
    public void DuasColunas_LeAEsquerdaInteiraAntesDaDireita()
    {
        var document = S21.Build(S21.TwoColumns());
        var page = Assert.Single(document.Pages);

        Assert.Equal(2, page.Columns.Count);

        var esquerda = Texto(page.Columns[0]);
        var direita = Texto(page.Columns[1]);

        Assert.Contains("Coluna esquerda com uma linha", esquerda, StringComparison.Ordinal);
        Assert.DoesNotContain("direita", esquerda, StringComparison.Ordinal);

        Assert.Contains("Coluna direita com uma linha", direita, StringComparison.Ordinal);
        Assert.DoesNotContain("esquerda", direita, StringComparison.Ordinal);
    }

    [Fact]
    public void DuasColunas_AsColunasNaoSeSobrepoem()
    {
        var page = Assert.Single(S21.Build(S21.TwoColumns()).Pages);

        // A coluna 0 comeca em zero por construcao (o detector monta as faixas a
        // partir da margem da pagina); o que importa e onde o corredor termina.
        Assert.True(page.Columns[0].Box.Right < page.Columns[1].Box.Left,
            $"colunas se sobrepoem: {page.Columns[0]} / {page.Columns[1]}");

        // As linhas da direita comecam em x=430.
        Assert.Equal(430, page.Columns[1].Box.Left, 0);
    }

    [Fact]
    public void UmaColuna_NaoInventaColuna()
    {
        var pdf = SyntheticPdf.BuildText(
        [
            new SyntheticPdf.TextLine(60, 700, "Primeira linha"),
            new SyntheticPdf.TextLine(60, 680, "Segunda linha"),
            new SyntheticPdf.TextLine(60, 660, "Terceira linha"),
            new SyntheticPdf.TextLine(60, 640, "Quarta linha"),
        ]);

        var page = Assert.Single(S21.Build(pdf).Pages);

        Assert.Single(page.Columns);
    }

    /// <summary>
    /// Texto de uma coluna, na ordem de leitura dos blocos.
    /// </summary>
    private static string Texto(LayoutColumn coluna) =>
        string.Join(" ", coluna.Blocks.Select(b => b.Text));
}

/// <summary>S21 — agrupamento de linhas em paragrafos.</summary>
public class S21ParagraphTests
{
    [Fact]
    public void LinhasQuebradas_ViramUmParagrafo()
    {
        // A linha que chega ao fim da medida so parou ali porque nao cabia mais
        // nada; a curta seguinte continua o mesmo paragrafo. A curta e a que
        // separa: ela parou porque o autor quis.
        var pdf = SyntheticPdf.BuildText(
        [
            new SyntheticPdf.TextLine(60, 700, S21.CorpoCheio),
            new SyntheticPdf.TextLine(60, 685, S21.CorpoCheio),
            new SyntheticPdf.TextLine(60, 670, S21.CorpoCurto),
            new SyntheticPdf.TextLine(60, 655, S21.CorpoCheio),
            new SyntheticPdf.TextLine(60, 640, S21.CorpoCurto),
        ]);

        var blocos = S21.OfKind(S21.Build(pdf), LayoutBlockKind.Paragraph);

        Assert.Equal(2, blocos.Count);
        Assert.Equal($"{S21.CorpoCheio} {S21.CorpoCheio} {S21.CorpoCurto}", blocos[0].Text);
        Assert.Equal($"{S21.CorpoCheio} {S21.CorpoCurto}", blocos[1].Text);
    }

    [Fact]
    public void EspacoVerticalGrande_SeparaParagrafos()
    {
        // Espacamento normal de 15 pt; o buraco de 60 pt e um paragrafo novo.
        var pdf = SyntheticPdf.BuildText(
        [
            new SyntheticPdf.TextLine(60, 700, S21.CorpoCheio),
            new SyntheticPdf.TextLine(60, 685, S21.CorpoCheio),
            new SyntheticPdf.TextLine(60, 625, S21.CorpoCheio),
            new SyntheticPdf.TextLine(60, 610, S21.CorpoCheio),
        ]);

        Assert.Equal(2, S21.OfKind(S21.Build(pdf), LayoutBlockKind.Paragraph).Count);
    }

    [Fact]
    public void RecuoDiferente_SeparaParagrafos()
    {
        // O recuo real de paragrafo: as linhas recuadas comecam mais a direita e
        // terminam na MESMA margem direita (o texto e mais curto so na medida do
        // recuo).
        var pdf = SyntheticPdf.BuildText(
        [
            new SyntheticPdf.TextLine(60, 700, S21.CorpoCheio),
            new SyntheticPdf.TextLine(60, 685, S21.CorpoCheio),
            new SyntheticPdf.TextLine(60, 670, S21.CorpoCheio),
            new SyntheticPdf.TextLine(60, 655, S21.CorpoCheio),
            new SyntheticPdf.TextLine(80, 640, S21.CorpoRecuado),
            new SyntheticPdf.TextLine(80, 625, S21.CorpoRecuado),
        ]);

        Assert.Equal(2, S21.OfKind(S21.Build(pdf), LayoutBlockKind.Paragraph).Count);
    }

    [Fact]
    public void LinhaQueTerminaEmVirgula_MantemOParagrafoUnido()
    {
        // Mesmo sem chegar ao fim da medida, a virgula pede continuacao.
        var pdf = SyntheticPdf.BuildText(
        [
            new SyntheticPdf.TextLine(60, 700, "Uma linha curta que termina em virgula,"),
            new SyntheticPdf.TextLine(60, 685, "e continua na linha de baixo"),
        ]);

        var blocos = S21.OfKind(S21.Build(pdf), LayoutBlockKind.Paragraph);

        Assert.Single(blocos);
        Assert.Equal("Uma linha curta que termina em virgula, e continua na linha de baixo", blocos[0].Text);
    }

    [Fact]
    public void ParagrafoAlinhadoAEsquerda_EReconhecidoComoEsquerda()
    {
        var pdf = SyntheticPdf.BuildText(
        [
            new SyntheticPdf.TextLine(60, 700, S21.CorpoCheio),
            new SyntheticPdf.TextLine(60, 685, S21.CorpoCheio),
            new SyntheticPdf.TextLine(60, 670, S21.CorpoCheio),
        ]);

        var bloco = Assert.Single(S21.OfKind(S21.Build(pdf), LayoutBlockKind.Paragraph));

        Assert.Equal(LayoutAlignment.Left, bloco.Alignment);
    }

    [Fact]
    public void BlocoCentralizado_EReconhecidoComoCentro()
    {
        // As bordas esquerdas variam e as direitas tambem; o que fica constante
        // e o centro. Decidir por borda classificaria como "esquerda", e quebrar
        // por borda esquerda daria um paragrafo por linha.
        var bloco = Assert.Single(S21.OfKind(S21.Build(S21.CenteredBlock()), LayoutBlockKind.Paragraph));

        Assert.Equal(LayoutAlignment.Center, bloco.Alignment);
    }
}

/// <summary>S21 — deteccao de titulos por corpo.</summary>
public class S21HeadingTests
{
    [Fact]
    public void CorpoMaiorQueOCorpoDoTexto_ViraTitulo()
    {
        var blocos = S21.Blocks(S21.Build(S21.HeadingAndBody()));
        var titulo = Assert.Single(blocos, b => b.Kind == LayoutBlockKind.Heading);

        Assert.Equal("Titulo do documento", titulo.Text);
        Assert.Equal(1, titulo.NestingLevel);
        Assert.Equal(20, titulo.Spans[0].Style.FontSizePt);
    }

    [Fact]
    public void Titulo_NaoSeJuntaAoCorpo()
    {
        var blocos = S21.Blocks(S21.Build(S21.HeadingAndBody()));

        Assert.Equal(2, blocos.Count);
        Assert.Equal(LayoutBlockKind.Heading, blocos[0].Kind);
        Assert.Equal(LayoutBlockKind.Paragraph, blocos[1].Kind);
    }

    [Fact]
    public void TituloNegrito_ChegaNegritoNoModelo()
    {
        var titulo = Assert.Single(
            S21.Blocks(S21.Build(S21.HeadingAndBody())),
            b => b.Kind == LayoutBlockKind.Heading);

        Assert.True(titulo.Spans[0].Style.Bold);
    }

    [Fact]
    public void CorpoTodoDoMesmoTamanho_NaoTemTitulo()
    {
        var pdf = SyntheticPdf.BuildText(
        [
            new SyntheticPdf.TextLine(60, 700, "Primeira linha do documento"),
            new SyntheticPdf.TextLine(60, 685, "Segunda linha do documento"),
            new SyntheticPdf.TextLine(60, 670, "Terceira linha do documento"),
        ]);

        Assert.Empty(S21.OfKind(S21.Build(pdf), LayoutBlockKind.Heading));
    }

    [Fact]
    public void DoisCorposDiferentes_AcimaDoTexto_DaoDoisNiveis()
    {
        var pdf = SyntheticPdf.BuildText(
        [
            new SyntheticPdf.TextLine(60, 780, "Titulo principal", 24, Bold: true),
            new SyntheticPdf.TextLine(60, 740, "Subtitulo da secao", 16, Bold: true),
            new SyntheticPdf.TextLine(60, 700, "Corpo do texto em corpo normal."),
            new SyntheticPdf.TextLine(60, 685, "Mais uma linha de corpo do texto."),
        ]);

        var titulos = S21.OfKind(S21.Build(pdf), LayoutBlockKind.Heading);

        Assert.Equal(2, titulos.Count);
        Assert.Equal(1, titulos[0].NestingLevel);
        Assert.Equal(2, titulos[1].NestingLevel);
    }
}

/// <summary>S21 — cabecalho e rodape por faixa repetida.</summary>
public class S21HeaderFooterTests
{
    [Fact]
    public void LinhaRepetidaNoTopo_ViraCabecalho()
    {
        var document = S21.Build(S21.ThreePagesWithHeaderFooter());

        Assert.All(document.Pages, page =>
            Assert.Equal("Relatorio Interno 2026", Assert.Single(page.Headers).Text));
    }

    [Fact]
    public void RodapeComNumeracaoQueMuda_EORodapeMesmoAssim()
    {
        // "Pagina 1 de 3" e "Pagina 2 de 3" nao sao strings iguais, e sao o mesmo
        // rodape: a comparacao normaliza os digitos para '#'.
        var document = S21.Build(S21.ThreePagesWithHeaderFooter());

        Assert.All(document.Pages, page => Assert.Single(page.Footers));
        Assert.Equal("Pagina 1 de 3", document.Pages[0].Footers[0].Text);
        Assert.Equal("Pagina 2 de 3", document.Pages[1].Footers[0].Text);
        Assert.Equal("Pagina 3 de 3", document.Pages[2].Footers[0].Text);
    }

    [Fact]
    public void CabecalhoERodape_NaoEntramNoCorpo()
    {
        var document = S21.Build(S21.ThreePagesWithHeaderFooter());

        Assert.All(document.Pages, page =>
        {
            var corpo = string.Join(" ", page.Columns.SelectMany(c => c.Blocks).Select(b => b.Text));

            Assert.DoesNotContain("Relatorio Interno", corpo, StringComparison.Ordinal);
            Assert.DoesNotContain("Pagina 1 de 3", corpo, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void UmaPaginaSo_NaoHaRepeticaoParaReconhecer()
    {
        // Com uma pagina nao existe "repetido": a linha do topo e corpo, e o
        // cabecalho nao pode ser inventado a partir de uma amostra.
        var pdf = SyntheticPdf.BuildText(
        [
            new SyntheticPdf.TextLine(60, 800, "Relatorio Interno 2026"),
            new SyntheticPdf.TextLine(60, 700, "Corpo da pagina unica"),
            new SyntheticPdf.TextLine(60, 685, "Segunda linha do corpo"),
        ]);

        var page = Assert.Single(S21.Build(pdf).Pages);

        Assert.Empty(page.Headers);
        Assert.Empty(page.Footers);
    }

    [Fact]
    public void Relatorio_ContaCabecalhoERodape()
    {
        var report = S21.Build(S21.ThreePagesWithHeaderFooter()).Report;

        Assert.Equal(3, report.HeaderCount);
        Assert.Equal(3, report.FooterCount);
        Assert.Equal(3, report.PageCount);
    }
}

/// <summary>
/// S21 — o paragrafo de um <b>Word de verdade</b> com texto alinhado a esquerda.
/// </summary>
/// <remarks>
/// <para>
/// <b>Este e o primeiro item do DoD</b> ("PDF de 2 paginas do Word -> DOCX com
/// paragrafos e negrito preservados"), e ele <i>so</i> pode ser provado com um
/// PDF de verdade: as fixtures sinteticas escrevem linhas de mesmo comprimento,
/// que e justamente o caso em que a regra de quebra nao tem o que decidir. No
/// Word a margem direita e irregular — cada linha para onde a proxima palavra
/// deixou de caber — e foi ai que a regra errou.
/// </para>
/// <para>
/// <b>A amostra foi gerada pelo Word e versionada</b>
/// (<c>tests/corpus/pdf/real-04-word-2paginas.pdf</c>): o corpus nao tinha
/// nenhum PDF de Word com mais de uma pagina, e sem ele a linha do DoD so
/// poderia ser presumida. O gerador esta em
/// <c>artifacts/analysis/s21/make-word-sample.ps1</c>.
/// </para>
/// </remarks>
public class S21WordSampleTests
{
    /// <summary>Um dos 16 paragrafos do Word, que a leitura partia em dois.</summary>
    private const string ParagrafoQuebrado =
        "O paragrafo precisa chegar ao Word inteiro, e nao picado em um paragrafo por " +
        "linha do PDF, senao corrigir o texto vira trabalho manual.";

    [Fact]
    public void WordDeDuasPaginas_ViraDuasPaginas()
    {
        var document = S21.Build(File.ReadAllBytes(AnalysisTestSupport.CorpusPath("real-04-word-2paginas.pdf")));

        Assert.Equal(2, document.Pages.Count);
    }

    [Fact]
    public void WordDeDuasPaginas_PreservaOsParagrafos()
    {
        // Medido antes da correcao: 19 paragrafos para os 16 do Word, com tres
        // frases partidas ao meio no ponto em que a folga ate a margem passava de
        // 12 pt (13,6 e 24,5) — o limite em pontos da versao anterior.
        var document = S21.Build(File.ReadAllBytes(AnalysisTestSupport.CorpusPath("real-04-word-2paginas.pdf")));
        var blocos = S21.OfKind(document, LayoutBlockKind.Paragraph);

        Assert.Contains(blocos, b => Normaliza(b.Text).Contains(
            Normaliza(ParagrafoQuebrado), StringComparison.Ordinal));
    }

    [Fact]
    public void WordDeDuasPaginas_NenhumParagrafoComecaNoMeioDeUmaFrase()
    {
        // A prova negativa: nenhum bloco pode terminar sem ponto, virgula, dois
        // pontos ou hifen se a frase continua no bloco seguinte. "por"/"linha do
        // PDF" era exatamente isso.
        var document = S21.Build(File.ReadAllBytes(AnalysisTestSupport.CorpusPath("real-04-word-2paginas.pdf")));

        var terminacoes = S21.OfKind(document, LayoutBlockKind.Paragraph)
            .Select(b => Normaliza(b.Text).TrimEnd())
            .Where(t => t.Length > 0)
            .ToList();

        Assert.NotEmpty(terminacoes);
        Assert.All(terminacoes, t => Assert.True(
            t[^1] is '.' or ':' or ';' or ',' or '"' or '-' or '!',
            $"Paragrafo terminado no meio da frase: \"{t[^Math.Min(60, t.Length)..]}\""));
    }

    [Fact]
    public void WordDeDuasPaginas_PreservaOTituloEOsNegritos()
    {
        var document = S21.Build(File.ReadAllBytes(AnalysisTestSupport.CorpusPath("real-04-word-2paginas.pdf")));

        var titulos = S21.OfKind(document, LayoutBlockKind.Heading);
        var titulo = Assert.Single(titulos);
        Assert.Equal("Relatorio de duas paginas", Normaliza(titulo.Text).Trim());
        Assert.True(titulo.Box.Left < 100, "o titulo saiu fora da margem esquerda");

        // O terceiro paragrafo do Word esta inteiro em negrito.
        var negrito = S21.OfKind(document, LayoutBlockKind.Paragraph)
            .Where(b => Normaliza(b.Text).StartsWith("Este paragrafo esta inteiro em negrito", StringComparison.Ordinal))
            .ToList();

        var bloco = Assert.Single(negrito);
        Assert.All(bloco.Spans.Where(s => s.Text.Trim().Length > 0), s => Assert.True(s.Style.Bold));
    }

    private static string Normaliza(string texto) =>
        texto.Replace('\u00a0', ' ').Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\n', ' ');
}
