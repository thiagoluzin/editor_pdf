using System.Text.Json;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing.Commands;

public enum ObjectArrangement { Left, HorizontalCenter, Right, Top, VerticalCenter, Bottom, HorizontalSpacing, VerticalSpacing }

public sealed class PageLayoutItem
{
    private readonly TextObject? _text;
    private readonly ImageObject? _image;
    private readonly VectorPath? _drawing;
    private readonly PageModel? _page;
    private readonly Func<TextObject,ModelBounds>? _textBounds;
    private readonly Func<TextObject,ModelPoint,MoveTextCommand>? _moveText;
    private PageLayoutItem(TextObject text,Func<TextObject,ModelBounds>? bounds,Func<TextObject,ModelPoint,MoveTextCommand>? move) =>
        (_text,_textBounds,_moveText) = (text,bounds,move);
    private PageLayoutItem(ImageObject image) => _image = image;
    private PageLayoutItem(PageModel page, VectorPath drawing) => (_page, _drawing) = (page, drawing);
    public string Id => _text?.Id ?? _image?.Id ?? _drawing!.Id;
    public string Label => _drawing is not null ? $"Desenho · {_drawing.EditedBounds.Width:0.#} × {_drawing.EditedBounds.Height:0.#} pt" :
        _text is null ? $"Imagem {_image!.ImageIndex + 1}" :
        string.IsNullOrWhiteSpace(_text.CurrentText) ? $"Texto {Id}" : _text.CurrentText.Trim();
    public ModelBounds Bounds => _text is { } t ? _textBounds?.Invoke(t) ?? t.BoundingBox : _image?.CurrentBounds ?? _drawing!.EditedBounds;
    internal int PageIndex => _text?.PageIndex ?? _image?.PageIndex ?? _drawing!.PageIndex;
    internal ICommand Move(double dx, double dy)
    {
        if (_text != null)
        {
            var offset = _text.MoveOffset.Offset(dx,dy);
            return _moveText?.Invoke(_text,offset) ?? new MoveTextCommand(_text,offset);
        }
        if (_image != null) return new MoveImageCommand(_image, dx, dy);
        var current = _drawing!.Appearance;
        return new VectorPathEdit(_page!, _drawing, current with { LeftOffset = current.LeftOffset + dx, BottomOffset = current.BottomOffset + dy });
    }
    public static IReadOnlyList<PageLayoutItem> Read(PageModel page,Func<TextObject,ModelBounds>? bounds = null,
        Func<TextObject,ModelPoint,MoveTextCommand>? move = null) =>
        page.TextObjects.Concat(page.InsertedTextObjects).Where(t => t.CanMove && !t.BoundingBox.IsEmpty)
            .Select(t => new PageLayoutItem(t,bounds,move)).Concat(page.ImageObjects.Concat(page.InsertedImageObjects)
                .Where(i => i.CanTransform && !i.IsDeleted && !i.CurrentBounds.IsEmpty).Select(i => new PageLayoutItem(i)))
            .Concat(page.VectorPaths.Where(CanMoveDrawing).Select(v => new PageLayoutItem(page, v)))
            .OrderByDescending(i => i.Bounds.Top).ThenBy(i => i.Bounds.Left).ToArray();

    public static bool CanMoveDrawing(VectorPath path) => !path.Appearance.Deleted && !path.IsClipping &&
        path.Source is { HasExplicitClip: false } site && site.Ctm.TryInvert(out _) &&
        site.FormPath.All(f => !f.HasStructureParent || f.IsOnlyInvocation) &&
        (path.EditedBounds.Width > 0 || path.EditedBounds.Height > 0);
}

public sealed class ArrangePageObjectsCommand : ICommand
{
    private readonly List<ICommand> _changes = [];
    private readonly string _id;
    private readonly DateTimeOffset _created = DateTimeOffset.UtcNow;
    public string Description { get; }
    public bool HasChanges => _changes.Count > 0;

