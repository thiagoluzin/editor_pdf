using System.Text;
using System.Text.RegularExpressions;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Analysis;

/// <summary>
/// Invariantes de codigo que a S09 pede explicitamente como "verificavel por
/// grep" — so que como teste, para nao depender de alguem lembrar de rodar o
/// grep.
/// </summary>
/// <remarks>
/// <para>
/// Estes testes leem o <b>codigo-fonte</b>, nao o comportamento. Sao mais
/// frageis que um teste normal, e por isso cada um verifica uma regra que a
/// sessao declarou e que nao tem outra forma de verificacao automatica (o
/// controle WPF nao e alcancavel do projeto de teste <c>net10.0</c>).
/// </para>
/// <para>
/// <b>Comentarios sao removidos antes da varredura.</b> O proprio codigo explica
/// as armadilhas em comentario ("este objeto nao conhece zoom nem rotacao"), e
/// sem isso o teste reprovaria a documentacao em vez do codigo.
/// </para>
/// </remarks>
public sealed class OverlaySourceInvariantTests(ITestOutputHelper output)
{
    private readonly ITestOutputHelper _output = output;

    /// <summary>Arquivos que <b>desenham</b> o overlay: nao podem fazer conta de coordenada.</summary>
    private static readonly string[] OverlayPainters =
    [
        "src/PDFStudio.UI/Viewing/ObjectOverlay.cs",
        "src/PDFStudio.UI/Viewing/ObjectInspectorPanel.xaml",
        "src/PDFStudio.UI/Viewing/ObjectInspectorPanel.xaml.cs",
    ];

    /// <summary>
    /// <b>Armadilha nº 1 e item do DoD:</b> "PageGeometry e a unica fonte de
    /// transformacao: nenhuma conta de zoom ou rotacao dentro do controle de
    /// overlay".
    /// </summary>
    /// <remarks>
    /// O controle recebe os cantos <b>ja</b> em pixels de dispositivo e nao
    /// conhece rotacao nenhuma. Se algum destes arquivos mencionar zoom, rotacao,
    /// escala de DPI ou <c>PageGeometry</c> fora de comentario, existe uma segunda
    /// formula de coordenada no projeto — e ela vai divergir da primeira.
    /// </remarks>
    [Fact]
    public void ArquivosDoOverlay_NaoFazemContaDeCoordenada()
    {
        string[] forbidden = ["Zoom", "Rotation", "DpiScale", "PageGeometry", "Scale"];

        foreach (var relative in OverlayPainters)
        {
            var code = StripComments(Read(relative));

            // Guarda de vacuidade: se o removedor de comentarios apagasse o
            // arquivo inteiro, todas as assercoes abaixo passariam sozinhas.
            // O nome do proprio tipo tem que sobreviver ao corte.
            // ("ObjectInspectorPanel.xaml.cs" -> "ObjectInspectorPanel": cortar
            // so a ultima extensao daria "ObjectInspectorPanel.xaml".)
            var typeName = Path.GetFileName(relative).Split('.')[0];
            Assert.Contains(typeName, code, StringComparison.Ordinal);
            Assert.True(code.Length > 100, $"{relative}: sobraram {code.Length} caracteres apos tirar comentarios");

            foreach (var token in forbidden)
            {
                Assert.False(
                    ContainsToken(code, token),
                    $"{relative} menciona \"{token}\" fora de comentario (armadilha nº 1)");
            }
        }
    }

    /// <summary>
    /// O controle tambem nao pode montar geometria: quem sabe o tamanho da pagina
    /// e <c>TextObjectHitTester.DisplayGeometry</c>, num lugar so.
    /// </summary>
    [Fact]
    public void Controle_NaoConstroiPageGeometry()
    {
        foreach (var relative in new[]
        {
            "src/PDFStudio.UI/Viewing/PdfViewerControl.xaml.cs",
            "src/PDFStudio.UI/Viewing/PdfViewerControl.xaml",
        })
        {
            var code = StripComments(Read(relative));

            Assert.False(
                ContainsToken(code, "PageGeometry"),
                $"{relative} constroi PageGeometry: a conversao tem que vir pronta do modelo");
            Assert.False(
                ContainsToken(code, "Rotation"),
                $"{relative} menciona Rotation fora de comentario");
        }
    }

    /// <summary>
    /// <b>Armadilha nº 8:</b> o inspetor <b>le</b> o veredito, nao recalcula. Uma
    /// regra de editabilidade escrita na UI diria "editavel" onde a S11 recusa.
    /// </summary>
    /// <remarks>
    /// A verificacao e: nenhum arquivo da UI compara <c>EditCapability</c>
    /// diretamente. O texto exibido vem de
    /// <c>NativeEditCapabilityEvaluator.DescribeCapability</c> e a decisao de
    /// "nao editavel" vem de <c>TextObject.IsNativelyEditable</c>.
    /// </remarks>
    [Fact]
    public void UI_NaoTemRegraPropriaDeEditabilidade()
    {
        var offenders = new List<string>();
        var scanned = 0;

        foreach (var path in SourceFiles("src/PDFStudio.UI").Concat(SourceFiles("src/PDFStudio.App")))
        {
            scanned++;
            var code = StripComments(File.ReadAllText(path));
            if (code.Contains("EditCapability.", StringComparison.Ordinal))
            {
                offenders.Add(Relative(path));
            }
        }

        _output.WriteLine($"arquivos varridos: {scanned}");

        // Guarda de vacuidade: um diretorio que nao fosse encontrado devolveria
        // zero arquivos e o teste passaria sem varrer nada.
        Assert.True(scanned >= 20, $"so {scanned} arquivos varridos na UI");

        Assert.Empty(offenders);
    }

