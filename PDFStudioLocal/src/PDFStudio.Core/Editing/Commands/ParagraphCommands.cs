using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing.Commands;

/// <summary>
/// Une a linha selecionada com a linha imediatamente abaixo dentro do mesmo
/// parágrafo lógico, expandindo sua área e marcando a segunda linha como apagada.
/// </summary>
public sealed class MergeWithNextLineCommand : ICommand
{
    private readonly TextObject _primary;
    private readonly TextObject _nextLine;
    private readonly string _oldPrimaryText;
    private readonly ModelBounds _oldPrimaryBounds;
    private readonly string _oldNextText;
    private readonly bool _wasNextDeleted;

    public MergeWithNextLineCommand(PageModel page, TextObject primary, TextObject nextLine)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(primary);
        ArgumentNullException.ThrowIfNull(nextLine);

        if (ReferenceEquals(primary, nextLine))
        {
            throw new ArgumentException("Não é possível unir um bloco consigo mesmo.", nameof(nextLine));
        }

        _primary = primary;
        _nextLine = nextLine;
        _oldPrimaryText = primary.CurrentText;
        _oldPrimaryBounds = primary.BoundingBox;
        _oldNextText = nextLine.CurrentText;
        _wasNextDeleted = nextLine.IsDeleted;
    }

    public string Description => "Unir bloco com linha abaixo";

    public void Execute()
    {
        var mergedText = string.IsNullOrWhiteSpace(_oldPrimaryText)
            ? _oldNextText.TrimStart()
            : string.IsNullOrWhiteSpace(_oldNextText)
                ? _oldPrimaryText.TrimEnd()
                : $"{_oldPrimaryText.TrimEnd()} {_oldNextText.TrimStart()}";

        _primary.CurrentText = mergedText;
        _primary.BoundingBox = ModelBounds.FromEdges(
            Math.Min(_oldPrimaryBounds.Left, _nextLine.BoundingBox.Left),
            Math.Min(_oldPrimaryBounds.Bottom, _nextLine.BoundingBox.Bottom),
            Math.Max(_oldPrimaryBounds.Right, _nextLine.BoundingBox.Right),
            Math.Max(_oldPrimaryBounds.Top, _nextLine.BoundingBox.Top));

        _nextLine.IsDeleted = true;
        _nextLine.CurrentText = string.Empty;
    }

    public void Undo()
    {
        _primary.CurrentText = _oldPrimaryText;
        _primary.BoundingBox = _oldPrimaryBounds;
        _nextLine.IsDeleted = _wasNextDeleted;
        _nextLine.CurrentText = _oldNextText;
    }

    public bool TryCoalesce(ICommand previous) => false;

    public CommandRecord Serialize() => new(
        CommandRecordConstants.CurrentVersion,
        DateTimeOffset.UtcNow.ToString("o"),
        typeof(MergeWithNextLineCommand).FullName!,
        _primary.Id,
        "{}");
}

/// <summary>
/// Divide um bloco de texto inserido multi-linha (<c>\n</c>) em blocos
/// independentes por linha dentro da mesma caixa vertical.
/// </summary>
public sealed class SplitInsertedBlockCommand : ICommand
{
    private readonly PageModel _page;
    private readonly TextObject _multilineBlock;
    private readonly List<TextObject> _splitBlocks;
    private int _removedIndex = -1;

    public SplitInsertedBlockCommand(PageModel page, TextObject multilineBlock)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(multilineBlock);

        if (!multilineBlock.IsInserted)
        {
            throw new ArgumentException("Somente blocos inseridos podem ser divididos em linhas independentes.", nameof(multilineBlock));
        }

        var lines = (multilineBlock.CurrentText ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (lines.Length < 2)
        {
            throw new ArgumentException("O bloco precisa conter pelo menos duas linhas para ser dividido.", nameof(multilineBlock));
        }

        _page = page;
        _multilineBlock = multilineBlock;
        _splitBlocks = new List<TextObject>(lines.Length);

        var box = multilineBlock.BoundingBox;
        var sliceHeight = Math.Max(1.0, box.Height / lines.Length);
        var family = multilineBlock.CurrentFontFamily ?? multilineBlock.Font?.BaseFont ?? "Arial";
        var fontSize = multilineBlock.CurrentFontSize ?? multilineBlock.FontSize;
        var fillColor = multilineBlock.CurrentFillColor ?? multilineBlock.FillColor;
        var nextSequence = page.InsertedTextObjects.Count + 100;

        for (var i = 0; i < lines.Length; i++)
        {
            var top = box.Top - (i * sliceHeight);
            var bottom = top - sliceHeight;
            var lineBox = ModelBounds.FromEdges(box.Left, bottom, box.Right, top);
            var block = InsertTextCommand.NewBlock(
                page.PageIndex,
                lineBox,
                lines[i],
                family,
                fontSize,
                fillColor,
                multilineBlock.TextAlignment,
                multilineBlock.LineSpacing,
                sequence: nextSequence + i);
            _splitBlocks.Add(block);
        }
    }

    public IReadOnlyList<TextObject> CreatedBlocks => _splitBlocks;

    public string Description => "Dividir bloco em linhas";

    public void Execute()
    {
        _removedIndex = _page.InsertedTextObjects.IndexOf(_multilineBlock);
        _page.InsertedTextObjects.Remove(_multilineBlock);
        foreach (var block in _splitBlocks)
        {
            _page.InsertedTextObjects.Add(block);
        }
    }

    public void Undo()
    {
        foreach (var block in _splitBlocks)
        {
            _page.InsertedTextObjects.Remove(block);
        }

        if (_removedIndex >= 0 && _removedIndex <= _page.InsertedTextObjects.Count)
        {
            _page.InsertedTextObjects.Insert(_removedIndex, _multilineBlock);
        }
        else
        {
            _page.InsertedTextObjects.Add(_multilineBlock);
        }
    }

    public bool TryCoalesce(ICommand previous) => false;

    public CommandRecord Serialize() => new(
        CommandRecordConstants.CurrentVersion,
        DateTimeOffset.UtcNow.ToString("o"),
        typeof(SplitInsertedBlockCommand).FullName!,
        _multilineBlock.Id,
        "{}");
}
