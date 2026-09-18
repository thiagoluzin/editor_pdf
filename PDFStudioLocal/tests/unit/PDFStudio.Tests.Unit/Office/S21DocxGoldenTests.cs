using System.Text.RegularExpressions;
using PDFStudio.Tests.Unit.Analysis;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Office;

/// <summary>
/// Golden do DOCX da S21: o <c>word/document.xml</c> de PDFs conhecidos tem que
/// bater com o arquivo versionado em <c>tests/golden/docx/</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>O que este golden trava.</b> A <i>estrutura</i> do documento: quais
/// paragrafos existem, com que estilo, em que ordem, com que tamanho de fonte,
/// onde ha <c>w:tbl</c>, onde ha <c>w:drawing</c>, onde ha quebra de pagina. E o
/// item do DoD "Golden test: DOCX de referencia com estrutura verificada por
/// XML" — a comparacao e com o XML do pacote, nao com um resumo do modelo.
/// </para>
/// <para>
/// <b>O que sobra de aleatorio, e por que nao da para evitar.</b> O Open XML SDK
/// gera o id de relacionamento de uma parte de imagem <b>aleatorio</b>
/// (<c>Rd76411817062483c</c>, <c>R35f618cb0fc34a84</c> — medido: duas
/// exportacoes do mesmo PDF dao ids diferentes). Nao e escolha do exportador: o
/// <c>r:embed</c> vem de <c>AddImagePart</c>. Entao o golden normaliza
/// <b>so o valor</b> desse atributo — a presenca, a posicao e a contagem dos
/// <c>w:drawing</c> continuam sendo comparadas, e um teste proprio exige as
/// marcas estruturais no arquivo versionado. Todo o resto do XML (inclusive o
/// <c>wp:docPr/@id</c>, que e um contador nosso) e comparado byte a byte.
/// </para>
/// <para>
/// <b>Para regravar depois de uma mudanca intencional:</b> rode o probe
/// (<c>artifacts/analysis/s21/probe</c>), que grava
/// <c>artifacts/analysis/s21/xml/&lt;stem&gt;.document.xml</c>, confira o diff e
/// copie para <c>tests/golden/docx/</c>. Nao regrave sem ler o diff.
/// </para>
/// </remarks>
public sealed class S21DocxGoldenTests
{
    /// <summary>Id de relacionamento aleatorio gerado pelo SDK.</summary>
    /// <remarks>
    /// O formato e <c>R</c> seguido de hexadecimais minusculos (o
    /// <c>rId1</c>/<c>rId2</c> que o proprio codigo usa nao casa com o padrao, e
    /// por isso continua sendo comparado literalmente).
    /// </remarks>
    private static readonly Regex IdAleatorio = new(
        "(r:(?:embed|id|link)=\")R[0-9a-f]{8,}(\")",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    /// <summary>
    /// Os PDFs com golden de DOCX. Escolhidos por cobrirem, entre si, tudo o que
    /// o exportador escreve: <b>quebra de pagina + negrito</b> (o PDF de Word de
    /// duas paginas), <b>tabela</b> (grade 3x3) e <b>imagem</b> (desenho com
    /// extensao em EMU e id proprio).
    /// </summary>
    public static readonly string[] GoldenNames =
    [
        "real-04-word-2paginas",
        "hard-14-tabela-grade",
        "hard-08-imagens-inline-xobject",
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

    public S21DocxGoldenTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [MemberData(nameof(GoldenFiles))]
    public void Golden_Xml_BateComOArquivoVersionado(string stem)
    {
        var path = GoldenPath(stem);
        Assert.True(
            File.Exists(path),
            $"Golden ausente: {path}. Rode o probe da S21 e copie " +
            $"artifacts/analysis/s21/xml/{stem}.document.xml para tests/golden/docx/.");

        var actual = Normalize(S21Office.DocumentXml(stem));
        var expected = Normalize(File.ReadAllText(path));

        _output.WriteLine($"{stem}: golden {expected.Length} chars, atual {actual.Length} chars");

        Assert.Equal(expected, actual);
    }

    /// <summary>
    /// Nenhum golden pode ficar orfao: todo arquivo em <c>tests/golden/docx</c>
    /// tem que estar listado aqui e ter PDF no corpus.
    /// </summary>
    [Fact]
    public void Golden_SemArquivoOrfao()
    {
        var declarado = GoldenNames.ToHashSet(StringComparer.Ordinal);
        var presente = Directory.Exists(GoldenDirectory)
            ? Directory.GetFiles(GoldenDirectory, "*.document.xml")
                .Select(f => Path.GetFileName(f).Replace(".document.xml", string.Empty, StringComparison.Ordinal))
                .ToHashSet(StringComparer.Ordinal)
            : [];

        Assert.Equal(declarado.Order(), presente.Order());

        foreach (var stem in declarado)
        {
            Assert.True(
                File.Exists(AnalysisTestSupport.CorpusPath(stem + ".pdf")),
                $"O golden {stem} nao tem PDF correspondente no corpus.");
        }
    }

    /// <summary>
    /// O XML tem que ser deterministico: duas exportacoes do mesmo PDF dao o
    /// mesmo texto, <b>depois</b> de normalizado o id aleatorio do SDK. Sem isso
    /// o golden quebraria sozinho — e a causa seria a exportacao, nao o golden.
    /// </summary>
    [Fact]
    public void Golden_Xml_E_Deterministico()
    {
        foreach (var stem in GoldenNames)
        {
            Assert.Equal(
                Normalize(S21Office.DocumentXml(stem)),
                Normalize(S21Office.DocumentXml(stem)));
        }
    }

    /// <summary>
    /// As marcas que o golden precisa conter — a estrutura que ele existe para
    /// travar, escrita por extenso.
    /// </summary>
    /// <remarks>
    /// <b>Guarda contra o mascaramento.</b> Como o golden normaliza o id da
    /// imagem, uma exportacao que deixasse de emitir o <c>w:drawing</c> inteiro
    /// nao apareceria na comparacao de um documento <i>so</i> de imagens. Aqui a
    /// marca tem que estar no arquivo versionado, seja qual for o id.
    /// </remarks>
    [Fact]
    public void Golden_ContemAsMarcasEstruturais()
    {
        Assert.Contains("<w:br w:type=\"page\"", LerGolden("real-04-word-2paginas"), StringComparison.Ordinal);
        Assert.Contains("<w:b />", LerGolden("real-04-word-2paginas"), StringComparison.Ordinal);
        Assert.Contains("<w:pStyle w:val=\"Heading1\" />", LerGolden("real-04-word-2paginas"), StringComparison.Ordinal);

        Assert.Contains("<w:tbl>", LerGolden("hard-14-tabela-grade"), StringComparison.Ordinal);

        Assert.Contains("<w:drawing>", LerGolden("hard-08-imagens-inline-xobject"), StringComparison.Ordinal);
        Assert.Contains("<wp:extent", LerGolden("hard-08-imagens-inline-xobject"), StringComparison.Ordinal);
    }

    /// <summary>
    /// O golden e de <b>estrutura</b>, e nao de bytes do pacote: o XML nao pode
    /// carregar caminho absoluto nem nome de arquivo temporario, senao o golden
    /// so passaria na maquina que o gerou.
    /// </summary>
    [Fact]
    public void Golden_Xml_SemCaminhoAbsoluto()
    {
        foreach (var stem in GoldenNames)
        {
            var xml = S21Office.DocumentXml(stem);

            Assert.DoesNotContain("D:\\", xml, StringComparison.Ordinal);
            Assert.DoesNotContain("D:/", xml, StringComparison.Ordinal);
            Assert.DoesNotContain(AnalysisTestSupport.RepoRoot, xml, StringComparison.Ordinal);
            Assert.DoesNotContain(Path.GetTempPath(), xml, StringComparison.Ordinal);
        }
    }

    private static string GoldenDirectory =>
        Path.Combine(AnalysisTestSupport.RepoRoot, "tests", "golden", "docx");

    private static string GoldenPath(string stem) =>
        Path.Combine(GoldenDirectory, stem + ".document.xml");

    private static string LerGolden(string stem) => Normalize(File.ReadAllText(GoldenPath(stem)));

    /// <summary>Fim de linha e id aleatorio do SDK fora: o resto e comparado cru.</summary>
    private static string Normalize(string text) =>
        IdAleatorio.Replace(
            text.Replace("\r\n", "\n", StringComparison.Ordinal),
            "$1R{id-do-sdk}$2");
}
