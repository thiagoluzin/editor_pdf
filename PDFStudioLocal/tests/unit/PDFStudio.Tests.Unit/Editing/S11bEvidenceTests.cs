using System.Globalization;
using System.Text;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Analysis;
using SkiaSharp;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// Gera a evidencia da S11b em <c>artifacts/analysis/s11b/</c>: o PDF real com a
/// cor trocada, o PDF real com o bloco inserido, os PNGs antes/depois e o
/// levantamento com os numeros.
/// </summary>
/// <remarks>
/// <para>
/// Como <c>artifacts/</c> esta no <c>.gitignore</c>, a evidencia <b>nao</b> e
/// versionada — ela e regenerada rodando este teste. O que fica versionado sao a
/// <see cref="TextStyleTests"/>, a <see cref="TextInsertionTests"/> e a
/// <see cref="TextStylePixelTests"/>, que medem os mesmos fatos.
/// </para>
/// <para>
/// <b>Estes testes medem coisas de verdade.</b> Nao sao geradores de arquivo
/// disfarcados: cada um assere que o prefixo do salvo e byte-identico ao
/// original (a regra de ouro do incremental update), que o conteudo original
/// continua intacto e que a tinta mudou onde devia. Sem essas assercoes eles
/// passariam com o writer quebrado.
/// </para>
/// <para>
/// <b>Dois documentos reais, um por promessa.</b> <c>hard-09</c> tem quatro
/// linhas de texto na <b>mesma</b> content stream — trocar a cor de uma e o
/// unico jeito de provar que a cor <i>nao vaza</i> para as outras.
/// <c>hard-12</c> e uma pagina <b>sem texto nenhum</b> — o caso do DoD que
/// nenhum sintetico reproduz com a mesma confianca.
/// </para>
/// </remarks>
public sealed class S11bEvidenceTests
{
    private const string StyleFile = "hard-09-fontes-std14-subset.pdf";
    private const string StyleFragment = "ArialMT com prefixo";
    private const string InsertionFile = "hard-12-vetorial-sem-texto.pdf";

    private static readonly ModelColor Red = new(255, 255, 0, 0);
    private static readonly Encoding Latin1 = Encoding.Latin1;

    // ======================================== A. estilo numa pagina real ----

    [Fact]
    public void Gerar_Evidencia_Da_Cor_Trocada_Em_Documento_Real()
    {
        var directory = Path.Combine(AnalysisTestSupport.ArtifactsDirectory, "s11b");
        Directory.CreateDirectory(directory);

        var model = new PdfAnalyzer().Analyze(AnalysisTestSupport.CorpusPath(StyleFile));
        var target = model.Pages[0].TextObjects
            .FirstOrDefault(t => t.OriginalText.Contains(StyleFragment, StringComparison.Ordinal))
            ?? throw new InvalidOperationException(
                $"guarda de vacuidade: '{StyleFile}' sem bloco contendo \"{StyleFragment}\"");

        var engine = new TextEngine();
        var command = new ChangeTextStyleCommand(target, new TextStyleRequest(FillColor: Red), engine);
        command.Execute();

        var plans = EditPlanBuilder.CollectDirtyPlans(model.Pages, engine);
        Assert.Single(plans);

        var style = plans[0].Style;
        Assert.NotNull(style);
        Assert.Equal("1 0 0 rg", style!.FillColorOperator);
        Assert.Equal("0 g", style.RestoreFillColorOperator);

        var original = AnalysisTestSupport.CorpusPath(StyleFile);
        var saved = Path.Combine(directory, "estilo-hard-09.pdf");
        File.Copy(original, saved, overwrite: true);

        new IncrementalPatchWriter().Apply(saved, saved, plans);

        var originalBytes = File.ReadAllBytes(original);
        var savedBytes = File.ReadAllBytes(saved);

        // A regra de ouro. Falha aqui invalida toda a evidencia abaixo.
        Assert.True(
            savedBytes.Length > originalBytes.Length
            && savedBytes.AsSpan(0, originalBytes.Length).SequenceEqual(originalBytes),
            "o prefixo do salvo nao e byte-identico ao original");

        // As outras tres linhas continuam com a tinta que tinham. Este e o par
        // que prova que a cor nao vazou para o resto do content stream.
        using var before = Render(original);
        using var after = Render(saved);

        var vermelhoAntes = EditPixelSupport.RedDominantCount(before, target.BoundingBox);
        var vermelhoDepois = EditPixelSupport.RedDominantCount(after, target.BoundingBox);
        Assert.Equal(0, vermelhoAntes);
        Assert.True(vermelhoDepois > 20, $"a linha editada nao ficou vermelha ({vermelhoDepois} px)");

        var outros = model.Pages[0].TextObjects.Where(t => !ReferenceEquals(t, target)).ToList();
        Assert.True(outros.Count >= 3, "a pagina precisa de vizinhos para a prova de nao-vazamento");
        foreach (var vizinho in outros)
        {
            Assert.Equal(0, EditPixelSupport.RedDominantCount(after, vizinho.BoundingBox));
        }

        SavePng(before, Path.Combine(directory, "estilo-antes.png"));
        SavePng(after, Path.Combine(directory, "estilo-depois.png"));

        File.WriteAllText(
            Path.Combine(directory, "estilo-levantamento.md"),
            BuildStyleReport(target, outros, originalBytes, savedBytes, plans[0]),
            new UTF8Encoding(false));
    }

