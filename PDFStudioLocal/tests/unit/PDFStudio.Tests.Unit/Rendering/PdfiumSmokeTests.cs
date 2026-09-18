using PDFStudio.Core.Pdf;
using PDFStudio.Rendering;
using SkiaSharp;

namespace PDFStudio.Tests.Unit.Rendering;

/// <summary>
/// Teste de fumaca da cadeia nativa: localizar pdfium.dll, abrir cada PDF do
/// corpus, contar paginas e renderizar a pagina 1 em artifacts/smoke.
///
/// Se algo aqui falhar, nao ha sentido em avancar para a edicao.
/// </summary>
public sealed class PdfiumSmokeTests
{
    private static readonly string RepoRoot = FindRepoRoot();

    private static string CorpusDirectory => Path.Combine(RepoRoot, "tests", "corpus", "pdf");

    private static string SmokeDirectory => Path.Combine(RepoRoot, "artifacts", "smoke");

    private static IPdfDocumentService CreateService() => new PdfiumDocumentService();

    [Fact]
    public void PdfiumNative_DeveSerEncontrado()
    {
        var path = ResolvePdfiumForTest();

        Assert.False(
            string.IsNullOrEmpty(path),
            "pdfium.dll nao encontrado. Rode tools/fetch-native.ps1 antes de executar os testes.");
        Assert.True(File.Exists(path), $"pdfium.dll apontado nao existe: {path}");
    }

    [Theory]
    [InlineData("sample-01-texto-1pagina.pdf", 1)]
    [InlineData("sample-02-texto-3paginas.pdf", 3)]
    [InlineData("sample-03-rotacionado-90.pdf", 1)]
    public void Abrir_DeveReportarNumeroCorretoDePaginas(string fileName, int expectedPageCount)
    {
        var path = Path.Combine(CorpusDirectory, fileName);
        Assert.True(File.Exists(path), $"Corpus incompleto: {path}. Rode tools/make-sample-pdfs.ps1.");

        using var document = CreateService().Open(path);

        Assert.Equal(expectedPageCount, document.PageCount);
    }

    [Theory]
    [InlineData("sample-01-texto-1pagina.pdf")]
    [InlineData("sample-02-texto-3paginas.pdf")]
    [InlineData("sample-03-rotacionado-90.pdf")]
    public void RenderizarPagina1_DeveGerarPngNaoVazio(string fileName)
    {
        var path = Path.Combine(CorpusDirectory, fileName);

        using var document = CreateService().Open(path);
        using var bitmap = document.RenderPage(0, scale: 1.0);

        Assert.True(bitmap.Width > 0, "Bitmap com largura zero.");
        Assert.True(bitmap.Height > 0, "Bitmap com altura zero.");

        Directory.CreateDirectory(SmokeDirectory);
        var pngPath = Path.Combine(
            SmokeDirectory, Path.GetFileNameWithoutExtension(fileName) + ".png");

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = File.OpenWrite(pngPath);
        data.SaveTo(stream);

        Assert.True(new FileInfo(pngPath).Length > 0, $"PNG vazio: {pngPath}");
    }

    [Theory]
    // PDFium ja devolve o tamanho com a rotacao aplicada: A4 vira paisagem.
    [InlineData("sample-01-texto-1pagina.pdf", 595, 842)]
    [InlineData("sample-03-rotacionado-90.pdf", 842, 595)]
    public void ObterTamanho_DeveRespeitarRotacao(string fileName, int expectedWidth, int expectedHeight)
    {
        using var document = CreateService().Open(Path.Combine(CorpusDirectory, fileName));

        var size = document.GetPageSize(0);

        Assert.Equal(expectedWidth, (int)Math.Round(size.Width));
        Assert.Equal(expectedHeight, (int)Math.Round(size.Height));
    }

    [Fact]
    public void Renderizar_ComEscalaMaior_DeveAmpliarProporcionalmente()
    {
        using var document = CreateService().Open(Path.Combine(CorpusDirectory, "sample-01-texto-1pagina.pdf"));

        using var oneX = document.RenderPage(0, 1.0);
        using var twoX = document.RenderPage(0, 2.0);

        // O tamanho da pagina nao e inteiro (A4 = 595,276 x 841,89 pt),
        // entao o dobro exato so existe dentro de 1 px de arredondamento.
        Assert.InRange(twoX.Width, oneX.Width * 2 - 1, oneX.Width * 2 + 1);
        Assert.InRange(twoX.Height, oneX.Height * 2 - 1, oneX.Height * 2 + 1);
    }

    [Fact]
    public void Abrir_ComSenhaCorreta_DeveFuncionar()
    {
        var path = Path.Combine(CorpusDirectory, "sample-04-protegido.pdf");
        Assert.True(File.Exists(path), $"Corpus incompleto: {path} (ver tests/corpus/pdf/README.md).");

        using var document = CreateService().Open(path, password: "pdfstudio");

        Assert.Equal(1, document.PageCount);
    }

    [Fact]
    public void Abrir_SemSenha_DeveLancarPdfPasswordException()
    {
        var path = Path.Combine(CorpusDirectory, "sample-04-protegido.pdf");
        Assert.True(File.Exists(path), $"Corpus incompleto: {path} (ver tests/corpus/pdf/README.md).");

        // Nao deve estourar AccessViolation nem travar: tem que virar excecao tipada.
        var exception = Assert.Throws<PdfPasswordException>(() => CreateService().Open(path));

        Assert.NotEmpty(exception.Message);
    }

    [Fact]
    public void Abrir_ArquivoInexistente_DeveLancarFileNotFound()
    {
        var missing = Path.Combine(CorpusDirectory, "nao-existe.pdf");

        Assert.Throws<FileNotFoundException>(() => CreateService().Open(missing));
    }

    [Fact]
    public void AbrirEFecharMuitasVezes_NaoDeveEstourar()
    {
        var path = Path.Combine(CorpusDirectory, "sample-02-texto-3paginas.pdf");

        var before = GC.GetTotalMemory(forceFullCollection: true);

        for (var i = 0; i < 50; i++)
        {
            using var document = CreateService().Open(path);
            _ = document.PageCount;
        }

        var after = GC.GetTotalMemory(forceFullCollection: true);

        // Sem vazamento obvio: 50 aberturas nao podem inflar a memoria sem controle.
        Assert.True(
            after - before < 64L * 1024 * 1024,
            $"Crescimento de memoria suspeito: {before} -> {after} bytes.");
    }

    /// <summary>
    /// O PDFium e resolvido por PdfiumLibrary a partir de AppContext.BaseDirectory,
    /// subindo diretorios. Aqui apenas confirmamos que a busca encontra o arquivo.
    /// </summary>
    private static string? ResolvePdfiumForTest()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var level = 0; level <= 8 && directory is not null; level++)
        {
            var candidate = Path.Combine(directory.FullName, "native", "pdfium", "pdfium.dll");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        return null;
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "PDFStudioLocal.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            "Nao foi possivel localizar a raiz do repositorio (PDFStudioLocal.slnx).");
    }
}
