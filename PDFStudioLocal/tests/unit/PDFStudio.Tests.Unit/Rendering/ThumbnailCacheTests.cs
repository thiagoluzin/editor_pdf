using System.Diagnostics;
using PDFStudio.Core.Pdf;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Rendering;

/// <summary>
/// Cache de miniaturas em disco e a chave de documento (S05).
/// </summary>
public sealed class ThumbnailCacheTests
{
    private readonly ITestOutputHelper _output;

    public ThumbnailCacheTests(ITestOutputHelper output)
    {
        _output = output;
    }

    private static string TemporaryRoot =>
        Path.Combine(LargePdfFactory.FindRepoRoot(), "artifacts", "thumb-cache-tests");

    private static SKBitmap Sample()
    {
        var bitmap = new SKBitmap(new SKImageInfo(40, 56, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        bitmap.Erase(SKColors.LightBlue);
        return bitmap;
    }

    [Fact]
    public void DoisLeitoresDoMesmoArquivoAcompanhamMiniaturasERecuperamRegistroIncompleto()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-thumb-readers-");
        try
        {
            const string key = "teste";
            var path = Path.Combine(folder.FullName, key + ".pack");
            using var bitmap = Sample();
            using (var first = new ThumbnailDiskCache(folder.FullName))
            using (var second = new ThumbnailDiskCache(folder.FullName))
            {
                Assert.True(first.TryPut(key, 0, bitmap));
                Assert.Equal(first.TryGet(key, 0), second.TryGet(key, 0));
                Assert.True(first.TryPut(key, 1, bitmap));
                Assert.Equal(first.TryGet(key, 1), second.TryGet(key, 1));
            }
            var size = new FileInfo(path).Length;
            using (var append = File.Open(path, FileMode.Append)) append.Write("PST"u8);
            using (var repaired = new ThumbnailDiskCache(folder.FullName))
            {
                Assert.NotNull(repaired.TryGet(key, 1));
                Assert.Equal(size, new FileInfo(path).Length);
                Assert.True(repaired.TryPut(key, 2, bitmap));
            }
            using var reopened = new ThumbnailDiskCache(folder.FullName);
            Assert.NotNull(reopened.TryGet(key, 2));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void DocumentoIgual_DeveGerarMesmaChave()
    {
        var path = LargePdfFactory.Create(10);

        Assert.Equal(DocumentFingerprint.Compute(path), DocumentFingerprint.Compute(path));
        Assert.Equal(16, DocumentFingerprint.Compute(path).Length);
    }

    [Fact]
    public void ArquivoRegravado_DeveGerarChaveDiferente()
    {
        // "Revisao" do documento = conteudo diferente. Tocar no arquivo tem que
        // invalidar o cache, senao a miniatura mentiria.
        var directory = Path.Combine(TemporaryRoot, "revisao");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "doc.pdf");

        File.WriteAllText(path, "versao 1");
        var first = DocumentFingerprint.Compute(path);

        File.WriteAllText(path, "versao 2 com outro tamanho");
        var second = DocumentFingerprint.Compute(path);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Cache_DeveGuardarEDevolverOMesmoConteudo()
    {
        var root = Path.Combine(TemporaryRoot, "roundtrip");
        var cache = new ThumbnailDiskCache(root);
        const string key = "abcdef0123456789";

        using (var bitmap = Sample())
        {
            Assert.True(cache.TryPut(key, 3, bitmap));
        }

        var bytes = cache.TryGet(key, 3);
        Assert.NotNull(bytes);
        Assert.True(bytes.Length > 0);
        Assert.True(File.Exists(Path.Combine(root, key + ".pack")));

        // O PNG tem que ser decodificavel e ter o tamanho certo: se a escrita
        // corromper, a segunda abertura mostraria lixo.
        using var decoded = SKBitmap.Decode(bytes);
        Assert.NotNull(decoded);
        Assert.Equal(40, decoded.Width);
        Assert.Equal(56, decoded.Height);
    }

    [Fact]
    public void Cache_PaginaInexistente_DeveDevolverNulo()
    {
        var cache = new ThumbnailDiskCache(Path.Combine(TemporaryRoot, "vazio"));

        Assert.Null(cache.TryGet("naoexiste", 0));
    }

    /// <summary>
    /// Segunda abertura tem que ser mais rapida: e a razao de ser do cache.
    /// Renderiza 120 miniaturas "na primeira vez" e le do disco na segunda.
    /// </summary>
    [Fact]
    public async Task SegundaAbertura_DeveUsarODiscoESerMaisRapida()
    {
        const int pageCount = 120;
        var path = LargePdfFactory.Create(pageCount);
        var root = Path.Combine(TemporaryRoot, $"segunda-{pageCount}");

        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }

        var cache = new ThumbnailDiskCache(root);
        var key = DocumentFingerprint.Compute(path);

        using var document = new PdfiumDocumentService().Open(path);
        var renderService = new PageRenderService(document, maxInFlight: 1);

        // Primeira passagem: renderiza tudo.
        var stopwatch = Stopwatch.StartNew();
        for (var page = 0; page < pageCount; page++)
        {
            var scale = ThumbnailDiskCache.ScaleFor(document.GetPageSize(page), 110.0);
            using var bitmap = await renderService.RenderAsync(page, scale, CancellationToken.None);
            cache.TryPut(key, page, bitmap);
        }

        var firstPass = stopwatch.ElapsedMilliseconds;

        // Segunda passagem: so leitura do disco.
        stopwatch.Restart();
        var hits = 0;
        for (var page = 0; page < pageCount; page++)
        {
            if (cache.TryGet(key, page) is not null)
            {
                hits++;
            }
        }

        var secondPass = stopwatch.ElapsedMilliseconds;

        _output.WriteLine($"Miniaturas de {pageCount} paginas: render+gravacao {firstPass} ms, " +
                          $"leitura do cache {secondPass} ms.");

        Assert.Equal(pageCount, hits);
        Assert.True(secondPass <= firstPass, "Ler do disco nao foi mais rapido que renderizar.");
    }

    [Theory]
    [InlineData(595.276, 110.0)]
    [InlineData(1190.0, 110.0)]
    [InlineData(200.0, 110.0)]
    internal void EscalaDaMiniatura_DeveCaberNaLargura(double pageWidth, double target)
    {
        var scale = ThumbnailDiskCache.ScaleFor(new PdfSize(pageWidth, 841.89), target);

        // Nunca amplia: miniatura de pagina pequena nao vira gigante.
        Assert.True(scale <= 0.5 + double.Epsilon);
        Assert.True(pageWidth * scale <= target + 0.5, "Miniatura ficou mais larga que o alvo.");
    }
}
