using System.Runtime.InteropServices;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Analysis;
using SkiaSharp;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S13 — verificação por pixel diff: provar que o reflow mexe <b>só</b> na
/// região do bloco e deixa o resto da página praticamente idêntico.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que existe.</b> "Não quebrar nada" é a promessa central do editor, e
/// a única forma de provar é comparando pixels: o mesmo PDF antes e depois da
/// edição, no mesmo DPI e na mesma origem.
/// </para>
/// <para>
/// <b>Determinismo vem primeiro (armadilha 9).</b> Se renderizar o mesmo PDF
/// duas vezes já desse diferença, qualquer tolerância seria mentira — o teste
/// abaixo mede esse piso antes de confiar no diff.
/// </para>
/// <para>
/// <b>Comparação por canal, não binária (armadilha 8).</b> Anti-aliasing muda
/// 1–2 níveis de canal na borda de cada glifo mesmo quando nada mudou; comparar
/// "pixel igual/diferente" acusaria diferença em todo o texto. O limiar é de
/// <see cref="ChannelThreshold"/> níveis por canal.
/// </para>
/// <para>
/// <b>Não mexer no golden para o diff passar (armadilha 13).</b> Se este teste
/// falhar, o defeito é do reflow — não se ajusta a tolerância.
/// </para>
/// </remarks>
public class ReflowPixelDiffTests
{
    /// <summary>144 DPI (72 × 2). O diff só faz sentido com DPI e origem iguais (armadilha 12).</summary>
    private const double Scale = 2.0;

    /// <summary>Diferença mínima por canal para contar o pixel como mudado.</summary>
    private const int ChannelThreshold = 8;

    /// <summary>Teto do DoD: menos de 0,5% dos pixels fora da região editada.</summary>
    private const double MaxDiffOutsideRegion = 0.005;

    private static SKBitmap Render(string path, int pageIndex = 0)
    {
        using var document = new PdfiumDocumentService().Open(path);
        return document.RenderPage(pageIndex, Scale);
    }

    // --------------------------------------------------------- determinismo --

    [Fact]
    public void Determinismo_MesmoPdfRenderizadoDuasVezes_DiffZero()
    {
        // Armadilha 9: se isto falhar, nenhum diff de regressão é confiável.
        var original = AnalysisTestSupport.CorpusPath("sample-01-texto-1pagina.pdf");

        using var a = Render(original);
        using var b = Render(original);

        Assert.Equal(a.Width, b.Width);
        Assert.Equal(a.Height, b.Height);
        Assert.Equal(0.0, DiffRatio(a, b, null));
    }

    // ------------------------------------------------------------- reflow --

    [Fact]
    public void Reflow_EmDocumentoReal_RegiaoMudaERestoFicaInalterado()
    {
        // Procura no corpus um objeto cujo reflow seja aplicável (quebra em
        // várias linhas sem invadir vizinho). Guarda de vacuidade: se nenhum
        // existir, o teste FALHA em vez de passar sem medir.
        var found = TryFindReflowCase(out var fileName, out var obj, out var plan, out var reason);

        Assert.True(found, "Nenhum objeto do corpus aceitou reflow aplicável: " + reason);

        var original = AnalysisTestSupport.CorpusPath(fileName);
        var saved = Path.Combine(Path.GetTempPath(), $"s13-reflow-{Guid.NewGuid():N}.pdf");

        try
        {
            File.Copy(original, saved, overwrite: true);
            new IncrementalPatchWriter().Apply(saved, saved, [plan]);

            using var before = Render(original);
            using var after = Render(saved);

            Assert.Equal(before.Width, after.Width);
            Assert.Equal(before.Height, after.Height);

            // A região editada é o bloco: a caixa do objeto mais a altura que
            // o reflow acrescentou para baixo (as linhas novas descem).
            var region = ToPixels(
                new ModelBounds(
                    obj.BoundingBox.Left - 4,
                    obj.BoundingBox.Bottom - plan.Reflow!.BlockHeightPt - 4,
                    obj.BoundingBox.Width + 8,
                    obj.BoundingBox.Height + plan.Reflow.BlockHeightPt + 8),
                before.Height);

            // 1) O resto da página não mudou (a promessa central).
            var outside = DiffRatio(before, after, region);
            Assert.True(
                outside <= MaxDiffOutsideRegion,
                $"O resto da página mudou: {outside:P3} dos pixels fora da região " +
                $"editada (teto {MaxDiffOutsideRegion:P3}). Objeto {obj.Id} em {fileName}.");

            // 2) A região editada realmente mudou (senão o teste é vácuo).
            var inside = DiffRatioInside(before, after, region);
            Assert.True(
                inside > 0,
                $"A região editada não mudou nada ({obj.Id} em {fileName}): " +
                "ou o reflow não foi gravado, ou a região calculada está errada.");
        }
        finally
        {
            if (File.Exists(saved))
            {
                File.Delete(saved);
            }
        }
    }

    // ------------------------------------------------------------- varredura --

