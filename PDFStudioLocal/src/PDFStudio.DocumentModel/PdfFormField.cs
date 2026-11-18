namespace PDFStudio.DocumentModel;

/// <summary>Tipo de campo interativo de formulário PDF (ISO 32000-1 §12.7).</summary>
public enum PdfFormFieldKind
{
    TextField = 0,
    CheckBox = 1,
    RadioButton = 2,
    ComboBox = 3,
    SignatureField = 4,
}

/// <summary>Campo interativo AcroForm (<c>/Widget</c>) pertencente a uma página.</summary>
public sealed class PdfFormField
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    public required int PageIndex { get; init; }

    public required string Name { get; set; }

    public required PdfFormFieldKind Kind { get; init; }

    public required ModelBounds Bounds { get; set; }

    public string OriginalValue { get; init; } = string.Empty;

    public bool OriginalChecked { get; init; }

    public string Value { get; set; } = string.Empty;

    public bool IsChecked { get; set; }

    public IReadOnlyList<string> Options { get; init; } = [];

    public bool IsReadOnly { get; set; }

    /// <summary>Quando verdadeiro, o campo foi achatado no conteúdo estático da página.</summary>
    public bool IsFlattened { get; set; }

    /// <summary>Número do objeto indireto do <c>/Widget</c> existente, ou 0 quando criado na sessão.</summary>
    public int WidgetObjectNumber { get; init; }

    /// <summary>Objeto pai da árvore <c>/AcroForm /Fields</c> quando separado do widget, ou 0 se mesclado.</summary>
    public int ParentFieldObjectNumber { get; init; }

    public bool IsNew => WidgetObjectNumber <= 0;

    public bool IsModified =>
        IsNew || IsFlattened || !string.Equals(Value, OriginalValue, StringComparison.Ordinal) || IsChecked != OriginalChecked;
}
