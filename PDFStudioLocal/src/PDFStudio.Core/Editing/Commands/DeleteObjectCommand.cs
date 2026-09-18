using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing.Commands;

/// <summary>
/// Remove um <see cref="TextObject"/> da pagina.
/// </summary>
/// <remarks>
/// <b>S10.</b> Memento: o objeto removido e o indice onde estava.
/// <c>Undo</c> reinsere no mesmo indice; <c>Redo</c> remove de novo.
/// </remarks>
public sealed class DeleteObjectCommand : ICommand
{
    private readonly EditableDocument _document;
    private readonly int _pageIndex;
    private readonly int _objectIndex;
    private readonly TextObject _removed;
    private readonly DateTimeOffset _timestampUtc;

    public DeleteObjectCommand(EditableDocument document, int pageIndex, int objectIndex)
    {
        ArgumentNullException.ThrowIfNull(document);
        _document = document;
        _pageIndex = pageIndex;
        _objectIndex = objectIndex;
        _removed = document.GetText(pageIndex, objectIndex);
        _timestampUtc = DateTimeOffset.UtcNow;
    }

    public string Description => $"Apagar '{Truncate(_removed.OriginalText, 16)}'";

    public void Execute()
    {
        _document.RemoveText(_pageIndex, _objectIndex);
    }

    public void Undo()
    {
        _document.InsertText(_pageIndex, _objectIndex, _removed);
    }

    public CommandRecord Serialize() => new(
        CommandRecordConstants.CurrentVersion,
        _timestampUtc.ToString("o"),
        typeof(DeleteObjectCommand).FullName!,
        _removed.Id,
        System.Text.Json.JsonSerializer.Serialize(
            new Payload(_pageIndex, _objectIndex, _removed),
            CommandJson.Options));

    private static string Truncate(string s, int max) =>
        string.IsNullOrEmpty(s) ? "(vazio)" :
        s.Length <= max ? s : s[..max] + "\u2026";

    private sealed record Payload(
        int PageIndex,
        int ObjectIndex,
        TextObject Removed);
}