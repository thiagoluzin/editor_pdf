using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PDFStudio.Core.Forms;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App;

public partial class FlatFormWindow : Window
{
    private readonly string _source;
    private readonly PageModel _page;
    private readonly CancellationTokenSource _closing = new();
    private IReadOnlyList<FlatFormMark> _marks = [];
    private byte[]? _picture;
    private string? _pictureExtension;
    private bool _updating;
    internal IReadOnlyList<FlatFormMark> Marks => _marks;
    private string SelectedKind => (Kind.SelectedItem as ComboBoxItem)?.Tag as string ?? "text";

    internal FlatFormWindow(string source, PdfViewerViewModel viewer, PageModel page)
    {
        _source = source;
        _page = page;
        InitializeComponent();
        Title = $"Preencher e assinar · Página {page.PageIndex + 1}";
        Width = Math.Min(1040, SystemParameters.WorkArea.Width * .95);
        Height = Math.Min(780, SystemParameters.WorkArea.Height * .92);
        Surface.Width = page.WidthPt;
        Surface.Height = page.HeightPt;
        if (viewer.Pages[page.PageIndex].Image is { } background) Surface.Background = new ImageBrush(background) { Stretch = Stretch.Fill };
        SetCoordinates(page.WidthPt / 2, page.HeightPt / 2);
        ShowFields();
        Closed += (_, _) => _closing.Cancel();
    }

    private void KindChanged(object sender, SelectionChangedEventArgs e) => ShowFields();
    private void ShowFields()
    {
        if (Accept is null) return;
        bool signature = SelectedKind is "signature" or "initials";
        Value.Visibility = SelectedKind == "text" || signature ? Visibility.Visible : Visibility.Collapsed;
        SizeField.Visibility = SelectedKind is "text" or "date" ? Visibility.Visible : Visibility.Collapsed;
        PictureButton.Visibility = Scan.Visibility = signature ? Visibility.Visible : Visibility.Collapsed;
        bool drawing = signature && DrawButton.IsChecked == true;
        DrawButton.Visibility = signature ? Visibility.Visible : Visibility.Collapsed;
        DrawingPanel.Visibility = drawing ? Visibility.Visible : Visibility.Collapsed;
        Value.IsEnabled = !signature || _picture is null && !drawing;
        PictureButton.IsEnabled = !drawing;
        Scan.IsEnabled = signature && _picture is not null && !drawing;
        MoveButton.IsEnabled = RemoveButton.IsEnabled = Accept.IsEnabled = !_updating && _marks.Count > 0;
    }

    private void DrawingChanged(object sender, RoutedEventArgs e) => ShowFields();
    private void UndoStroke(object sender, RoutedEventArgs e)
    {
        if (Ink.Strokes.Count > 0) Ink.Strokes.RemoveAt(Ink.Strokes.Count - 1);
    }
    private void ClearDrawing(object sender, RoutedEventArgs e) => Ink.Strokes.Clear();

    private byte[] RenderInk()
    {
        var bounds = Ink.Strokes.GetBounds();
        bounds.Inflate(2, 2);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.PushTransform(new TranslateTransform(-bounds.X, -bounds.Y));
            Ink.Strokes.Draw(context);
            context.Pop();
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(bounds.Width * 2), (int)Math.Ceiling(bounds.Height * 2), 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var data = new MemoryStream();
        encoder.Save(data);
        return data.ToArray();
    }

    private void PickImage(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        if (_picture is not null)
        {
            _picture = null;
            PictureButton.Content = "Escolher imagem…";
            ShowFields();
            return;
        }
        var dialog = new OpenFileDialog { Filter = "Imagem da assinatura|*.png;*.jpg;*.jpeg" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            using var stream = File.OpenRead(dialog.FileName);
            if (stream.Length > 4 * 1024 * 1024) { Status.Text = "Escolha uma imagem de até 4 MiB."; return; }
            var data = new byte[checked((int)stream.Length)];
            stream.ReadExactly(data);
            _picture = data;
            _pictureExtension = Path.GetExtension(dialog.FileName);
            PictureButton.Content = $"Remover {Path.GetFileName(dialog.FileName)}";
            ShowFields();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = ex.Message; }
    }

