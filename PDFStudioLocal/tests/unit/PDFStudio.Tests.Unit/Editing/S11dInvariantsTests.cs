using System.Diagnostics;
using System.Text;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Analysis;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S11da R3 — <c>qpdf --check</c> no PDF salvo pela insercao da S11d, <b>assertido</b>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que este teste existe.</b> A revisao da S11d mediu que <c>qpdf --check</c>
/// era documentado em todos os relatorios de evidencia e <b>executado por nenhum</b>
/// teste: os <c>S11*EvidenceTests</c> apenas <i>escreviam a linha de comando</i> no
/// relatorio (<c>report.AppendLine("native/qpdf/qpdf.exe --check ...")</c>), sem
/// roda-la. Uma regressao de invariants — um writer que gravasse xref invalido,
/// <c>/Length</c> errado ou stream corrompido — passava pela suite inteira verde e
/// so apareceria quando um leitor externo recusasse o arquivo do usuario.
/// </para>
/// <para>
/// <b>Por que a assercao e a frase de veredito, e nao "sem error".</b> Medido com o
/// qpdf desta arvore: o SUCESSO do <c>--check</c> termina em "errors that qpdf
/// cannot detect" — a frase de sucesso CONTEM a palavra "errors". Assertar
/// <c>!Contains("error")</c> recusaria arquivo saudavel; assertar
/// <c>Contains("No syntax or stream encoding errors found")</c> le o veredito.
/// <c>WARNING</c>, ao contrario, so aparece quando ha problema.
/// </para>
/// <para>
/// <b>Skip visivel, nao mascara.</b> O DoD pedia "pular com Assert.Skip se o qpdf
/// nao estiver no PATH — evita verde por vacuidade, mas nao mascara". Duas
/// adaptacoes medidas: (1) o qpdf do projeto mora em <c>native/qpdf/qpdf.exe</c>
/// (<see cref="QpdfTool"/>, mesma origem que a S15 usa), nao no PATH; (2) xUnit
/// 2.9 nao tem <c>Assert.Skip</c> — o skip e o <see cref="QpdfRequiredFactAttribute"/>,
/// que aparece como IGNORADO na saida do runner (visivel, ao contrario de um Fact
/// verde que teria passado por vacuidade).
/// </para>
/// <para>
/// <b>O controle negativo (arquivo quebrado) e parte da sessao.</b> Sem ele, um
/// leitor de saida errado — que considerasse exit 0 "veredito limpo" sem olhar o
/// stdout — passaria pelo positivo sem provar a leitura. O quebrado e gerado no
/// <see cref="Fixture"/> (xUnit o executa uma vez por classe, antes dos Facts) e
/// cada teste le o caminho gravado — sem dependencia de ordem.
/// </para>
/// </remarks>
public sealed class S11dInvariantsTests : IClassFixture<S11dInvariantsTests.Fixture>
{
    private readonly Fixture _fixture;

    public S11dInvariantsTests(Fixture fixture) => _fixture = fixture;

    /// <summary>Fact que so roda com o qpdf da arvore; sem ele, SKIP visivel.</summary>
    public sealed class QpdfRequiredFactAttribute : FactAttribute
    {
        public QpdfRequiredFactAttribute()
        {
            if (!new QpdfTool().IsAvailable)
            {
                Skip = "qpdf ausente: native/qpdf/qpdf.exe (tools/fetch-native.ps1)";
            }
        }
    }

