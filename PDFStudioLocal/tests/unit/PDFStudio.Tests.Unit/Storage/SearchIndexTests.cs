using PDFStudio.Core.Pdf;
using PDFStudio.Rendering;
using PDFStudio.Storage;
using PDFStudio.Tests.Unit.Support;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Storage;

/// <summary>
/// Indice FTS5: insere termos por pagina e consulta.
/// </summary>
public sealed class SearchIndexTests
{
    private readonly ITestOutputHelper _output;

    public SearchIndexTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void SavedMatchingOptionsApplyBeforeTheLimitAndPreserveAccentInsensitiveHits()
    {
        var root = Directory.CreateTempSubdirectory("pdfstudio-search-options-");
        try
        {
            using var index = SearchIndex.OpenOrCreate("matching", root.FullName);
            index.InsertPage(0, ["café", "Fiscal", "CAFÉ", "fiscal", "CAFÉS", "Fiscal", "(CAFÉ)", "Fiscal.", "CAFÉ", "Fiscais"]);
            Assert.Equal(new[] { 2, 6, 8 }, index.Query("CAFE", 20, true, true).Select(hit => hit.WordIndex));
            Assert.Equal(2, Assert.Single(index.Query("CAFE", 1, true, true)).WordIndex);
            Assert.Equal(new[] { 2, 4, 6, 8 }, index.Query("CAF", 20, true).Select(hit => hit.WordIndex));
            Assert.Equal(new[] { 0, 2, 6 }, index.Query("cafe fiscal", 20, false, true).Select(hit => hit.WordIndex));
            var phrase = Assert.Single(index.Query("CAFE Fiscal", 20, true, true));
            Assert.Equal(6, phrase.WordIndex);
            Assert.Equal(2, phrase.WordCount);
            Assert.Equal(new[] { 6, 8 }, index.Query("CAFE Fisc", 20, true).Select(hit => hit.WordIndex));
        }
        finally { root.Delete(true); }
    }

    private static string TempRoot =>
        Path.Combine(LargePdfFactory.FindRepoRoot(), "artifacts", "search-tests");

    [Fact]
    public void InserirEConsultar_DeveEncontrarTermo()
    {
        var dir = Path.Combine(TempRoot, "basico");
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, true);
        }

        using var index = SearchIndex.OpenOrCreate("chave-basico", dir);

        index.InsertPage(0, new[] { "PDF", "Studio", "Local" });
        index.InsertPage(1, new[] { "Teste", "FTS5" });

        var hits = index.Query("PDF");

        Assert.Single(hits);
        Assert.Equal(0, hits[0].PageIndex);
        Assert.Equal(0, hits[0].WordIndex);
    }

    [Fact]
    public void ConsultaDeveSerCaseInsensitive()
    {
        var dir = Path.Combine(TempRoot, "case");
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, true);
        }

        using var index = SearchIndex.OpenOrCreate("chave-case", dir);
        index.InsertPage(2, new[] { "Acrobat", "Pro" });

        Assert.Single(index.Query("acrobat"));
        Assert.Single(index.Query("ACROBAT"));
    }

    [Fact]
    public void InsercaoDeMesmoPagina_DeveSubstituir()
    {
        var dir = Path.Combine(TempRoot, "idempotente");
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, true);
        }

        using var index = SearchIndex.OpenOrCreate("chave-idem", dir);

        index.InsertPage(0, new[] { "velho" });
        index.InsertPage(0, new[] { "novo" });

        Assert.Empty(index.Query("velho"));
        Assert.Single(index.Query("novo"));
    }

    [Fact]
    public void TermoNaoExistente_NaoDeveLancar()
    {
        var dir = Path.Combine(TempRoot, "vazio");
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, true);
        }

        using var index = SearchIndex.OpenOrCreate("chave-vazio", dir);
        index.InsertPage(0, new[] { "PDF", "local" });

        Assert.Empty(index.Query("hipopotamo"));
    }

    /// <summary>
    /// Insercao de 300 paginas (1000 palavras cada) e busca por termo
    /// comum — e o cenario S06 "PDF de 300 paginas".
    /// </summary>
    [Fact]
    public void BuscaEmPdfGrande_DeveCompletarRapido()
    {
        // DUAS medidas na mesma execucao, de proposito. A pequena (30 paginas)
        // e a referencia de quanto ESTA maquina custa por termo agora.
        //
        // O teste antigo asseria um teto absoluto de 30 s e ficava vermelho
        // sozinho de vez em quando: medido em 36,5 s numa execucao carregada,
        // contra ~25 s numa tranquila. Teto absoluto mede a maquina — e a
        // maquina tem outro agente compilando e rodando mutacao em paralelo.
        var (referencia, referenciaMs) = Indexar("grande-referencia", 30);
        using (referencia)
        {
            var (index, indexTime) = Indexar("grande", 300);
            using (index)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var hits = index.Query("sinal");
                sw.Stop();
                var queryTime = sw.ElapsedMilliseconds;

                _output.WriteLine(
                    $"Referencia 30 paginas (30k termos): {referenciaMs} ms. " +
                    $"Indice de 300 paginas (300k termos): {indexTime} ms, " +
                    $"query \"sinal\": {queryTime} ms, {hits.Count} ocorrencias.");

                // A invariante que este teste guarda e ESCALA LINEAR, nao um
                // numero de segundos: 300 paginas sao 10x as 30, entao o custo
                // tem de ficar na mesma ordem. Um defeito quadratico daria ~100x
                // e estoura aqui mesmo numa maquina lenta, porque a referencia
                // cresce junto.
                //
                // O piso de 30 s existe para o caso oposto: numa maquina rapida
                // a referencia fica pequena e a razao viraria ruido de
                // cronometro, apertando o teste sem motivo.
                var teto = Math.Max(30_000, referenciaMs * 15);
                Assert.True(
                    indexTime < teto,
                    $"Indice: {indexTime} ms (referencia de 30 paginas: {referenciaMs} ms, teto: {teto} ms).");

                // A busca continua com teto absoluto: e ela que a S06 promete
                // ("menor que 300 ms apos indexacao"), e 191 ms foi o pior
                // medido — a folga aqui e de mais de 20x.
                Assert.True(queryTime < 5_000, $"Query: {queryTime} ms.");
                Assert.True(hits.Count > 0);
            }
        }
    }

    /// <summary>
    /// Monta um indice de <paramref name="paginas"/> paginas x 1000 termos e
    /// devolve o indice aberto com o tempo de insercao.
    /// </summary>
    /// <param name="chave">Chave do indice.</param>
    /// <param name="paginas">Quantidade de paginas a indexar.</param>
    /// <returns>O indice aberto (quem chama descarta) e os milissegundos.</returns>
    /// <remarks>
    /// Extraido para que a referencia e a medida grande usem <b>exatamente</b> o
    /// mesmo caminho de codigo. Duas copias do laco divergiriam, e a razao entre
    /// elas deixaria de significar escala.
    /// </remarks>
    private static (SearchIndex Indice, long Ms) Indexar(string chave, int paginas)
    {
        var dir = Path.Combine(TempRoot, chave);
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, true);
        }

        var index = SearchIndex.OpenOrCreate(chave, dir);

        // Palavras que se repetem em todas as paginas e algumas unicas.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (var p = 0; p < paginas; p++)
        {
            var words = new string[1000];
            for (var w = 0; w < words.Length; w++)
            {
                words[w] = w % 7 == 0 ? $"sinal-{p}" : "ruido";
            }

            index.InsertPage(p, words);
        }

        sw.Stop();
        return (index, sw.ElapsedMilliseconds);
    }
}
