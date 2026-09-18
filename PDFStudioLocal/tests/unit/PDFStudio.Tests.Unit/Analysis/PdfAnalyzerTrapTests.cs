using PDFStudio.DocumentModel;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Analysis;

/// <summary>
/// As sete armadilhas da S07, uma por teste, com os valores <b>medidos</b> no
/// corpus sintetico (nao presumidos).
/// </summary>
/// <remarks>
/// <para>
/// Estes testes sao o "Definicao de pronto — complemento" da sessao. Cada um
/// verifica duas coisas: que o caso dificil e tratado, e que o tratamento
/// <b>nao transborda</b> para o texto normal do mesmo arquivo. Um analyzer que
/// marca tudo como suspeito tambem passaria num teste ingenuo de "nao
/// derrubou" — por isso cada armadilha vem acompanhada do controle ao lado.
/// </para>
/// <para>
/// Os valores esperados foram lidos do JSON de evidencia gerado por
/// <see cref="AnalysisEvidenceTests"/>, em <c>artifacts/analysis/json/</c>.
/// </para>
/// </remarks>
public sealed class PdfAnalyzerTrapTests
{
    private readonly ITestOutputHelper _output;

    public PdfAnalyzerTrapTests(ITestOutputHelper output) => _output = output;

    /// <summary>
    /// Armadilha 2: <c>/Contents</c> em array. Os dois streams tem que ser
    /// lidos, na ordem, e o texto de ambos tem que aparecer.
    /// </summary>
    [Fact]
    public void Hard02_ContentsEmArray_LeTodosOsStreams()
    {
        var model = AnalysisTestSupport.Analyze("hard-02-contents-array.pdf");
        var page = model.Pages[0];

        Assert.Equal(["p0/c0", "p0/c1"], page.ContentStreamIds);
        Assert.Equal(4, page.TextObjects.Count);

        // Dois blocos por stream: se so o primeiro fosse lido, os ids de c1
        // nao existiriam.
        var fromFirst = page.TextObjects.Where(t => t.SourceStreamId == "p0/c0").ToList();
        var fromSecond = page.TextObjects.Where(t => t.SourceStreamId == "p0/c1").ToList();

        Assert.Equal(2, fromFirst.Count);
        Assert.Equal(2, fromSecond.Count);
        Assert.Equal("Parte A - primeiro stream", fromFirst[0].OriginalText);
        Assert.Equal("Parte B - segundo stream", fromSecond[0].OriginalText);

        foreach (var text in page.TextObjects)
        {
            Assert.Equal(1.0, text.Confidence);
        }

        _output.WriteLine($"streams={string.Join(", ", page.ContentStreamIds)} blocos={page.TextObjects.Count}");
    }

    /// <summary>
    /// Armadilha 3: fonte Type3. Nao pode derrubar, tem que sair com confianca
    /// 0 e motivo — e o texto WinAnsi ao lado tem que continuar perfeito.
    /// </summary>
    [Fact]
    public void Hard03_Type3_ConfiancaZeroComMotivo()
    {
        var model = AnalysisTestSupport.Analyze("hard-03-type3.pdf");
        var page = model.Pages[0];

        var type3 = page.Resources.FindFont("F3");
        Assert.NotNull(type3);
        Assert.True(type3.IsType3);
        Assert.Equal("Type3", type3.Subtype);
        Assert.Equal("Differences", type3.Encoding);

        var glyphs = AnalysisTestSupport.TextContaining("hard-03-type3.pdf", "AB");
        Assert.Equal(0, glyphs.Confidence);
        Assert.Equal(AnalysisCodes.Type3Font, glyphs.ConfidenceReason);
        Assert.Equal(EditCapability.Vector, glyphs.EditCapability);
        Assert.False(glyphs.IsReliable);

        Assert.Contains(
            page.Diagnostics,
            d => d.Code == AnalysisCodes.Type3Font);

        // Controle: o texto WinAnsi do mesmo arquivo nao pode ter sido
        // degradado junto.
        var control = AnalysisTestSupport.TextContaining("hard-03-type3.pdf", "Texto WinAnsi ao lado do Type3");
        Assert.Equal(1.0, control.Confidence);
        Assert.Equal(EditCapability.Native, control.EditCapability);
        Assert.Equal("WinAnsiEncoding", control.Encoding);
    }

