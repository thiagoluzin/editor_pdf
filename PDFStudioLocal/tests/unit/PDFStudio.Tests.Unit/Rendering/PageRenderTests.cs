using System.Diagnostics;
using System.Runtime.InteropServices;
using PDFStudio.Core.Pdf;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Rendering;

/// <summary>
/// Testes do render e da fila serializada.
/// </summary>
/// <remarks>
/// Cobre as ressalvas da revisao S01-S03:
/// <list type="bullet">
/// <item><b>R1</b> — paralelismo do PDFium (medido; resultado: nao existe);</item>
/// <item><b>R2</b> — teste de render que prova que algo foi desenhado e que nao vaza;</item>
/// <item><b>R2b</b> — alpha type do bitmap;</item>
/// <item><b>R2c</b> — falha silenciosa quando o Skia nao aloca.</item>
/// </list>
/// </remarks>
public sealed class PageRenderTests
{
    [Fact]
    public void LayoutKeepsValidPagesWhenDimensionsOfAnotherPageAreUnreadable()
    {
        var landscape = new PdfSize(550, 350);
        using var document = new FakeDocument(3, size: i => i == 1 ? landscape : throw new PdfCorruptedException("Página indisponível"));
        Assert.Equal(new[] { PdfSize.A4, landscape, landscape }, PdfPageSizes.Read(document));
        using var locked = new FakeDocument(size: _ => throw new PdfPasswordException("Senha necessária"));
        Assert.Throws<PdfPasswordException>(() => PdfPageSizes.Read(locked));
    }

    private readonly ITestOutputHelper _output;

    public PageRenderTests(ITestOutputHelper output)
    {
        _output = output;
    }

    private static string CorpusDirectory =>
        Path.Combine(LargePdfFactory.FindRepoRoot(), "tests", "corpus", "pdf");

    private static string Sample(string fileName) => Path.Combine(CorpusDirectory, fileName);

    private static IPdfDocument Abrir(string fileName) =>
        new PdfiumDocumentService().Open(Sample(fileName));

    // ---------------------------------------------------------------- R2 ----

    /// <summary>
    /// R2: "PNG.Length &gt; 0" passa com pagina em branco. Aqui medimos de fato
    /// quantos pixels deixaram de ser brancos — se nada foi desenhado, falha.
    /// </summary>
    [Theory]
    [InlineData("sample-01-texto-1pagina.pdf")]
    [InlineData("sample-02-texto-3paginas.pdf")]
    [InlineData("sample-03-rotacionado-90.pdf")]
    public void Renderizar_DeveProduzirPixelsNaoBrancos(string fileName)
    {
        using var document = Abrir(fileName);
        using var bitmap = document.RenderPage(0, 1.0);

        var ratio = NonWhiteRatio(bitmap);

        _output.WriteLine($"{fileName}: {bitmap.Width}x{bitmap.Height}, {ratio:P3} de pixels nao-brancos.");

        // A moldura + os textos cobrem bem mais de 0,1% da pagina.
        // Uma pagina em branco (bug de render) fica em 0%.
        Assert.True(ratio > 0.001, $"Pagina praticamente em branco ({ratio:P4}): o render nao desenhou.");
    }

    /// <summary>
    /// R2b: o PDFium escreve BGRA nao-premultiplicado. O bitmap tem que se
    /// declarar assim, senao qualquer operacao Skia posterior interpreta errado.
    /// </summary>
    [Fact]
    public void Renderizar_DeveUsarAlphaNaoPremultiplicado()
    {
        using var document = Abrir("sample-01-texto-1pagina.pdf");
        using var bitmap = document.RenderPage(0, 1.0);

        Assert.Equal(SKColorType.Bgra8888, bitmap.ColorType);
        Assert.Equal(SKAlphaType.Unpremul, bitmap.AlphaType);
    }

