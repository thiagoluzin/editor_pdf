using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PDFStudio.Core.Pdf;

namespace PDFStudio.App;

public partial class LayerPreviewWindow : Window
{
    private PdfLayerPreview? _document;
    private readonly string _source;
    private readonly Func<string, string?>? _chooseDestination;
    private readonly CancellationTokenSource _cancel = new();
    private bool[] _visible = [];
    private int _page;
    private Task _work = Task.CompletedTask;
    private bool _closing;

    internal LayerPreviewWindow(string source, int page, Func<string, string?>? chooseDestination = null)
    {
        InitializeComponent();
        _source = source;
        _chooseDestination = chooseDestination;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .92);
        Loaded += (_, _) => _work = RunAsync(async () =>
        {
            _document = await PdfLayerPreview.OpenAsync(source, _cancel.Token);
            _page = Math.Clamp(page, 1, _document.Pages.Count);
            _visible = _document.Layers.Select(layer => layer.Visible).ToArray();
            foreach (var row in _document.Order)
            {
                var margin = new Thickness(5 + 12 * Math.Clamp(row.Depth, 0, 10), 4, 4, 4);
                if (row.LayerNumber is not int n || n < 1 || n > _visible.Length)
                { LayerList.Children.Add(new TextBlock { Text = row.Name, Margin = margin }); continue; }
                var check = new CheckBox { Content = row.Name, Tag = n - 1, IsChecked = _visible[n - 1], Margin = margin };
                check.Click += ToggleLayer;
                LayerList.Children.Add(check);
            }
            await RenderAsync();
        });
        Closing += OnClosing;
        Closed += (_, _) => { _document?.Dispose(); _cancel.Dispose(); };
    }

    private async Task RunAsync(Func<Task> action)
    {
        IsEnabled = false;
        try { await action(); }
        catch (OperationCanceledException) when (_cancel.IsCancellationRequested) { }
        catch (Exception ex) { Preview.Source = null; Status.Text = ex.Message; }
        finally { IsEnabled = true; }
    }

    private async Task RenderAsync()
    {
        if (_document is null) return;
        var pixels = await _document.RenderAsync(_page, _visible, _cancel.Token);
        _cancel.Token.ThrowIfCancellationRequested();
        using var stream = new MemoryStream(pixels);
        var image = new BitmapImage();
        image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = stream; image.EndInit(); image.Freeze();
        Preview.Source = image;
        PageNumber.Text = $"{_page} / {_document.Pages.Count}";
        Previous.IsEnabled = _page > 1;
        Next.IsEnabled = _page < _document.Pages.Count;
        Reset.IsEnabled = _visible.Length > 0;
        DiscardHiddenLayersButton.IsEnabled = _visible.Length > 0;
        Status.Text = LayerList.Children.Count == 0 ? "O documento não lista camadas para visualização." : "";
    }

    private void ToggleLayer(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        _visible[(int)box.Tag] = box.IsChecked == true;
        RefreshChecks();
        _work = RunAsync(RenderAsync);
    }
    private void ResetLayers(object sender, RoutedEventArgs e)
    {
        if (_document is null) return;
        _visible = _document.Layers.Select(layer => layer.Visible).ToArray();
        RefreshChecks();
        _work = RunAsync(RenderAsync);
    }
    private void RefreshChecks()
    {
        foreach (var box in LayerList.Children.OfType<CheckBox>()) box.IsChecked = _visible[(int)box.Tag];
    }
    private void Back(object sender, RoutedEventArgs e) { _page--; _work = RunAsync(RenderAsync); }
    private void Forward(object sender, RoutedEventArgs e) { _page++; _work = RunAsync(RenderAsync); }

    private void DiscardHiddenLayersClick(object sender, RoutedEventArgs e)
    {
        if (_document is null || _visible.Length == 0) return;
        var suggested = Path.Combine(
            Path.GetDirectoryName(_source) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.GetFileNameWithoutExtension(_source) + "-camadas-achatadas.pdf");
        string? destination = _chooseDestination is not null
            ? _chooseDestination(suggested)
            : PromptSaveFlattenedPdf(suggested);
        if (string.IsNullOrWhiteSpace(destination)) return;

        var snapshot = (bool[])_visible.Clone();
        _work = RunAsync(async () =>
        {
            Status.Text = "Descartando camadas ocultas e achatando camadas visíveis…";
            await PdfLayerFlattener.DiscardHiddenAndFlattenAsync(_source, destination, snapshot, _cancel.Token);
            Status.Text = $"Camadas ocultas descartadas em {Path.GetFileName(destination)}.";
        });
    }

    private string? PromptSaveFlattenedPdf(string suggested)
    {
        var picker = new SaveFileDialog
        {
            Title = "Salvar cópia sem camadas ocultas",
            Filter = "Arquivo PDF|*.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            InitialDirectory = Path.GetDirectoryName(suggested),
            FileName = Path.GetFileName(suggested)
        };
        return picker.ShowDialog(this) == true ? picker.FileName : null;
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_work.IsCompleted) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        _cancel.Cancel();
        await _work;
        Close();
    }
}
