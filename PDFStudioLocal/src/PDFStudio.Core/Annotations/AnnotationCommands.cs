using System.Globalization;
using System.Text.Json;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Annotations;

public sealed class MoveCommentPopupCommand(PdfAnnotationItem item, ModelBounds bounds) : ICommand
{
    private readonly ModelBounds? _before = item.PopupBounds;
    private readonly DateTimeOffset _created = DateTimeOffset.UtcNow;
    public string Description => "Mover janela do comentário";
    public void Execute() => item.PopupBounds = bounds;
    public void Undo() => item.PopupBounds = _before;
    public CommandRecord Serialize() => new(CommandRecordConstants.CurrentVersion, _created.ToString("o"),
        typeof(MoveCommentPopupCommand).FullName!, item.Id, JsonSerializer.Serialize(bounds));
}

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

public sealed class RemoveSavedCommentsCommand(IReadOnlyList<PdfAnnotationItem> comments) : ICommand
{
    private readonly DateTimeOffset _created = DateTimeOffset.UtcNow;
    public string Description => "Remover comentário";
    public void Execute() { foreach (var item in comments) item.Removed = true; }
    public void Undo() { foreach (var item in comments) item.Removed = false; }
    public CommandRecord Serialize() => new(CommandRecordConstants.CurrentVersion, _created.ToString("O"),
        typeof(RemoveSavedCommentsCommand).FullName!, comments[0].Id,
        JsonSerializer.Serialize(comments.Select(c => new { c.PageIndex, c.SourceObject, c.SourceGeneration })));
}

public sealed class EraseInkStrokesCommand(PageModel page, PdfAnnotationItem item, IReadOnlyList<IReadOnlyList<ModelPoint>> remaining) : ICommand
{
    private readonly IReadOnlyList<IReadOnlyList<ModelPoint>>? _original = item.EditedInk;
    private readonly ModelBounds _bounds = item.Bounds;
    private readonly string? _subtype = item.SourceSubtype;
    private readonly DateTimeOffset _created = DateTimeOffset.UtcNow;
    public string Description => "Apagar traços de tinta";
    public void Execute()
    {
        item.EditedInk = remaining;
        if (remaining.Count > 0) { item.Bounds = PdfAnnotationEngine.InkBounds(remaining, item.InkWidth); return; }
        // Keep the thread on the page when its last line of ink is erased.
        double width = Math.Min(18,page.WidthPt), height = Math.Min(18,page.HeightPt);
        item.Bounds = new(Math.Clamp(_bounds.Left,0,page.WidthPt-width), Math.Clamp(_bounds.Top-height,0,page.HeightPt-height),width,height);
        item.Kind = PdfAnnotationKind.StickyNote;
        item.SourceSubtype = "Text";
    }
    public void Undo() => (item.EditedInk, item.Bounds, item.Kind, item.SourceSubtype) = (_original, _bounds, PdfAnnotationKind.FreehandInk, _subtype);
    public CommandRecord Serialize() => new(CommandRecordConstants.CurrentVersion, _created.ToString("O"),
        typeof(EraseInkStrokesCommand).FullName!, item.Id, JsonSerializer.Serialize(new { item.PageIndex, remaining }));
}

public sealed class RemoveCommentSelectionCommand(IReadOnlyList<ICommand> changes, string description = "Remover comentários selecionados") : ICommand
{
    private readonly DateTimeOffset _created = DateTimeOffset.UtcNow;
    public string Description => description;
    public void Execute() { foreach (var change in changes) change.Execute(); }
    public void Undo() { for (int i = changes.Count - 1; i >= 0; i--) changes[i].Undo(); }
    public CommandRecord Serialize() => new(CommandRecordConstants.CurrentVersion, _created.ToString("O"),
        typeof(RemoveCommentSelectionCommand).FullName!, "comentarios", JsonSerializer.Serialize(changes.Select(change => change.Serialize())));
}

public sealed class EditCommentTextCommand(PdfAnnotationItem item, string text, string? author = null, string? subject = null) : ICommand
{
    private readonly (string Text, string Author, string Subject) _previous = (item.Text, item.Author, item.Subject);
    private readonly DateTimeOffset _created = DateTimeOffset.UtcNow;
    public string Description => "Editar comentário";
    public void Execute() => (item.Text, item.Author, item.Subject) = (text, author ?? _previous.Author, subject ?? _previous.Subject);
    public void Undo() => (item.Text, item.Author, item.Subject) = _previous;
    public CommandRecord Serialize() => new(CommandRecordConstants.CurrentVersion, _created.ToString("O"),
        typeof(EditCommentTextCommand).FullName!, item.Id, JsonSerializer.Serialize(new { item.PageIndex, text, author, subject }));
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