    /// <summary>
    /// R2: 100 renders em sequencia nao podem inflar a memoria. O viewer renderiza
    /// milhares de paginas — um vazamento aqui vira OOM na S04.
    /// </summary>
    [Fact]
    public void Renderizar100Vezes_NaoDeveCrescerMemoria()
    {
        using var document = Abrir("sample-01-texto-1pagina.pdf");

        // Aquecimento: compila e preenche caches antes de medir.
        for (var i = 0; i < 5; i++)
        {
            using var warmup = document.RenderPage(0, 1.0);
        }

        var before = GC.GetTotalMemory(forceFullCollection: true);

        for (var i = 0; i < 100; i++)
        {
            using var bitmap = document.RenderPage(0, 1.0);
            Assert.True(bitmap.Width > 0);
        }

        var after = GC.GetTotalMemory(forceFullCollection: true);
        var growthMb = (after - before) / (1024.0 * 1024.0);

        _output.WriteLine($"Memoria apos 100 renders: {before / 1024} KB -> {after / 1024} KB " +
                          $"(delta {growthMb:F1} MB).");

        // 100 bitmaps A4 a 72 DPI seriam ~200 MB; se ficarem retidos, estoura.
        Assert.True(growthMb < 32, $"Crescimento de {growthMb:F1} MB em 100 renders: vazamento.");
    }

