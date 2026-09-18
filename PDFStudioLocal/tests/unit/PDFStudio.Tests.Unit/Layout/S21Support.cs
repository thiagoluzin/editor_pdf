using PDFStudio.Analysis;
using PDFStudio.DocumentModel;
using PDFStudio.Layout;
using PDFStudio.Tests.Unit.Support;
namespace PDFStudio.Tests.Unit.Layout;

/// <summary>
/// Apoio comum dos testes da S21: PDF sintetico -> <see cref="LayoutDocument"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>O caminho e o de producao, nao um atalho.</b> Os testes escrevem um PDF de
/// verdade em disco e passam pelo <c>PdfAnalyzer</c> (PdfPig) e pelo
/// <c>LayoutEngine</c> reais. Montar um <c>PageModel</c> a mao seria mais rapido
/// e provaria menos: e justamente a conversao de bytes em <c>TextObject</c>
/// (matriz de texto, caixa, corpo, cor) que ja errou antes neste projeto.
/// </para>
/// <para>
/// <b>O arquivo temporario precisa existir durante o <c>Build</c>.</b> O motor
/// abre o PDF de novo para extrair as imagens (o <c>ImageExtractor</c> le os
/// bytes do arquivo), entao apagar antes do fim do <c>Build</c> quebra o caminho
/// de imagem. O <c>try/finally</c> mantem o arquivo vivo ate o layout estar
/// pronto.
/// </para>
/// </remarks>
internal static class S21
{
    /// <summary>Le o PDF sintetico e devolve o layout.</summary>
    public static LayoutDocument Build(byte[] pdf, LayoutOptions? options = null)
    {
        var path = Temp(pdf);

        try
        {
            var model = new PdfAnalyzer().Analyze(path);
            return new LayoutEngine(options).Build(model);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Le o PDF sintetico e devolve o modelo (sem layout).</summary>
    public static PdfDocumentModel Analyze(byte[] pdf)
    {
        var path = Temp(pdf);

        try
        {
            return new PdfAnalyzer().Analyze(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Grava os bytes num arquivo temporario e devolve o caminho.</summary>
    public static string Temp(byte[] pdf)
    {
        var path = Path.Combine(Path.GetTempPath(), $"s21-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        return path;
    }

    /// <summary>Todos os blocos de corpo (colunas), na ordem de leitura.</summary>
    public static IReadOnlyList<LayoutBlock> Blocks(LayoutDocument document) =>
        document.Pages.SelectMany(p => p.Columns).SelectMany(c => c.Blocks).ToList();

    /// <summary>Blocos de corpo da primeira pagina, na ordem de leitura.</summary>
    public static IReadOnlyList<LayoutBlock> Blocks(LayoutDocument document, int pageIndex) =>
        document.Pages[pageIndex].Columns.SelectMany(c => c.Blocks).ToList();

    /// <summary>Blocos de um tipo, em todas as paginas.</summary>
    public static IReadOnlyList<LayoutBlock> OfKind(LayoutDocument document, LayoutBlockKind kind) =>
        Blocks(document).Where(b => b.Kind == kind).ToList();

    /// <summary>
    /// Duas colunas de texto na mesma pagina, com um corredor largo entre elas.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>O corpus nao tem nenhuma amostra multicoluna</b> — e o DoD exige que
    /// "PDF multicoluna vire secoes/colunas, nao texto embolado". A coluna da
    /// esquerda ocupa <c>[60 .. ~300]</c> e a da direita comeca em <c>430</c>: o
    /// corredor tem mais de <c>120 pt</c>, entao nao ha duvida possivel sobre onde
    /// ele esta, e um teste que falhasse aqui nao seria por margem apertada.
    /// </para>
    /// <para>
    /// <b>Sete palavras por linha, e nao tres, por uma razao medida.</b> O
    /// detector de tabelas recusa uma grade quando a media de palavras por celula
    /// passa de <b>4</b> (o maior celula de tabela do corpus tem 2; a menor linha
    /// de prosa tem 6). Uma fixture de coluna com 3 palavras por linha seria
    /// indistinguivel de uma tabela de duas colunas — e viraria tabela, com
    /// razao. Uma coluna de texto de verdade tem muito mais que isso.
    /// </para>
    /// </remarks>
    public static byte[] TwoColumns()
    {
        // Mesmo comprimento em todas as linhas: e o que faz a coluna parecer uma
        // coluna (linhas que chegam ao fim da medida) em vez de uma lista de
        // frases soltas.
        const string esquerdaTexto = "Coluna esquerda com uma linha de texto corrido";
        const string direitaTexto = "Coluna direita com uma linha de texto corrido";

        var linhas = new List<SyntheticPdf.TextLine>();

        for (var i = 0; i < 5; i++)
        {
            var y = 740 - (i * 20);
            linhas.Add(new SyntheticPdf.TextLine(60, y, esquerdaTexto));
            linhas.Add(new SyntheticPdf.TextLine(430, y, direitaTexto));
        }

        return SyntheticPdf.BuildText(linhas);
    }

    /// <summary>Largura da pagina A4 usada pelas fixtures.</summary>
    public const double PageWidth = SyntheticPdf.A4Width;

    /// <summary>Altura da pagina A4 usada pelas fixtures.</summary>
    public const double PageHeight = SyntheticPdf.A4Height;

    /// <summary>
    /// Uma linha de corpo "cheia": chega ao fim da medida da coluna.
    /// </summary>
    /// <remarks>
    /// <b>Comprimento constante de proposito.</b> O motor decide "o paragrafo
    /// continua" pela linha ter sido <b>quebrada</b>, e a borda direita do corpo
    /// sai do percentil 80 das bordas das linhas. Uma fixture em que cada linha
    /// tem um comprimento diferente faz a borda do corpo cair no meio e as linhas
    /// deixam de parecer quebradas — foi o que aconteceu na primeira versao
    /// destes testes, com tres paragrafos onde se esperava um.
    /// </remarks>
    public const string CorpoCheio = "Linha de corpo com comprimento comparavel ao das outras";

    /// <summary>Uma linha curta: parou porque o autor quis, nao porque nao cabia.</summary>
    public const string CorpoCurto = "curta";

    /// <summary>
    /// Linha de corpo com recuo: comeca mais a direita e termina na <b>mesma</b>
    /// margem direita, como um paragrafo com recuo de primeira linha.
    /// </summary>
    /// <remarks>
    /// <b>Mais curta na medida do recuo, nao do mesmo tamanho.</b> Se a linha
    /// recuada tivesse o mesmo comprimento das outras, a borda direita do corpo
    /// cairia <i>nela</i> (o percentil 80 pega a maior) e as linhas da margem
    /// passariam a parecer curtas — o motor quebraria o paragrafo a cada linha.
    /// </remarks>
    public const string CorpoRecuado = "Linha de corpo com comprimento comparavel as outras";

    /// <summary>
    /// Tres paginas com cabecalho e rodape <b>repetidos</b>, e um corpo diferente
    /// em cada uma.
    /// </summary>
    /// <remarks>
    /// <b>A numeracao muda e a repeticao continua.</b> "Pagina 1 de 3" e
    /// "Pagina 2 de 3" nao sao strings iguais, e sao a mesma linha de rodape: a
    /// deteccao normaliza os digitos para <c>#</c> antes de comparar. Sem isso o
    /// rodape mais comum do mundo (numeracao) nao seria reconhecido como rodape.
    /// </remarks>
    public static byte[] ThreePagesWithHeaderFooter()
    {
        var pages = new List<IReadOnlyList<SyntheticPdf.TextLine>>();

        for (var i = 1; i <= 3; i++)
        {
            pages.Add(
            [
                new SyntheticPdf.TextLine(60, 800, "Relatorio Interno 2026"),
                new SyntheticPdf.TextLine(60, 700, CorpoCheio),
                new SyntheticPdf.TextLine(60, 685, CorpoCheio),
                new SyntheticPdf.TextLine(60, 670, $"Fim do corpo da pagina {i}"),
                new SyntheticPdf.TextLine(60, 50, $"Pagina {i} de 3"),
            ]);
        }

        return SyntheticPdf.BuildText(pages);
    }

    /// <summary>
    /// Bloco de tres linhas <b>centralizadas</b> no mesmo eixo.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>O x de cada linha e medido, nao estimado.</b> Para centralizar de
    /// verdade e preciso saber a largura de cada linha, e estimar "5,5 pt por
    /// caractere" erra por varios pontos — o bastante para os centros nao
    /// coincidirem dentro da tolerancia de 2 pt e o bloco sair como tres
    /// paragrafos. Entao a fixture monta o PDF uma vez com x=0, <b>mede</b> o
    /// centro da tinta de cada linha e remonta com o deslocamento exato.
    /// </para>
    /// <para>
    /// <b>As linhas terminam em virgula de proposito.</b> Numa linha centralizada
    /// a borda direita nunca chega a medida da coluna (a linha encolhe dos dois
    /// lados), entao <c>WasWrapped</c> e falso; o sinal de continuacao tem de vir
    /// da pontuacao. E o caso real de um titulo centralizado de varias linhas.
    /// </para>
    /// </remarks>
    public static byte[] CenteredBlock(double center = 300, double firstBaselineY = 700)
    {
        string[] textos = ["Uma linha centralizada bem comprida,", "Linha media do bloco,", "Curta,"];

        // Primeira passagem: mede o centro da tinta de cada linha em x=0.
        var provisorio = textos
            .Select((t, i) => new SyntheticPdf.TextLine(0, firstBaselineY - (i * 15), t))
            .ToList();

        var page = Analyze(SyntheticPdf.BuildText(provisorio)).Pages[0];
        var medidas = LineBuilder.Build(page, LayoutOptions.Default)
            .OrderByDescending(l => l.BaselineY)
            .ToList();

        Assert.Equal(textos.Length, medidas.Count);

        var finais = medidas
            .Select((l, i) => new SyntheticPdf.TextLine(center - l.Box.CenterX, l.BaselineY, textos[i]))
            .ToList();

        return SyntheticPdf.BuildText(finais);
    }

    /// <summary>
    /// Tabela de 3 colunas por 3 linhas, com corredores largos entre as celulas.
    /// </summary>
    /// <remarks>
    /// <b>Os corredores sao de 100 pt, nao de 5.</b> A deteccao separa celulas por
    /// um limiar de <c>0,45 x corpo</c> (4,95 pt com corpo 11), e um teste que
    /// usasse o corredor minimo mediria a margem do limiar, nao a deteccao. Aqui
    /// a coluna 1 esta em x=60, a 2 em x=200 e a 3 em x=340: nao ha como confundir
    /// celula com palavra vizinha.
    /// </remarks>
    public static byte[] SimpleTable()
    {
        var linhas = new List<SyntheticPdf.TextLine>();

        string[] cabecalho = ["Item", "Qtd", "Preco"];
        string[] primeira = ["Parafuso", "120", "0,45"];
        string[] segunda = ["Porca M8", "80", "0,22"];

        foreach (var (textos, y) in new[] { (cabecalho, 700d), (primeira, 680d), (segunda, 660d) })
        {
            linhas.Add(new SyntheticPdf.TextLine(60, y, textos[0]));
            linhas.Add(new SyntheticPdf.TextLine(200, y, textos[1]));
            linhas.Add(new SyntheticPdf.TextLine(340, y, textos[2]));
        }

        return SyntheticPdf.BuildText(linhas);
    }

    /// <summary>
    /// Pagina com um titulo de 20 pt e tres linhas de corpo de 11 pt.
    /// </summary>
    /// <remarks>
    /// <b>A diferenca de corpo e o sinal, e ela e grande de proposito.</b> O
    /// limiar de titulo e <c>1,15 x</c> o corpo do texto; 20 contra 11 da
    /// <c>1,8 x</c>, para que o teste nao dependa de o limiar estar no fio.
    /// </remarks>
    public static byte[] HeadingAndBody()
    {
        var linhas = new List<SyntheticPdf.TextLine>
        {
            new(60, 760, "Titulo do documento", 20, Bold: true),
            new(60, 700, CorpoCheio),
            new(60, 685, CorpoCheio),
            new(60, 670, CorpoCurto),
        };

        return SyntheticPdf.BuildText(linhas);
    }
}
