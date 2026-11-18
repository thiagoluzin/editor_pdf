using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing.Commands;

/// <summary>
/// Remove um bloco de texto <b>inserido</b> da pagina (<see cref="PageModel.InsertedTextObjects"/>).
/// </summary>
public sealed class DeleteInsertedTextCommand : ICommand
{
    private readonly PageModel _page;
    private readonly TextObject _block;
    private readonly int _index;
    private readonly DateTimeOffset _timestampUtc;

    public DeleteInsertedTextCommand(PageModel page, TextObject block)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(block);

        if (!block.IsInserted)
        {
            throw new ArgumentException("Apenas blocos inseridos podem ser removidos da lista de insercoes.", nameof(block));
        }

        var index = page.InsertedTextObjects.IndexOf(block);
        if (index < 0)
        {
            throw new InvalidOperationException($"O bloco inserido '{block.Id}' nao pertence a pagina {page.PageIndex}.");
        }

        _page = page;
        _block = block;
        _index = index;
        _timestampUtc = DateTimeOffset.UtcNow;
    }

    public string Description => $"Apagar bloco '{Truncate(_block.CurrentText, 20)}'";

    public void Execute() => _page.InsertedTextObjects.Remove(_block);

    public void Undo()
    {
        var insertAt = Math.Clamp(_index, 0, _page.InsertedTextObjects.Count);
        _page.InsertedTextObjects.Insert(insertAt, _block);
    }

    public bool TryCoalesce(ICommand previous) => false;

    public CommandRecord Serialize() => new(
        CommandRecordConstants.CurrentVersion,
        _timestampUtc.ToString("o"),
        typeof(DeleteInsertedTextCommand).FullName!,
        _block.Id,
        System.Text.Json.JsonSerializer.Serialize(
            new Payload(_page.PageIndex, _block), CommandJson.Options));

    private static string Truncate(string s, int max) =>
        string.IsNullOrEmpty(s) ? "(vazio)" :
        s.Length <= max ? s : s[..max] + "\u2026";

    private sealed record Payload(int PageIndex, TextObject Block);
}
