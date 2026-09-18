using System.Globalization;
using PDFStudio.DocumentModel;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Analysis;

/// <summary>
/// A regra unica de editabilidade (<see cref="IEditCapabilityEvaluator"/>).
/// </summary>
/// <remarks>
/// <para>
/// Testada em dois niveis: com <see cref="EditCapabilityInput"/> montado a mao
/// (rapido e deterministico, cobre cada ramo) e contra o corpus (prova que o
/// analisador esta ligado na regra, e nao numa copia).
/// </para>
/// <para>
/// Armadilha nº 13 da S09: o enum <see cref="EditCapability"/> <b>nao</b> tem
/// valor <c>NONE</c>. "Nao editavel" e <see cref="EditCapability.Unknown"/> ou
/// <see cref="EditCapability.Vector"/>, e os dois casos de corpus
/// (<c>hard-03</c> Type3 e <c>hard-04</c> CID sem <c>/ToUnicode</c>) tem que
/// cair exatamente nesses dois valores — nunca em <c>Native</c>, que prometeria
/// uma edicao que a S11 vai recusar.
/// </para>
/// </remarks>
public sealed class EditCapabilityEvaluatorTests
{
    private readonly ITestOutputHelper _output;

    public EditCapabilityEvaluatorTests(ITestOutputHelper output) => _output = output;

    private static IEditCapabilityEvaluator Evaluator => NativeEditCapabilityEvaluator.Instance;

    [Fact]
    public void FonteNaoResolvida_NaoEditavelComMotivo()
    {
        var verdict = Evaluator.Evaluate(Input(fontResolved: false));

        Assert.Equal(EditCapability.Unknown, verdict.Capability);
        Assert.True(verdict.IsNonEditable);
        Assert.Equal(0, verdict.Confidence);
        Assert.Equal(AnalysisCodes.FontNotResolved, verdict.ReasonCode);
        Assert.False(string.IsNullOrWhiteSpace(verdict.Reason));
    }

