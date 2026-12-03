using System.Globalization;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;

namespace PDFStudio.UI.Viewing;

public sealed partial class PdfViewerViewModel
{
    private long? _writtenTextVersion;
    private IReadOnlyDictionary<TextObject,ModelQuad[]>? _writtenTextShapes;
    private IReadOnlyDictionary<TextObject,ModelQuad[]>? WrittenTextShapes =>
        _writtenTextVersion == Stack?.CurrentVersion ? _writtenTextShapes : null;

    public void SetWrittenTextShapes(long? version,IReadOnlyDictionary<TextObject,ModelQuad[]> shapes)
    {
        if (version != Stack?.CurrentVersion) return;
        bool refresh = shapes.Count > 0 || _writtenTextShapes?.Count > 0;
        var previous = refresh ? SelectedTextPosition() : null;
        bool updatePosition = previous is { } p && TextLeftPosition == DisplayCoordinate(p.X) && TextTopPosition == DisplayCoordinate(p.Y);
        _writtenTextVersion = version;
        _writtenTextShapes = shapes;
        if (refresh)
        {
            _pagesNeedingOverlay.UnionWith(_pagesWithObjectOverlays);
            RefreshOverlays();
            if (updatePosition) RefreshTextProperties();
        }
    }

    internal ModelQuad DisplayTextQuad(TextObject text)
    {
        if (WrittenTextShapes?.TryGetValue(text,out var shapes) == true)
            return shapes.Length == 1 ? shapes[0] : ModelQuad.FromBounds(shapes.Aggregate(ModelBounds.Empty,(b,q) => b.Union(q.Bounds)));
        return text.IsInserted && text.Quad.IsDegenerate ? ModelQuad.FromBounds(text.BoundingBox) : text.Quad;
    }

    public IRelayCommand<string> ConvertTextColorCommand { get; }
    public IAsyncRelayCommand PositionSelectedTextCommand { get; }
    public IAsyncRelayCommand ResizeTextBoxCommand { get; }
    public Func<PdfViewerViewModel, TextObject, ModelBounds, double, Task>? ResizeExistingParagraph { get; set; }
    public bool CanResizeTextBox => IsEditMode && Stack != null && SelectedObject is { CanMove: true } text &&
        (text.IsInserted || ResizeExistingParagraph != null && text.IsNativelyEditable && !string.IsNullOrWhiteSpace(text.CurrentText) &&
            text.WritingMode == WritingMode.Horizontal && text.TransformMatrix.A > 0 && Math.Abs(text.TransformMatrix.B) < .001);
    public bool CanSetTextBoxHeight => CanResizeTextBox && SelectedObject!.IsInserted;

    internal ModelBounds TextBoxBounds(PageModel page, TextObject text) => text.IsInserted ? text.BoundingBox :
        ParagraphClusterer.EditingRows(page, text).SelectMany(row => row)
            .Aggregate(ModelBounds.Empty, (box, run) => box.Union(DisplayTextQuad(run).Bounds));

    public void SelectResizedParagraph(PageModel page, ModelBounds bounds)
    {
        var candidates = page.TextObjects.Where(t => bounds.Contains(t.BoundingBox.CenterX, t.BoundingBox.CenterY));
        var first = page.Rotation switch
        {
            90 => candidates.OrderByDescending(t => t.BoundingBox.Right).ThenByDescending(t => t.BoundingBox.Top),
            180 => candidates.OrderBy(t => t.BoundingBox.Bottom).ThenByDescending(t => t.BoundingBox.Right),
            270 => candidates.OrderBy(t => t.BoundingBox.Left).ThenBy(t => t.BoundingBox.Bottom),
            _ => candidates.OrderByDescending(t => t.BoundingBox.Top).ThenBy(t => t.BoundingBox.Left)
        };
        SetSelectedObject(first.FirstOrDefault());
    }
    public string TextBoxWidth { get; set => SetProperty(ref field, value); } = "";
    public string TextBoxHeight { get; set => SetProperty(ref field, value); } = "";
    public Func<PdfViewerViewModel, IReadOnlyList<TextObject>, int?, ModelPoint, Task>? TransferTextToPosition { get; set; }
    public Func<PdfViewerViewModel, IReadOnlyList<TextObject>, int, ModelPoint, Task>? PlaceTextAtPoint { get; set; }

