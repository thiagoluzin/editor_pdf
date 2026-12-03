using System.Globalization;
using System.Text.Json;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Forms;

public sealed class SetChoiceCopyCommand(IReadOnlyList<PdfFormField> widgets, ChoiceCopyRule? rule) : ICommand
{
    private readonly (PdfFormField Field, ChoiceCopyRule? Before)[] _fields = widgets.Select(f => (f,f.ChoiceCopy)).ToArray();
    private readonly DateTimeOffset _time = DateTimeOffset.UtcNow;
    public string Description => "Configurar mudança de seleção";
    public void Execute() { foreach (var item in _fields) item.Field.ChoiceCopy = rule; }
    public void Undo() { foreach (var item in _fields) item.Field.ChoiceCopy = item.Before; }
    public bool TryCoalesce(ICommand previous) => false;
    public CommandRecord Serialize() => new(CommandRecordConstants.CurrentVersion, _time.ToString("o", CultureInfo.InvariantCulture),
        typeof(SetChoiceCopyCommand).FullName!, _fields[0].Field.Id, JsonSerializer.Serialize(rule, CommandJson.Options));
}

public sealed class SelectAndCopyAnswerCommand(UpdateFormFieldCommand selection, UpdateFormFieldCommand copy) : ICommand
{
    public string Description => "Selecionar opção e preencher campo vinculado";
    public void Execute() { selection.Execute(); copy.Execute(); }
    public void Undo() { copy.Undo(); selection.Undo(); }
    public bool TryCoalesce(ICommand previous) => false;
    public CommandRecord Serialize() => selection.Serialize() with { Type = typeof(SelectAndCopyAnswerCommand).FullName!,
        Payload = JsonSerializer.Serialize(new[] { selection.Serialize(), copy.Serialize() }, CommandJson.Options) };
}

public sealed class SetSignatureFieldLockCommand(IReadOnlyList<PdfFormField> widgets, SignatureFieldLock? rule) : ICommand
{
    private readonly (PdfFormField Field, SignatureFieldLock? Before)[] _fields = widgets.Select(f => (f, f.SignatureLock)).ToArray();
    private readonly DateTimeOffset _time = DateTimeOffset.UtcNow;
    public string Description => "Configurar bloqueio após a assinatura";
    public void Execute() { foreach (var item in _fields) item.Field.SignatureLock = rule; }
    public void Undo() { foreach (var item in _fields) item.Field.SignatureLock = item.Before; }
    public bool TryCoalesce(ICommand previous) => false;
    public CommandRecord Serialize() => new(CommandRecordConstants.CurrentVersion, _time.ToString("o", CultureInfo.InvariantCulture),
        typeof(SetSignatureFieldLockCommand).FullName!, _fields[0].Field.Id, JsonSerializer.Serialize(rule, CommandJson.Options));
}

/// <summary>Adiciona um campo interativo AcroForm à página com Undo/Redo.</summary>
public sealed class AddFormFieldCommand : ICommand
{
    private readonly PageModel _page;
    private readonly PdfFormField _field;
    private readonly DateTimeOffset _timestamp = DateTimeOffset.UtcNow;

    public AddFormFieldCommand(PageModel page, PdfFormField field)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(field);
        _page = page;
        _field = field;
    }

    public string Description => $"Criar campo '{_field.Name}'";

    public void Execute()
    {
        if (!_page.FormFields.Contains(_field))
        {
            _page.FormFields.Add(_field);
        }
    }

    public void Undo() => _page.FormFields.Remove(_field);

    public bool TryCoalesce(ICommand previous) => false;

    public CommandRecord Serialize() => new(
        CommandRecordConstants.CurrentVersion,
        _timestamp.ToString("o", CultureInfo.InvariantCulture),
        typeof(AddFormFieldCommand).FullName!,
        _field.Id,
        JsonSerializer.Serialize(new { _page.PageIndex, _field.Name, _field.Kind }, CommandJson.Options));
}

/// <summary>Adiciona um lote de campos detectados pelo <c>Prepare Form</c> em 1 passo de Undo.</summary>
public sealed class AddFormFieldsBatchCommand : ICommand
{
    private readonly IReadOnlyList<(PageModel Page, PdfFormField Field)> _entries;
    private readonly DateTimeOffset _timestamp = DateTimeOffset.UtcNow;

