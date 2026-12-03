using System.Globalization;

namespace PDFStudio.DocumentModel;

/// <summary>
/// Os campos que o painel de propriedades (S09) mostra de um
/// <see cref="TextObject"/>, ja em texto pronto.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que isto existe fora da UI.</b> O projeto de teste de unidade nao
/// referencia WPF (o <c>PDFStudio.UI</c> e <c>net10.0-windows</c> e os testes sao
/// <c>net10.0</c>). Se a projecao morasse no code-behind ou no XAML, as regras
/// das armadilhas nº 10 e nº 11 — que sao as que mais enganam — ficariam sem
/// teste. Aqui elas sao uma funcao pura de <see cref="TextObject"/>.
/// </para>
/// <para>
/// <b>Nao recalcula nada.</b> <see cref="Capability"/> e
/// <see cref="Reason"/> vem do objeto, produzidos pelo
/// <c>IEditCapabilityEvaluator</c> unico (armadilha nº 8). O inspetor <b>le</b>.
/// </para>
/// </remarks>
public readonly record struct TextObjectDescription
{
    /// <summary>Texto do objeto como esta no arquivo.</summary>
    public required string Text { get; init; }

    /// <summary>Fonte: nome do recurso e <c>/BaseFont</c>.</summary>
    public required string FontName { get; init; }

    /// <summary>Estado de embutimento em texto (armadilha nº 11).</summary>
    public required string FontEmbedding { get; init; }

    /// <summary>Tamanho efetivo em pontos.</summary>
    public required string FontSize { get; init; }

    /// <summary>Encoding efetivo.</summary>
    public required string Encoding { get; init; }

    /// <summary>
    /// Cor de preenchimento: hexadecimal, ou <see cref="UnresolvedColorText"/>
    /// quando nao ha representacao RGB (armadilha nº 10).
    /// </summary>
    public required string Color { get; init; }

    /// <summary>Operador de cor original do content stream, quando conhecido.</summary>
    public required string ColorOperator { get; init; }
    public string? ColorSpace { get; init; }

    /// <summary>Verdadeiro quando a cor nao pode ser expressa em RGB.</summary>
    public required bool IsColorUnresolved { get; init; }

    /// <summary>Nivel de edicao previsto, em texto.</summary>
    public required string Capability { get; init; }

    /// <summary>Motivo legivel quando o objeto nao e editavel nativamente.</summary>
    public required string Reason { get; init; }

    /// <summary>Confianca formatada (<c>92%</c>).</summary>
    public required string Confidence { get; init; }

    /// <summary>Verdadeiro quando a edicao nativa provavelmente vai recusar.</summary>
    public required bool IsNonEditable { get; init; }

    /// <summary>Avisos adicionais (texto invisivel, cor nao resolvida, ...).</summary>
    public required string Notes { get; init; }

    /// <summary>Texto que o painel mostra quando nao ha cor RGB.</summary>
    public const string UnresolvedColorText = "cor nao resolvida";

    /// <summary>Texto do painel quando nao ha objeto selecionado.</summary>
    public const string NoSelectionText = "Nenhum objeto selecionado";

    /// <summary>Projeta um objeto de texto nos campos do painel.</summary>
    public static TextObjectDescription From(TextObject text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var notes = new List<string>(2);

        if (text.IsInvisible)
        {
            notes.Add("Texto invisivel no arquivo (Tr 3/Tr 7).");
        }

        bool unresolved = text.FillColorUnresolved && text.CurrentFillColor is null;
        if (unresolved)
        {
            notes.Add("Cor nao resolvida: nao ha RGB para este preenchimento.");
        }

        if (text.OriginalText.Length == 0)
        {
            notes.Add("Operador sem texto extraido.");
        }

        return new TextObjectDescription
        {
            Text = text.CurrentText.Length == 0 ? "(sem texto)" : text.CurrentText,
            FontName = text.CurrentFontFamily ?? (text.Font is null
                ? "(fonte nao resolvida)"
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $"{text.Font.BaseFont} (/{text.Font.ResourceName}, {text.Font.Subtype})")),
            FontEmbedding = text.CurrentFontFilePath is { Length: > 0 } ? "Incorporação ao salvar" : text.Font is null
                ? FontEmbeddingStateText.Describe(FontEmbeddingState.Unknown)
                : FontEmbeddingStateText.Describe(text.Font.EmbeddingState),
            FontSize = string.Create(CultureInfo.InvariantCulture, $"{text.CurrentFontSize ?? text.FontSize:0.##} pt"),
            Encoding = text.Encoding.Length == 0 ? "(sem /Encoding)" : text.Encoding,
            Color = unresolved ? UnresolvedColorText : (text.CurrentFillColor ?? text.FillColor).ToString(),
            ColorSpace = text.EffectiveColorSpace ?? "Não identificado",
            ColorOperator = text.FillColorOperator ?? "(operador desconhecido)",
            IsColorUnresolved = unresolved,
            Capability = NativeEditCapabilityEvaluator.DescribeCapability(text.EditCapability),
            Reason = text.EditCapabilityReason ?? string.Empty,
            Confidence = NativeEditCapabilityEvaluator.DescribeConfidence(text.Confidence),
            IsNonEditable = !text.IsNativelyEditable,
            Notes = string.Join(' ', notes),
        };
    }

    /// <summary>Descricao vazia, para quando nao ha selecao.</summary>
    public static TextObjectDescription None => new()
    {
        Text = NoSelectionText,
        FontName = string.Empty,
        FontEmbedding = string.Empty,
        FontSize = string.Empty,
        Encoding = string.Empty,
        Color = string.Empty,
        ColorOperator = string.Empty,
        IsColorUnresolved = false,
        Capability = string.Empty,
        Reason = string.Empty,
        Confidence = string.Empty,
        IsNonEditable = false,
        Notes = string.Empty,
    };
}
