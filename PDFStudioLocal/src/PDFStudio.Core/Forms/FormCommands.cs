using System.Globalization;
using System.Text.Json;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Forms;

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
    private readonly string _oldValue;
    private readonly bool _oldChecked;
    private readonly string _newValue;
    private readonly bool _newChecked;
    private readonly DateTimeOffset _timestamp = DateTimeOffset.UtcNow;

    public UpdateFormFieldCommand(PdfFormField field, string newValue, bool newChecked)
    {
        ArgumentNullException.ThrowIfNull(field);
        _field = field;
        _oldValue = field.Value;
        _oldChecked = field.IsChecked;
        _newValue = newValue ?? string.Empty;
        _newChecked = newChecked;
    }

    public string Description => $"Preencher campo '{_field.Name}'";

    public void Execute()
    {
        _field.Value = _newValue;
        _field.IsChecked = _newChecked;
    }

    public void Undo()
    {
        _field.Value = _oldValue;
        _field.IsChecked = _oldChecked;
    }

    public bool TryCoalesce(ICommand previous) => false;

    public CommandRecord Serialize() => new(
        CommandRecordConstants.CurrentVersion,
        _timestamp.ToString("o", CultureInfo.InvariantCulture),
        typeof(UpdateFormFieldCommand).FullName!,
        _field.Id,
        JsonSerializer.Serialize(new { _field.Name, _newValue, _newChecked }, CommandJson.Options));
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