    /// <summary>
    /// Armadilha 5: <c>Identity-H</c> sem <c>/ToUnicode</c>. O PdfPig devolve os
    /// bytes CID crus; o analyzer <b>nao</b> pode repassar isso como texto.
    /// </summary>
    [Fact]
    public void Hard04_IdentityHSemToUnicode_NaoDevolveLixo()
    {
        var model = AnalysisTestSupport.Analyze("hard-04-identity-h-sem-tounicode.pdf");
        var page = model.Pages[0];

        var cidFont = page.Resources.FindFont("F0");
        Assert.NotNull(cidFont);
        Assert.True(cidFont.IsCid);
        Assert.False(cidFont.HasToUnicode);
        Assert.Equal("Identity-H", cidFont.Encoding);
        Assert.Equal("ABCDEF+SourceHanSans", cidFont.BaseFont);
        Assert.True(cidFont.IsSubset);
        Assert.Equal("ABCDEF", cidFont.SubsetPrefix);

        var garbage = page.TextObjects[0];
        Assert.Equal(0, garbage.Confidence);
        Assert.Equal(AnalysisCodes.CidWithoutToUnicode, garbage.ConfidenceReason);
        Assert.Equal(EditCapability.Unknown, garbage.EditCapability);
        Assert.Equal("Identity-H", garbage.Encoding);

        // O ponto do teste: nada de caractere de controle no modelo. O PdfPig
        // devolve "\x01\x02\x03\x04" para esta linha; isso nao e texto.
        Assert.Equal(string.Empty, garbage.OriginalText);
        Assert.DoesNotContain(garbage.OriginalText, char.IsControl);

        Assert.Contains(page.Diagnostics, d => d.Code == AnalysisCodes.CidWithoutToUnicode);

        // Controle: a linha WinAnsi do mesmo arquivo continua legivel.
        var control = AnalysisTestSupport.TextContaining("hard-04-identity-h-sem-tounicode.pdf", "Controle WinAnsi");
        Assert.Equal(1.0, control.Confidence);
        Assert.Equal("WinAnsiEncoding", control.Encoding);
    }

    /// <summary>
    /// Armadilha 6: <c>Tr 3</c> (invisivel) e <c>Tr 7</c> (invisivel + clip).
    /// Sao texto real — nao podem ser descartados, nem tratados como visiveis.
    /// </summary>
    [Fact]
    public void Hard05_Tr3_E_Tr7_SaoMarcadosComoInvisiveis()
    {
        var model = AnalysisTestSupport.Analyze("hard-05-tr3-tr7.pdf");
        var page = model.Pages[0];

        Assert.Equal(4, page.TextObjects.Count);

        var invisible = AnalysisTestSupport.TextContaining("hard-05-tr3-tr7.pdf", "Texto invisivel Tr3");
        Assert.Equal(TextRenderMode.Invisible, invisible.TextRenderMode);
        Assert.True(invisible.IsInvisible);

        var clipping = AnalysisTestSupport.TextContaining("hard-05-tr3-tr7.pdf", "CLIP");
        Assert.Equal(TextRenderMode.InvisibleAndClip, clipping.TextRenderMode);
        Assert.True(clipping.IsInvisible);

        // O texto invisivel continua sendo texto: confianca cheia, so sinalizado.
        // Quem decide nao desenhar e a UI (S09+), nao o analyzer.
        Assert.Equal(1.0, invisible.Confidence);
        Assert.NotEmpty(invisible.OriginalText);

        Assert.Equal(2, page.Diagnostics.Count(d => d.Code == AnalysisCodes.InvisibleText));

        // Controle: os blocos visiveis do mesmo arquivo nao sao marcados.
        var visible = AnalysisTestSupport.TextContaining("hard-05-tr3-tr7.pdf", "Texto visivel Tr0");
        Assert.False(visible.IsInvisible);
        Assert.Equal(TextRenderMode.Fill, visible.TextRenderMode);

        var afterClip = AnalysisTestSupport.TextContaining("hard-05-tr3-tr7.pdf", "Depois do clipping");
        Assert.False(afterClip.IsInvisible);
        Assert.Equal(TextRenderMode.Fill, afterClip.TextRenderMode);
    }

    /// <summary>
    /// Armadilha 7: <c>/Resources</c> herdado de <c>/Pages</c>. A pagina nao tem
    /// o dicionario proprio, entao a fonte so aparece se a cadeia for resolvida.
    /// </summary>
    [Fact]
    public void Hard07_RecursosHerdados_SaoResolvidos()
    {
        var model = AnalysisTestSupport.Analyze("hard-07-recursos-herdados.pdf");
        var page = model.Pages[0];

        Assert.True(page.Resources.InheritedFromParent);
        Assert.True(page.Resources.InheritanceDepth >= 1);
        Assert.Contains("F1", page.Resources.Fonts.Keys);

        var text = AnalysisTestSupport.TextContaining("hard-07-recursos-herdados.pdf", "Fonte herdada de Pages");
        Assert.NotNull(text.Font);
        Assert.Equal("Helvetica", text.Font.BaseFont);
        Assert.Equal(1.0, text.Confidence);

        _output.WriteLine($"depth={page.Resources.InheritanceDepth} fontes={page.Resources.Fonts.Count}");
    }