    internal IReadOnlyList<TextObject> CommitTextForPlacement()
    {
        if (TextDraft is not { } draft || GetPageModel(draft.PageIndex) is not { } page) return [];
        bool inserting = IsInsertingText;
        if (inserting && string.IsNullOrWhiteSpace(draft.Text))
        {
            draft.Warning = "Digite o texto que deseja posicionar.";
            return [];
        }
        var anchor = SelectedObject;
        IReadOnlyList<TextObject> members = inserting ? [] : draft.ParagraphLines ?? MovableTextLines(page);
        if (!inserting && (members.Count == 0 || members.Any(line => !line.CanMove))) return [];
        // Reflow can add runs to the paragraph. An insertion creates a new block.
        var before = inserting || draft.ParagraphLines != null ? page.InsertedTextObjects.ToHashSet() : null;
        if (!CommitPendingText()) return [];
        var lines = members.Where(line => line.CanMove && line.CurrentText.Length != 0).ToList();
        if (before != null) lines.AddRange(page.InsertedTextObjects.Where(line => !before.Contains(line) && line.CanMove));
        if (lines.Count == 0) return [];
        if (inserting)
        {
            IsInsertMode = false;
            IsEditMode = true;
        }
        if (anchor == null || !lines.Contains(anchor)) SetSelectedObject(lines[0]);
        return lines;
    }
    public string TextDestinationPage { get; set => SetProperty(ref field, value); } = string.Empty;
    public string TextLeftPosition
    {
        get;
        set { if (SetProperty(ref field, value)) OnPropertyChanged(nameof(TextLeftPt)); }
    } = string.Empty;
    public string TextTopPosition
    {
        get;
        set { if (SetProperty(ref field, value)) OnPropertyChanged(nameof(TextTopPt)); }
    } = string.Empty;
    public string TextLeftPt
    {
        get => ConvertCoordinate(TextLeftPosition, GridSettings.Unit, RulerUnit.Points);
        set => TextLeftPosition = ConvertCoordinate(value, RulerUnit.Points, GridSettings.Unit);
    }
    public string TextTopPt
    {
        get => ConvertCoordinate(TextTopPosition, GridSettings.Unit, RulerUnit.Points);
        set => TextTopPosition = ConvertCoordinate(value, RulerUnit.Points, GridSettings.Unit);
    }

    private bool CanConvertTextColor(string? name) => CanEditSelectedText && Stack != null &&
        SelectedObject is { } text && (!text.FillColorUnresolved || text.CurrentFillColor.HasValue) &&
        Enum.TryParse<PdfDeviceColorSpace>(name, out var space) && Enum.IsDefined(space) && space.ToString() != text.EffectiveColorSpace;

    private void ConvertTextColor(string? name)
    {
        if (!CommitPendingText() || !CanConvertTextColor(name) || SelectedObject is not { } text) return;
        var space = Enum.Parse<PdfDeviceColorSpace>(name!);
        var color = text.CurrentFillColor ?? text.FillColor;
        if (space == PdfDeviceColorSpace.DeviceGray) color = color.ToGray();
        var request = new TextStyleRequest(FillColor: color, ColorSpace: space);
        var page = GetPageModel(text.PageIndex);
        var preview = TextStylePlanner.Preview(text, request, _textEngine, page is null ? null : EditPlanBuilder.Obstacles(page));
        if (preview.CanApply) ApplyTextStyle(request, preview);
        else EditMessage = preview.Reason;
    }

    public Point PositionOnScreen(ModelBounds b, PageModel page)
    {
        return ViewRotation switch
        {
            90 => new(b.Bottom, b.Left),
            180 => new(page.WidthPt - b.Right, b.Bottom),
            270 => new(page.HeightPt - b.Top, page.WidthPt - b.Right),
            _ => new(b.Left, page.HeightPt - b.Top)
        };
    }

    public ModelPoint TextPlacementOffset(ModelBounds anchor, PageModel page, ModelPoint position)
    {
        var current = PositionOnScreen(anchor, page);
        var (dx, down) = ScreenDeltaToPage(position.X - current.X, position.Y - current.Y);
        return new(dx, -down);
    }

    public TextInsertionPlan WrittenInsertionLayout(TextObject block) =>
        _textEngine.PlanInsertion(EditPlanBuilder.InsertionRequestOf(block)).Insertion ??
        throw new InvalidOperationException("Não foi possível localizar a composição do bloco inserido.");

    public bool ApplyWrittenTextPosition(IReadOnlyList<TextObject> lines, ModelPoint delta, ModelPoint topLeft)
    {
        if (!ApplyTextTranslation(lines, delta)) return false;
        TextLeftPt = topLeft.X.ToString("0.####", CultureInfo.CurrentCulture);
        TextTopPt = topLeft.Y.ToString("0.####", CultureInfo.CurrentCulture);
        EditMessage = "Texto reposicionado.";
        return true;
    }

    private Point? SelectedTextPosition() => SelectedObject is { } text && GetPageModel(text.PageIndex) is { } page
            ? PositionOnScreen(DisplayTextQuad(text).Bounds, page) : null;

    private static string Coordinate(double value) => value.ToString("0.####",CultureInfo.CurrentCulture);
    private string DisplayCoordinate(double value) => ConvertCoordinate(Coordinate(value), RulerUnit.Points, GridSettings.Unit);