    /// <summary>
    /// Procura o primeiro objeto do corpus cujo reflow seja aplicável.
    /// </summary>
    private static bool TryFindReflowCase(
        out string fileName,
        out TextObject obj,
        out TextEditPlan plan,
        out string reason)
    {
        // "Thiago Luzin" -> nome longo: o caso do DoD, forçando quebra.
        const string newText = "Thiago Aparecido Luzin da Silva Junior e mais palavras para forcar a quebra";

        var engine = new TextEngine();
        var log = new List<string>();

        foreach (var file in AnalysisTestSupport.CorpusFiles)
        {
            var name = Path.GetFileName(file);
            PdfDocumentModel model;

            try
            {
                model = AnalysisTestSupport.Analyze(name);
            }
            catch (Exception ex)
            {
                log.Add($"{name}: analise falhou ({ex.GetType().Name})");
                continue;
            }

            for (var p = 0; p < model.Pages.Count; p++)
            {
                var page = model.Pages[p];
                var texts = page.TextObjects;

                for (var i = 0; i < texts.Count; i++)
                {
                    var candidate = texts[i];
                    if (!candidate.IsNativelyEditable || !candidate.IsReliable)
                    {
                        continue;
                    }

                    // Só operador na própria página (XObject é recusado por design).
                    if (candidate.SourceStreamId.Count(c => c == '/') != 1)
                    {
                        continue;
                    }

                    var walls = texts
                        .Where(t => !ReferenceEquals(t, candidate))
                        .Select(t => t.BoundingBox)
                        .ToList();

                    TextEditPlan candidatePlan;
                    try
                    {
                        candidatePlan = engine.Edit(candidate, newText, walls);
                    }
                    catch (Exception ex)
                    {
                        log.Add($"{name}/{candidate.Id}: {ex.GetType().Name}");
                        continue;
                    }

                    if (candidatePlan is { CanApply: true, Level: TextEditLevel.Reflow } &&
                        candidatePlan.Reflow is { Lines.Count: > 1 })
                    {
                        fileName = name;
                        obj = candidate;
                        plan = candidatePlan;
                        reason = string.Empty;
                        return true;
                    }

                    // A recusa do motor chega em Warning (Reject preenche esse campo).
                    if (candidatePlan.Level == TextEditLevel.Reflow)
                    {
                        log.Add($"{name}/{candidate.Id}: {candidatePlan.Warning}");
                    }
                }
            }
        }

        fileName = string.Empty;
        obj = null!;
        plan = null!;
        reason = string.Join(" | ", log.Take(8));
        return false;
    }

    // ---------------------------------------------------------------- diff --

    private readonly record struct PixelRect(int X0, int Y0, int X1, int Y1)
    {
        public bool Contains(int x, int y) => x >= X0 && x < X1 && y >= Y0 && y < Y1;
    }

    /// <summary>Converte uma caixa em pontos PDF (Y para cima) para pixels (Y para baixo).</summary>
    private static PixelRect ToPixels(ModelBounds box, int bitmapHeight)
    {
        var x0 = (int)Math.Floor(box.Left * Scale);
        var x1 = (int)Math.Ceiling(box.Right * Scale);
        var yTop = (int)Math.Floor(bitmapHeight - (box.Top * Scale));
        var yBottom = (int)Math.Ceiling(bitmapHeight - (box.Bottom * Scale));

        return new PixelRect(
            Math.Max(0, x0),
            Math.Max(0, yTop),
            x1,
            Math.Max(0, yBottom));
    }

    /// <summary>Fração de pixels diferentes em toda a imagem, opcionalmente fora de uma região.</summary>
    private static double DiffRatio(SKBitmap a, SKBitmap b, PixelRect? exclude)
    {
        var width = Math.Min(a.Width, b.Width);
        var height = Math.Min(a.Height, b.Height);

        var bytesA = CopyPixels(a);
        var bytesB = CopyPixels(b);

        long diff = 0;
        long total = 0;

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (exclude.HasValue && exclude.Value.Contains(x, y))
                {
                    continue;
                }

                total++;
                if (Differs(bytesA, bytesB, a.RowBytes, b.RowBytes, x, y))
                {
                    diff++;
                }
            }
        }

        return total == 0 ? 0 : (double)diff / total;
    }

    /// <summary>Fração de pixels diferentes <b>dentro</b> da região.</summary>
    private static double DiffRatioInside(SKBitmap a, SKBitmap b, PixelRect region)
    {
        var bytesA = CopyPixels(a);
        var bytesB = CopyPixels(b);

        var x1 = Math.Min(region.X1, Math.Min(a.Width, b.Width));
        var y1 = Math.Min(region.Y1, Math.Min(a.Height, b.Height));

        long diff = 0;
        long total = 0;

        for (var y = Math.Max(0, region.Y0); y < y1; y++)
        {
            for (var x = Math.Max(0, region.X0); x < x1; x++)
            {
                total++;
                if (Differs(bytesA, bytesB, a.RowBytes, b.RowBytes, x, y))
                {
                    diff++;
                }
            }
        }

        return total == 0 ? 0 : (double)diff / total;
    }

    private static bool Differs(byte[] a, byte[] b, int strideA, int strideB, int x, int y)
    {
        var ia = (y * strideA) + (x * 4);
        var ib = (y * strideB) + (x * 4);

        // Compara os tres canais de cor e ignora o alpha: a ordem (RGBA/BGRA)
        // nao importa quando se olha a magnitude da diferenca por canal.
        for (var k = 0; k < 3; k++)
        {
            if (Math.Abs(a[ia + k] - b[ib + k]) > ChannelThreshold)
            {
                return true;
            }
        }

        return false;
    }

    private static byte[] CopyPixels(SKBitmap bitmap)
    {
        var ptr = bitmap.GetPixels(out var length);
        var size = (int)length; // IntPtr/nint nao casa com o Marshal.Copy de int
        var buffer = new byte[size];
        Marshal.Copy(ptr, buffer, 0, size);
        return buffer;
    }
}
