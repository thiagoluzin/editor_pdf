using PDFStudio.Analysis;
using PDFStudio.Rendering;
using SkiaSharp;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Rendering;

/// <summary>
/// Guarda de regressao do corpus sintetico dificil gerado por
/// <c>tools/make-hard-samples.ps1</c> (Parte 3, 2026-09-14). Cada teste abre
/// uma amostra em <c>tests/corpus/pdf/hard-*.pdf</c> com PDFium, renderiza a
/// pagina 1 e extrai texto com PdfPig. Se uma futura alteracao no script
/// quebrar a estrutura, este teste detecta e impede regressao silenciosa.
///
/// Historico: a primeira versao so verificava "abre + extrai sem crash" e
/// passava com a pagina em branco. Em 2026-09-14 descobriu-se que quatro
/// amostras (hard-01/02/06/10) desenhavam o texto com a MESMA cor do fundo
/// (o <c>rg</c> do retangulo de fundo nunca voltava para preto, e em modo de
/// render 0 o <c>rg</c> tambem e a cor do texto). O texto estava no arquivo e
/// o PdfPig o encontrava, mas era invisivel no render — e a conclusao errada
/// ("PDFium nao renderiza texto de Form XObject") chegou a ser registrada no
/// README do corpus e na S07. Por isso as assercoes de tinta abaixo: elas
/// existem para que "texto invisivel" nunca mais passe por "texto ausente".
///
/// Para (re)gerar os PNGs de evidencia em <c>artifacts/hard-corpus/</c>:
/// <c>PDFSTUDIO_EVIDENCE=1 dotnetw test</c>. Sem a variavel o teste nao
/// escreve nada em disco.
/// </summary>
public sealed class HardCorpusSamplesTests
{
    private readonly ITestOutputHelper _output;

    public HardCorpusSamplesTests(ITestOutputHelper output) => _output = output;

    /// <summary>Piso de tinta escura para a pagina inteira. Uma pagina em
    /// branco da 0; as amostras reais ficam bem acima disso.</summary>
    private const double MinDarkRatio = 0.0005;

    private static bool DumpEvidence =>
        Environment.GetEnvironmentVariable("PDFSTUDIO_EVIDENCE") == "1";

    private static string CorpusDirectory =>
        Path.Combine(FindRepoRoot(), "tests", "corpus", "pdf");

    [Theory]
    [InlineData("hard-01-form-xobject.pdf")]
    [InlineData("hard-02-contents-array.pdf")]
    [InlineData("hard-03-type3.pdf")]
    [InlineData("hard-04-identity-h-sem-tounicode.pdf")]
    [InlineData("hard-05-tr3-tr7.pdf")]
    [InlineData("hard-06-tabela-tj-kerning.pdf")]
    [InlineData("hard-07-recursos-herdados.pdf")]
    [InlineData("hard-08-imagens-inline-xobject.pdf")]
    [InlineData("hard-09-fontes-std14-subset.pdf")]
    [InlineData("hard-10-rotacionado-misto.pdf")]
    public void Medir(string fileName)
    {
        var path = Path.Combine(CorpusDirectory, fileName);

        using var document = new PdfiumDocumentService().Open(path);
        using var bitmap = document.RenderPage(0, 1.0);
        var size = document.GetPageSize(0);

        var dark = DarkRatio(bitmap);
        var ink = NonWhiteRatio(bitmap);

        SaveEvidence(bitmap, fileName);

        using var extractor = new PdfPigTextExtractor(path);
        var text = extractor.Extract(0);
        var words = string.Join(" ", text.Words.Select(w => w.Text));

        _output.WriteLine(
            $"{fileName}: paginas={document.PageCount} " +
            $"{size.Width:F0}x{size.Height:F0} rot={text.Rotation} " +
            $"tinta={ink:P3} escuro={dark:P4} palavras={text.Words.Count}");
        _output.WriteLine($"   TEXTO: {words}");

        Assert.True(document.PageCount >= 1);
        Assert.NotNull(text.Words);

        // Sem isto o teste passava com a pagina em branco (ressalva R2 da
        // revisao S01-S03). Texto invisivel deixa a pagina sem tinta escura.
        Assert.True(
            dark >= MinDarkRatio,
            $"{fileName}: pagina praticamente sem tinta escura " +
            $"(escuro={dark:P4}, piso={MinDarkRatio:P4}). " +
            "Provavel texto desenhado na cor do fundo ou conteudo nao renderizado.");
    }

