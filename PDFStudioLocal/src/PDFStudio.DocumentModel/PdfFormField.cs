using System.ComponentModel;

namespace PDFStudio.DocumentModel;

/// <summary>Tipo de campo interativo de formulário PDF (ISO 32000-1 §12.7).</summary>
public enum PdfFormFieldKind
{
    TextField = 0,
    CheckBox = 1,
    RadioButton = 2,
    ComboBox = 3,
    SignatureField = 4,
    PushButton = 5,
    Unknown = 6,
}

public sealed class PdfChoiceOption(string exportValue, string label)
{
    public string ExportValue { get; } = exportValue;
    public string Label { get; } = label;
}

public sealed record ChoiceCopyRule(string TargetName, bool UseExportValue)
{
    public string Answer(PdfChoiceOption option) => UseExportValue ? option.ExportValue : option.Label;
    public bool Fits(IReadOnlyList<PdfChoiceOption> options, int maxLength) =>
        maxLength <= 0 || options.All(option => Answer(option).Length <= maxLength);
}

public enum PdfFormActionKind
{
    None, FirstPage, PreviousPage, NextPage, LastPage, GoToPage, ResetForm, HideFields, ShowFields
}

public enum FieldLockAction { All, Include, Exclude }
public enum BarcodeSymbology { QRCode, PDF417, DataMatrix }
public sealed record BarcodePrintSettings(double Resolution, int ModuleDots, int RowRatio, int ErrorCorrection);

public sealed record SignatureFieldLock(FieldLockAction Action, IReadOnlyList<string> Names)
{
    public bool Locks(string name)
    {
        if (Action == FieldLockAction.All) return true;
        bool listed = Names.Any(entry => name == entry || name.StartsWith(entry + ".", StringComparison.Ordinal));
        return Action == FieldLockAction.Include ? listed : !listed;
    }

    public bool Matches(SignatureFieldLock? other) => other?.Action == Action && Names.SequenceEqual(other.Names);
}

