using System.Globalization;
using System.Text;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.OCR;
using PDFStudio.ScannedEdit;
using PDFStudio.Storage;
using PDFStudio.Tests.Unit.Analysis;
using PDFStudio.Tests.Unit.OCR;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.Unit.ScannedEdit;

/// <summary>
/// S20 — a cadeia inteira, com OCR de verdade: nota fiscal de <c>R$ 500,00</c>
/// que passa a dizer <c>R$ 750,00</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que este teste existe além dos de componente.</b> Os outros testes
/// constroem a linha de OCR com a geometria que o teste conhece; aqui quem
/// informa a caixa é o <b>reconhecedor</b> (S19), e é ele que decide onde o texto
/// estava. É a diferença entre "a edição funciona na geometria certa" e "a
/// geometria que o produto tem em mãos serve para editar".
/// </para>
/// <para>
/// <b>A busca é o juiz.</b> O DoD pede "camada pesquisável atualizada (busca acha
/// o novo texto)". A busca da S06 não sabe nada de OCR nem de imagem: ela recebe
/// palavras de quem as extrai. Se ela acha <c>750,00</c> e não acha mais
/// <c>500,00</c>, então a camada da página realmente mudou — e nenhuma camada
/// nova precisa ser inventada para isso.
/// </para>
/// </remarks>
[Collection(OcrCollection.Name)]
public sealed class S20IntegracaoTests : IDisposable
{
    private const string ValorAntigo = "500,00";
    private const string ValorNovo = "750,00";

