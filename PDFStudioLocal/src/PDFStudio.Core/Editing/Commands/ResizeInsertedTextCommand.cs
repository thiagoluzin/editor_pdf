using System.Text.Json;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing.Commands;

public sealed class ResizeInsertedTextCommand : ICommand
{
    private readonly TextObject _text;
    private readonly ModelBounds _before;
    private readonly DateTimeOffset _created = DateTimeOffset.UtcNow;
    public ModelBounds Bounds { get; }
    public int LineCount { get; }
    public string Description => "Redimensionar caixa de texto";

    public ResizeInsertedTextCommand(TextObject text, PageModel page, double width, double? height, ITextEngine engine)
    {
        if (!text.IsInserted || !text.CanMove || !page.InsertedTextObjects.Contains(text))
            throw new InvalidOperationException("Selecione um bloco de texto inserido nesta página.");
        _text = text;
        _before = text.BoundingBox;
        if (!double.IsFinite(width) || width < TextInsertionPlanner.MinimumBoxWidthPt)
            throw new InvalidOperationException($"A largura mínima da caixa é {TextInsertionPlanner.MinimumBoxWidthPt} pt.");
        if (height is double h && (!double.IsFinite(h) || h < TextInsertionPlanner.MinimumBoxHeightPt))
            throw new InvalidOperationException($"A altura mínima da caixa é {TextInsertionPlanner.MinimumBoxHeightPt} pt.");
        if (_before.Left + width > page.WidthPt + .00001)
            throw new InvalidOperationException("A caixa ultrapassaria a borda direita da página.");

        var request = EditPlanBuilder.InsertionRequestOf(text) with { BoxWidthPt = width };
        var plan = engine.PlanInsertion(request);
        if (!plan.CanApply || plan.Insertion is not { } layout)
            throw new InvalidOperationException(plan.Warning ?? "O texto não cabe nessa largura.");
        LineCount = layout.Lines.Count;
        var needed = Math.Max(TextInsertionPlanner.MinimumBoxHeightPt, layout.BlockHeightPt);
        if (height < needed - .00001)
            throw new InvalidOperationException($"O texto precisa de {needed:0.##} pt de altura. Deixe a altura em branco para ajustá-la.");
        double applied = height ?? needed;
        if (applied > _before.Top + .00001)
            throw new InvalidOperationException("A caixa ultrapassaria a borda inferior da página.");
        Bounds = new(_before.Left, _before.Top - applied, width, applied);
    }

    public void Execute() => _text.BoundingBox = Bounds;
    public void Undo() => _text.BoundingBox = _before;
    public CommandRecord Serialize() => new(CommandRecordConstants.CurrentVersion, _created.ToString("O"),
        typeof(ResizeInsertedTextCommand).FullName!, _text.Id, JsonSerializer.Serialize(Bounds));
}