    private void SetCoordinates(double x, double y)
    {
        X.Text = x.ToString("0.###", CultureInfo.CurrentCulture);
        Y.Text = y.ToString("0.###", CultureInfo.CurrentCulture);
    }
    private async void OnPageClick(object sender, MouseButtonEventArgs e)
    {
        if (_updating) return;
        var point = e.GetPosition(Surface);
        SetCoordinates(point.X, point.Y);
        await PlaceAsync(false);
    }
    private async void AddAtCoordinates(object sender, RoutedEventArgs e) => await PlaceAsync(false);
    private async void MoveAtCoordinates(object sender, RoutedEventArgs e) => await PlaceAsync(true);

    internal async Task PlaceAsync(bool move)
    {
        if (_updating) return;
        if (!double.TryParse(X.Text, out var x) || !double.TryParse(Y.Text, out var y) || !double.IsFinite(x) ||
            !double.IsFinite(y) || x < 0 || y < 0 || x > _page.WidthPt || y > _page.HeightPt)
        { Status.Text = "Escolha uma posição dentro da página."; return; }
        var next = _marks.ToList();
        int current = Existing.SelectedIndex;
        if (move)
        {
            if (current < 0) return;
            next[current] = next[current] with { X = x, Y = y };
        }
        else
        {
            var kind = SelectedKind;
            double size = 12;
            if (kind is "text" or "date" && (!double.TryParse(FontSizeBox.Text, out size) || !double.IsFinite(size) || size is < 4 or > 300))
            { Status.Text = "O corpo deve ficar entre 4 e 300 pontos."; return; }
            bool signature = kind is "signature" or "initials";
            bool drawing = signature && DrawButton.IsChecked == true;
            if (drawing && Ink.Strokes.Count == 0) { Status.Text = "Desenhe a assinatura antes de inseri-la."; return; }
            var picture = drawing ? RenderInk() : signature ? _picture : null;
            string? text = kind == "text" || signature && picture is null ? Value.Text : null;
            if (text is not null && string.IsNullOrWhiteSpace(text)) { Status.Text = "Digite o texto a inserir."; return; }
            next.Add(new(kind, x, y, size, text, picture, drawing ? ".png" : _pictureExtension,
                picture != null && !drawing && Scan.IsChecked == true, kind == "date" ? DateOnly.FromDateTime(DateTime.Now) : null));
            current = next.Count - 1;
        }
        await PreviewAsync(next, current);
    }

    private async void RemoveSelected(object sender, RoutedEventArgs e)
    {
        if (_updating || Existing.SelectedIndex < 0) return;
        var next = _marks.ToList();
        next.RemoveAt(Existing.SelectedIndex);
        await PreviewAsync(next, Math.Min(Existing.SelectedIndex, next.Count - 1));
    }

    private async Task PreviewAsync(List<FlatFormMark> next, int selected)
    {
        _updating = true;
        ShowFields();
        Status.Text = "Atualizando a prévia…";
        var token = _closing.Token;
        var temp = Path.Combine(Path.GetTempPath(), $"pdfstudio-preenchimento-{Guid.NewGuid():N}.pdf");
        try
        {
            if (next.Count != 0) await FlatFormWriter.WriteAsync(_source, _page.PageIndex + 1, next, false, temp, token);
            var preview = await Task.Run(() =>
            {
                using var image = PdfiumDocumentService.RenderThumbnail(next.Count == 0 ? _source : temp, _page.PageIndex, 1440, false, token);
                return SkiaBitmapConverter.ToBitmapSource(image);
            }, token);
            token.ThrowIfCancellationRequested();
            _marks = next;
            Surface.Background = new ImageBrush(preview) { Stretch = Stretch.Fill };
            Existing.ItemsSource = next.Select((mark, index) => $"{index + 1} · {mark.Text ?? Kind.Items.Cast<ComboBoxItem>().First(item => Equals(item.Tag, mark.Kind)).Content}").ToList();
            Existing.SelectedIndex = selected;
            Status.Text = next.Count == 0 ? "Clique na página para inserir." : "Prévia atualizada. Clique em Concluir para aplicar.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { }
            _updating = false;
            ShowFields();
        }
    }

    private void Finish(object sender, RoutedEventArgs e)
    {
        if (!_updating && _marks.Count > 0) DialogResult = true;
    }
}