    [Fact]
    public void Type3_ViraVetorial_NaoEditavelComMotivo()
    {
        var verdict = Evaluator.Evaluate(Input(isType3: true));

        Assert.Equal(EditCapability.Vector, verdict.Capability);
        Assert.True(verdict.IsNonEditable);
        Assert.Equal(0, verdict.Confidence);
        Assert.Equal(AnalysisCodes.Type3Font, verdict.ReasonCode);
        Assert.Contains("desenho", verdict.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CidSemToUnicode_NaoEditavelComMotivo()
    {
        var verdict = Evaluator.Evaluate(Input(isCid: true, hasToUnicode: false));

        Assert.Equal(EditCapability.Unknown, verdict.Capability);
        Assert.True(verdict.IsNonEditable);
        Assert.Equal(0, verdict.Confidence);
        Assert.Equal(AnalysisCodes.CidWithoutToUnicode, verdict.ReasonCode);
        Assert.Contains("ToUnicode", verdict.Reason, StringComparison.Ordinal);
    }

    /// <summary>CID <b>com</b> <c>/ToUnicode</c> e editavel — o oposto do caso anterior.</summary>
    [Fact]
    public void CidComToUnicode_EhNativo()
    {
        var verdict = Evaluator.Evaluate(Input(isCid: true, hasToUnicode: true));

        Assert.Equal(EditCapability.Native, verdict.Capability);
        Assert.False(verdict.IsNonEditable);
        Assert.Equal(1.0, verdict.Confidence);
    }

    [Fact]
    public void SemLetras_NaoEditavelComMotivo()
    {
        var verdict = Evaluator.Evaluate(Input(hasLetters: false));

        Assert.Equal(EditCapability.Unknown, verdict.Capability);
        Assert.Equal(AnalysisCodes.TextWithoutLetters, verdict.ReasonCode);
        Assert.False(string.IsNullOrWhiteSpace(verdict.Reason));
    }

    [Fact]
    public void TextoNaoDecodificavel_NaoEditavelComMotivo()
    {
        var verdict = Evaluator.Evaluate(Input(hasText: false, undecodable: true));

        Assert.Equal(EditCapability.Unknown, verdict.Capability);
        Assert.Equal(AnalysisCodes.UndecodableText, verdict.ReasonCode);
        Assert.False(string.IsNullOrWhiteSpace(verdict.Reason));
    }

    [Fact]
    public void TextoVazio_NaoEditavel()
    {
        var verdict = Evaluator.Evaluate(Input(hasText: false, undecodable: false));

        Assert.Equal(EditCapability.Unknown, verdict.Capability);
        Assert.Equal(AnalysisCodes.EmptyText, verdict.ReasonCode);
    }

    /// <summary>
    /// Texto invisivel continua <b>nativo</b>: existe no arquivo e pode ser
    /// editado. O que a UI tem que fazer e nao desenhar a caixa como se fosse
    /// texto visivel — nao rebaixar a editabilidade.
    /// </summary>
    [Theory]
    [InlineData(3)]
    [InlineData(7)]
    public void TextoInvisivel_ContinuaNativo(int renderMode)
    {
        var verdict = Evaluator.Evaluate(Input(renderMode: renderMode));

        Assert.Equal(EditCapability.Native, verdict.Capability);
        Assert.Equal(1.0, verdict.Confidence);
        Assert.Null(verdict.ReasonCode);
        Assert.Equal(AnalysisCodes.InvisibleText, verdict.Diagnostic?.Code);
    }

    [Fact]
    public void TextoNormal_EhNativoComConfiancaMaxima()
    {
        var verdict = Evaluator.Evaluate(Input());

        Assert.Equal(EditCapability.Native, verdict.Capability);
        Assert.Equal(1.0, verdict.Confidence);
        Assert.Null(verdict.ReasonCode);
        Assert.Null(verdict.Diagnostic);
        Assert.False(verdict.IsNonEditable);
    }

    /// <summary>
    /// A ordem das regras e contrato: Type3 explica melhor que CID, e ambos
    /// explicam melhor que "texto vazio". Trocar a ordem muda o motivo lido.
    /// </summary>
    [Fact]
    public void Type3_TemPrioridadeSobreCidESemLetras()
    {
        var verdict = Evaluator.Evaluate(Input(
            isType3: true, isCid: true, hasToUnicode: false, hasLetters: false, hasText: false));

        Assert.Equal(AnalysisCodes.Type3Font, verdict.ReasonCode);
        Assert.Equal(EditCapability.Vector, verdict.Capability);
    }

    /// <summary>Todo veredito nao-editavel tem que trazer motivo legivel.</summary>
    [Fact]
    public void TodoVereditoNaoEditavel_TemMotivoLegivel()
    {
        var cases = new[]
        {
            Input(fontResolved: false),
            Input(isType3: true),
            Input(isCid: true, hasToUnicode: false),
            Input(hasLetters: false),
            Input(hasText: false, undecodable: true),
            Input(hasText: false),
        };

        foreach (var input in cases)
        {
            var verdict = Evaluator.Evaluate(input);
            Assert.True(verdict.IsNonEditable);
            Assert.False(
                string.IsNullOrWhiteSpace(verdict.Reason),
                $"Veredito {verdict.ReasonCode} veio sem motivo legivel.");
            Assert.False(
                string.IsNullOrWhiteSpace(verdict.ReasonCode),
                "Veredito nao-editavel veio sem codigo de motivo.");
        }
    }

    /// <summary>
    /// <c>hard-03</c> (fonte Type3): os glifos sao desenho. Tem que sair
    /// <b>nao editavel</b> com motivo legivel — e nao mostrar o nome de glifo
    /// como se fosse texto de verdade.
    /// </summary>
    [Fact]
    public void Hard03_Type3_NaoEditavelComMotivoLegivel()
    {
        var text = AnalysisTestSupport.TextContaining("hard-03-type3.pdf", "AB");

        Assert.Equal(EditCapability.Vector, text.EditCapability);
        Assert.Equal(AnalysisCodes.Type3Font, text.ConfidenceReason);
        Assert.False(string.IsNullOrWhiteSpace(text.EditCapabilityReason));
        Assert.Equal(0, text.Confidence);

        _output.WriteLine($"{text.Id} \"{text.OriginalText}\" -> {text.EditCapability}: {text.EditCapabilityReason}");
    }

    /// <summary>
    /// <c>hard-04</c> (CID <c>Identity-H</c> sem <c>/ToUnicode</c>): os bytes
    /// crus nao podem ser mostrados como texto.
    /// </summary>
    [Fact]
    public void Hard04_CidSemToUnicode_NaoEditavelComMotivoLegivel()
    {
        var page = AnalysisTestSupport.Analyze("hard-04-identity-h-sem-tounicode.pdf").Pages[0];

        var broken = page.TextObjects
            .Where(t => t.ConfidenceReason == AnalysisCodes.CidWithoutToUnicode)
            .ToList();

        Assert.NotEmpty(broken);

        foreach (var text in broken)
        {
            Assert.Equal(EditCapability.Unknown, text.EditCapability);
            Assert.Equal(0, text.Confidence);
            Assert.False(string.IsNullOrWhiteSpace(text.EditCapabilityReason));
            _output.WriteLine($"{text.Id} \"{text.OriginalText}\" -> {text.EditCapability}: {text.EditCapabilityReason}");
        }
    }

    /// <summary>
    /// Invariante que amarra confianca e capacidade no corpus inteiro: confianca
    /// maxima so com nivel editavel, e confianca zero sempre com nivel nao
    /// editavel e motivo. E o que impede o inspetor de dizer "editavel" onde a
    /// S11 vai recusar.
    /// </summary>
    [Fact]
    public void Corpus_Inteiro_ConfiancaECapacidadeSaoCoerentes()
    {
        var failures = new List<string>();
        var measured = 0;

        foreach (var path in AnalysisTestSupport.CorpusFiles)
        {
            var fileName = Path.GetFileName(path);
            var model = AnalysisTestSupport.Analyze(fileName);

            foreach (var page in model.Pages)
            {
                foreach (var text in page.TextObjects)
                {
                    measured++;
                    var nonEditable = text.EditCapability is EditCapability.Unknown or EditCapability.Vector;

                    if (nonEditable)
                    {
                        if (text.Confidence != 0)
                        {
                            failures.Add(string.Create(
                                CultureInfo.InvariantCulture,
                                $"{fileName} {text.Id}: {text.EditCapability} com confianca {text.Confidence:0.##}"));
                        }

                        if (string.IsNullOrWhiteSpace(text.ConfidenceReason)
                            || string.IsNullOrWhiteSpace(text.EditCapabilityReason))
                        {
                            failures.Add($"{fileName} {text.Id}: {text.EditCapability} sem motivo (codigo ou texto).");
                        }
                    }
                    else if (text.Confidence != 1.0)
                    {
                        failures.Add(string.Create(
                            CultureInfo.InvariantCulture,
                            $"{fileName} {text.Id}: {text.EditCapability} com confianca {text.Confidence:0.##} (esperado 1)"));
                    }
                }
            }
        }

        _output.WriteLine($"blocos medidos: {measured}");
        Assert.NotEqual(0, measured);
        Assert.Empty(failures);
    }

    /// <summary>Formatos do painel: <c>92%</c> e nao <c>92 %</c> (defeito da S08).</summary>
    [Fact]
    public void FormatoDaConfianca_NaoTemEspaco()
    {
        Assert.Equal("92%", NativeEditCapabilityEvaluator.DescribeConfidence(0.92));
        Assert.Equal("100%", NativeEditCapabilityEvaluator.DescribeConfidence(1.0));
        Assert.Equal("0%", NativeEditCapabilityEvaluator.DescribeConfidence(0));
    }

    private static EditCapabilityInput Input(
        bool fontResolved = true,
        bool isType3 = false,
        bool isCid = false,
        bool hasToUnicode = false,
        bool hasLetters = true,
        bool hasText = true,
        bool undecodable = false,
        int renderMode = 0) =>
        new(
            FontResolved: fontResolved,
            IsType3: isType3,
            IsCid: isCid,
            HasToUnicode: hasToUnicode,
            HasLetters: hasLetters,
            HasText: hasText,
            HadUndecodableCharacters: undecodable,
            RenderMode: renderMode,
            FontResourceName: "F1",
            BaseFont: "Helvetica",
            Encoding: "WinAnsiEncoding",
            Location: "p0/c0@0-10",
            PageIndex: 0);
}
