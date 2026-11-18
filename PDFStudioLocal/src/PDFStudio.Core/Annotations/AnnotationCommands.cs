using System.Globalization;
using System.Text.Json;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Annotations;

/// <summary>Adiciona uma anotação ou carimbo a uma página com suporte a Undo/Redo.</summary>
public sealed class AddAnnotationCommand : ICommand
{
    private readonly PageModel _page;
    private readonly PdfAnnotationItem _item;
    private readonly DateTimeOffset _timestamp = DateTimeOffset.UtcNow;

    public AddAnnotationCommand(PageModel page, PdfAnnotationItem item, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(item);
        _page = page;
        _item = item;
        Description = description ?? $"Adicionar anotação ({item.Kind})";
    }

    public string Description { get; }

    public PdfAnnotationItem Item => _item;

    public void Execute()
    {
        if (!_page.Annotations.Contains(_item))
        {
            _page.Annotations.Add(_item);
        }
    }

    public void Undo() => _page.Annotations.Remove(_item);

    public bool TryCoalesce(ICommand previous) => false;

    public CommandRecord Serialize() => new(
        CommandRecordConstants.CurrentVersion,
        _timestamp.ToString("o", CultureInfo.InvariantCulture),
        typeof(AddAnnotationCommand).FullName!,
        _item.Id,
        JsonSerializer.Serialize(new { _page.PageIndex, _item.Kind, _item.Text }, CommandJson.Options));
}

/// <summary>Remove uma anotação da página com suporte a Undo/Redo.</summary>
public sealed class RemoveAnnotationCommand : ICommand
{
    private readonly PageModel _page;
    private readonly PdfAnnotationItem _item;
    private readonly DateTimeOffset _timestamp = DateTimeOffset.UtcNow;
    private int _removedIndex = -1;

    public RemoveAnnotationCommand(PageModel page, PdfAnnotationItem item)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(item);
        _page = page;
        _item = item;
    }

    public string Description => $"Remover anotação ({_item.Kind})";

    public void Execute()
    {
        _removedIndex = _page.Annotations.IndexOf(_item);
        if (_removedIndex >= 0)
        {
            _page.Annotations.RemoveAt(_removedIndex);
        }
    }

    public void Undo()
    {
        if (_page.Annotations.Contains(_item))
        {
            return;
        }

        if (_removedIndex >= 0 && _removedIndex <= _page.Annotations.Count)
        {
            _page.Annotations.Insert(_removedIndex, _item);
        }
        else
        {
            _page.Annotations.Add(_item);
        }
    }

    public bool TryCoalesce(ICommand previous) => false;

    public CommandRecord Serialize() => new(
        CommandRecordConstants.CurrentVersion,
        _timestamp.ToString("o", CultureInfo.InvariantCulture),
        typeof(RemoveAnnotationCommand).FullName!,
        _item.Id,
        JsonSerializer.Serialize(new { _page.PageIndex, _item.Id }, CommandJson.Options));
}

/// <summary>Aplica em lote anotações em múltiplas páginas (ex.: Cabeçalho/Rodapé, Marca d'Água, Bates) com Undo em 1 passo.</summary>
public sealed class AddAnnotationBatchCommand : ICommand
{
    private readonly IReadOnlyList<(PageModel Page, PdfAnnotationItem Item)> _entries;
    private readonly DateTimeOffset _timestamp = DateTimeOffset.UtcNow;

    public AddAnnotationBatchCommand(
        IReadOnlyList<(PageModel Page, PdfAnnotationItem Item)> entries,
        string description)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0)
        {
            throw new ArgumentException("Nenhuma anotação fornecida para o lote.", nameof(entries));
        }

        _entries = entries;
        Description = description;
    }

    public string Description { get; }

    public IReadOnlyList<(PageModel Page, PdfAnnotationItem Item)> Entries => _entries;

    public void Execute()
    {
        foreach (var (page, item) in _entries)
        {
            if (!page.Annotations.Contains(item))
            {
                page.Annotations.Add(item);
            }
        }
    }

    public void Undo()
    {
        for (var i = _entries.Count - 1; i >= 0; i--)
        {
            _entries[i].Page.Annotations.Remove(_entries[i].Item);
        }
    }

    public bool TryCoalesce(ICommand previous) => false;

    public CommandRecord Serialize() => new(
        CommandRecordConstants.CurrentVersion,
        _timestamp.ToString("o", CultureInfo.InvariantCulture),
        typeof(AddAnnotationBatchCommand).FullName!,
        $"batch:{_entries.Count}",
        JsonSerializer.Serialize(new { Count = _entries.Count, Description }, CommandJson.Options));
}