    // ================================== B. insercao numa pagina sem texto ----

    [Fact]
    public void Gerar_Evidencia_Da_Insercao_Em_Pagina_Sem_Texto()
    {
        var directory = Path.Combine(AnalysisTestSupport.ArtifactsDirectory, "s11b");
        Directory.CreateDirectory(directory);

        var model = new PdfAnalyzer().Analyze(AnalysisTestSupport.CorpusPath(InsertionFile));
        Assert.Empty(model.Pages[0].TextObjects);

        // Faixa livre da pagina. hard-12 tem 5 linhas de retangulos (y=60, 210,
        // 360, 510, 660 — 120 pt de altura cada) e 8 linhas horizontais (y=50,
        // 145, ..., 715). Acima de y=780 nao ha nada: e a unica faixa
        // confortavelmente livre, e escolher a borda de um retangulo daria
        // pixels anti-seralhados dentro da sonda.
        var box = new ModelBounds(60, 790, 240, 30);
        var block = InsertTextCommand.NewBlock(
            0, box, "Bloco inserido num PDF real sem texto", "Arial", 12, Red);

        var engine = new TextEngine();
        var plan = engine.PlanInsertion(EditPlanBuilder.InsertionRequestOf(block));
        Assert.True(plan.CanApply, plan.Warning);
        Assert.NotNull(plan.Insertion);

        var original = AnalysisTestSupport.CorpusPath(InsertionFile);
        var saved = Path.Combine(directory, "insercao-hard-12.pdf");
        File.Copy(original, saved, overwrite: true);

        new IncrementalPatchWriter().Apply(saved, saved, [plan]);

        var originalBytes = File.ReadAllBytes(original);
        var savedBytes = File.ReadAllBytes(saved);

        Assert.True(
            savedBytes.Length > originalBytes.Length
            && savedBytes.AsSpan(0, originalBytes.Length).SequenceEqual(originalBytes),
            "o prefixo do salvo nao e byte-identico ao original");

        // O conteudo vetorial original continua byte a byte o mesmo: o writer
        // anexou um stream novo em vez de reescrever o que existia.
        var conteudoAntes = AnalysisTestSupport.DecodePageContentStream(InsertionFile, 0);
        var conteudoDepois = AnalysisTestSupport.DecodePageContentStreamFromPath(saved, 0, streamIndex: 0);
        Assert.Equal(conteudoAntes, conteudoDepois);

        var streamNovo = Latin1.GetString(
            AnalysisTestSupport.DecodePageContentStreamFromPath(saved, 0, streamIndex: 1));
        Assert.Contains("Bloco inserido num PDF real sem texto", streamNovo);

        using var before = Render(original);
        using var after = Render(saved);

        Assert.Equal(0, EditPixelSupport.DarkCount(before, box));
        Assert.Equal(0, EditPixelSupport.RedDominantCount(before, box));

        var vermelho = EditPixelSupport.RedDominantCount(after, box);
        Assert.True(vermelho > 20, $"o bloco nao apareceu na tinta ({vermelho} px vermelhos)");

        // Nada mudou fora da caixa do bloco.
        var region = EditPixelSupport.ToPixels(box, before.Height);
        var fora = EditPixelSupport.DiffRatio(before, after, region);
        Assert.True(fora <= 0.001, $"fora do bloco {fora:P2} dos pixels mudaram");

        SavePng(before, Path.Combine(directory, "insercao-antes.png"));
        SavePng(after, Path.Combine(directory, "insercao-depois.png"));

        File.WriteAllText(
            Path.Combine(directory, "insercao-levantamento.md"),
            BuildInsertionReport(box, plan, originalBytes, savedBytes, streamNovo),
            new UTF8Encoding(false));
    }

    // ================================================== apoio ----