    public ArrangePageObjectsCommand(IReadOnlyList<PageLayoutItem> selection, ModelPoint offset)
    {
        if (selection.Count == 0 || selection.Any(i => i.PageIndex != selection[0].PageIndex))
            throw new ArgumentException("Selecione objetos da mesma página.", nameof(selection));
        if (!double.IsFinite(offset.X) || !double.IsFinite(offset.Y))
            throw new ArgumentOutOfRangeException(nameof(offset));
        _id = selection[0].Id;
        Description = selection.Count == 1 ? "Mover objeto" : "Mover objetos";
        if (offset.X != 0 || offset.Y != 0)
            foreach (var item in selection.DistinctBy(i => i.Id)) _changes.Add(item.Move(offset.X, offset.Y));
    }

    public ArrangePageObjectsCommand(IEnumerable<PageLayoutItem> selection, ObjectArrangement mode)
    {
        var items = selection.DistinctBy(i => (i.PageIndex, i.Id)).ToList();
        bool spacing = mode is ObjectArrangement.HorizontalSpacing or ObjectArrangement.VerticalSpacing;
        if (items.Count < (spacing ? 3 : 2) || items.Any(i => i.PageIndex != items[0].PageIndex))
            throw new InvalidOperationException(spacing ? "Selecione três ou mais objetos da mesma página." : "Selecione dois ou mais objetos da mesma página.");
        _id = items[0].Id;
        Description = spacing ? "Distribuir objetos" : "Alinhar objetos";
        var frame = ModelBounds.FromEdges(items.Min(i => i.Bounds.Left), items.Min(i => i.Bounds.Bottom),
            items.Max(i => i.Bounds.Right), items.Max(i => i.Bounds.Top));
        bool vertical = mode is ObjectArrangement.Top or ObjectArrangement.VerticalCenter or ObjectArrangement.Bottom or ObjectArrangement.VerticalSpacing;
        double Begin(ModelBounds box) => vertical ? box.Bottom : box.Left;
        double Size(ModelBounds box) => vertical ? box.Height : box.Width;
        if (spacing) items = items.OrderBy(i => Begin(i.Bounds) + Size(i.Bounds) / 2).ToList();
        var position = Begin(frame);
        var gap = spacing ? (Begin(items[^1].Bounds) - Begin(items[0].Bounds) - items.Take(items.Count - 1).Sum(i => Size(i.Bounds))) / (items.Count - 1) : 0;
        if (spacing) position = Begin(items[0].Bounds);
        foreach (var item in items)
        {
            var box = item.Bounds;
            var offset = mode switch
            {
                ObjectArrangement.HorizontalCenter or ObjectArrangement.VerticalCenter => Begin(frame) + (Size(frame) - Size(box)) / 2 - Begin(box),
                ObjectArrangement.Top or ObjectArrangement.Right => Begin(frame) + Size(frame) - Begin(box) - Size(box),
                ObjectArrangement.HorizontalSpacing or ObjectArrangement.VerticalSpacing => position - Begin(box),
                _ => Begin(frame) - Begin(box)
            };
            if (Math.Abs(offset) > .000001) _changes.Add(item.Move(vertical ? 0 : offset, vertical ? offset : 0));
            position += Size(box) + gap;
        }
    }
    public void Execute()
    {
        int applied = 0;
        try { for (; applied < _changes.Count; applied++) _changes[applied].Execute(); }
        catch
        {
            while (applied > 0) _changes[--applied].Undo();
            throw;
        }
    }
    public void Undo() { for (int i = _changes.Count - 1; i >= 0; i--) _changes[i].Undo(); }
    public CommandRecord Serialize() => new(CommandRecordConstants.CurrentVersion, _created.ToString("O"),
        typeof(ArrangePageObjectsCommand).FullName!, _id, JsonSerializer.Serialize(_changes.Select(c => c.Serialize())));
}
