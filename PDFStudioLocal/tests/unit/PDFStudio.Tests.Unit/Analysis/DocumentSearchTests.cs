using System.Diagnostics;
using PDFStudio.Analysis;
using PDFStudio.Core;
using PDFStudio.Core.Pdf;
using PDFStudio.Storage;
using PDFStudio.Tests.Unit.Support;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Analysis;

/// <summary>
/// Extracao (PdfPig) e busca (FTS5) sobre um PDF real gerado no teste.
/// </summary>
/// <remarks>
/// E o teste que prova a S06 de ponta a ponta: texto extraido, indice
/// construido, termo encontrado e retangulo calculado no espaco da pagina.
/// </remarks>
public sealed class DocumentSearchTests
{
    private readonly ITestOutputHelper _output;

    public DocumentSearchTests(ITestOutputHelper output) => _output = output;

    private static string IndexRoot =>
        Path.Combine(LargePdfFactory.FindRepoRoot(), "artifacts", "search-docs");

    private static DocumentSearchService Create(string path, int pageCount)
    {
        var fingerprint = DocumentFingerprint.Compute(path);
        var extractor = new PdfPigTextExtractor(path);
        var index = SearchIndex.OpenOrCreate(fingerprint, IndexRoot);
        return new DocumentSearchService(extractor, index, pageCount);
    }

    [Fact]
    public async Task Extracao_DeveTrazerTextoDaPagina()
    {
        var path = LargePdfFactory.Create(3);

        using var search = Create(path, 3);
        var text = search.GetPageText(0);

        _output.WriteLine($"Pagina 1: {text.Words.Count} palavras.");

        Assert.NotEmpty(text.Words);

        var joined = string.Join(" ", text.Words.Select(w => w.Text));
        _output.WriteLine($"Texto: {joined}");

        Assert.Contains("Pagina", joined);
    }

    [Fact]
    public async Task Extracao_DeveTrazerRetangulosDentroDaPagina()
    {
        var path = LargePdfFactory.Create(3);

        using var search = Create(path, 3);
        var text = search.GetPageText(0);

        // A4 retrato: 595 x 842 pontos. Nenhuma caixa pode sair disso.
        foreach (var word in text.Words)
        {
            Assert.True(word.Bounds.Width > 0, $"'{word.Text}' sem largura.");
            Assert.True(word.Bounds.Height > 0, $"'{word.Text}' sem altura.");
            Assert.InRange(word.Bounds.X, -1, 596);
            Assert.InRange(word.Bounds.Y, -1, 843);
        }
    }

    [Fact]
    public async Task Busca_DeveEncontrarTermoDeCadaPagina()
    {
        const int pages = 6;
        var path = LargePdfFactory.Create(pages);

        using var search = Create(path, pages);
        await search.BuildIndexAsync();

        Assert.True(search.IsReady);

        var hits = search.Search("Pagina");

        _output.WriteLine($"Busca 'Pagina': {hits.Count} ocorrencias em {pages} paginas.");

        // O PDF gerado tem "Pagina N" e "paginas." por pagina, e a busca e por
        // prefixo: cada pagina contribui com mais de uma ocorrencia. O que
        // importa e que TODAS as paginas aparecam e em ordem de leitura.
        Assert.True(hits.Count >= pages, $"Esperava ao menos {pages} ocorrencias, veio {hits.Count}.");
        Assert.Equal(0, hits[0].PageIndex);
        Assert.Equal(pages - 1, hits[^1].PageIndex);

        for (var i = 1; i < hits.Count; i++)
        {
            Assert.True(
                hits[i].PageIndex > hits[i - 1].PageIndex
                || (hits[i].PageIndex == hits[i - 1].PageIndex
                    && hits[i].WordIndex > hits[i - 1].WordIndex),
                "As ocorrencias devem vir em ordem de leitura.");
        }

        Assert.Equal(pages, hits.Select(h => h.PageIndex).Distinct().Count());
    }