    private static string BuildStyleReport(
        TextObject target,
        IReadOnlyList<TextObject> others,
        byte[] originalBytes,
        byte[] savedBytes,
        TextEditPlan plan)
    {
        var report = new StringBuilder();
        report.AppendLine("# S11b — evidencia da troca de cor (documento real)");
        report.AppendLine();
        report.AppendLine("Gerado por `S11bEvidenceTests`. Nao versionado.");
        report.AppendLine();
        report.AppendLine("| Medida | Valor |");
        report.AppendLine("| --- | --- |");
        report.AppendLine($"| Arquivo de origem | `{StyleFile}` |");
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Bloco editado | `{target.Id}` \"{target.OriginalText}\" |"));
        report.AppendLine($"| Nivel do plano | `{plan.Level}` |");
        report.AppendLine($"| Operador novo | `{plan.Style!.FillColorOperator}` |");
        report.AppendLine($"| Operador de volta | `{plan.Style.RestoreFillColorOperator}` |");
        report.AppendLine($"| Recurso de fonte | `/{plan.Style.FontResourceName}` (mesmo) |");
        report.AppendLine($"| Original | {originalBytes.Length} bytes |");
        report.AppendLine($"| Salvo | {savedBytes.Length} bytes |");
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Acrescimo | {savedBytes.Length - originalBytes.Length} bytes |"));
        report.AppendLine("| Prefixo byte-identico | sim |");
        report.AppendLine();
        report.AppendLine("## O que conferir nos PNGs");
        report.AppendLine();
        report.AppendLine($"`estilo-antes.png` / `estilo-depois.png`: a linha `{target.Id}` passa a");
        report.AppendLine("vermelha. As outras linhas de texto continuam escuras — e e isso que");
        report.AppendLine("prova que o operador de cor foi **restaurado** depois do trecho.");
        report.AppendLine();
        report.AppendLine("Vizinhos verificados por pixel (nenhum pixel vermelho depois):");
        report.AppendLine();
        foreach (var other in others)
        {
            report.AppendLine($"- `{other.Id}` \"{other.OriginalText}\"");
        }

        report.AppendLine();
        report.AppendLine("## Conferencia estrutural");
        report.AppendLine();
        report.AppendLine("```bash");
        report.AppendLine("tools/check-pdf-invariants.py artifacts/analysis/s11b/estilo-hard-09.pdf");
        report.AppendLine("native/qpdf/qpdf.exe --check artifacts/analysis/s11b/estilo-hard-09.pdf");
        report.AppendLine("```");

        return report.ToString();
    }

    private static string BuildInsertionReport(
        ModelBounds box,
        TextEditPlan plan,
        byte[] originalBytes,
        byte[] savedBytes,
        string newStream)
    {
        var insertion = plan.Insertion!;
        var report = new StringBuilder();

        report.AppendLine("# S11b — evidencia da insercao (pagina real sem texto)");
        report.AppendLine();
        report.AppendLine("Gerado por `S11bEvidenceTests`. Nao versionado.");
        report.AppendLine();
        report.AppendLine("| Medida | Valor |");
        report.AppendLine("| --- | --- |");
        report.AppendLine($"| Arquivo de origem | `{InsertionFile}` |");
        report.AppendLine("| Texto do arquivo | nenhum (40 retangulos + 8 linhas) |");
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Caixa arrastada | ({box.Left}, {box.Bottom}) {box.Width}x{box.Height} pt |"));
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Linha de base | ({insertion.BaselineX}, {insertion.BaselineY:0.##}) pt |"));
        report.AppendLine($"| Familia embutida | `{insertion.Family}` |");
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Entrelinha | {insertion.LineStepPt:0.##} pt |"));
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Linhas | {insertion.Lines.Count} |"));
        report.AppendLine($"| Original | {originalBytes.Length} bytes |");
        report.AppendLine($"| Salvo | {savedBytes.Length} bytes |");
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| Acrescimo | {savedBytes.Length - originalBytes.Length} bytes (fonte inteira + stream novo) |"));
        report.AppendLine("| Prefixo byte-identico | sim |");
        report.AppendLine("| Content stream original | byte a byte o mesmo (verificado) |");
        report.AppendLine();
        report.AppendLine("## Trecho anexado");
        report.AppendLine();
        report.AppendLine("```");
        report.AppendLine(newStream.TrimEnd());
        report.AppendLine("```");
        report.AppendLine();
        report.AppendLine("## O que conferir nos PNGs");
        report.AppendLine();
        report.AppendLine("`insercao-antes.png` / `insercao-depois.png`: os retangulos coloridos e as");
        report.AppendLine("linhas horizontais ficam **identicos**; o texto novo aparece em vermelho");
        report.AppendLine("dentro da caixa. Os dois lados da prova sao necessarios: sem o lado");
        report.AppendLine("\"identico\", um writer que redesenhasse a pagina passaria.");
        report.AppendLine();
        report.AppendLine("## Conferencia estrutural");
        report.AppendLine();
        report.AppendLine("```bash");
        report.AppendLine("tools/check-pdf-invariants.py artifacts/analysis/s11b/insercao-hard-12.pdf");
        report.AppendLine("native/qpdf/qpdf.exe --check artifacts/analysis/s11b/insercao-hard-12.pdf");
        report.AppendLine("```");

        return report.ToString();
    }

    private static SKBitmap Render(string path)
    {
        using var document = new PdfiumDocumentService().Open(path);
        return document.RenderPage(0, EditPixelSupport.Scale);
    }

    private static void SavePng(SKBitmap bitmap, string path)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.OpenWrite(path);
        data.SaveTo(file);
    }
}
