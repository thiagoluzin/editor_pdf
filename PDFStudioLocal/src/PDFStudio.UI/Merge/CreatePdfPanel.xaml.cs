using System.IO;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PDFStudio.Core.Merge;
using PDFStudio.Core.Split;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;

namespace PDFStudio.UI.Merge;

/// <summary>
/// Tela CRIAR PDF. Só a ponte com a view — a lista e o pipeline estão em
/// <see cref="CreatePdfViewModel"/>.
/// </summary>
public partial class CreatePdfPanel : UserControl
{
    private static readonly SemaphoreSlim PreviewSlots = new(3);
    private readonly HashSet<Task> _previews = [];
    private readonly CancellationTokenSource _previewLifetime = new();
    private readonly Dictionary<(string Path, long Size, DateTime Modified, int Quality), Task<string>> _converted = [];
    private readonly HashSet<Image> _visiblePreviews = [];
    private DirectoryInfo? _previewFolder;
    private Task? _finishing;
    private bool _closing;
    private const string OrderFormat = "PDFStudio.Local.Combine.Order";
    private Point _mouseDown;
    private CreatePdfItemViewModel[] _dragCandidate = [];
    private CreatePdfItemViewModel[] _dragging = [];
    private long _lastDragScroll;

    private void LoadPreview(object sender, RoutedEventArgs e)
    {
        var image = (Image)sender;
        _visiblePreviews.Add(image);
        ShowPreview(image);
    }
    private void PreviewChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is Image { IsLoaded: true } image) ShowPreview(image);
    }
    private void UnloadPreview(object sender, RoutedEventArgs e)
    {
        var image = (Image)sender;
        _visiblePreviews.Remove(image);
        ClearPreview(image);
    }

    private static void ClearPreview(Image image)
    {
        if (image.Tag is CancellationTokenSource previous) previous.Cancel();
        image.Tag = image.Source = null;
        image.ToolTip = null;
    }

    private async void ShowPreview(Image image)
    {
        if (_closing) return;
        var task = RenderPreviewAsync(image);
        _previews.Add(task);
        try { await task; }
        finally { _previews.Remove(task); }
    }

    public Task FinishPreviewsAsync() => _finishing ??= ClosePreviewsAsync();

    private async Task ClosePreviewsAsync()
    {
        _closing = true;
        _previewLifetime.Cancel();
        try { await Task.WhenAll(_previews.Concat(_converted.Values)); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex.Message); }
        finally
        {
            _previewLifetime.Dispose();
            _previewFolder?.Delete(true);
        }
    }

    private Task<string> GetPreviewSource(CreatePdfItemViewModel item, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_closing) throw new OperationCanceledException(_previewLifetime.Token);
        if (item.Kind == MergeItemKind.Pdf) return Task.FromResult(item.Path);
        var file = new FileInfo(item.Path);
        var model = ViewModel ?? throw new InvalidOperationException("A lista de arquivos não está disponível.");
        var key = (file.FullName, file.Length, file.LastWriteTimeUtc, item.Kind == MergeItemKind.Image ? model.ImageEncodingQuality : 0);
        if (!_converted.TryGetValue(key, out var ready) || ready.IsFaulted || ready.IsCanceled)
        {
            _previewFolder ??= Directory.CreateTempSubdirectory("pdfstudio-previa-combinacao-");
            var output = Path.Combine(_previewFolder.FullName, Guid.NewGuid().ToString("N") + ".pdf");
            ready = _converted[key] = model.PreparePreviewAsync(item, output, _previewLifetime.Token);
        }
        return ready;
    }

    private async Task RenderPreviewAsync(Image image)
    {
        ClearPreview(image);
        if (image.DataContext is not CreatePdfItemViewModel item || item.Kind == MergeItemKind.Unsupported) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_previewLifetime.Token);
        image.Tag = request;
        try
        {
            await PreviewSlots.WaitAsync(request.Token);
            try
            {
                var path = await GetPreviewSource(item, request.Token);
                var selection = item.PageSelection;
                var preview = await Task.Run(() =>
                {
                    int FirstPage(int count)
                    {
                        if (string.IsNullOrWhiteSpace(selection)) return 0;
                        var parsed = PageRangeParser.ParseInOrder(selection, count);
                        if (parsed.HasErrors) throw new InvalidDataException(parsed.Errors[0].Message);
                        return parsed.Pages[0] - 1;
                    }
                    using var pixels = PdfiumDocumentService.RenderThumbnail(path, FirstPage, 220, false, request.Token);
                    return SkiaBitmapConverter.ToBitmapSource(pixels);
                }, request.Token);
                if (image.Tag == request) image.Source = preview;
            }
            finally { PreviewSlots.Release(); }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { if (image.Tag == request) image.ToolTip = $"Prévia indisponível. {ex.Message}"; }
        finally { if (image.Tag == request) image.Tag = null; }
    }
    public event EventHandler? ScanRequested;
    public event EventHandler? OpenDocumentsRequested;
    private void OpenDocumentsClick(object sender, RoutedEventArgs e) => OpenDocumentsRequested?.Invoke(this, EventArgs.Empty);
    public event EventHandler? CaptureRequested;
    private void CaptureClick(object sender, RoutedEventArgs e) => CaptureRequested?.Invoke(this, EventArgs.Empty);
    public event EventHandler? PasteRequested;
    public event EventHandler? BlankRequested;
    private void PasteClick(object sender, RoutedEventArgs e) => PasteRequested?.Invoke(this, EventArgs.Empty);
    private void BlankClick(object sender, RoutedEventArgs e) => BlankRequested?.Invoke(this, EventArgs.Empty);
    private void ScanClick(object sender, RoutedEventArgs e) => ScanRequested?.Invoke(this, EventArgs.Empty);
    public CreatePdfPanel()
    {
        InitializeComponent();
        SizeChanged += (_, e) => ConversionReport.MaxHeight = Math.Clamp((e.NewSize.Height - 300) * .5, 40, 120);
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is CreatePdfViewModel previous) previous.PropertyChanged -= EncodingChanged;
            if (e.NewValue is CreatePdfViewModel current) current.PropertyChanged += EncodingChanged;
        };
    }

    private void EncodingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CreatePdfViewModel.ImageEncodingQuality)) return;
        foreach (var image in _visiblePreviews)
            if (image.DataContext is CreatePdfItemViewModel { Kind: MergeItemKind.Image }) ShowPreview(image);
    }

    public bool GridView { get => ShowGrid.IsChecked == true; set => ShowGrid.IsChecked = value; }
    public double CardHeight { get => ThumbnailSize.Value; set => ThumbnailSize.Value = Math.Clamp(value, ThumbnailSize.Minimum, ThumbnailSize.Maximum); }

    private void SizeCards(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        FileList?.SetValue(ThumbnailsPanel.GridScaleProperty, e.NewValue / 110);
    }

    private void ResizeCardsWithWheel(object sender, MouseWheelEventArgs e)
    {
        if (!GridView || Keyboard.Modifiers != ModifierKeys.Control) return;
        CardHeight += 15 * Math.Sign(e.Delta);
        e.Handled = true;
    }

    private CreatePdfViewModel? ViewModel => DataContext as CreatePdfViewModel;

    private void OpenPreview(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: CreatePdfItemViewModel item } || item.Kind == MergeItemKind.Unsupported) return;
        var selection = item.PageSelection;
        new CombineFilePreview(item, token => GetPreviewSource(item, token).WaitAsync(token)) { Owner = Window.GetWindow(this) }.ShowDialog();
        if (_closing || selection == item.PageSelection) return;
        foreach (var image in _visiblePreviews)
            if (image.DataContext == item) ShowPreview(image);
    }

    private void RememberDrag(object sender, MouseButtonEventArgs e)
    {
        _dragCandidate = [];
        if (Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is not DependencyObject hit ||
            ItemsControl.ContainerFromElement(FileList, hit) is not ListBoxItem { Content: CreatePdfItemViewModel item } row) return;
        for (DependencyObject? node = hit; node != null && node != row; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node is ButtonBase or TextBoxBase) return;
        _mouseDown = e.GetPosition(FileList);
        _dragCandidate = row.IsSelected ? FileList.SelectedItems.Cast<CreatePdfItemViewModel>().ToArray() : [item];
    }

    private void StartDrag(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) { _dragCandidate = []; return; }
        var delta = e.GetPosition(FileList) - _mouseDown;
        if (_dragCandidate.Length == 0 || (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)) return;
        _dragging = _dragCandidate;
        _dragCandidate = [];
        try { DragDrop.DoDragDrop(FileList, new DataObject(OrderFormat, true), DragDropEffects.Move); }
        finally { _dragging = []; }
    }

    private void MoveSelectionByKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBoxBase) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && ViewModel?.UndoListCommand.CanExecute(null) == true)
        {
            ViewModel.UndoListCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (GridView && Keyboard.Modifiers == ModifierKeys.Control && key is Key.Add or Key.OemPlus or Key.Subtract or Key.OemMinus or Key.D0 or Key.NumPad0)
        {
            CardHeight = key switch { Key.Add or Key.OemPlus => CardHeight + 15, Key.Subtract or Key.OemMinus => CardHeight - 15, _ => 110 };
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.Alt || key is not (Key.Up or Key.Down)) return;
        var selected = FileList.SelectedItems.Cast<CreatePdfItemViewModel>().ToArray();
        if (selected.Length == 0) return;
        var indices = selected.Select(FileList.Items.IndexOf);
        int gap = key == Key.Up ? Math.Max(0, indices.Min() - 1) : Math.Min(FileList.Items.Count, indices.Max() + 2);
        RestoreGroupAfterMove(selected, gap);
        e.Handled = true;
    }

    internal void MoveFilesAt(IReadOnlyList<CreatePdfItemViewModel> files, Point position)
    {
        var hit = FileList.InputHitTest(position) as DependencyObject;
        var row = hit == null ? null : ItemsControl.ContainerFromElement(FileList, hit) as ListBoxItem;
        int gap = FileList.Items.Count;
        if (row != null)
        {
            var local = FileList.TranslatePoint(position, row);
            bool after = ShowGrid.IsChecked == true ? local.X >= row.ActualWidth / 2 : local.Y >= row.ActualHeight / 2;
            gap = FileList.ItemContainerGenerator.IndexFromContainer(row) + (after ? 1 : 0);
        }
        RestoreGroupAfterMove(files, gap);
    }

    private void RestoreGroupAfterMove(IReadOnlyList<CreatePdfItemViewModel> files, int gap)
    {
        if (ViewModel?.MoveFiles(files, gap) != true) return;
        FileList.SelectedItems.Clear();
        foreach (var item in files) FileList.SelectedItems.Add(item);
        FileList.ScrollIntoView(files[0]);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (_dragging.Length != 0 && e.Data.GetDataPresent(OrderFormat))
        {
            e.Effects = DragDropEffects.Move;
            var at = e.GetPosition(FileList);
            if (at.Y >= 0 && at.Y <= FileList.ActualHeight && (at.Y < 25 || at.Y > FileList.ActualHeight - 25)
                && Environment.TickCount64 - _lastDragScroll >= 75)
            {
                ScrollViewer? scroll = null;
                for (var node = FileList.InputHitTest(at) as Visual; node != null && node != FileList; node = VisualTreeHelper.GetParent(node) as Visual)
                    if (node is ScrollViewer viewer) scroll = viewer;
                if (scroll != null)
                {
                    if (at.Y < 25) scroll.LineUp(); else scroll.LineDown();
                    _lastDragScroll = Environment.TickCount64;
                }
            }
        }
        else e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (_dragging.Length != 0 && e.Data.GetDataPresent(OrderFormat))
        {
            MoveFilesAt(_dragging, e.GetPosition(FileList));
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            return;
        }
        if (ViewModel is null || !e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return;
        }

        if (e.Data.GetData(DataFormats.FileDrop) is not string[] arquivos)
        {
            return;
        }

        ViewModel.AddFiles(arquivos);
        e.Handled = true;
    }
}
