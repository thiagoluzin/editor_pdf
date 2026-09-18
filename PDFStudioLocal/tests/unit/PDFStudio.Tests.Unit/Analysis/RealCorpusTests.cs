using PDFStudio.DocumentModel;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Analysis;

/// <summary>
/// Corpus de <b>documentos reais</b> (Word, Excel e Chromium), nao sinteticos.
/// </summary>
/// <remarks>
/// <para>
/// Ate aqui o corpus era 100% gerado por script, e dois defeitos sobreviveram
/// da S07 a S09 exatamente porque <b>nenhum PDF sintetico exercita o caso</b>:
/// </para>
/// <list type="bullet">
/// <item>
/// o Chromium escala a pagina por CTM (<c>0,24 cm</c> dentro de
/// <c>3,125 cm</c> = 0,75), entao o operando do <c>Tf</c> nunca bate com o
/// tamanho das letras — a conferencia comparava espacos diferentes;
/// </item>
/// <item>
/// o Word escreve <c>/DescendantFonts</c> como <b>referencia indireta</b> para
/// um array, e nao como array direto; sem resolver a referencia, toda fonte
/// Type0 do Word saia como "nao embutida".
/// </item>
/// </list>
/// <para>
/// Cada teste abaixo e a regressao de um desses dois defeitos, e cada um tem
/// uma <b>guarda de vacuidade</b>: se o corpus deixar de conter o caso que o
/// motiva, o teste falha em vez de passar sem medir nada.
/// </para>
/// </remarks>
public sealed class RealCorpusTests(ITestOutputHelper output)
{
    /// <summary>Arquivos reais do corpus: produtor de verdade, nao script.</summary>
    public static TheoryData<string> RealFiles =>
    [
        "real-01-chromium.pdf",
        "real-02-word.pdf",
        "real-03-excel.pdf",
    ];

    [Theory]
    [MemberData(nameof(RealFiles))]
    public void Real_SemDiagnosticoDeDivergenciaDeEstadoDeTexto(string fileName)
    {
        var divergences = AnalysisTestSupport.Analyze(fileName)
            .AllDiagnostics
            .Where(d => d.Code == AnalysisCodes.TextStateMismatch)
            .ToList();

        foreach (var divergence in divergences)
        {
            output.WriteLine($"{fileName}: {divergence}");
        }

        Assert.Empty(divergences);
    }

    /// <summary>
    /// Guarda de vacuidade do teste acima: prova que o corpus <b>tem</b> um PDF
    /// cujo CTM escala a pagina, caso em que o operando do <c>Tf</c> e o
    /// tamanho efetivo sao numeros diferentes. Se nenhum arquivo exercitar isso,
    /// a conferencia pode voltar a comparar <c>Tf</c> com <c>PointSize</c> e
    /// nenhum teste vai notar.
    /// </summary>
    [Fact]
    public void Real_Chromium_TemCTMComEscala_E_TfDiferDoTamanhoEfetivo()
    {
        var scaled = AnalysisTestSupport.Analyze("real-01-chromium.pdf")
            .Pages
            .SelectMany(p => p.TextObjects)
            .Select(t => new { t.FontSize, Effective = VerticalScale(t.TransformMatrix) })
            .Where(x => x.FontSize > 0 && x.Effective > 0)
            .ToList();

        Assert.NotEmpty(scaled);

        var differing = scaled.Where(x => Math.Abs(x.Effective - x.FontSize) > 0.05).ToList();
        Assert.NotEmpty(differing);

        // O Chromium monta a pagina em 96 dpi e converte com 0,24 x 3,125.
        var ratio = differing[0].Effective / differing[0].FontSize;
        output.WriteLine($"Tf={differing[0].FontSize:0.###} efetivo={differing[0].Effective:0.###} razao={ratio:0.####}");
        Assert.Equal(0.75, ratio, 0.02);
    }

    /// <summary>
    /// O Word escreve <c>/DescendantFonts</c> como referencia indireta
    /// (<c>/DescendantFonts 37 0 R</c>), nao como array direto como o Chromium
    /// (<c>/DescendantFonts [ 29 0 R ]</c>). A fonte Type0 do Word esta
    /// embutida, e tem que ser reconhecida como tal.
    /// </summary>
    [Fact]
    public void Real_Word_FonteType0ComDescendantFontsIndireto_EhEmbutida()
    {
        var type0 = FontsOf("real-02-word.pdf")
            .Where(f => string.Equals(f.Subtype, "Type0", StringComparison.Ordinal))
            .ToList();

        // Guarda de vacuidade: o arquivo precisa ter fonte Type0.
        Assert.NotEmpty(type0);

        foreach (var font in type0)
        {
            output.WriteLine($"{font.BaseFont}: embutida={font.IsEmbedded} estado={font.EmbeddingState} chave={font.EmbeddedFileKey}");
        }

        Assert.All(type0, f => Assert.True(f.IsEmbedded, $"{f.BaseFont} deveria estar embutida"));
        Assert.All(type0, f => Assert.Equal(FontEmbeddingState.EmbeddedSubset, f.EmbeddingState));
        Assert.All(type0, f => Assert.Equal("FontFile2", f.EmbeddedFileKey));
    }

    /// <summary>
    /// Caminho positivo que o corpus sintetico nunca teve: <b>nenhum</b> PDF
    /// gerado por script tem <c>/FontFile</c>, entao "fonte embutida" nunca
    /// era exercitado de verdade. Os tres produtores reais embutem subset.
    /// </summary>
    [Theory]
    [MemberData(nameof(RealFiles))]
    public void Real_TodoProdutorReal_EmbuteFonteSubset(string fileName)
    {
        var fonts = FontsOf(fileName);

        Assert.NotEmpty(fonts);
        Assert.All(fonts, f => Assert.True(f.IsSubset, $"{f.BaseFont} deveria ser subset"));
        Assert.All(fonts, f => Assert.Equal(FontEmbeddingState.EmbeddedSubset, f.EmbeddingState));

        // Guarda de vacuidade: pelo menos uma fonte tem que ter arquivo embutido.
        Assert.Contains(fonts, f => f.EmbeddedFileKey is not null);
    }

    [Theory]
    [MemberData(nameof(RealFiles))]
    public void Real_AnaliseSemErro_ETemTextoExtraivel(string fileName)
    {
        var model = AnalysisTestSupport.Analyze(fileName);

        Assert.False(model.HasErrors);
        Assert.True(model.PageCount >= 1);
        Assert.NotEmpty(model.Pages.SelectMany(p => p.TextObjects));

        var text = string.Concat(model.Pages.SelectMany(p => p.TextObjects).Select(t => t.OriginalText));
        output.WriteLine($"{fileName}: {model.PageCount} pag, {text.Length} chars");
        Assert.True(text.Length > 0);
    }

    private static IReadOnlyList<FontInfo> FontsOf(string fileName) =>
        AnalysisTestSupport.Analyze(fileName)
            .Pages
            .SelectMany(p => p.TextObjects)
            .Select(t => t.Font)
            .Where(f => f is not null)
            .Select(f => f!)
            .DistinctBy(f => f.BaseFont + "|" + f.Subtype)
            .ToList();

    /// <summary>
    /// Escala vertical da matriz texto -&gt; pagina, que ja carrega
    /// <c>Tf</c> x <c>Tm</c> x <c>CTM</c>. E este o numero comparavel com o
    /// <c>Letter.PointSize</c> do PdfPig, nao o operando cru do <c>Tf</c>.
    /// </summary>
    private static double VerticalScale(ModelMatrix m) =>
        Math.Sqrt((m.B * m.B) + (m.D * m.D));
}
