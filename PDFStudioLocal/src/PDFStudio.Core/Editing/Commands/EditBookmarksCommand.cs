using System.Text.Json;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing.Commands;

public sealed class EditBookmarksCommand(SessionSegment segment, IReadOnlyList<PdfBookmarkNode> edited, string description) : ICommand
{
    private readonly IReadOnlyList<PdfBookmarkNode>? _before = segment.EditedBookmarks;
    private readonly DateTimeOffset _created = DateTimeOffset.UtcNow;
    public string Description => description;
    public void Execute() => segment.EditedBookmarks = edited;
    public void Undo() => segment.EditedBookmarks = _before;
    public CommandRecord Serialize() => new(CommandRecordConstants.CurrentVersion, _created.ToString("O"),
        typeof(EditBookmarksCommand).FullName!, "Outlines", JsonSerializer.Serialize(edited));
}
