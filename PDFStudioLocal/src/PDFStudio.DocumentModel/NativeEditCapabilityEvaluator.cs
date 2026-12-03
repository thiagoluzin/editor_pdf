using System.Globalization;

namespace PDFStudio.DocumentModel;

/// <summary>
/// Implementacao unica da regra de editabilidade: o que a S07 mediu, o que a
/// S09 mostra e o que a S11 vai consultar antes de tentar editar.
/// </summary>
/// <remarks>
/// <para>
/// <b>A ordem importa.</b> O primeiro problema encontrado e o que explica o
/// objeto: uma fonte Type3 explica melhor do que "bytes nao decodificaveis", e
/// CID sem <c>/ToUnicode</c> explica melhor do que "texto vazio". Trocar a ordem
/// muda o motivo que o usuario le.
/// </para>
/// <para>
/// Extraida de <c>PdfAnalyzer.Classify</c> na S09 <b>sem mudar comportamento</b>
/// (mesmos codigos, mesmas mensagens, mesmos niveis): os testes de armadilha da
/// S07 e os 4 goldens passam sem alteracao.
/// </para>
/// </remarks>
public sealed class NativeEditCapabilityEvaluator : IEditCapabilityEvaluator
{
    /// <summary>Instancia unica — a regra e sem estado.</summary>
    public static NativeEditCapabilityEvaluator Instance { get; } = new();

    /// <inheritdoc />
    public EditCapabilityVerdict Evaluate(EditCapabilityInput input)
    {
        if (!input.FontResolved)
        {
            return Verdict(
                EditCapability.Unknown,
                0,
                AnalysisCodes.FontNotResolved,
                $"O recurso de fonte /{input.FontResourceName} nao existe nos recursos do escopo do texto.",
                DiagnosticSeverity.Warning,
                AnalysisCodes.FontNotResolved,
                $"O recurso de fonte /{input.FontResourceName} nao existe nos recursos do escopo do texto.",
                input);
        }

        if (input.IsType3)
        {
            // Glifos desenhados por procedimento: nao ha CMap para reescrever.
            return Verdict(
                EditCapability.Vector,
                0,
                AnalysisCodes.Type3Font,
                "Fonte Type3: os glifos sao desenho, nao ha texto editavel para reescrever.",
                DiagnosticSeverity.Info,
                AnalysisCodes.Type3Font,
                $"Texto com fonte Type3 /{input.FontResourceName}: os glifos sao desenho, nao ha texto editavel.",
                input,
                input.BaseFont);
        }

        if (input.IsCid && !input.HasToUnicode && !input.HasRecoveredText)
        {
            // Sem /ToUnicode o PdfPig devolve os codigos CID crus ("\x01\x02...").
            // Isso nao e texto: mostrar na tela faria a UI exibir lixo e a S11
            // gravar lixo.
            return Verdict(
                EditCapability.Unknown,
                0,
                AnalysisCodes.CidWithoutToUnicode,
                $"Fonte CID ({input.Encoding}) sem /ToUnicode: os bytes nao podem ser lidos como texto.",
                DiagnosticSeverity.Warning,
                AnalysisCodes.CidWithoutToUnicode,
                $"Fonte CID /{input.FontResourceName} ({input.Encoding}) sem /ToUnicode: o texto nao pode ser lido.",
                input,
                input.BaseFont);
        }

        if (!input.HasLetters)
        {
            return Verdict(
                EditCapability.Unknown,
                0,
                AnalysisCodes.TextWithoutLetters,
                "Operador de texto sem letras extraidas: o bloco ficou sem texto e sem caixa.",
                DiagnosticSeverity.Warning,
                AnalysisCodes.TextWithoutLetters,
                "Operador de texto sem letras extraidas; o bloco ficou sem texto e sem caixa.",
                input);
        }

        if (!input.HasText && input.HadUndecodableCharacters)
        {
            return Verdict(
                EditCapability.Unknown,
                0,
                AnalysisCodes.UndecodableText,
                "Os bytes do operador nao formam texto legivel (so caracteres de controle).",
                DiagnosticSeverity.Warning,
                AnalysisCodes.UndecodableText,
                "Os bytes do operador nao formam texto legivel (so caracteres de controle).",
                input);
        }

        if (!input.HasText)
        {
            // Sem diagnostico: e o caso normal de um operador so de espacamento.
            return new EditCapabilityVerdict(
                EditCapability.Unknown,
                0,
                AnalysisCodes.EmptyText,
                "O operador nao produz texto (so espacamento).",
                null);
        }

        var invisible = input.RenderMode is (int)TextRenderMode.Invisible
            or (int)TextRenderMode.InvisibleAndClip;

        if (invisible)
        {
            // Texto real, porem invisivel (camada OCR, texto fantasma). Nao e
            // motivo para baixar a confianca — e motivo para a UI nao desenhar
            // a caixa como se fosse texto visivel.
            return Verdict(
                EditCapability.Native,
                1.0,
                null,
                "Texto invisivel (camada OCR ou texto fantasma): existe no arquivo mas nao aparece na pagina.",
                DiagnosticSeverity.Info,
                AnalysisCodes.InvisibleText,
                $"Texto invisivel (Tr {input.RenderMode}); existe no arquivo mas nao aparece na pagina.",
                input);
        }

        return new EditCapabilityVerdict(
            EditCapability.Native,
            1.0,
            null,
            "Texto decodificado, fonte resolvida: edicao nativa.",
            null);
    }

    private static EditCapabilityVerdict Verdict(
        EditCapability capability,
        double confidence,
        string? reasonCode,
        string reason,
        DiagnosticSeverity severity,
        string code,
        string message,
        EditCapabilityInput input,
        string? context = null) =>
        new(
            capability,
            confidence,
            reasonCode,
            reason,
            new AnalysisDiagnostic(
                severity,
                code,
                message,
                input.PageIndex,
                context ?? input.Location));

    /// <summary>
    /// Texto legivel do nivel de edicao, para o painel de propriedades.
    /// </summary>
    public static string DescribeCapability(EditCapability capability) => capability switch
    {
        EditCapability.Native => "Nativo",
        EditCapability.Reflow => "Reflow",
        EditCapability.Rebuilt => "Reconstruido",
        EditCapability.Ocr => "OCR",
        EditCapability.Vector => "Vetorial (nao editavel)",
        _ => "Desconhecido (nao editavel)",
    };

    /// <summary>
    /// Texto legivel da confianca, no formato que o DoD pede (sem o espaco que a
    /// cultura invariante insere: <c>92%</c>, nao <c>92 %</c>).
    /// </summary>
    public static string DescribeConfidence(double confidence) =>
        string.Create(CultureInfo.InvariantCulture, $"{confidence * 100:0}%");
}