    public AddFormFieldsBatchCommand(IReadOnlyList<(PageModel Page, PdfFormField Field)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _entries = entries;
    }

    public string Description => $"Preparar formulário ({_entries.Count} campo(s))";

    public void Execute()
    {
        foreach (var (page, field) in _entries)
        {
            if (!page.FormFields.Contains(field))
            {
                page.FormFields.Add(field);
            }
        }
    }

    public void Undo()
    {
        for (var i = _entries.Count - 1; i >= 0; i--)
        {
            _entries[i].Page.FormFields.Remove(_entries[i].Field);
        }
    }

    public bool TryCoalesce(ICommand previous) => false;

    public CommandRecord Serialize() => new(
        CommandRecordConstants.CurrentVersion,
        _timestamp.ToString("o", CultureInfo.InvariantCulture),
        typeof(AddFormFieldsBatchCommand).FullName!,
        $"prepare:{_entries.Count}",
        JsonSerializer.Serialize(new { Count = _entries.Count }, CommandJson.Options));
}

/// <summary>Preenche ou marca/desmarca um campo de formulário existente com Undo/Redo.</summary>
public sealed class UpdateFormFieldCommand : ICommand
{
    private readonly PdfFormField _field;
    private readonly (PdfFormField Field, string Value, bool Checked, IReadOnlyList<int> ChoiceIndices, string? Rich)[] _before;
    private string _newValue;
    private string? _rich;
    private readonly bool _newChecked;
    private readonly bool _typing;
    private readonly IReadOnlyList<int> _choiceIndices;
    private DateTimeOffset _timestamp = DateTimeOffset.UtcNow;

    public UpdateFormFieldCommand(PdfFormField field, string newValue, bool newChecked,
        IReadOnlyList<PdfFormField>? relatedWidgets = null, bool typing = false, IReadOnlyList<int>? choiceIndices = null, string? rich = null)
    {
        ArgumentNullException.ThrowIfNull(field);
        _field = field;
        _before = (relatedWidgets ?? [field]).Append(field).Distinct().Select(f => (f, f.Value, f.IsChecked, f.ChoiceIndices, f.RichValue)).ToArray();
        _choiceIndices = choiceIndices?.ToArray() ?? [];
        _newValue = field.IsToggle ? (newChecked ? field.OnState : "Off") : newValue ?? string.Empty;
        _newChecked = field.IsToggle && newChecked;
        if (field.IsRichText) _rich = rich ?? RichFieldText.ReplaceText(field.RichValue, field.Value, _newValue, field.DefaultRichStyle);
        _typing = typing && field.Kind == PdfFormFieldKind.TextField;
    }

    public string Description => $"Preencher campo '{_field.Name}'";

    public void Execute()
    {
        foreach (var (widget, _, _, _, _) in _before)
        {
            if (widget.IsChoice) widget.ChoiceIndices = _choiceIndices;
            widget.Value = _newValue;
            if (widget.IsRichText) widget.RichValue = _rich;
            widget.IsChecked = _newChecked && (widget == _field ||
                ((_field.Kind == PdfFormFieldKind.CheckBox || _field.RadiosInUnison) && widget.OnState == _newValue));
        }
    }

    public void Undo()
    {
        foreach (var (widget, value, wasChecked, indices, rich) in _before)
        {
            if (widget.IsChoice) widget.ChoiceIndices = indices;
            widget.Value = value;
            if (widget.IsRichText) widget.RichValue = rich;
            widget.IsChecked = wasChecked;
        }
    }

    public bool TryCoalesce(ICommand previous)
    {
        if (!_typing || previous is not UpdateFormFieldCommand prior || !prior._typing ||
            prior._field != _field || (_timestamp - prior._timestamp).TotalMilliseconds is < 0 or > 800)
            return false;
        prior._newValue = _newValue;
        prior._rich = _rich;
        prior._timestamp = _timestamp;
        return true;
    }

    public CommandRecord Serialize() => new(
        CommandRecordConstants.CurrentVersion,
        _timestamp.ToString("o", CultureInfo.InvariantCulture),
        typeof(UpdateFormFieldCommand).FullName!,
        _field.Id,
        JsonSerializer.Serialize(new { _field.Name, _newValue, _newChecked, _choiceIndices }, CommandJson.Options));
}

