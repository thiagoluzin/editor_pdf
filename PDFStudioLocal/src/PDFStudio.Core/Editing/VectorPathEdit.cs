using System.Globalization;
using System.Text;
using System.Text.Json;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing;

public sealed class VectorPathEdit : ICommand
{
    private readonly VectorPath _path;
    private readonly VectorAppearance _previous, _next;
    private readonly DateTimeOffset _created = DateTimeOffset.UtcNow;
    public VectorPathEdit(PageModel page, VectorPath path, VectorAppearance next)
    {
        if (!page.VectorPaths.Contains(path)) throw new InvalidOperationException("O desenho pertence a outra página.");
        Plan(page, path, next);
        (_path, _previous, _next) = (path, path.Appearance, next);
    }
    public string Description => _next.Deleted ? "Excluir desenho vetorial" : "Editar desenho vetorial";
    public void Execute() => _path.Appearance = _next;
    public void Undo() => _path.Appearance = _previous;
    public CommandRecord Serialize() => new(CommandRecordConstants.CurrentVersion, _created.ToString("O"),
        typeof(VectorPathEdit).FullName!, _path.Id, JsonSerializer.Serialize(_next));

    internal static TextEditPlan Plan(PageModel page, VectorPath path, VectorAppearance next)
    {
        var source = path.Source ?? throw new InvalidOperationException("O desenho não pôde ser isolado no conteúdo da página.");
        if (path.IsClipping || !source.Ctm.TryInvert(out var toLocal) || !page.DisplayToPage.TryInvert(out var toDisplay) ||
            source.FormPath.Any(f => f.HasStructureParent && !f.IsOnlyInvocation))
            throw new InvalidOperationException("O desenho compartilha um recorte ou uma estrutura que impede a edição isolada.");
        if (!(double.IsFinite(next.ScaleX) && next.ScaleX > 0 && double.IsFinite(next.ScaleY) && next.ScaleY > 0 &&
            double.IsFinite(next.LeftOffset) && double.IsFinite(next.BottomOffset)))
            throw new InvalidOperationException("Informe uma posição válida e uma escala positiva.");
        var b = path.BoundingBox;
        var transformed = new ModelBounds(b.Left + next.LeftOffset, b.Bottom + next.BottomOffset,
            b.Width * next.ScaleX, b.Height * next.ScaleY);
        var geometryChanged = next.LeftOffset != 0 || next.BottomOffset != 0 || next.ScaleX != 1 || next.ScaleY != 1;
        if (geometryChanged && !next.Deleted && source.HasExplicitClip)
            throw new InvalidOperationException("Este desenho tem uma máscara de recorte. É possível alterar a tinta ou excluir o desenho.");
        if (!next.Deleted && geometryChanged && (transformed.Left < -.01 || transformed.Bottom < -.01 ||
            transformed.Right > page.WidthPt + .01 || transformed.Top > page.HeightPt + .01 ||
            source.FormPath.Any(f => !f.ContainsPageBounds(page.DisplayToPage.TransformBounds(transformed)))))
            throw new InvalidOperationException("A nova posição ultrapassa a página ou o recorte do desenho.");
        var operators = new StringBuilder();
        if (!next.Deleted)
        {
            if (geometryChanged)
            {
                var change = ModelMatrix.Translation(-b.Left, -b.Bottom).Multiply(ModelMatrix.Scaling(next.ScaleX, next.ScaleY))
                    .Multiply(ModelMatrix.Translation(transformed.Left, transformed.Bottom));
                var m = source.Ctm.Multiply(toDisplay).Multiply(change).Multiply(page.DisplayToPage).Multiply(toLocal);
                operators.Append(FormattableString.Invariant($"{m.A:0.########} {m.B:0.########} {m.C:0.########} {m.D:0.########} {m.E:0.########} {m.F:0.########} cm\n"));
            }
            void Color(ModelColor? color, string op)
            {
                if (color is not { } c) return;
                operators.Append(CultureInfo.InvariantCulture, $"{c.R / 255d:0.######} {c.G / 255d:0.######} {c.B / 255d:0.######} {op}\n");
            }
            Color(next.Fill, "rg");
            Color(next.Stroke, "RG");
            if (operators.Length == 0) operators.Append(' ');
        }
        var state = new TextEditState(path.Id, source.StreamId, source.Range, null, 0, false, 0, 100, 0, 0, 0, 0,
            ModelColor.Black, false) { FormPath = source.FormPath };
        return new TextEditPlan(TextEditLevel.Native, true, "", state, [], null, 1, [], TextEncodingKind.Literal, 0, 0, false)
            { VectorPrefix = Encoding.ASCII.GetBytes(operators.ToString()) };
    }
}