    /// <summary>
    /// <b>Item do DoD:</b> "<c>IEditCapabilityEvaluator</c> e uma so, usada por
    /// S09 e S11".
    /// </summary>
    /// <remarks>
    /// Verifica as duas metades: existe exatamente <b>uma</b> implementacao em
    /// <c>src/</c>, e ela mora no modelo — nao numa copia dentro da UI ou da
    /// analise.
    /// </remarks>
    [Fact]
    public void IEditCapabilityEvaluator_TemUmaUnicaImplementacao()
    {
        var implementations = new List<string>();

        foreach (var path in SourceFiles("src"))
        {
            var code = StripComments(File.ReadAllText(path));
            if (Regex.IsMatch(code, @":\s*IEditCapabilityEvaluator\b"))
            {
                implementations.Add(Relative(path));
            }
        }

        _output.WriteLine($"implementacoes: {string.Join(", ", implementations)}");

        Assert.Single(implementations);
        Assert.Equal("src/PDFStudio.DocumentModel/NativeEditCapabilityEvaluator.cs", implementations[0]);
    }

    /// <summary>
    /// A geometria de exibicao dos objetos nasce num lugar so: se aparecer
    /// <c>new PageGeometry</c> num arquivo novo, e sinal de que alguem abriu uma
    /// segunda formula.
    /// </summary>
    /// <remarks>
    /// Os tres pontos conhecidos e justificados sao: o extrator da S07 (MediaBox
    /// sem rotacao), o <c>TextObjectHitTester</c> (geometria de exibicao) e o
    /// <c>GetGeometry</c> do viewModel (destaque de texto da S06). Nenhum deles e
    /// arquivo de overlay.
    /// </remarks>
    [Fact]
    public void NewPageGeometry_ApareceSoNosTresPontosConhecidos()
    {
        var sites = new List<string>();

        foreach (var path in SourceFiles("src"))
        {
            var code = StripComments(File.ReadAllText(path));
            if (code.Contains("new PageGeometry", StringComparison.Ordinal))
            {
                sites.Add(Relative(path));
            }
        }

        _output.WriteLine($"pontos com new PageGeometry: {string.Join(", ", sites)}");

        Assert.Equal(
            [
                "src/PDFStudio.Analysis/PdfPigTextExtractor.cs",
                "src/PDFStudio.Analysis/TextObjectHitTester.cs",
                "src/PDFStudio.UI/Viewing/PdfViewerViewModel.cs",
            ],
            sites);
    }

    // ------------------------------------------------------------- apoio ----

    /// <summary>
    /// O verificador de token precisa <b>poder</b> achar o token. Se ele sempre
    /// devolvesse <c>false</c>, todos os "nao menciona" acima passariam sem
    /// provar nada — o modo de falha mais facil de nao perceber.
    /// </summary>
    [Fact]
    public void VerificadorDeToken_ReconheceIdentificadorInteiro()
    {
        Assert.True(ContainsToken("var z = Zoom;", "Zoom"));
        Assert.True(ContainsToken("PageGeometry g = default;", "PageGeometry"));
        Assert.True(ContainsToken("x.Scale = 1;", "Scale"));

        // Nao pode casar dentro de identificador maior.
        Assert.False(ContainsToken("var m = ZoomMode.FitWidth;", "Zoom"));
        Assert.False(ContainsToken("var d = DpiScaleX;", "DpiScale"));
        Assert.False(ContainsToken("var p = PageGeometryHelper.X;", "PageGeometry"));
    }

    private static string RepoRoot => AnalysisTestSupport.RepoRoot;

    private static string Read(string relative) =>
        File.ReadAllText(Path.Combine(RepoRoot, relative.Replace('/', Path.DirectorySeparatorChar)));

    private static string Relative(string absolute) =>
        Path.GetRelativePath(RepoRoot, absolute).Replace(Path.DirectorySeparatorChar, '/');

    private static IEnumerable<string> SourceFiles(string relativeDirectory) =>
        Directory
            .EnumerateFiles(
                Path.Combine(RepoRoot, relativeDirectory.Replace('/', Path.DirectorySeparatorChar)),
                "*.*",
                SearchOption.AllDirectories)
            .Where(p => p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                     || p.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .OrderBy(p => p, StringComparer.Ordinal);

    /// <summary>
    /// Remove comentarios de C# e de XAML. Sem isto o teste reprovaria os
    /// comentarios que explicam as proprias armadilhas.
    /// </summary>
    private static string StripComments(string source)
    {
        var withoutBlocks = Regex.Replace(source, @"<!--.*?-->", " ", RegexOptions.Singleline);
        withoutBlocks = Regex.Replace(withoutBlocks, @"/\*.*?\*/", " ", RegexOptions.Singleline);

        var builder = new StringBuilder(withoutBlocks.Length);
        foreach (var line in withoutBlocks.Split('\n'))
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("//", StringComparison.Ordinal)
                || trimmed.StartsWith("*", StringComparison.Ordinal))
            {
                continue;
            }

            builder.Append(line).Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>
    /// Verdadeiro se o token aparece como <b>identificador</b> — <c>Zoom</c> conta,
    /// <c>ZoomMode</c> nao (e <c>Zoomable</c> tambem nao).
    /// </summary>
    private static bool ContainsToken(string code, string token) =>
        Regex.IsMatch(code, $@"(?<![A-Za-z0-9_]){Regex.Escape(token)}(?![A-Za-z0-9_])");
}
