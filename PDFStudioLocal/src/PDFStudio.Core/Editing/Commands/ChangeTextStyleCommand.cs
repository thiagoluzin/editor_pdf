using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing.Commands;

/// <summary>
/// Troca fonte, tamanho e/ou cor de preenchimento de um bloco existente (S11b).
/// </summary>
/// <remarks>
/// <para>
/// <b>Muda o modelo, nao o PDF.</b> O comando escreve os campos correntes de
/// estilo no <see cref="TextObject"/> (<c>CurrentFontFamily</c>,
/// <c>CurrentFontSize</c>, <c>CurrentFillColor</c>). O PDF so muda no
/// "Salvar", quando o <see cref="EditPlanBuilder"/> recomputa o plano a partir do
/// modelo — a mesma divisao que a S10/S11/S12 ja usam para o texto.
/// </para>
/// <para>
/// <b>A validacao acontece no construtor.</b> Um comando que o motor recusa
/// <b>nao existe</b>: lancar no construtor e melhor que aplicar metade do estilo
/// e deixar o bloco com fonte nova e cor velha. A interface chama o motor antes,
/// mostra o motivo ao usuario, e so entao cria o comando.
/// </para>
/// <para>
/// <b>Memento dos quatro campos.</b> <c>Undo</c> devolve o estado exato de antes,
/// incluindo o caso em que o campo era <c>null</c> ("igual ao original") — por
/// isso o memento guarda <c>double?</c> e <c>ModelColor?</c>, e nao valores ja
/// resolvidos.
/// </para>
/// </remarks>
public sealed class ChangeTextStyleCommand : ICommand
{
    private readonly TextObject _target;
    private readonly TextStyleRequest _style;
    private readonly double? _originalSize;
    private readonly ModelColor? _originalColor;
    private readonly PdfDeviceColorSpace? _originalSpace;
    private readonly string? _originalFamily;
    private readonly string? _originalFilePath;
    private readonly DateTimeOffset _timestampUtc;

    /// <summary>
    /// Constroi o comando, <b>validando antes</b> que o motor consegue aplicar a
    /// troca de estilo.
    /// </summary>
    /// <param name="target">Bloco a reestilizar (referencia viva).</param>
    /// <param name="style">Estilo pedido; campo nulo significa "nao mexer".</param>
    /// <param name="engine">Motor que decide se a troca e aplicavel.</param>
    /// <param name="obstacles">
    /// Caixas dos vizinhos, para o motor recusar solucoes que invadam alguem.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// O motor recusou a troca (licenca, glifo ausente, nao cabe). A mensagem e o
    /// motivo legivel, o mesmo que a interface deve mostrar.
    /// </exception>
    public ChangeTextStyleCommand(
        TextObject target,
        TextStyleRequest style,
        ITextEngine engine,
        IReadOnlyList<ModelBounds>? obstacles = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(style);
        ArgumentNullException.ThrowIfNull(engine);

        if (style.IsEmpty)
        {
            throw new InvalidOperationException("Nada a mudar: o estilo pedido esta vazio.");
        }

        var plan = engine.EditWithStyle(target, target.CurrentText, style, obstacles);
        if (!plan.CanApply)
        {
            throw new InvalidOperationException(
                plan.Warning ?? "O motor recusou a troca de estilo sem informar o motivo.");
        }

        _target = target;
        _originalHeight = target.BoundingBox.Height;
        _style = style;
        Plan = plan;
        _originalSize = target.CurrentFontSize;
        _originalColor = target.CurrentFillColor;
        _originalSpace = target.CurrentColorSpace;
        _originalFamily = target.CurrentFontFamily;
        _originalFilePath = target.CurrentFontFilePath;
        _timestampUtc = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Plano validado no momento da construcao — o que a interface usa para
    /// mostrar o aviso (corpo reduzido, fonte embutida, reflow) antes de aplicar.
    /// </summary>
    /// <remarks>
    /// <b>Nao e o plano que vai para o arquivo.</b> A gravacao recomputa a partir
    /// do modelo (<see cref="EditPlanBuilder"/>), porque o
    /// <c>OperatorRange</c> muda a cada save. Este aqui serve para decidir e para
    /// avisar.
    /// </remarks>
    public TextEditPlan Plan { get; }
    private readonly double _originalHeight;

    /// <summary>Aviso nao bloqueante do plano (fonte embutida, corpo alterado, reflow).</summary>
    public string? Warning => Plan.Warning;

    public string Description => Describe(_style);

    public void Execute()
    {
        if (_target.IsInserted && Plan.Insertion is { } block && block.BlockHeightPt > _originalHeight)
            _target.BoundingBox = _target.BoundingBox.WithHeightFromTop(block.BlockHeightPt);
        if (!string.IsNullOrEmpty(_style.FontFamily))
        {
            _target.CurrentFontFamily = _style.FontFamily;
            _target.CurrentFontFilePath = _style.FontFilePath;
        }

        if (_style.FontSizePt is { } size)
        {
            _target.CurrentFontSize = size;
        }

        if (_style.FillColor is { } color)
        {
            _target.CurrentFillColor = color;
            _target.CurrentColorSpace = _style.ColorSpace;
        }
    }

    public void Undo()
    {
        if (_target.IsInserted && Plan.Insertion is { } block && block.BlockHeightPt > _originalHeight)
            _target.BoundingBox = _target.BoundingBox.WithHeightFromTop(_originalHeight);
        _target.CurrentFontSize = _originalSize;
        _target.CurrentFillColor = _originalColor;
        _target.CurrentColorSpace = _originalSpace;
        _target.CurrentFontFamily = _originalFamily;
        _target.CurrentFontFilePath = _originalFilePath;
    }

    /// <summary>Nao coalesce: cada troca de estilo e discreta e o usuario quer desfazer uma por vez.</summary>
    public bool TryCoalesce(ICommand previous) => false;

    public CommandRecord Serialize() => new(
        CommandRecordConstants.CurrentVersion,
        _timestampUtc.ToString("o"),
        typeof(ChangeTextStyleCommand).FullName!,
        _target.Id,
        System.Text.Json.JsonSerializer.Serialize(
            new Payload(
                _target.Id, _style, _originalFamily, _originalFilePath, _originalSize, _originalColor, _originalSpace),
            CommandJson.Options));

    private static string Describe(TextStyleRequest style)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrEmpty(style.FontFamily))
        {
            parts.Add($"fonte {style.FontFamily}");
        }

        if (style.FontSizePt is { } size)
        {
            parts.Add($"corpo {size:0.##} pt");
        }

        if (style.FillColor is { } color)
        {
            parts.Add($"cor {color}");
        }

        return parts.Count == 0 ? "Estilo" : "Estilo: " + string.Join(", ", parts);
    }

    private sealed record Payload(
        string ObjectId,
        TextStyleRequest Style,
        string? OriginalFamily,
        string? OriginalFilePath,
        double? OriginalSize,
        ModelColor? OriginalColor, PdfDeviceColorSpace? OriginalSpace);
}
