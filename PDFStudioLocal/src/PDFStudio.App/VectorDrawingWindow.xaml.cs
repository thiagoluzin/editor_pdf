using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App;

public partial class VectorDrawingWindow : Window
{
    private readonly PdfViewerViewModel _viewer;
    private readonly PageModel _page;
    private readonly VectorPath[] _paths;
    private readonly Rectangle _outline = new() { Stroke = Brushes.DarkOrange, StrokeThickness = 1.5, IsHitTestVisible = false };
    private Point? _start;
    private Point _originalPosition;
    private bool _updating;
    private VectorPath? Selected => Drawings.SelectedIndex is var i && i >= 0 && i < _paths.Length ? _paths[i] : null;

    internal VectorDrawingWindow(PdfViewerViewModel viewer, PageModel page, System.Windows.Media.Imaging.BitmapSource? preview = null)
    {
        _viewer = viewer;
        _page = page;
        _paths = page.VectorPaths.Where(p => p.Source is { } site && !p.Appearance.Deleted &&
            site.Ctm.TryInvert(out _) && site.FormPath.All(f => !f.HasStructureParent || f.IsOnlyInvocation)).ToArray();
        InitializeComponent();
        Width = Math.Min(900, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(720, SystemParameters.WorkArea.Height * .9);
        Title += $" · Página {page.PageIndex + 1}";
        Surface.Width = page.WidthPt;
        Surface.Height = page.HeightPt;
        if ((preview ?? viewer.Pages[page.PageIndex].Image) is { } bitmap) Surface.Background = new ImageBrush(bitmap) { Stretch = Stretch.Fill };
        Surface.Children.Add(_outline);
        Drawings.ItemsSource = _paths.Select((p, i) => $"{i + 1} · {(p.IsFilled ? p.IsStroked ? "Preenchimento e contorno" : "Preenchimento" : "Contorno")} · {F(p.EditedBounds.Width)} × {F(p.EditedBounds.Height)} pt").ToArray();
        Drawings.SelectedIndex = _paths.Length > 0 ? 0 : -1;
        ApplyButton.IsEnabled = DeleteButton.IsEnabled = _paths.Length > 0;
        if (_paths.Length == 0) Status.Text = "Esta página não contém um desenho vetorial que possa ser editado separadamente.";
    }

    private static string F(double value) => value.ToString("0.######", CultureInfo.CurrentCulture);
    private static double Number(TextBox box) => double.TryParse(box.Text, NumberStyles.Float,
        CultureInfo.CurrentCulture, out var value) && double.IsFinite(value) ? value :
        throw new FormatException("Confira os valores da posição e da escala.");
    private static ModelColor? ColorOf(string text)
    {
        var value = text.Trim();
        if (value.Length == 0) return null;
        if (value.Length != 7 || value[0] != '#' || !int.TryParse(value.AsSpan(1), NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out var rgb)) throw new FormatException("Informe as cores no formato #RRGGBB.");
        return new ModelColor(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }
    private static string Hex(ModelColor? c) => c is { } v ? $"#{v.R:X2}{v.G:X2}{v.B:X2}" : "";

    private void SelectDrawing(object sender, SelectionChangedEventArgs e)
    {
        if (Selected is not { } path) return;
        _updating = true;
        var bounds = path.EditedBounds;
        LeftPt.Text = F(bounds.Left);
        TopPt.Text = F(_page.HeightPt - bounds.Top);
        WidthScale.Text = F(path.Appearance.ScaleX * 100);
        HeightScale.Text = F(path.Appearance.ScaleY * 100);
        FillHex.IsEnabled = path.IsFilled;
        StrokeHex.IsEnabled = path.IsStroked;
        FillHex.Text = Hex(path.Appearance.Fill);
        StrokeHex.Text = Hex(path.Appearance.Stroke);
        Status.Text = "";
        _updating = false;
        DrawOutline();
    }

    private void UpdateOutline(object sender, TextChangedEventArgs e) { if (!_updating) DrawOutline(); }
    private void DrawOutline()
    {
        if (Selected is not { } path || HeightScale is null) return;
        try
        {
            var left = Number(LeftPt);
            var top = Number(TopPt);
            _outline.Width = Math.Clamp(path.BoundingBox.Width * Number(WidthScale) / 100, 1.5, _page.WidthPt * 4);
            _outline.Height = Math.Clamp(path.BoundingBox.Height * Number(HeightScale) / 100, 1.5, _page.HeightPt * 4);
            Canvas.SetLeft(_outline, left); Canvas.SetTop(_outline, top);
        }
        catch (FormatException) { /* Allow an unfinished number while typing. */ }
    }
    private void BeginDrag(object sender, MouseButtonEventArgs e)
    {
        if (Selected is null) return;
        var p = e.GetPosition(Surface);
        int hit = DrawingAt(p);
        if (hit < 0) return;
        Drawings.SelectedIndex = hit;
        _start = p;
        _originalPosition = new(Canvas.GetLeft(_outline), Canvas.GetTop(_outline));
        Surface.CaptureMouse();
        e.Handled = true;
    }
    internal int DrawingAt(Point p)
    {
        for (int i = _paths.Length - 1; i >= 0; i--)
        {
            var path = _paths[i];
            var point = new ModelPoint(p.X, _page.HeightPt - p.Y);
            if (path == Selected)
            {
                // Numeric edits move the selection outline before the document is committed.
                var b = path.EditedBounds;
                double x = p.X - Canvas.GetLeft(_outline), y = p.Y - Canvas.GetTop(_outline);
                point = new(b.Left + (b.Width > 0 ? x * b.Width / _outline.Width : x),
                    b.Top - (b.Height > 0 ? y * b.Height / _outline.Height : y));
            }
            if (VectorOutlineHitTester.Contains(path, point, 2)) return i;
        }
        return -1;
    }
    private void Drag(object sender, MouseEventArgs e)
    {
        if (_start is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(Surface) - start;
        LeftPt.Text = F(_originalPosition.X + delta.X);
        TopPt.Text = F(_originalPosition.Y + delta.Y);
    }
    private void EndDrag(object sender, MouseButtonEventArgs e) => Surface.ReleaseMouseCapture();
    private void LostCapture(object sender, MouseEventArgs e) => _start = null;
    private void Delete(object sender, RoutedEventArgs e) { if (Selected is { } path) Commit(path, path.Appearance with { Deleted = true }); }
    private void Apply(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } path) return;
        try
        {
            var b = path.BoundingBox;
            double Read(TextBox field, double initial) => field.Text == F(initial) ? initial : Number(field);
            double sx = Read(WidthScale, path.Appearance.ScaleX * 100) / 100;
            double sy = Read(HeightScale, path.Appearance.ScaleY * 100) / 100;
            double x = Read(LeftPt, path.EditedBounds.Left) - b.Left;
            double y = _page.HeightPt - Read(TopPt, _page.HeightPt - path.EditedBounds.Top) - b.Bottom - b.Height * sy;
            Commit(path, new(x, y, sx, sy, ColorOf(FillHex.Text), ColorOf(StrokeHex.Text)));
        }
        catch (FormatException ex) { Status.Text = ex.Message; }
    }
    private void Commit(VectorPath path, VectorAppearance next)
    {
        try
        {
            if (path.Appearance != next) _viewer.Stack!.Push(new VectorPathEdit(_page, path, next));
            DialogResult = true;
        }
        catch (InvalidOperationException ex) { Status.Text = ex.Message; }
    }
}
