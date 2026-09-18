using System.Text;
using PDFStudio.Analysis;
using PDFStudio.DocumentModel;
using SkiaSharp;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Analysis;

/// <summary>
/// Gera a evidencia da S07: o JSON do modelo e o PNG com as caixas de texto
/// desenhadas por cima da pagina renderizada.
/// </summary>
/// <remarks>
/// <para>
/// O "Definicao de pronto" da S07 pede conferencia visual ("exportar JSON +
/// sobreposicao nos PNGs de artifacts/"). Como <c>artifacts/</c> esta no
/// <c>.gitignore</c>, a evidencia <b>nao</b> e versionada — ela e regenerada
/// rodando este teste. O que fica versionado e o golden de
/// <c>tests/golden/analysis/</c>, comparado por
/// <see cref="AnalysisGoldenTests"/>.
/// </para>
/// <para>
/// O overlay e honesto: a caixa e desenhada <b>no lugar que o modelo diz</b>,
/// nao no lugar onde o texto foi encontrado. Se o modelo errar a caixa, o
/// retangulo aparece fora do texto no PNG.
/// </para>
/// </remarks>
public sealed class AnalysisEvidenceTests
{
    private readonly ITestOutputHelper _output;

    public AnalysisEvidenceTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Gerar_Evidencia_Json_E_Sobreposicao()
    {
        var jsonDirectory = Path.Combine(AnalysisTestSupport.ArtifactsDirectory, "json");
        var overlayDirectory = Path.Combine(AnalysisTestSupport.ArtifactsDirectory, "overlay");
        Directory.CreateDirectory(jsonDirectory);
        Directory.CreateDirectory(overlayDirectory);

        var files = AnalysisTestSupport.CorpusFiles;
        Assert.NotEmpty(files);

        var jsonCount = 0;
        var overlayCount = 0;

        foreach (var path in files)
        {
            var fileName = Path.GetFileName(path);
            var stem = Path.GetFileNameWithoutExtension(fileName);
            var model = AnalysisTestSupport.Analyze(fileName);

            var json = PdfAnalysisJson.Write(model);
            File.WriteAllText(Path.Combine(jsonDirectory, stem + ".json"), json, new UTF8Encoding(false));
            jsonCount++;

            if (model.IsEncrypted || model.PageCount == 0)
            {
                // Sem pagina renderizavel nao ha sobreposicao possivel.
                _output.WriteLine($"{fileName,-44} json={json.Length,7} bytes  (sem overlay: cifrado ou vazio)");
                continue;
            }

            using var bitmap = AnalysisTestSupport.RenderFirstPage(fileName);
            DrawOverlay(bitmap, model.Pages[0]);

            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            using (var file = File.Create(Path.Combine(overlayDirectory, stem + ".png")))
            {
                data.SaveTo(file);
            }

            overlayCount++;
            _output.WriteLine(
                $"{fileName,-44} json={json.Length,7} bytes  " +
                $"caixas={model.Pages[0].TextObjects.Count} " +
                $"imagens={model.Pages[0].ImageObjects.Count} " +
                $"paths={model.Pages[0].VectorPaths.Count}");
        }

        _output.WriteLine($"json: {jsonCount} arquivo(s) em {jsonDirectory}");
        _output.WriteLine($"overlay: {overlayCount} arquivo(s) em {overlayDirectory}");

        Assert.Equal(files.Count, jsonCount);

        // Todo PDF nao cifrado tem que produzir sobreposicao; so o cifrado fica de fora.
        var expectedOverlays = files.Count(f => !Path.GetFileName(f).StartsWith("sample-04", StringComparison.Ordinal));
        Assert.Equal(expectedOverlays, overlayCount);
    }

    /// <summary>
    /// Desenha as caixas de texto do modelo sobre a pagina renderizada.
    /// </summary>
    /// <remarks>
    /// A caixa do modelo esta no espaco <b>exibido</b> da pagina (Y para cima,
    /// rotacao ja aplicada), que e o mesmo espaco que o PDFium devolve no
    /// bitmap (Y para baixo). Por isso so a inversao vertical e necessaria —
    /// nenhuma compensacao de rotacao aqui.
    /// </remarks>
    private static void DrawOverlay(SKBitmap bitmap, PageModel page)
    {
        using var canvas = new SKCanvas(bitmap);
        using var visible = new SKPaint
        {
            Color = SKColors.Red,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1,
            IsAntialias = false,
        };

        using var invisible = new SKPaint
        {
            Color = SKColors.Blue,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1,
            IsAntialias = false,
            PathEffect = SKPathEffect.CreateDash([3f, 3f], 0),
        };

        foreach (var text in page.TextObjects)
        {
            if (text.BoundingBox.IsEmpty)
            {
                continue;
            }

            // Texto invisivel (Tr 3/Tr 7) sai tracejado: existe no arquivo, mas
            // nao deveria aparecer na pagina.
            canvas.DrawRect(ToScreen(bitmap.Height, text.BoundingBox), text.IsInvisible ? invisible : visible);
        }

        canvas.Flush();
    }

    private static SKRect ToScreen(int bitmapHeight, ModelBounds bounds) => new(
        (float)bounds.Left,
        (float)(bitmapHeight - bounds.Top),
        (float)bounds.Right,
        (float)(bitmapHeight - bounds.Bottom));
}