    private static bool ReadCoordinate(string field, out double value) =>
        double.TryParse(field.Trim().Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    private static string ConvertCoordinate(string input, RulerUnit from, RulerUnit to)
    {
        if (from == to || !ReadCoordinate(input, out var value)) return input;
        return (value * PageGridSettings.PointsPerUnit(from) / PageGridSettings.PointsPerUnit(to))
            .ToString("0.########", CultureInfo.CurrentCulture);
    }

    private void RefreshTextProperties()
    {
        var point = SelectedTextPosition();
        TextLeftPt = point.HasValue ? Coordinate(point.Value.X) : string.Empty;
        TextTopPt = point.HasValue ? Coordinate(point.Value.Y) : string.Empty;
        OnPropertyChanged(nameof(Description));
        ConvertTextColorCommand.NotifyCanExecuteChanged();
        PositionSelectedTextCommand.NotifyCanExecuteChanged();
        TextBoxWidth = "";
        if (CanResizeTextBox && SelectedObject is { } block && GetPageModel(block.PageIndex) is { } page)
        {
            var bounds = TextBoxBounds(page, block);
            TextBoxWidth = DisplayCoordinate(!block.IsInserted && page.Rotation is 90 or 270 ? bounds.Height : bounds.Width);
        }
        TextBoxHeight = "";
        OnPropertyChanged(nameof(CanResizeTextBox));
        OnPropertyChanged(nameof(CanSetTextBoxHeight));
        ResizeTextBoxCommand.NotifyCanExecuteChanged();
    }

    private async Task ResizeTextBox()
    {
        double factor = PageGridSettings.PointsPerUnit(GridSettings.Unit);
        double? height = null;
        if (!ReadCoordinate(TextBoxWidth, out var width))
        {
            EditMessage = $"Informe a largura em {GridSettings.Suffix}.";
            return;
        }
        if (!string.IsNullOrWhiteSpace(TextBoxHeight))
        {
            if (!ReadCoordinate(TextBoxHeight, out var h))
            {
                EditMessage = $"Informe a altura em {GridSettings.Suffix} ou deixe o campo em branco.";
                return;
            }
            height = h * factor;
        }
        await ResizeSelectedTextBox(width * factor, height);
    }

    internal async Task ResizeSelectedTextBox(double width, double? height)
    {
        if (!CanResizeTextBox || !CommitPendingText() || SelectedObject is not { } text ||
            GetPageModel(text.PageIndex) is not { } page || Stack is not { } stack) return;
        try
        {
            if (!text.IsInserted && ResizeExistingParagraph is { } resize)
            {
                await resize(this, text, DisplayTextQuad(text).Bounds, width);
                return;
            }
            var command = new ResizeInsertedTextCommand(text, page, width, height, _textEngine);
            if (command.Bounds != text.BoundingBox) stack.Push(command);
            EditMessage = $"Caixa de {DisplayCoordinate(command.Bounds.Width)} × {DisplayCoordinate(command.Bounds.Height)} {GridSettings.Suffix} · {command.LineCount} linha(s).";
        }
        catch (InvalidOperationException error) { EditMessage = error.Message; }
    }

    private async Task PositionSelectedText()
    {
        if (!ReadCoordinate(TextLeftPt, out var x) || !ReadCoordinate(TextTopPt, out var y))
        {
            EditMessage = $"Informe a distância da esquerda e do topo em {GridSettings.Suffix}.";
            return;
        }
        string destination = TextDestinationPage.Trim();
        int number = 0;
        if (destination.Length > 0 && (!int.TryParse(destination, NumberStyles.None, CultureInfo.CurrentCulture, out number) || number < 1))
        {
            EditMessage = "Informe o número da página de destino.";
            return;
        }
        if (!CommitPendingText() || SelectedObject is not { CanMove: true } text || GetPageModel(text.PageIndex) is not { } page) return;
        var selected = MovableTextLines(page);
        if (selected.Count == 0) { EditMessage = "O parágrafo contém uma linha com posição fixa."; return; }
        if (number > 0 || TransferTextToPosition != null && selected.Any(line => !line.IsInserted && line.HasEditedAppearance))
        {
            if (TransferTextToPosition != null) await TransferTextToPosition(this, selected, number > 0 ? number : null, new(x, y));
            else EditMessage = "Abra o documento no editor principal para mover o texto entre páginas.";
            return;
        }
        var offset = TextPlacementOffset(text.BoundingBox, page, new(x, y));
        double dx = offset.X, down = -offset.Y;
        if (Math.Abs(dx) < .00005) dx = 0;
        if (Math.Abs(down) < .00005) down = 0;
        if (dx == 0 && down == 0) return;
        var b = selected.Select(line => line.BoundingBox).Aggregate((a, next) => a.Union(next));
        if (dx < Math.Min(0, -b.Left) || dx > Math.Max(0, page.WidthPt - b.Right) ||
            -down < Math.Min(0, -b.Bottom) || -down > Math.Max(0, page.HeightPt - b.Top))
        {
            EditMessage = "Essa posição deixaria parte do texto fora da página.";
            return;
        }
        PreviewTextMove(dx * Zoom, down * Zoom);
        if (FinishTextMove(true)) EditMessage = "Texto reposicionado.";
    }
}
