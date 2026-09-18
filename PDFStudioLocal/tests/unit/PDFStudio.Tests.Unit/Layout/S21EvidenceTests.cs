using System.Globalization;
using System.Text;
using PDFStudio.Layout;
using PDFStudio.Tests.Unit.Analysis;

namespace PDFStudio.Tests.Unit.Layout;

/// <summary>
/// Gera a evidencia da S21: as <b>linhas</b> que o motor leu e os numeros que
/// decidem se duas linhas vizinhas sao o mesmo paragrafo.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que a decisao de agrupamento precisa de evidencia.</b> A regra de
/// continuacao e uma conjuncao de quatro limiares (lacuna vertical, recuo,
/// estilo e "a linha chegou ao fim da coluna"). Quando um paragrafo sai partido
/// em dois, "abriu errado" nao diz nada: a pergunta e <i>qual</i> dos quatro
/// reprovou, e com que numero. Este dump imprime os quatro, lado a lado, com o
/// resultado de <see cref="ParagraphBuilder.Continues"/> — a funcao real, e nao
/// uma copia da condicao.
/// </para>
/// <para>
/// <b>Como <c>artifacts/</c> esta no <c>.gitignore</c>, a evidencia nao e
/// versionada</b> — ela e regerada rodando este teste, igual a
/// <c>AnalysisEvidenceTests</c>. O que fica versionado e o golden de DOCX
/// (<c>tests/golden/docx/</c>).
/// </para>
/// </remarks>
public sealed class S21EvidenceTests
{
    /// <summary>
    /// Os PDFs do dump. Escolhidos por serem os que tem <b>paragrafo de varias
    /// linhas</b> — que e o que a regra de continuacao decide: um PDF de uma
    /// linha por bloco nao exercita nada.
    /// </summary>
    public static readonly string[] Stems =
    [
        "real-04-word-2paginas",
        "real-02-word",
        "real-01-chromium",
        "sample-02-texto-3paginas",
        "hard-06-tabela-tj-kerning",
    ];

    private static string EvidenceDirectory =>
        Path.Combine(AnalysisTestSupport.ArtifactsDirectory, "s21");

    [Fact]
    public void Gerar_Evidencia_Dos_Paragrafos()
    {
        Directory.CreateDirectory(EvidenceDirectory);

        var resumo = new StringBuilder();
        resumo.AppendLine("Paragrafos por PDF (dump linha a linha em paragrafos-<stem>.txt)");
        resumo.AppendLine();

        foreach (var stem in Stems)
        {
            var pdf = AnalysisTestSupport.CorpusPath(stem + ".pdf");
            Assert.True(File.Exists(pdf), $"Sem PDF no corpus para o dump: {pdf}");

            var model = AnalysisTestSupport.Analyze(stem + ".pdf");
            var texto = new StringBuilder();

            for (var i = 0; i < model.Pages.Count; i++)
            {
                DumpPagina(texto, stem, i, model.Pages[i]);
            }

            File.WriteAllText(
                Path.Combine(EvidenceDirectory, $"paragrafos-{stem}.txt"),
                texto.ToString(),
                new UTF8Encoding(false));

            var layout = new LayoutEngine().Build(model);
            var blocos = layout.Pages
                .SelectMany(p => p.Columns)
                .SelectMany(c => c.Blocks)
                .ToList();

            resumo.AppendLine(
                $"{stem,-28} paginas={model.PageCount} " +
                $"paragrafos={blocos.Count(b => b.Kind == LayoutBlockKind.Paragraph)} " +
                $"titulos={blocos.Count(b => b.Kind == LayoutBlockKind.Heading)} " +
                $"tabelas={blocos.Count(b => b.Kind == LayoutBlockKind.Table)} " +
                $"imagens={blocos.Count(b => b.Kind == LayoutBlockKind.Image)}");
        }

        File.WriteAllText(
            Path.Combine(EvidenceDirectory, "paragrafos.txt"),
            resumo.ToString(),
            new UTF8Encoding(false));
    }

    private static void DumpPagina(StringBuilder sb, string stem, int pageIndex, PDFStudio.DocumentModel.PageModel page)
    {
        var options = LayoutOptions.Default;
        var lines = LineBuilder.Build(page, options);

        if (lines.Count == 0)
        {
            sb.AppendLine($"-- {stem} pagina {pageIndex}: nenhuma linha visivel");
            sb.AppendLine();
            return;
        }

        var body = HeadingDetector.BodyFontSize(lines);
        var bodyLeft = ParagraphBuilder.BodyLeftEdge(lines);
        var bodyRight = ParagraphBuilder.BodyRightEdge(lines);

        sb.AppendLine($"== {stem} pagina {pageIndex}  {page.WidthPt:0.#}x{page.HeightPt:0.#}");
        sb.AppendLine($"   corpo={F(body)}  medida=[{F(bodyLeft)}..{F(bodyRight)}] " +
                      $"largura={F(bodyRight - bodyLeft)}  linhas={lines.Count}");
        sb.AppendLine();

        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            sb.AppendLine(
                $"   [{i,2}] y={F(l.BaselineY),7} x=[{F(l.Box.Left),7}..{F(l.Box.Right),7}] " +
                $"centro={F(l.Box.CenterX),7} corpo={F(l.FontSizePt),5} " +
                $"{(HeadingDetector.IsHeading(l, body, options) ? "TITULO" : "corpo ")} " +
                $"\"{Corta(l.Text, 64)}\"");
        }

        sb.AppendLine();
        sb.AppendLine("   par  lacuna/lim  enchimento/lim  pontuacao  estilo  recuo  centro  continua?");

        for (var i = 1; i < lines.Count; i++)
        {
            var previous = lines[i - 1];
            var next = lines[i];

            var gap = previous.BaselineY - next.BaselineY;
            var gapLimit = options.ParagraphGapFactor * Math.Max(previous.FontSizePt, next.FontSizePt);
            var filled = previous.Box.Right - bodyLeft;
            var filledLimit = options.WrappedLineFillRatio * (bodyRight - bodyLeft);
            var continuation = ParagraphBuilder.EndsWithContinuation(previous.Text);
            var sameStyle = string.Equals(
                previous.DominantStyle.Key, next.DominantStyle.Key, StringComparison.Ordinal);
            var tolerance = Math.Max(options.IndentTolerancePt, 1.0);
            var shifted = Math.Abs(previous.Box.Left - next.Box.Left) > tolerance;
            var centerDelta = Math.Abs(previous.Box.CenterX - next.Box.CenterX);
            var continues = ParagraphBuilder.Continues(previous, next, bodyLeft, bodyRight, options);

            sb.AppendLine(
                $"   {i - 1,2}>{i,-2} {F(gap),6}/{F(gapLimit),6} {F(filled),8}/{F(filledLimit),8} " +
                $"{(continuation ? "sim" : "nao"),-9} {(sameStyle ? "igual" : "MUDOU"),-7} " +
                $"{(shifted ? "sim" : "nao"),-5} {F(centerDelta),6}  " +
                $"{(continues ? "SIM" : "NAO")}");
        }

        sb.AppendLine();
    }

    private static string F(double value) =>
        value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Corta(string texto, int limite) =>
        texto.Length <= limite ? texto : texto[..limite] + "...";
}