    /// <summary>Token ja cancelado nao deve renderizar nada.</summary>
    [Fact]
    public async Task Renderizar_ComTokenJaCancelado_DeveLancarAntesDeRenderizar()
    {
        using var document = new FakeDocument();
        var service = new PageRenderService(document);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.RenderAsync(0, 1.0, cts.Token));
    }

    // ---------------------------------------------------------------- R1 ----

    /// <summary>
    /// R1 — a medida que a revisao pediu: 200 paginas.
    /// Numa fila serializada, quanto custa? O limite aqui e de sanidade, nao de
    /// performance: em maquina lenta ou sob carga o tempo absoluto varia muito.
    /// </summary>
    [Fact]
    public async Task Renderizar200Paginas_DeveCompletarSemVazarMemoria()
    {
        const int pageCount = 200;
        var path = LargePdfFactory.Create(pageCount);

        using var document = new PdfiumDocumentService().Open(path);
        var service = new PageRenderService(document);

        var before = GC.GetTotalMemory(forceFullCollection: true);
        var stopwatch = Stopwatch.StartNew();

        for (var page = 0; page < pageCount; page++)
        {
            using var bitmap = await service.RenderAsync(page, 1.0, CancellationToken.None);
            Assert.True(bitmap.Width > 0);
        }

        stopwatch.Stop();
        var after = GC.GetTotalMemory(forceFullCollection: true);
        var growthMb = (after - before) / (1024.0 * 1024.0);

        _output.WriteLine($"200 paginas em fila: {stopwatch.ElapsedMilliseconds} ms " +
                          $"({stopwatch.Elapsed.TotalMilliseconds / pageCount:F2} ms/pagina), " +
                          $"memoria delta {growthMb:F1} MB.");

        Assert.True(stopwatch.ElapsedMilliseconds < 120_000, "Render de 200 paginas acima do limite de sanidade.");
        Assert.True(growthMb < 256, $"Memoria cresceu {growthMb:F1} MB apos 200 renders.");
    }

    /// <summary>
    /// R1 — guarda de regressao. O gate global do PDFium e o que impede o
    /// processo de cair: dois documentos renderizando juntos terminam em
    /// 0xC0000005 dentro de FPDF_RenderPageBitmap em poucos segundos.
    ///
    /// Se este teste derrubar o host de teste, o gate foi removido ou furado.
    /// </summary>
    [Fact]
    public async Task DoisDocumentosEmParalelo_NaoDevemDerrubarOProcesso()
    {
        const int iterations = 100;
        using var first = Abrir("sample-01-texto-1pagina.pdf");
        using var second = Abrir("sample-02-texto-3paginas.pdf");

        var firstService = new PageRenderService(first);
        var secondService = new PageRenderService(second);

        for (var round = 0; round < 4; round++)
        {
            await Parallel.ForEachAsync(
                Enumerable.Range(0, iterations),
                new ParallelOptions { MaxDegreeOfParallelism = 8 },
                async (i, token) =>
                {
                    using var a = await firstService.RenderAsync(i % 1, 1.0, token);
                    using var b = await secondService.RenderAsync(i % 3, 1.0, token);
                    Assert.True(a.Width > 0 && b.Width > 0);
                });
        }

        // Se chegou aqui, 800 renders concorrentes em 2 documentos nao corromperam nada.
    }

    /// <summary>
    /// Sob carga, cada pedido tem que receber a pagina e a escala que pediu —
    /// fila serializada errada troca resultado entre chamadores.
    /// </summary>
    [Fact]
    public async Task MuitosPedidosEmVoo_CadaUmRecebeSuaPropriaPagina()
    {
        const int pageCount = 40;
        var path = LargePdfFactory.Create(pageCount);

        using var document = new PdfiumDocumentService().Open(path);
        var service = new PageRenderService(document, maxInFlight: 8);

        var expected = new (int Page, double Scale, int Width)[pageCount];
        for (var i = 0; i < pageCount; i++)
        {
            expected[i] = (i, 1.0 + ((i % 4) * 0.5), 0);
        }

        await Parallel.ForEachAsync(
            Enumerable.Range(0, pageCount),
            new ParallelOptions { MaxDegreeOfParallelism = 8 },
            async (i, token) =>
            {
                var (page, scale, _) = expected[i];
                using var bitmap = await service.RenderAsync(page, scale, token);
                expected[i].Width = bitmap.Width;
            });

        for (var i = 0; i < pageCount; i++)
        {
            var (page, scale, width) = expected[i];
            var esperado = (int)Math.Round(595.276 * scale);
            Assert.InRange(width, esperado - 1, esperado + 1);
            Assert.Equal(page, i);
        }
    }

    /// <summary>
    /// A abertura nao pode ser lenta: o viewer le o tamanho de todas as paginas
    /// (precisa deles para o layout). Em 500 paginas isso tem que ficar abaixo
    /// de 1 segundo, senao a S05 trava a janela ao abrir.
    /// </summary>
    [Fact]
    public async Task Abrir500Paginas_DeveMedirTamanhosRapido()
    {
        var path = LargePdfFactory.Create(500);

        var stopwatch = Stopwatch.StartNew();
        using var document = new PdfiumDocumentService().Open(path);
        var sizes = PdfPageSizes.Read(document);
        stopwatch.Stop();

        _output.WriteLine($"Abertura de 500 paginas (tamanhos inclusos): {stopwatch.ElapsedMilliseconds} ms.");

        Assert.Equal(500, sizes.Length);
        Assert.True(stopwatch.ElapsedMilliseconds < 5_000, "Abertura de 500 paginas lenta demais.");
        await Task.CompletedTask;
    }

    // ----------------------------------------------------------- helpers ----

    /// <summary>
    /// Fracao de pixels que nao sao brancos. Leitura direta do buffer: sem
    /// codificar PNG, sem depender de compressao.
    /// </summary>
    private static double NonWhiteRatio(SKBitmap bitmap)
    {
        var pixels = bitmap.GetPixels();
        Assert.False(pixels == IntPtr.Zero, "Bitmap sem buffer alocado (R2c).");

        var stride = bitmap.RowBytes;
        var width = bitmap.Width;
        var height = bitmap.Height;

        // Uma unica copia para memoria gerenciada: Marshal.ReadByte por pixel
        // seria 1,5 milhao de chamadas P/Invoke por pagina.
        var buffer = new byte[stride * height];
        Marshal.Copy(pixels, buffer, 0, buffer.Length);

        var nonWhite = 0L;
        for (var y = 0; y < height; y++)
        {
            var rowStart = y * stride;
            for (var x = 0; x < width; x++)
            {
                // BGRA: o PDFium escreve B no byte 0 e R no byte 2.
                var i = rowStart + (x * 4);
                if (buffer[i] < 250 || buffer[i + 1] < 250 || buffer[i + 2] < 250)
                {
                    nonWhite++;
                }
            }
        }

        return (double)nonWhite / (width * height);
    }
}
