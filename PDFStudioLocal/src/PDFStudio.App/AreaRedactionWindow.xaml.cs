using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using PDFStudio.Core.Redaction;
using PDFStudio.Core.Split;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App;

public partial class AreaRedactionWindow : Window
{
    private readonly Func<SkiaSharp.SKBitmap, int, CancellationToken, PDFStudio.DocumentModel.OcrPage>? _recognize;
    private readonly string _source, _document;
    private readonly HashSet<string> _protected;
    private readonly List<RedactedPdfPublication.Area[]> _marks = [];
    internal IEnumerable<RedactedPdfPublication.Area> ActiveAreas => _marks.Take(_applied).SelectMany(group => group);
    private readonly CancellationTokenSource _cancel = new();
    private IPdfDocument? _pdf;
    private int _page, _applied;
    private bool _busy, _closing;
    private string[] _codeSet = RedactionCodesWindow.Foia;
    private string[] _selectedCodes = [];
    private Point? _start;
    private Rectangle? _rubber;
    private Task _work = Task.CompletedTask;
    public string? SavedPath { get; private set; }

    public AreaRedactionWindow(string source, string document, int page, IEnumerable<string> open,
        Func<SkiaSharp.SKBitmap, int, CancellationToken, PDFStudio.DocumentModel.OcrPage>? recognize = null)
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * 0.94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * 0.92);
        SizeChanged += (_, _) => OptionsScroll.MaxHeight = ActualHeight * 0.32;
        _recognize = recognize;
        KeepSearchable.IsEnabled = recognize is not null;
        _source = source;
        _document = document;
        _page = page;
        _protected = open.Append(source).Append(document).Select(System.IO.Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Loaded += (_, _) => _work = ShowPage(page);
        Closing += OnClosing;
        Closed += (_, _) => { _pdf?.Dispose(); _cancel.Dispose(); };
        SyncButtons();
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closing) { e.Cancel = !_work.IsCompleted; return; }
        if (SavedPath is not null) return;
        if (_applied > 0 && MessageBox.Show(this, "Descartar as áreas marcadas?", Title, MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) { e.Cancel = true; return; }
        if (!_work.IsCompleted)
        {
            e.Cancel = true;
            _closing = true;
            _cancel.Cancel();
            await _work;
            _ = Dispatcher.BeginInvoke(() => { if (IsVisible) Close(); });
        }
    }

    private async Task ShowPage(int page)
    {
        _busy = true;
        SyncButtons();
        try
        {
            _pdf ??= await Task.Run(() => new PdfiumDocumentService().Open(_source), _cancel.Token);
            page = Math.Clamp(page, 0, _pdf.PageCount - 1);
            var frame = await Task.Run(() =>
            {
                var size = _pdf.GetPageSize(page);
                using var bitmap = _pdf.RenderPage(page, Math.Min(2, 1600 / Math.Max(size.Width, size.Height)), _cancel.Token);
                return SkiaBitmapConverter.ToBitmapSource(bitmap);
            }, _cancel.Token);
            Paper.Width = frame.PixelWidth;
            Paper.Height = frame.PixelHeight;
            PageImage.Source = frame;
            _page = page;
            PageLabel.Text = $"Página {page + 1} de {_pdf.PageCount}";
            DrawAreas();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { _busy = false; SyncButtons(); }
    }

    internal RedactionAppearance Appearance => new(
        SkiaSharp.SKColor.Parse((MaskFill.SelectedItem as ComboBoxItem)?.Tag as string ?? "#000000"),
        MaskLabel.Text, RepeatLabel.IsChecked == true);
    private void ChangeAppearance(object sender, RoutedEventArgs e)
    {
        if (IsLoaded && _pdf is not null && !_busy) DrawAreas();
    }
    private void ChooseCodes(object sender, RoutedEventArgs e)
    {
        var dialog = new RedactionCodesWindow(_codeSet, _selectedCodes) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        UseCodes(dialog.Codes, dialog.SelectedCodes);
    }

    internal void UseCodes(string[] codes, string[] selected)
    {
        _codeSet = codes;
        _selectedCodes = selected;
        ActiveCodes.Text = string.Join(" · ", selected);
    }
    private void DrawAreas()
    {
        Overlay.Children.Clear();
        var marked = ActiveAreas.Where(a => a.PageIndex == _page).ToList();
        if (marked.Count > 0 && Paper.Width > 0 && Paper.Height > 0 && _pdf is not null)
        {
            using var bitmap = new SkiaSharp.SKBitmap((int)Paper.Width, (int)Paper.Height);
            using var canvas = new SkiaSharp.SKCanvas(bitmap);
            canvas.Clear(SkiaSharp.SKColors.Transparent);
            var appearance = Appearance;
            float scale = (float)(Paper.Width / _pdf.GetPageSize(_page).Width);
            foreach (var mark in marked)
                mark.WithCodes(appearance).Paint(canvas, new((float)Math.Floor(mark.Left * Paper.Width), (float)Math.Floor(mark.Top * Paper.Height),
                    (float)Math.Ceiling(mark.Right * Paper.Width), (float)Math.Ceiling(mark.Bottom * Paper.Height)), scale);
            canvas.Flush();
            Overlay.Children.Add(new Image { Source = SkiaBitmapConverter.ToBitmapSource(bitmap), Width = Paper.Width, Height = Paper.Height, IsHitTestVisible = false });
        }
        Status.Text = $"{ActiveAreas.Count()} área(s) marcada(s) no documento.";
        SyncButtons();
    }
    private void Draw(Point a, Point b, Rectangle shape)
    {
        if (shape.Parent is null) Overlay.Children.Add(shape);
        Canvas.SetLeft(shape, Math.Min(a.X, b.X) * Paper.Width);
        Canvas.SetTop(shape, Math.Min(a.Y, b.Y) * Paper.Height);
        shape.Width = Math.Abs(a.X - b.X) * Paper.Width;
        shape.Height = Math.Abs(a.Y - b.Y) * Paper.Height;
    }
    private Point Location(MouseEventArgs e)
    {
        var p = e.GetPosition(Overlay);
        return new(Math.Clamp(p.X / Paper.Width, 0, 1), Math.Clamp(p.Y / Paper.Height, 0, 1));
    }
    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        if (_busy || PageImage.Source is null || !Overlay.CaptureMouse()) return;
        _start = Location(e);
        var fill = Appearance.Fill;
        _rubber = new Rectangle { Fill = new SolidColorBrush(Color.FromRgb(fill.Red, fill.Green, fill.Blue)) };
        e.Handled = true;
    }
    private void MoveDrag(object sender, MouseEventArgs e)
    {
        if (_start is { } start && _rubber is not null) Draw(start, Location(e), _rubber);
    }
    private void EndDrag(object sender, MouseButtonEventArgs e)
    {
        if (_start is not { } start) return;
        var end = Location(e);
        if (Math.Abs(start.X - end.X) * Paper.Width >= 1 && Math.Abs(start.Y - end.Y) * Paper.Height >= 1)
        {
            AddMark([new(_page, Math.Min(start.X, end.X), Math.Min(start.Y, end.Y), Math.Max(start.X, end.X), Math.Max(start.Y, end.Y))]);
        }
        Overlay.ReleaseMouseCapture();
        DrawAreas();
    }
    private void AddMark(RedactedPdfPublication.Area[] group)
    {
        if (_selectedCodes.Length > 0)
        {
            string caption = string.Join(" · ", _selectedCodes);
            group = group.Select(area => area with { CodeCaption = caption }).ToArray();
        }
        _marks.RemoveRange(_applied, _marks.Count - _applied);
        _marks.Add(group);
        _applied++;
    }
    private void MarkPages(object sender, RoutedEventArgs e)
    {
        if (_busy || _pdf is null) return;
        var range = PageRangeParser.Parse(string.IsNullOrWhiteSpace(PageRange.Text) ? (_page + 1).ToString() : PageRange.Text, _pdf.PageCount);
        if (range.HasErrors) { Status.Text = range.Errors[0].Message; return; }
        var covered = ActiveAreas.Where(a => a.CoversPage).Select(a => a.PageIndex).ToHashSet();
        var group = range.Pages.Where(page => !covered.Contains(page - 1))
            .Select(page => new RedactedPdfPublication.Area(page - 1, 0, 0, 1, 1)).ToArray();
        if (group.Length == 0) { Status.Text = "As páginas selecionadas já estão marcadas."; return; }
        AddMark(group);
        _work = ShowPage(group[0].PageIndex);
    }
    internal void OpenSearch()
    {
        SearchOptions.IsExpanded = true;
        Loaded += (_, _) => SearchPhrase.Focus();
    }

    private void ChangePattern(object sender, SelectionChangedEventArgs e)
    {
        if (SearchPhrase is null || MatchCase is null) return;
        SearchPhrase.IsEnabled = MatchCase.IsEnabled = PatternPicker.SelectedIndex < 2;
    }

    private void MarkText(object sender, RoutedEventArgs e)
    {
        if (_busy || _pdf is null) return;
        bool usePattern = PatternPicker.SelectedIndex != 0;
        var preset = Enum.TryParse<RedactionPreset>((PatternPicker.SelectedItem as ComboBoxItem)?.Tag as string, out var selected)
            ? selected : RedactionPreset.Custom;
        if (preset == RedactionPreset.Custom && string.IsNullOrWhiteSpace(SearchPhrase.Text)) { SearchPhrase.Focus(); return; }
        if (!int.TryParse(KeepSuffix.Text, out var keep) || keep < 0) { Status.Text = "Informe quantos caracteres finais devem permanecer visíveis."; return; }
        string phrase = SearchPhrase.Text;
        bool matchCase = MatchCase.IsChecked == true;
        _work = Locate();
        async Task Locate()
        {
            _busy = true;
            SyncButtons();
            Status.Text = "Localizando as ocorrências no documento…";
            try
            {
                var matches = await Task.Run(() => usePattern
                    ? PdfTextRegionSearch.FindPattern(_source, preset, phrase, keep, matchCase, _cancel.Token)
                    : PdfTextRegionSearch.Find(_source, phrase, keep, matchCase, _cancel.Token), _cancel.Token);
                if (matches.Count == 0) { Status.Text = "Nenhuma ocorrência encontrada no texto pesquisável."; return; }
                var group = matches.SelectMany(RedactedPdfPublication.Area.FromMatch).Distinct().ToArray();
                AddMark(group);
                await ShowPage(group[0].PageIndex);
                Status.Text = $"{matches.Count} ocorrência(s) marcada(s). Confira as áreas antes de salvar a cópia.";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Status.Text = ex.Message; }
            finally { _busy = false; SyncButtons(); }
        }
    }
    private void LostDrag(object sender, MouseEventArgs e)
    {
        if (_rubber is not null) Overlay.Children.Remove(_rubber);
        _rubber = null;
        _start = null;
    }
    private void SyncButtons()
    {
        Back.IsEnabled = !_busy && _page > 0;
        Next.IsEnabled = !_busy && _pdf is not null && _page < _pdf.PageCount - 1;
        UndoButton.IsEnabled = PublishButton.IsEnabled = !_busy && _applied > 0;
        RedoButton.IsEnabled = !_busy && _applied < _marks.Count;
        MarkPagesButton.IsEnabled = MarkTextButton.IsEnabled = !_busy && _pdf is not null;
        Overlay.IsEnabled = !_busy;
        AppearanceOptions.IsEnabled = !_busy;
    }
    private void GoBack(object sender, RoutedEventArgs e) => _work = ShowPage(_page - 1);
    private void GoForward(object sender, RoutedEventArgs e) => _work = ShowPage(_page + 1);
    private void Undo(object sender, RoutedEventArgs e) { _applied--; _work = ShowPage(_marks[_applied][0].PageIndex); }
    private void Redo(object sender, RoutedEventArgs e) { var page = _marks[_applied++][0].PageIndex; _work = ShowPage(page); }
    private async void Publish(object sender, RoutedEventArgs e)
    {
        var picker = new SaveFileDialog { Filter = "Arquivo PDF|*.pdf", DefaultExt = ".pdf", AddExtension = true, OverwritePrompt = true,
            InitialDirectory = System.IO.Path.GetDirectoryName(_document), FileName = System.IO.Path.GetFileNameWithoutExtension(_document) + "-com-tarjas.pdf" };
        if (picker.ShowDialog(this) != true) return;
        if (_protected.Contains(System.IO.Path.GetFullPath(picker.FileName))) { Status.Text = "Escolha um nome diferente dos documentos abertos."; return; }
        _busy = true;
        SyncButtons();
        Status.Text = "Gravando as páginas com as tarjas incorporadas à imagem…";
        var areas = ActiveAreas.ToArray();
        var appearance = Appearance;
        var recognize = KeepSearchable.IsChecked == true ? _recognize : null;
        _work = Write();
        await _work;
        if (SavedPath is not null && !_closing) DialogResult = true;
        async Task Write()
        {
            try
            {
                await Task.Run(() => RedactedPdfPublication.PublishAreas(_source, picker.FileName, areas, _cancel.Token, recognize, appearance), _cancel.Token);
                SavedPath = picker.FileName;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Status.Text = ex.Message; }
            finally { _busy = false; SyncButtons(); }
        }
    }
}