    /// <summary>
    /// O caso que a assercao global NAO pega: em hard-01 o texto da pagina e
    /// preto (tinta escura existe), mas o texto de dentro do Form XObject
    /// pode ficar invisivel sem que a pagina inteira fique em branco.
    /// Aqui a regiao do XObject e medida isoladamente.
    /// </summary>
    [Fact]
    public void Hard01_TextoDentroDoFormXObjectEstaVisivel()
    {
        var path = Path.Combine(CorpusDirectory, "hard-01-form-xobject.pdf");

        using var document = new PdfiumDocumentService().Open(path);
        using var bitmap = document.RenderPage(0, 1.0);

        // A pagina faz "1 0 0 1 40 40 cm" e o XObject tem /BBox [0 0 400 200].
        // Em coordenadas de imagem (origem no topo, 842 de altura):
        // x de 40 a 440; y de 842-240=602 a 842-40=802.
        var darkInsideForm = DarkRatio(bitmap, 40, 602, 440, 802);

        _output.WriteLine($"escuro dentro do Form XObject: {darkInsideForm:P4}");

        Assert.True(
            darkInsideForm > 0.001,
            "O texto dentro do Form XObject nao aparece no render. " +
            "Confira se o stream do XObject volta o preenchimento para preto " +
            "antes do BT (ver tools/make-hard-samples.ps1, hard-01).");
    }

    private static void SaveEvidence(SKBitmap bitmap, string fileName)
    {
        if (!DumpEvidence)
        {
            return;
        }

        var evidenceDirectory = Path.Combine(FindRepoRoot(), "artifacts", "hard-corpus");
        Directory.CreateDirectory(evidenceDirectory);

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.OpenWrite(
            Path.Combine(evidenceDirectory, Path.GetFileNameWithoutExtension(fileName) + ".png"));
        data.SaveTo(file);
    }

    /// <summary>Fracao de pixels escuros (R, G e B abaixo de 128) — o que
    /// texto preto produz. Ignora o cinza claro dos retangulos de fundo.</summary>
    private static double DarkRatio(
        SKBitmap bitmap, int x0 = 0, int y0 = 0, int x1 = -1, int y1 = -1)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        var right = x1 < 0 ? width : Math.Min(x1, width);
        var bottom = y1 < 0 ? height : Math.Min(y1, height);
        var top = Math.Max(y0, 0);
        var left = Math.Max(x0, 0);

        var pixels = bitmap.GetPixels(out _);
        long dark = 0;
        long total = 0;

        for (var y = top; y < bottom; y++)
        {
            var rowStart = y * bitmap.RowBytes;
            for (var x = left; x < right; x++)
            {
                var offset = rowStart + (x * 4);
                var b = System.Runtime.InteropServices.Marshal.ReadByte(pixels, offset);
                var g = System.Runtime.InteropServices.Marshal.ReadByte(pixels, offset + 1);
                var r = System.Runtime.InteropServices.Marshal.ReadByte(pixels, offset + 2);

                total++;
                if (r < 128 && g < 128 && b < 128)
                {
                    dark++;
                }
            }
        }

        return total == 0 ? 0 : (double)dark / total;
    }

    private static double NonWhiteRatio(SKBitmap bitmap)
    {
        var pixels = bitmap.GetPixels(out var length);
        long nonWhite = 0;
        long total = 0;
        const int step = 4; // BGRA

        for (var i = 0; i + 3 < length; i += step)
        {
            var b = System.Runtime.InteropServices.Marshal.ReadByte(pixels, i);
            var g = System.Runtime.InteropServices.Marshal.ReadByte(pixels, i + 1);
            var r = System.Runtime.InteropServices.Marshal.ReadByte(pixels, i + 2);

            total++;
            if (r < 245 || g < 245 || b < 245)
            {
                nonWhite++;
            }
        }

        return total == 0 ? 0 : (double)nonWhite / total;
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

        throw new InvalidOperationException("Raiz do repositorio nao encontrada.");
    }
}
