using System.Text.Json;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing.Commands;

/// <summary>Valida todas as linhas antes de alterar o parágrafo e desfaz a edição inteira.</summary>
public sealed class ParagraphTextChange : ICommand
{
    private readonly List<ICommand> _changes;
    private readonly string _firstId;
    private readonly DateTimeOffset _created = DateTimeOffset.UtcNow;

    private ParagraphTextChange(string firstId, List<ICommand> changes, string description = "Editar parágrafo")
        => (_firstId, _changes, Description) = (firstId, changes, description);

    public static ParagraphTextChange Move(IReadOnlyList<TextObject> lines, ModelPoint delta,
        Func<TextObject,ModelPoint,MoveTextCommand>? move = null)
    {
        if (lines.Count == 0 || lines.Any(line => !line.CanMove))
            throw new InvalidOperationException("Este parágrafo contém uma linha com posição fixa.");
        move ??= (line,point) => new MoveTextCommand(line,point);
        var moves = lines.Select(line => (ICommand)move(line,line.MoveOffset.Offset(delta.X,delta.Y))).ToList();
        return new ParagraphTextChange(lines[0].Id, moves, "Mover parágrafo");
    }

    public static ParagraphTextChange? Plan(PageModel page, IReadOnlyList<TextObject> lines, string value,
        ITextEngine engine, bool allowLayoutChange, string[]? styledValues = null)
    {
        var rows = styledValues ?? value.ReplaceLineEndings("\n").Split('\n');
        if (styledValues is null && lines.Count > 0 && rows.Length > lines.Count &&
            lines[^1] is { IsInserted: false, IsNativelyEditable: true, FollowsTextAdvance: false, NextShowUsesAdvance: false })
        {
            if (!allowLayoutChange) throw new InvalidOperationException("Permita ajustar as linhas para ampliar o parágrafo.");
            rows = [.. rows.Take(lines.Count - 1), string.Join("\n", rows.Skip(lines.Count - 1))];
        }
        var changes = new List<ICommand>();
        var obstacles = EditPlanBuilder.Obstacles(page);
        for (var i = 0; i < lines.Count; i++)
        {
            var target = lines[i];
            var next = i < rows.Length ? rows[i] : string.Empty;
            if (next == target.CurrentText) continue;
            if (next.Length == 0 && target.IsInserted)
            {
                changes.Add(new DeleteInsertedTextCommand(page, target));
                continue;
            }
            var placement = target;
            var room = obstacles;
            if (styledValues is not null && obstacles is PageEditObstacles pageSpace)
            {
                placement = pageSpace.PlaceListMarker(target, next);
                if (!ReferenceEquals(target, placement))
                {
                    room = EditPlanBuilder.Obstacles(page);
                    room.Remove(target.BoundingBox);
                    room.Add(placement.BoundingBox);
                    changes.Add(new MoveTextCommand(target, placement.MoveOffset));
                }
            }
            var plan = target.IsInserted
                ? engine.PlanInsertion(EditPlanBuilder.InsertionRequestOf(placement) with { Text = next })
                : EditPlanBuilder.PlanTextEdit(placement, next, engine, room);
            if (!plan.CanApply) throw new InvalidOperationException($"Linha {i + 1}. {plan.Warning}");
            if (!allowLayoutChange && plan.MovesAdjacentColumn)
                throw new InvalidOperationException($"Linha {i + 1}. O texto deslocaria a coluna seguinte. Encurte o valor ou permita ajustar o layout.");
            if (!allowLayoutChange && !plan.PreservesShapedFace && (plan.EmbeddedFont is not null || plan.DropKerning || plan.Reflow is not null))
                throw new InvalidOperationException($"Linha {i + 1}. O texto exige uma mudança de fonte ou espaçamento. Revise a linha ou permita o ajuste.");
            changes.Add(new EditTextCommand(target, next, committal: true, insertion: plan.Insertion));
        }
        if (rows.Length > lines.Count && rows.Skip(lines.Count).Any(row => row.Length > 0))
        {
            if (!allowLayoutChange) throw new InvalidOperationException("Permita ajustar as linhas para ampliar o parágrafo.");
            var last = lines[^1];
            var size = last.CurrentFontSize ?? last.FontSize;
            var step = lines.Count > 1 ? lines[^2].BoundingBox.Top - last.BoundingBox.Top : size * 1.2;
            var top = last.BoundingBox.Top - step;
            var left = last.BoundingBox.Left;
            var right = lines.Max(line => line.BoundingBox.Right);
            var bottom = 0d;
            foreach (var box in obstacles)
            {
                if (box.Right <= left || box.Left >= right || box.Bottom >= last.BoundingBox.Bottom) continue;
                bottom = Math.Max(bottom, box.Top);
            }
            var height = (rows.Length - lines.Count - 1) * step + size * 1.2;
            var bounds = ModelBounds.FromEdges(left, top - height, right, top);
            if (step <= 0 || bounds.Bottom < bottom)
                throw new InvalidOperationException("Falta espaço abaixo do parágrafo para acrescentar essas linhas.");
            var extra = string.Join("\n", rows.Skip(lines.Count));
            var draft = new TextInsertionDraft(extra, last.CurrentFontFamily ?? TextEngine.FamilyOf(last), size,
                last.CurrentFillColor ?? last.FillColor, LineSpacingPt: step);
            var preview = TextInsertionPlanner.Preview(page, bounds, draft, engine);
            if (!preview.CanApply && string.Equals(draft.Family, "Helvetica", StringComparison.OrdinalIgnoreCase))
            {
                preview = TextInsertionPlanner.Preview(page, bounds, draft with { Family = "Arial" }, engine);
            }
            if (!preview.CanApply || preview.Block is null || preview.LineCount > rows.Length - lines.Count)
                throw new InvalidOperationException(preview.Reason ?? "As novas linhas excedem a largura do parágrafo.");
            changes.Add(new InsertTextCommand(page, preview.Block, engine));
        }
        return changes.Count == 0 ? null : new ParagraphTextChange(lines[0].Id, changes);
    }

    public string Description { get; }
    public void Execute() { foreach (var change in _changes) change.Execute(); }
    public void Undo() { for (var i = _changes.Count - 1; i >= 0; i--) _changes[i].Undo(); }
    public CommandRecord Serialize() => new(CommandRecordConstants.CurrentVersion, _created.ToString("o"),
        typeof(ParagraphTextChange).FullName!, _firstId, JsonSerializer.Serialize(_changes.Select(change => change.Serialize())));
}

