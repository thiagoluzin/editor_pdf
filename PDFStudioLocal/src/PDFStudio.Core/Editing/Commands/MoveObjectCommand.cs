using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing.Commands;

/// <summary>
/// Move um <see cref="TextObject"/> para uma nova bounding box.
/// </summary>
/// <remarks>
/// <b>S10.</b> Memento: o <see cref="TextObject"/> original e o indice na
/// pagina. <c>Undo</c> recoloca o original; <c>Redo</c> (via re-execute)
/// recoloca o substituto. Nao coalesce — cada movimento e discreto.
/// </remarks>
public sealed class MoveObjectCommand : ICommand
{
    private readonly EditableDocument _document;
    private readonly int _pageIndex;
    private readonly int _objectIndex;
    private readonly TextObject _original;
    private readonly TextObject _replacement;
    private readonly DateTimeOffset _timestampUtc;

    public MoveObjectCommand(
        EditableDocument document,
        int pageIndex,
        int objectIndex,
        ModelBounds newBounds)
    {
        ArgumentNullException.ThrowIfNull(document);
        _document = document;
        _pageIndex = pageIndex;
        _objectIndex = objectIndex;
        _original = document.GetText(pageIndex, objectIndex);
        _replacement = _original.WithBoundingBox(newBounds);
        _timestampUtc = DateTimeOffset.UtcNow;
    }

    public string Description => $"Mover '{Truncate(_original.OriginalText, 16)}'";

    public void Execute()
    {
        _document.ReplaceText(_pageIndex, _objectIndex, _replacement);
    }

    public void Undo()
    {
        _document.ReplaceText(_pageIndex, _objectIndex, _original);
    }

    public CommandRecord Serialize() => new(
        CommandRecordConstants.CurrentVersion,
        _timestampUtc.ToString("o"),
        typeof(MoveObjectCommand).FullName!,
        _original.Id,
        System.Text.Json.JsonSerializer.Serialize(
            new Payload(_pageIndex, _objectIndex, _original, _replacement),
            CommandJson.Options));

    private static string Truncate(string s, int max) =>
        string.IsNullOrEmpty(s) ? "(vazio)" :
        s.Length <= max ? s : s[..max] + "\u2026";

    private sealed record Payload(
        int PageIndex,
        int ObjectIndex,
        TextObject Original,
        TextObject Replacement);
}