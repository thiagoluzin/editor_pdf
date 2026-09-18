using System.Globalization;
using PDFStudio.DocumentModel;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Analysis;

/// <summary>
/// Armadilha nº 11 da S09: <b>"fonte embutida" nao e um booleano</b>.
/// </summary>
/// <remarks>
/// <para>
/// O inspetor precisa mostrar <b>qual</b> dos estados e, porque cada um explica
/// um comportamento diferente da edicao nativa. Ver
/// <see cref="FontEmbeddingState"/> para a definicao de cada um.
/// </para>
/// <para>
/// <b>Lacuna medida e registrada:</b> nenhum PDF do corpus sintetico tem fonte
/// embutida de verdade (<c>/FontFile*</c>). Os estados
/// <see cref="FontEmbeddingState.Embedded"/> e
/// <see cref="FontEmbeddingState.EmbeddedSubset"/> por isso so podem ser
/// exercitados aqui por construcao direta de <see cref="FontInfo"/>; o caminho
/// de ponta a ponta depende do corpus real (Word/Excel/Chrome). Ver
/// <c>PENDENCIAS.md</c>.
/// </para>
/// </remarks>
public sealed class FontEmbeddingStateTests
{
    private readonly ITestOutputHelper _output;

    public FontEmbeddingStateTests(ITestOutputHelper output) => _output = output;

    /// <summary>
    /// <c>Type3</c> nao tem arquivo de fonte: a pergunta nao se aplica. Marcar
    /// como "ausente" mandaria o usuario procurar um defeito que nao existe.
    /// </summary>
    [Fact]
    public void Hard03_Type3_NaoSeAplica()
    {
        var fonts = AnalysisTestSupport.Analyze("hard-03-type3.pdf").Pages[0].Resources.Fonts.Values;

        var type3 = Assert.Single(fonts, f => f.IsType3);
        Assert.Equal(FontEmbeddingState.NotApplicable, type3.EmbeddingState);
    }

    /// <summary>
    /// Standard-14 sem arquivo e o caso <b>normal</b>, exigido pela spec — nao
    /// pode ser confundido com "fonte ausente".
    /// </summary>
    [Fact]
    public void Hard09_Standard14SemArquivo_NaoEhDefeito()
    {
        var text = AnalysisTestSupport.TextContaining("hard-09-fontes-std14-subset.pdf", "Helvetica Standard-14");
        var font = Assert.IsType<FontInfo>(text.Font);

        Assert.False(font.IsEmbedded);
        Assert.True(font.IsStandard14);
        Assert.Equal(FontEmbeddingState.Standard14, font.EmbeddingState);
    }

    /// <summary>
    /// <b>O caso que engana.</b> O nome <c>ABCDEE+ArialMT</c> tem prefixo de
    /// subset — parece fonte embutida — mas o <c>/FontDescriptor</c> nao aponta
    /// para nenhum <c>/FontFile*</c> e ArialMT nao e Standard-14. E um PDF
    /// gerado errado, e o inspetor tem que dizer isso.
    /// </summary>
    [Fact]
    public void Hard09_SubsetSemArquivo_EhFonteAusente()
    {
        var text = AnalysisTestSupport.TextContaining("hard-09-fontes-std14-subset.pdf", "ArialMT com prefixo");
        var font = Assert.IsType<FontInfo>(text.Font);

        Assert.True(font.IsSubset);
        Assert.Equal("ABCDEE", font.SubsetPrefix);
        Assert.False(font.IsEmbedded);
        Assert.Null(font.EmbeddedFileKey);
        Assert.False(font.IsStandard14);
        Assert.Equal(FontEmbeddingState.Missing, font.EmbeddingState);
    }

    /// <summary>
    /// Os dois estados que o corpus sintetico nao alcanca, fixados por
    /// construcao direta: sem isto a regra ficaria sem nenhuma cobertura e a S12
    /// descobriria a diferenca entre os dois em producao.
    /// </summary>
    [Theory]
    [InlineData(true, FontEmbeddingState.EmbeddedSubset)]
    [InlineData(false, FontEmbeddingState.Embedded)]
    public void ComArquivoDeFonte_SubsetMudaOEstado(bool subset, FontEmbeddingState expected)
    {
        var font = new FontInfo
        {
            ResourceName = "F1",
            BaseFont = subset ? "ABCDEE+ArialMT" : "ArialMT",
            Subtype = "TrueType",
            IsEmbedded = true,
            EmbeddedFileKey = "FontFile2",
            IsSubset = subset,
            SubsetPrefix = subset ? "ABCDEE" : string.Empty,
        };

        Assert.Equal(expected, font.EmbeddingState);
    }

    /// <summary>
    /// Sem dicionario de fonte nao ha estado: <c>Unknown</c>, e nao um chute.
    /// </summary>
    [Fact]
    public void SemArquivoESemStandard14_EhAusente_NaoDesconhecido()
    {
        var font = new FontInfo
        {
            ResourceName = "F9",
            BaseFont = "MinhaFonteCorporativa",
            Subtype = "TrueType",
        };

        Assert.Equal(FontEmbeddingState.Missing, font.EmbeddingState);
    }

    /// <summary>
    /// Invariante no corpus inteiro: o estado e sempre coerente com os campos que
    /// o originaram. E o teste que impede o estado de virar uma segunda verdade.
    /// </summary>
    [Fact]
    public void Corpus_Inteiro_EstadoDeFonteBateComOsCampos()
    {
        var problems = new List<string>();
        var seen = new SortedSet<FontEmbeddingState>();
        var fontsChecked = 0;

        foreach (var path in AnalysisTestSupport.CorpusFiles)
        {
            var model = AnalysisTestSupport.Analyze(Path.GetFileName(path));
            if (model.IsEncrypted)
            {
                continue;
            }

            foreach (var font in model.Pages.SelectMany(p => p.Resources.Fonts.Values))
            {
                fontsChecked++;
                seen.Add(font.EmbeddingState);

                var consistent = font.EmbeddingState switch
                {
                    FontEmbeddingState.NotApplicable => font.IsType3,
                    FontEmbeddingState.Embedded => font.IsEmbedded && !font.IsSubset,
                    FontEmbeddingState.EmbeddedSubset => font.IsEmbedded && font.IsSubset,
                    FontEmbeddingState.Standard14 => !font.IsEmbedded && font.IsStandard14,
                    FontEmbeddingState.Missing => !font.IsEmbedded && !font.IsStandard14,
                    _ => false,
                };

                if (!consistent)
                {
                    problems.Add(string.Create(
                        CultureInfo.InvariantCulture,
                        $"{font.ResourceName} {font.BaseFont}: estado={font.EmbeddingState} " +
                        $"embutida={font.IsEmbedded} subset={font.IsSubset} std14={font.IsStandard14}"));
                }

                _output.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{Path.GetFileName(path),-42} /{font.ResourceName,-4} {font.BaseFont,-26} " +
                    $"{font.EmbeddingState}"));
            }
        }

        Assert.Empty(problems);
        Assert.True(fontsChecked > 0, "nenhuma fonte no corpus");

        // Os dois estados que o corpus sintetico consegue medir de ponta a ponta.
        // Se um deles desaparecer do corpus, este teste avisa em vez de deixar a
        // cobertura sumir em silencio.
        Assert.Contains(FontEmbeddingState.Standard14, seen);
        Assert.Contains(FontEmbeddingState.Missing, seen);
    }
}