    /// <summary>
    /// Imagem via <c>Do</c> e imagem inline (<c>BI/ID/EI</c>) no mesmo arquivo:
    /// as duas aparecem, e o nome do recurso so existe para a que tem nome.
    /// </summary>
    [Fact]
    public void Hard08_ImagemXObject_E_Inline()
    {
        var model = AnalysisTestSupport.Analyze("hard-08-imagens-inline-xobject.pdf");
        var page = model.Pages[0];

        Assert.Equal(2, page.ImageObjects.Count);

        var xobject = page.ImageObjects[0];
        Assert.False(xobject.IsInline);
        Assert.Equal("Im1", xobject.ResourceName);
        Assert.Equal(2, xobject.WidthInSamples);
        Assert.Equal(2, xobject.HeightInSamples);

        var inline = page.ImageObjects[1];
        Assert.True(inline.IsInline);
        Assert.Null(inline.ResourceName);

        // A pagina faz Do num XObject /Image: o recurso tem que estar mapeado.
        Assert.True(page.Resources.XObjects.ContainsKey("Im1"));
        Assert.False(page.Resources.XObjects["Im1"].IsForm);
        Assert.True(page.Resources.XObjects["Im1"].IsImage);
    }

    /// <summary>
    /// Fontes Standard-14, subset e encodings. Os dois itens do "Definicao de
    /// pronto" principal que faltavam: nome/subset corretos e
    /// <c>Identity-H</c>/WinAnsi aparecendo em <c>Encoding</c>.
    /// </summary>
    [Fact]
    public void Hard09_Fontes_Std14_Subset_E_Encodings()
    {
        var model = AnalysisTestSupport.Analyze("hard-09-fontes-std14-subset.pdf");
        var page = model.Pages[0];

        // F1: Helvetica, Standard-14, nao embutida, nao subset.
        var helvetica = page.Resources.FindFont("F1");
        Assert.NotNull(helvetica);
        Assert.Equal("Helvetica", helvetica.BaseFont);
        Assert.True(helvetica.IsStandard14);
        Assert.False(helvetica.IsSubset);
        Assert.False(helvetica.IsEmbedded);

        // F2: subset ABCDEE+ArialMT — o nome tem o prefixo, entao IsSubset
        // tem que ser true e o prefixo tem que sair separado.
        var subset = page.Resources.FindFont("F2");
        Assert.NotNull(subset);
        Assert.Equal("ABCDEE+ArialMT", subset.BaseFont);
        Assert.True(subset.IsSubset);
        Assert.Equal("ABCDEE", subset.SubsetPrefix);

        // F3: Times-Roman com /Encoding por Differences.
        var times = page.Resources.FindFont("F3");
        Assert.NotNull(times);
        Assert.Equal("Times-Roman", times.BaseFont);
        Assert.Equal("Differences", times.Encoding);

        // F4: Courier, Standard-14.
        var courier = page.Resources.FindFont("F4");
        Assert.NotNull(courier);
        Assert.Equal("Courier", courier.BaseFont);
        Assert.True(courier.IsStandard14);

        // O encoding do bloco de texto vem da fonte, nao do extrator.
        var differences = AnalysisTestSupport.TextContaining("hard-09-fontes-std14-subset.pdf", "Times-Roman com Differences");
        Assert.Equal("Differences", differences.Encoding);
        Assert.Equal("Times-Roman", differences.Font?.BaseFont);

        var winAnsi = AnalysisTestSupport.TextContaining("hard-09-fontes-std14-subset.pdf", "Helvetica Standard-14");
        Assert.Equal("WinAnsiEncoding", winAnsi.Encoding);
        Assert.Equal("Type1", winAnsi.Font?.Subtype);

        foreach (var text in page.TextObjects)
        {
            Assert.Equal(1.0, text.Confidence);
        }

        _output.WriteLine($"fontes={page.Resources.Fonts.Count} blocos={page.TextObjects.Count}");
    }

    /// <summary>
    /// Pagina com <c>/Rotate 90</c> e XObject: o texto dentro do XObject tem que
    /// ser encontrado mesmo com a pagina rotacionada, e os recursos herdados
    /// resolvidos.
    /// </summary>
    [Fact]
    public void Hard10_RotacaoComXObject()
    {
        var model = AnalysisTestSupport.Analyze("hard-10-rotacionado-misto.pdf");
        var page = model.Pages[0];

        Assert.Equal(90, page.Rotation);
        Assert.True(page.Resources.InheritedFromParent);
        Assert.True(page.Resources.XObjects.ContainsKey("Fm1"));

        Assert.Equal(3, page.TextObjects.Count);

        var fromXObject = AnalysisTestSupport.TextContaining("hard-10-rotacionado-misto.pdf", "XObject em pagina rotacionada");
        Assert.Equal("p0/c0/Fm1", fromXObject.SourceStreamId);
        Assert.NotNull(fromXObject.Font);
        Assert.Equal(1.0, fromXObject.Confidence);

        var rotated = AnalysisTestSupport.TextContaining("hard-10-rotacionado-misto.pdf", "Texto girado por Tm");
        Assert.Equal(1.0, rotated.Confidence);

        // A matriz do texto girado tem que carregar a rotacao: b/c (ou a/b)
        // diferentes de zero. Texto nao girado teria b = c = 0.
        Assert.NotEqual(0.0, rotated.TransformMatrix.B);
        _output.WriteLine($"matriz do Tm girado: {rotated.TransformMatrix}");

        var straight = AnalysisTestSupport.TextContaining("hard-10-rotacionado-misto.pdf", "Texto normal em pagina Rotate");
        Assert.Equal(1.0, straight.Confidence);
    }
}