/// <summary>Campo interativo AcroForm (<c>/Widget</c>) pertencente a uma página.</summary>
public sealed class PdfFormField : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? ClearTransientInputRequested;
    public void ClearTransientInput() => ClearTransientInputRequested?.Invoke(this, EventArgs.Empty);
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    public required int PageIndex { get; init; }

    public required string Name { get; set; }
    public bool HasGeneratedName { get; init; }
    public bool ExcludesValueFromExport => (OriginalFieldFlags & 4) != 0;
    public string? AlternateName { get; init; }
    public bool IsRequired { get; init; }

    public required PdfFormFieldKind Kind { get; init; }

    public required ModelBounds Bounds { get; set; }
    public string? PageTabOrder { get; init; }
    public int? StructureOrder { get; init; }
    public bool RightToLeftOrder { get; init; }

    public string OriginalValue { get; init; } = string.Empty;
    public BarcodeSymbology? Barcode { get; init; }
    public BarcodePrintSettings? BarcodePrint { get; init; }
    public IReadOnlyList<string> BarcodeSources { get; init; } = [];
    private PdfFormField[]? _barcodeInputs;
    public void BindBarcodeInputs(IReadOnlyDictionary<string, PdfFormField> inputs)
    {
        if (Barcode == null || BarcodeSources.Count == 0 || IsSignatureLocked ||
            BarcodeSources.Any(name => !inputs.ContainsKey(name))) return;
        _barcodeInputs = BarcodeSources.Select(name => inputs[name]).ToArray();
    }

    public bool OriginalChecked { get; init; }

    public string Value
    {
        get => _barcodeInputs == null ? field : string.Join("\t", _barcodeInputs.Select(source => source.Value));
        set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(Value)));
        }
    } = string.Empty;

    public bool IsChecked
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(IsChecked)));
        }
    }

    public IReadOnlyList<PdfChoiceOption> Choices { get; init; } = [];
    public IReadOnlyList<string> Options
    {
        get => Choices.Select(option => option.Label).ToArray();
        init
        {
            if (Choices.Count == 0) Choices = value.Select(label => new PdfChoiceOption(label, label)).ToArray();
        }
    }
    public IReadOnlyList<int> OriginalChoiceIndices { get; init; } = [];
    public IReadOnlyList<int> ChoiceIndices
    {
        get;
        set
        {
            if (field.SequenceEqual(value)) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(ChoiceIndices)));
        }
    } = [];
    public bool IsChoice => Kind == PdfFormFieldKind.ComboBox;
    public bool IsDropDown { get; init; }
    public bool IsEditableChoice { get; init; }
    public bool AllowsMultiple { get; init; }
    public int TopChoiceIndex { get; init; }
    public bool IsSingleList => IsChoice && !IsDropDown && !AllowsMultiple;
    public ChoiceCopyRule? OriginalChoiceCopy { get; init; }
    public ChoiceCopyRule? ChoiceCopy { get; set; }
    public bool HasOtherSelectionAction { get; init; }
    public bool CanConfigureChoiceCopy => IsChoice && !AllowsMultiple && !IsEditableChoice && CanChangeWidget && !IsReadOnly && !HasOtherSelectionAction;

    public bool IsReadOnly { get; set; }
    public bool IsSigned { get; init; }
    public bool IsSignatureField => Kind == PdfFormFieldKind.SignatureField;
    public bool IsSignatureLocked { get; set; }
    public IReadOnlyList<SignatureFieldLock> AppliedSignatureLocks { get; init; } = [];
    public string SignatureLockSummary => string.Join(Environment.NewLine, AppliedSignatureLocks.Select(rule => rule.Action switch
    {
        FieldLockAction.All => "A assinatura bloqueou todos os campos.",
        FieldLockAction.Include when rule.Names.Count == 0 => "A assinatura manteve as permissões dos campos.",
        FieldLockAction.Include => "A assinatura bloqueou " + string.Join(", ", rule.Names) + ".",
        _ when rule.Names.Count == 0 => "A assinatura bloqueou todos os campos.",
        _ => "A assinatura bloqueou todos os campos exceto " + string.Join(", ", rule.Names) + "."
    }));
    public bool CanChangeWidget => !IsFlattened && !IsSigned && !IsSignatureLocked;
    public bool UnsupportedSignatureLock { get; init; }
    public SignatureFieldLock? OriginalSignatureLock { get; init; }
    public SignatureFieldLock? SignatureLock { get; set; }
    public bool CanConfigureSignatureLock => Kind == PdfFormFieldKind.SignatureField && CanChangeWidget && !IsReadOnly && !UnsupportedSignatureLock;
    public bool IsPassword { get; init; }
    public string? DatePattern { get; init; }
    public bool IsDate => DatePattern is not null;
    public bool IsMultiline { get; init; }
    public bool IsRichText => Kind == PdfFormFieldKind.TextField && !IsPassword && (OriginalFieldFlags & (1 << 25)) != 0;
    public string DefaultRichStyle { get; init; } = "";
    public string? OriginalRichValue { get; init; }
    public string? RichValue { get; set; }
    public bool IsComb { get; init; }
    public int MaxLength { get; init; }
    public int TextAlignment { get; init; }
    public double TextSize { get; init; } = 11;
    public string TextFont { get; init; } = "Helvetica";
    public FontInfo? SourceFont { get; init; }
    public ModelColor TextColor { get; init; } = ModelColor.Black;
    public ModelColor? BackgroundColor { get; init; }
    public ModelColor? BorderColor { get; init; }
    public double BorderWidth { get; init; } = 1;
    public int AppearanceRotation { get; set; }
    public bool IsVisibleOnPage { get; init; } = true;
    public string OnState { get; init; } = "Yes";
    public bool HasStateAppearances { get; init; }
    public bool RadiosInUnison { get; init; }
    public int OriginalFieldFlags { get; init; }
    public bool NoToggleToOff { get; init; }
    public bool IsToggle => Kind is PdfFormFieldKind.CheckBox or PdfFormFieldKind.RadioButton;
    public bool AcceptsText => Kind == PdfFormFieldKind.TextField && !IsPassword || IsEditableChoice;
    public bool AllowsSpelling => AcceptsText && (OriginalFieldFlags & (1 << 22)) == 0;
    public string DisplayName => Kind == PdfFormFieldKind.RadioButton ? $"{Name} · {OnState}" : Name;
    public string AccessibleName => string.IsNullOrWhiteSpace(AlternateName) ? DisplayName :
        Kind == PdfFormFieldKind.RadioButton ? $"{AlternateName} · {OnState}" : AlternateName;
    public PdfFormActionKind ButtonAction { get; init; }
    public IReadOnlyList<string> VisibilityTargets { get; init; } = [];
    public IReadOnlyList<string>? ResetFieldNames { get; init; }
    public bool ExcludeResetFields { get; init; }
    public IReadOnlyList<string> DefaultValues { get; init; } = [];
    public int DestinationPageIndex { get; init; } = -1;
    public string? ButtonCaption { get; init; }
    public bool IsActionButton => Kind == PdfFormFieldKind.PushButton && ButtonAction != PdfFormActionKind.None;
    public string ButtonLabel => string.IsNullOrEmpty(ButtonCaption) ? Name : ButtonCaption;
    public bool CanFill => !IsReadOnly && !IsFlattened && (IsToggle || AcceptsText || IsChoice || IsPassword || IsActionButton);

    /// <summary>Quando verdadeiro, o campo foi achatado no conteúdo estático da página.</summary>
    public bool IsFlattened
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(CanFill)));
            PropertyChanged?.Invoke(this, new(nameof(CanChangeWidget)));
            PropertyChanged?.Invoke(this, new(nameof(CanConfigureSignatureLock)));
            PropertyChanged?.Invoke(this, new(nameof(CanConfigureChoiceCopy)));
        }
    }

    /// <summary>Número do objeto indireto do <c>/Widget</c> existente, ou 0 quando criado na sessão.</summary>
    public int WidgetObjectNumber { get; init; }

    /// <summary>Objeto pai da árvore <c>/AcroForm /Fields</c> quando separado do widget, ou 0 se mesclado.</summary>
    public int ParentFieldObjectNumber { get; init; }

    public bool IsNew => WidgetObjectNumber <= 0;

    public bool IsModified =>
        IsNew || IsFlattened || SignatureLock != OriginalSignatureLock || ChoiceCopy != OriginalChoiceCopy || HasModifiedAnswer;

    public bool HasModifiedAnswer => Value != OriginalValue || RichValue != OriginalRichValue || IsChecked != OriginalChecked || !ChoiceIndices.SequenceEqual(OriginalChoiceIndices);
}
