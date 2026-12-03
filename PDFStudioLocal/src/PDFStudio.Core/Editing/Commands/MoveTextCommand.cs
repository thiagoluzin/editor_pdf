using System.Text.Json;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing.Commands;

// Reposition the composed glyphs. Reflowing them again against the destination's
// margins can shrink the type or reject a line that already fits on the page.
public sealed class MovedTextCompositions
{
    internal sealed record Layout(string Text, TextStyleRequest? Style, TextEditPlan Plan);
    private readonly Dictionary<TextObject,Layout> _layouts = new();
    internal void Clear() => _layouts.Clear();
    internal Layout? Saved(TextObject text) => _layouts.GetValueOrDefault(text);
    internal void Restore(TextObject text,Layout? layout)
    {
        if (layout == null) _layouts.Remove(text);
        else _layouts[text] = layout;
    }
    public TextEditPlan? Current(TextObject text) =>
        !text.IsDeleted && Saved(text) is { } layout && layout.Text == text.CurrentText &&
        layout.Style == TextStyleRequest.FromModel(text) ? layout.Plan : null;

    public MoveTextCommand Move(TextObject text,ModelPoint destination,ITextEngine engine,IReadOnlyList<ModelBounds>? obstacles)
    {
        if (text.IsInserted || !text.HasEditedAppearance) return new(text,destination);
        var plan = Current(text) ?? EditPlanBuilder.PlanTextEdit(text,text.CurrentText,engine,obstacles);
        if (!plan.CanApply) throw new InvalidOperationException(plan.Warning ?? "Não foi possível compor este texto para movê-lo.");
        return new(text,destination,this,new(text.CurrentText,TextStyleRequest.FromModel(text),plan));
    }
}

public sealed class MoveTextCommand(TextObject target, ModelPoint destination) : ICommand
{
    private readonly MovedTextCompositions? _compositions;
    private readonly MovedTextCompositions.Layout? _before, _after;
    internal MoveTextCommand(TextObject text,ModelPoint offset,MovedTextCompositions compositions,MovedTextCompositions.Layout after)
        : this(text,offset)
    {
        _compositions = compositions;
        _before = compositions.Saved(text);
        _after = after;
    }
    private readonly ModelPoint _previous = target.MoveOffset;
    private readonly DateTimeOffset _created = DateTimeOffset.UtcNow;
    public string Description => "Mover texto";
    public void Execute() { target.MoveOffset = destination; _compositions?.Restore(target,_after); }
    public void Undo() { target.MoveOffset = _previous; _compositions?.Restore(target,_before); }
    public CommandRecord Serialize() => new(CommandRecordConstants.CurrentVersion, _created.ToString("O"),
        typeof(MoveTextCommand).FullName!, target.Id, JsonSerializer.Serialize(new { target.Id, Offset = destination }));
}