public sealed class ResetFormFieldsCommand : ICommand
{
    private sealed record State(string Value, bool Checked, IReadOnlyList<int> Indices, string? Rich)
    {
        public void Apply(PdfFormField field)
        {
            field.Value = Value;
            if (field.IsRichText) field.RichValue = Rich;
            field.IsChecked = Checked;
            if (field.IsChoice) field.ChoiceIndices = Indices;
        }
    }

    private readonly List<(PdfFormField Field, State Before, State After)> _changes = [];
    private readonly DateTimeOffset _timestamp = DateTimeOffset.UtcNow;
    public bool HasChanges => _changes.Count > 0;
    public string Description => "Restaurar valores do formulário";

    public ResetFormFieldsCommand(IEnumerable<PdfFormField> fields)
    {
        var selectedRadios = new HashSet<int>();
        foreach (var field in fields.Where(f => f.CanFill && !f.IsPassword && !f.IsActionButton))
        {
            var defaults = field.DefaultValues;
            string value = defaults.FirstOrDefault() ?? (field.IsToggle ? "Off" : "");
            var indices = field.IsChoice ? Enumerable.Range(0, field.Choices.Count)
                .Where(i => defaults.Contains(field.Choices[i].ExportValue, StringComparer.Ordinal))
                .Take(field.AllowsMultiple ? int.MaxValue : 1).ToArray() : [];
            if (field.IsChoice) value = indices.Length > 0 ? string.Join(", ", indices.Select(i => field.Choices[i].ExportValue)) :
                field.IsEditableChoice ? value : "";
            var check = field.IsToggle && field.OnState == value;
            if (check && field.Kind == PdfFormFieldKind.RadioButton && !field.RadiosInUnison && field.ParentFieldObjectNumber > 0)
                check = selectedRadios.Add(field.ParentFieldObjectNumber);
            if (field.Value != value || field.IsChecked != check || !field.ChoiceIndices.SequenceEqual(indices))
                _changes.Add((field, new(field.Value, field.IsChecked, field.ChoiceIndices, field.RichValue),
                    new(value, check, indices, field.IsRichText ? RichFieldText.Write([new(value, field.DefaultRichStyle)]) : null)));
        }
    }

    public void Execute() { foreach (var (field, _, after) in _changes) after.Apply(field); }
    public void Undo() { foreach (var (field, before, _) in _changes) before.Apply(field); }
    public bool TryCoalesce(ICommand previous) => false;
    public CommandRecord Serialize() => new(CommandRecordConstants.CurrentVersion, _timestamp.ToString("o", CultureInfo.InvariantCulture),
        typeof(ResetFormFieldsCommand).FullName!, "reset", JsonSerializer.Serialize(_changes.Select(c => c.Field.Id), CommandJson.Options));
}

/// <summary>Achata campos preenchidos no conteúdo estático da página com Undo/Redo.</summary>
public sealed class FlattenFormFieldsCommand : ICommand
{
    private readonly List<(PdfFormField Field, bool OldFlattened)> _targets;
    private readonly DateTimeOffset _timestamp = DateTimeOffset.UtcNow;

    public FlattenFormFieldsCommand(IEnumerable<PdfFormField> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        _targets = fields.Select(f => (f, f.IsFlattened)).ToList();
    }

    public string Description => $"Achatar formulário ({_targets.Count} campo(s))";

    public void Execute()
    {
        foreach (var (field, _) in _targets)
        {
            field.IsFlattened = true;
        }
    }

    public void Undo()
    {
        foreach (var (field, oldFlattened) in _targets)
        {
            field.IsFlattened = oldFlattened;
        }
    }

    public bool TryCoalesce(ICommand previous) => false;

    public CommandRecord Serialize() => new(
        CommandRecordConstants.CurrentVersion,
        _timestamp.ToString("o", CultureInfo.InvariantCulture),
        typeof(FlattenFormFieldsCommand).FullName!,
        $"flatten:{_targets.Count}",
        JsonSerializer.Serialize(new { Count = _targets.Count }, CommandJson.Options));
}