    private readonly string _dir = Directory.CreateTempSubdirectory("s20-integracao-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Temporario preso por handle de leitor: nao invalida o teste.
        }
    }

    [Fact]
    public void NotaFiscal_ValorTrocado_BuscaAchaONovoENaoOAchaOAntigo()
    {
        if (!OcrTestSupport.ModelosPresentes)
        {
            Assert.Fail(
                $"Os modelos de OCR nao estao em '{OcrTestSupport.ModelDirectory}': sem eles este " +
                "teste nao tem como rodar, e passar em silencio diria que a cadeia funciona numa " +
                "maquina sem OCR instalado.");
        }

        // 1. A "nota fiscal": uma foto de pagina inteira, sem texto vetorial.
        using var scan = S20Support.Desenhar(
        [
            new TestPageFactory.Linha("NOTA FISCAL 12345", 60f, 150f, 30f),
            new TestPageFactory.Linha("VALOR TOTAL R$ 500,00", 60f, 330f, S20Support.Corpo),
        ]);

        var origem = Path.Combine(_dir, "nota.pdf");
        S20Support.EscreverPdf(scan, origem);

        // 2. OCR de verdade (S19), sobre o bitmap na resolucao da imagem.
        var ocr = OcrTestSupport.MotorPadrao.Recognize(scan, pageIndex: 0);
        var linha = ocr.Objects.FirstOrDefault(o => o.Text.Contains(ValorAntigo, StringComparison.Ordinal));
        Assert.True(
            linha is not null,
            $"O OCR nao leu o valor na nota. Linhas lidas: [{string.Join(" | ", ocr.Objects.Select(o => o.Text))}]");

        // 3. O documento e a classificacao (S08) vem do arquivo, nao do teste.
        var modelo = new PdfAnalyzer().Analyze(origem);
        var pagina = modelo.Pages[0];
        var classificacao = new PageClassifier().Classify(pagina);
        Assert.Equal(PageKind.Scanned, classificacao.Kind);
        Assert.NotEmpty(pagina.ImageObjects);

        // 4. A camada pesquisavel do OCR (S19), como o usuario teria rodado antes.
        var comCamada = Path.Combine(_dir, "nota-com-camada.pdf");
        var writer = new IncrementalPatchWriter();
        writer.ApplySearchableLayer(
            origem,
            comCamada,
            [SearchableTextLayerBuilder.FromOcr(ocr, S20Support.LarguraPaginaPt, S20Support.AlturaPaginaPt)]);

        var palavrasOriginais = Palavras(comCamada);
        Assert.True(palavrasOriginais.Contains(ValorAntigo, StringComparer.Ordinal),
            $"OCR: {linha.Text} ({linha.Angle:F2}°, {linha.Quad}). Palavras no PDF: [{string.Join(" | ", palavrasOriginais)}].");

        // 5. Plano de edicao e edicao da regiao lida pelo OCR.
        var plano = ScannedEditPlanner.Plan(classificacao, ocr, pagina.ImageObjects, pageRotation: 0);
        Assert.True(plano.SupportsRegionEditing, plano.Reason);

        var regiao = plano.Regions.First(
            r => r.CurrentText.Contains(ValorAntigo, StringComparison.Ordinal));

        var textoNovo = regiao.CurrentText.Replace(
            ValorAntigo, ValorNovo, StringComparison.Ordinal);

        using var editado = ScannedRegionEditor.Edit(scan, regiao, textoNovo);
        Assert.Contains(ValorNovo, editado.UpdatedText.Text, StringComparison.Ordinal);

        // 6. Gravacao: imagem e camada no mesmo patch incremental.
        var patch = ScannedEditWriter.BuildPatch(
            regiao, editado, ocr, S20Support.LarguraPaginaPt, S20Support.AlturaPaginaPt);

        var salvo = Path.Combine(_dir, "nota-editada.pdf");
        writer.ApplyScannedEdit(comCamada, salvo, [patch]);

        // 7. A busca (S06) acha o valor novo e nao acha mais o antigo.
        using var indice = SearchIndex.OpenOrCreate("s20-nota", _dir);
        using (var documento = PdfDocument.Open(salvo))
        {
            var indicePagina = 0;
            foreach (var paginaPdf in documento.GetPages())
            {
                indice.InsertPage(indicePagina, [.. paginaPdf.GetWords().Select(w => w.Text)]);
                indicePagina++;
            }
        }

        Assert.Contains(indice.Query(ValorNovo), h => h.PageIndex == 0);
        Assert.Empty(indice.Query(ValorAntigo));

        var palavras = Palavras(salvo);
        Assert.Equal(1, palavras.Count(p => p == ValorNovo));

        // 8. Evidencia: os recortes a 400% e o arquivo salvo.
        EscreverEvidencia(scan, editado, salvo, regiao, palavras);
    }

    /// <summary>
    /// Grava a evidência da sessão em <c>artifacts/analysis/s20/</c>.
    /// </summary>
    /// <remarks>
    /// <c>artifacts/</c> está no <c>.gitignore</c>: a evidência é para o revisor
    /// olhar, não para o repositório. O PNG do recorte a 400% é o único jeito de
    /// julgar "sem fantasma" e "visualmente plausível" — os números provam
    /// geometria, não aparência.
    /// </remarks>
    private void EscreverEvidencia(
        SKBitmap scan,
        ScannedRegionEdit editado,
        string salvo,
        ScannedEditRegion regiao,
        List<string> palavras)
    {
        var destino = Path.Combine(AnalysisTestSupport.ArtifactsDirectory, "..", "s20");
        destino = Path.GetFullPath(destino);
        Directory.CreateDirectory(destino);

        SalvarPng(scan, Path.Combine(destino, "nota-fiscal-antes.png"));
        SalvarPng(editado.Image, Path.Combine(destino, "nota-fiscal-depois.png"));
        SalvarPng(editado.PreviewComparison, Path.Combine(destino, "nota-fiscal-400-antes-depois.png"));

        var relatorio = new StringBuilder();
        relatorio.AppendLine("# S20 — edicao de regiao em pagina escaneada");
        relatorio.AppendLine();
        relatorio.AppendLine("Caso: nota fiscal, `VALOR TOTAL R$ 500,00` -> `R$ 750,00`.");
        relatorio.AppendLine();
        relatorio.AppendLine("| Medida | Valor |");
        relatorio.AppendLine("|---|---|");
        relatorio.AppendLine($"| Texto lido pelo OCR | `{regiao.CurrentText}` |");
        relatorio.AppendLine($"| Confianca do OCR | {Num(regiao.Confidence)} |");
        relatorio.AppendLine($"| Pixels na mascara do texto antigo | {editado.Report.MaskPixels} |");
        relatorio.AppendLine($"| Fundo | {editado.Report.BackgroundFill} (desvio {Num(editado.Report.BorderStdDev)}) |");
        relatorio.AppendLine($"| Fonte desenhada | {editado.Report.Family}{(editado.Report.Bold ? " bold" : string.Empty)} {Num(editado.Report.FontSizePx)} px |");
        relatorio.AppendLine($"| Escala horizontal aplicada | {Num(editado.Report.HorizontalScale)} |");
        relatorio.AppendLine($"| Inclinacao usada | {Num(editado.Report.AngleDegrees)} graus |");
        relatorio.AppendLine($"| Palavras na pagina salva | `{string.Join(" ", palavras)}` |");
        relatorio.AppendLine($"| Avisos | {(editado.Report.Warnings.Count == 0 ? "nenhum" : string.Join("; ", editado.Report.Warnings))} |");
        relatorio.AppendLine();
        relatorio.AppendLine($"Arquivo salvo: `{Path.GetFileName(salvo)}` ({new FileInfo(salvo).Length} bytes).");
        relatorio.AppendLine();
        relatorio.AppendLine("`nota-fiscal-400-antes-depois.png` mostra a regiao a 400% (antes a esquerda, depois a direita).");

        File.WriteAllText(Path.Combine(destino, "relatorio.md"), relatorio.ToString());
    }

    private static void SalvarPng(SKBitmap bitmap, string caminho)
    {
        using var imagem = SKImage.FromBitmap(bitmap);
        using var dados = imagem.Encode(SKEncodedImageFormat.Png, 100);
        using var arquivo = File.Create(caminho);
        dados.SaveTo(arquivo);
    }

    private static List<string> Palavras(string caminhoPdf)
    {
        using var documento = PdfDocument.Open(caminhoPdf);
        return [.. documento.GetPage(1).GetWords().Select(w => w.Text)];
    }

    private static string Num(double valor) =>
        valor.ToString("0.###", CultureInfo.InvariantCulture);
}
