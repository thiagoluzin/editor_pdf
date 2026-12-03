using System.Windows;
using System.Windows.Controls;
using PDFStudio.DocumentModel;
using PDFStudio.OCR;
using PDFStudio.ScannedEdit;
using PDFStudio.UI.Viewing;
using SkiaSharp;

namespace PDFStudio.App;

internal partial class OcrReviewWindow : Window
{
    private sealed record Line(OCRObject Source)
    {
        public string Description => $"{Source.Confidence:P0} · {Source.Text}";
    }

    private readonly SKBitmap _raster;
    private readonly Dictionary<string, string> _changes = new();
    internal IReadOnlyDictionary<string, string> Corrections => _changes;

    internal OcrReviewWindow(OcrPage page, SKBitmap raster)
    {
        InitializeComponent();
        Title = $"Revisar texto digitalizado · Página {page.PageIndex + 1}";
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .94);
        _raster = raster;
        Lines.ItemsSource = page.Objects.Where(o => o.HasText).OrderBy(o => o.Confidence).Select(o => new Line(o)).ToArray();
        Lines.SelectedIndex = 0;
        Loaded += (_, _) => { Replacement.Focus(); Replacement.SelectAll(); };
    }

    private void SelectLine(object sender, SelectionChangedEventArgs e)
    {
        Scan.Source = null;
        if (Lines.SelectedItem is not Line line) return;
        var obj = line.Source;
        Replacement.Text = _changes.GetValueOrDefault(obj.Id, obj.Text);
        Previous.IsEnabled = Lines.SelectedIndex > 0;
        Next.IsEnabled = Lines.SelectedIndex + 1 < Lines.Items.Count;
        var bounds = new SKRectI(Math.Clamp((int)Math.Floor(obj.X) - 2, 0, _raster.Width),
            Math.Clamp((int)Math.Floor(obj.Y) - 2, 0, _raster.Height),
            Math.Clamp((int)Math.Ceiling(obj.X + obj.Width) + 2, 0, _raster.Width),
            Math.Clamp((int)Math.Ceiling(obj.Y + obj.Height) + 2, 0, _raster.Height));
        using var crop = new SKBitmap();
        if (bounds.IsEmpty || !_raster.ExtractSubset(crop, bounds)) return;
        var q = obj.Quad;
        if (q.LineHeight >= 1 && (Math.Abs(q.TopRight.Y - q.TopLeft.Y) > 1 || q.TopRight.X < q.TopLeft.X))
        {
            OcrPoint Local(OcrPoint p) => new(p.X - bounds.Left, p.Y - bounds.Top);
            var quad = new OcrQuad(Local(q.TopLeft), Local(q.TopRight), Local(q.BottomRight), Local(q.BottomLeft));
            using var pixels = SkiaInterop.ToBgr(crop);
            using var upright = OcrCrop.CropLine(pixels, quad);
            using var bitmap = SkiaBitmapBridge.ToBitmap(upright);
            Scan.Source = SkiaBitmapConverter.ToBitmapSource(bitmap);
        }
        else Scan.Source = SkiaBitmapConverter.ToBitmapSource(crop);
    }

    private void EditLine(object sender, TextChangedEventArgs e)
    {
        if (Lines.SelectedItem is not Line line) return;
        if (Replacement.Text == line.Source.Text) _changes.Remove(line.Source.Id);
        else _changes[line.Source.Id] = Replacement.Text;
    }

    private void PreviousLine(object sender, RoutedEventArgs e) => Lines.SelectedIndex--;
    private void NextLine(object sender, RoutedEventArgs e) => Lines.SelectedIndex++;
    private void ConfirmPage(object sender, RoutedEventArgs e) => DialogResult = true;
}