    [Fact]
    public async Task Busca_DeveTrazerRetanguloNoEspacoDaPagina()
    {
        var path = LargePdfFactory.Create(2);

        using var search = Create(path, 2);
        await search.BuildIndexAsync();

        var hits = search.Search("Pagina");
        Assert.NotEmpty(hits);

        var bounds = search.GetWordBounds(hits[0].PageIndex, hits[0].WordIndex);
        Assert.NotNull(bounds);

        // Converte para o espaco do controle em zoom 1: tem que cair dentro
        // da pagina (595 x 842 DIPs).
        var geometry = new PageGeometry(PdfSize.A4.Width, PdfSize.A4.Height, 0, 1.0);
        var rect = geometry.ToPixels(bounds!.Value);

        Assert.InRange(rect.X, -1, 596);
        Assert.InRange(rect.Y, -1, 843);
        Assert.True(rect.Width > 0 && rect.Height > 0);
    }

    /// <summary>
    /// O criterio da S06: busca em documento de 300 paginas em menos de
    /// 300 ms depois de indexado.
    /// </summary>
    [Fact]
    public async Task BuscaEm300Paginas_DeveResponderRapido()
    {
        const int pages = 300;
        var path = LargePdfFactory.Create(pages);

        var sw = Stopwatch.StartNew();
        using var search = Create(path, pages);
        await search.BuildIndexAsync();
        sw.Stop();
        var indexTime = sw.ElapsedMilliseconds;

        sw.Restart();
        var hits = search.Search("Pagina");
        sw.Stop();
        var queryTime = sw.ElapsedMilliseconds;

        _output.WriteLine($"300 paginas: indexacao {indexTime} ms, busca {queryTime} ms, " +
                          $"{hits.Count} ocorrencias.");

        Assert.True(queryTime < 300, $"Busca levou {queryTime} ms (limite: 300 ms).");
        Assert.True(hits.Count > 0);
    }

    /// <summary>
    /// O destaque tem que cair dentro do bitmap em qualquer rotacao.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Este teste existe por causa de um defeito real encontrado aqui. A
    /// primeira versao aplicava a rotacao da pagina sobre as caixas do PdfPig
    /// e 94 de 127 palavras (rotacao 90) e 33 de 127 (rotacao 270) caiam fora
    /// da pagina.
    /// </para>
    /// <para>
    /// A causa: o <b>PdfPig ja devolve o texto no espaco da pagina exibida</b>,
    /// com a rotacao aplicada (letras com <c>TextOrientation = Rotate90</c> e
    /// <c>Page.Width/Height</c> ja trocados). O PDFium faz o mesmo com
    /// <c>FPDF_GetPageWidthF</c>. As duas fontes concordam; girar de novo e
    /// girar duas vezes.
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public async Task DestaqueEmPaginaRotacionada_DeveCairDentroDoBitmap(int rotation)
    {
        var path = LargePdfFactory.Create(2, rotation);

        using var extractor = new PdfPigTextExtractor(path);
        var text = extractor.Extract(0);
        Assert.NotEmpty(text.Words);

        // O extrator desfaz a rotacao do PdfPig e entrega as caixas no MediaBox;
        // a geometria e que gira, uma unica vez.
        var geometry = new PageGeometry(
            text.PageWidthPt, text.PageHeightPt, text.Rotation, 1.0);

        var inside = 0;
        foreach (var word in text.Words)
        {
            var rect = geometry.ToPixels(word.Bounds);
            if (rect.X >= -1 && rect.Y >= -1
                && rect.Right <= geometry.PixelWidth + 1
                && rect.Bottom <= geometry.PixelHeight + 1)
            {
                inside++;
            }
        }

        _output.WriteLine($"Rotacao {rotation}: {inside}/{text.Words.Count} palavras dentro do bitmap " +
                          $"({geometry.PixelWidth:0.0}x{geometry.PixelHeight:0.0}).");

        Assert.Equal(text.Words.Count, inside);

        // O agrupamento tem que sobreviver a rotacao: foi o primeiro sintoma
        // do defeito (18 palavras sem rotacao, 127 "palavras" de uma letra com
        // /Rotate 90, porque o GetWords() do PdfPig nao agrupa texto girado).
        Assert.InRange(text.Words.Count, 15, 25);
    }
}
