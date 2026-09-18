using PDFStudio.Analysis;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Analysis;

/// <summary>
/// Golden JSON da S07: o modelo serializado de PDFs conhecidos tem que bater
/// com o arquivo versionado em <c>tests/golden/analysis/</c>.
/// </summary>
/// <remarks>
/// <para>
/// O golden e o que trava a <b>forma</b> do modelo. Qualquer mudanca de
/// comportamento do analyzer — uma caixa que se desloca, uma confianca que
/// muda, um encoding que passa a ser resolvido de outro jeito — aparece aqui
/// como diff, em vez de passar despercebida ate a S12.
/// </para>
/// <para>
/// A comparacao normaliza fim de linha (<c>\r\n</c> para <c>\n</c>) para o
/// arquivo poder ser versionado e comparado em qualquer sistema.
/// </para>
/// <para>
/// Para regravar depois de uma mudanca <b>intencional</b>: rode
/// <see cref="AnalysisEvidenceTests"/>, confira o JSON em
/// <c>artifacts/analysis/json/</c> e copie para <c>tests/golden/analysis/</c>.
/// Nao regrave sem ler o diff.
/// </para>
/// </remarks>
public sealed class AnalysisGoldenTests
{
    /// <summary>
    /// Os PDFs com golden versionado. Escolhidos por cobrirem, entre si, a
    /// estrutura (Form XObject), os encodings (Identity-H e WinAnsi), os modos
    /// de render (Tr 0/3/7) e a resolucao de fonte (Standard-14, subset).
    /// </summary>
    public static readonly string[] GoldenNames =
    [
        "hard-01-form-xobject",
        "hard-04-identity-h-sem-tounicode",
        "hard-05-tr3-tr7",
        "hard-09-fontes-std14-subset",
    ];

    public static TheoryData<string> GoldenFiles
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var name in GoldenNames)
            {
                data.Add(name);
            }

            return data;
        }
    }

    private readonly ITestOutputHelper _output;

    public AnalysisGoldenTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [MemberData(nameof(GoldenFiles))]
    public void Golden_Json_BateComOArquivoVersionado(string stem)
    {
        var path = GoldenPath(stem);
        Assert.True(
            File.Exists(path),
            $"Golden ausente: {path}. Rode o teste de evidencia e copie " +
            $"artifacts/analysis/json/{stem}.json para tests/golden/analysis/.");

        var model = AnalysisTestSupport.Analyze(stem + ".pdf");
        var actual = Normalize(PdfAnalysisJson.Write(model));
        var expected = Normalize(File.ReadAllText(path));

        _output.WriteLine($"{stem}: golden {expected.Length} chars, atual {actual.Length} chars");

        Assert.Equal(expected, actual);
    }

    /// <summary>
    /// Nenhum golden pode ficar orfao: todo arquivo em <c>tests/golden/analysis</c>
    /// tem que estar listado em <see cref="GoldenFiles"/> e ter PDF no corpus.
    /// </summary>
    [Fact]
    public void Golden_SemArquivoOrfao()
    {
        var declared = GoldenNames.ToHashSet(StringComparer.Ordinal);
        var present = Directory.Exists(AnalysisTestSupport.GoldenDirectory)
            ? Directory.GetFiles(AnalysisTestSupport.GoldenDirectory, "*.json")
                .Select(f => Path.GetFileNameWithoutExtension(f))
                .ToHashSet(StringComparer.Ordinal)
            : [];

        Assert.Equal(declared.Order(), present.Order());

        foreach (var stem in declared)
        {
            Assert.True(
                File.Exists(AnalysisTestSupport.CorpusPath(stem + ".pdf")),
                $"O golden {stem} nao tem PDF correspondente no corpus.");
        }
    }

    /// <summary>
    /// Contagem de blocos e texto de PDFs conhecidos, sem depender do diff do
    /// golden inteiro — quando algo muda, este teste diz <b>o que</b> mudou.
    /// </summary>
    [Fact]
    public void Golden_ContagemDeBlocos_E_Texto()
    {
        var form = AnalysisTestSupport.Analyze("hard-01-form-xobject.pdf");
        Assert.Equal(3, form.Pages[0].TextObjects.Count);
        Assert.Equal(
            ["Dentro do Form XObject", "Recurso proprio do XObject", "Texto direto na pagina"],
            form.Pages[0].TextObjects.Select(t => t.OriginalText));

        var multi = AnalysisTestSupport.Analyze("sample-02-texto-3paginas.pdf");
        Assert.Equal(3, multi.PageCount);
        Assert.Equal(12, multi.Pages.Sum(p => p.TextObjects.Count));

        var types = AnalysisTestSupport.Analyze("hard-03-type3.pdf");
        Assert.Equal(2, types.Pages[0].TextObjects.Count);
        Assert.Equal(["AB", "Texto WinAnsi ao lado do Type3"], types.Pages[0].TextObjects.Select(t => t.OriginalText));

        _output.WriteLine("hard-01=3, sample-02=12 em 3 paginas, hard-03=2");
    }

    /// <summary>
    /// O JSON tem que ser deterministico: duas escritas do mesmo modelo dao
    /// bytes iguais. Sem isso o golden quebraria sozinho.
    /// </summary>
    [Fact]
    public void Golden_Json_E_Deterministico()
    {
        foreach (var path in AnalysisTestSupport.CorpusFiles)
        {
            var model = AnalysisTestSupport.Analyze(Path.GetFileName(path));
            Assert.Equal(PdfAnalysisJson.Write(model), PdfAnalysisJson.Write(model));
        }
    }

    /// <summary>
    /// A serializacao nao pode gravar tempo nem caminho absoluto — os dois
    /// unicos campos do modelo que mudam entre execucoes e entre maquinas.
    /// </summary>
    [Fact]
    public void Golden_Json_SemTempoNemCaminhoAbsoluto()
    {
        var json = PdfAnalysisJson.Write(AnalysisTestSupport.Analyze("hard-01-form-xobject.pdf"));

        Assert.DoesNotContain("elapsed", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("D:\\", json, StringComparison.Ordinal);
        Assert.DoesNotContain("D:/", json, StringComparison.Ordinal);
        Assert.DoesNotContain(AnalysisTestSupport.RepoRoot, json, StringComparison.Ordinal);
        Assert.Contains("\"file\": \"hard-01-form-xobject.pdf\"", json, StringComparison.Ordinal);
    }

    private static string GoldenPath(string stem) =>
        Path.Combine(AnalysisTestSupport.GoldenDirectory, stem + ".json");

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);
}