    private static (int ExitCode, string StdOut, string StdErr) Check(string qpdf, string pdf)
    {
        var psi = new ProcessStartInfo
        {
            FileName = qpdf,
            // ArgumentList, nunca string concatenada — o mesmo contrato do QpdfTool:
            // caminho com espaco ou & passa inteiro, sem shell nem interpretacao.
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("--check");
        psi.ArgumentList.Add(pdf);

        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit(60_000);
        return (p.ExitCode, stdout, stderr);
    }

    [QpdfRequiredFact]
    public void Insercao_gravada_passa_no_qpdf_check()
    {
        var tool = new QpdfTool();
        var (exitCode, stdout, stderr) = Check(tool.ExecutablePath!, _fixture.SavedPdf);

        Assert.True(exitCode == 0, $"qpdf --check saiu {exitCode}: {stderr}");
        // A frase de veredito do --check saudavel (ver remarks: "errors" aparece
        // NA FRASE DE SUCESSO — a assercao e o veredito, nao a ausencia da palavra).
        Assert.Contains("No syntax or stream encoding errors found", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("WARNING", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("WARNING", stderr, StringComparison.Ordinal);
    }

    [QpdfRequiredFact]
    public void Controle_negativo_arquivo_quebrado_e_reprovado_pelo_qpdf()
    {
        var tool = new QpdfTool();
        var (exitCode, stdout, _) = Check(tool.ExecutablePath!, _fixture.BrokenPdf);

        // A recusa e do PROPRIO qpdf (exit != 0); o teste so a traduz. Se o qpdf
        // um dia aceitar o quebrado, o teste fica vermelho mandando consertar o
        // FIXTURE — a recusa dele e o controle que da valor ao positivo.
        Assert.True(
            exitCode != 0,
            "o qpdf aceitou o arquivo quebrado: conserte o fixture, a recusa dele e o controle");
        Assert.DoesNotContain("No syntax or stream encoding errors found", stdout, StringComparison.Ordinal);
    }

    /// <summary>
    /// Monta UMA vez (por classe) o PDF salvo da cadeia completa da S11d e o
    /// arquivo quebrado do controle. Grava ambos em disco; os Facts leem os
    /// caminhos — sem dependencia de ordem entre testes.
    /// </summary>
    public sealed class Fixture
    {
        public Fixture()
        {
            Directory.CreateDirectory(Work);

            // --- o PDF salvo: a mesma cadeia que a evidencia da S11d grava ---
            var engine = new TextEngine();
            var model = new PdfAnalyzer().Analyze(AnalysisTestSupport.CorpusPath(Arquivo));
            var page = model.Pages[0];
            Assert.Empty(page.TextObjects);

            var draft = new TextInsertionDraft("Invariants S11da", "Arial", 12, Red);
            var bloco = TextInsertionPlanner.BuildBlock(page, Alvo, draft);
            new CommandStack().Push(new InsertTextCommand(page, bloco, engine));

            var plans = EditPlanBuilder.CollectDirtyPlans(model.Pages, engine);
            Assert.Single(plans);
            Assert.NotNull(plans[0].Insertion);

            SavedPdf = Path.Combine(Work, "invariants-s11d.pdf");
            File.Copy(AnalysisTestSupport.CorpusPath(Arquivo), SavedPdf, overwrite: true);
            new IncrementalPatchWriter().Apply(SavedPdf, SavedPdf, plans);

            // --- o quebrado: pagina apontando para objeto que nao existe ---
            BrokenPdf = Path.Combine(Work, "quebrado.pdf");
            File.WriteAllText(
                BrokenPdf,
                "%PDF-1.4\n"
                    + "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n"
                    + "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n"
                    + "3 0 obj\n<< /Type /Page /Parent 2 0 R /Contents 99 0 R >>\nendobj\n"
                    + "xref\n0 4\n0000000000 65535 f \ntrailer\n<< /Size 4 /Root 1 0 R >>\nstartxref\n9\n%%EOF\n",
                new UTF8Encoding(false));
        }

        private const string Arquivo = "hard-12-vetorial-sem-texto.pdf";
        private static readonly ModelBounds Alvo = new(60, 790, 240, 30);
        private static readonly ModelColor Red = new(255, 255, 0, 0);

        private static string Work => Path.Combine(
            AnalysisTestSupport.ArtifactsDirectory, "s11da-invariants");

        public string SavedPdf { get; }
        public string BrokenPdf { get; }
    }
}
