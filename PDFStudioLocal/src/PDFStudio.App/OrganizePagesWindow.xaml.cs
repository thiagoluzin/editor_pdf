using System.Windows;
using System.Windows.Input;
using System.Globalization;
using System.IO;
using PDFStudio.App.ViewModels;
using PDFStudio.Core;
using PDFStudio.Core.Split;

namespace PDFStudio.App;

internal partial class OrganizePagesWindow : Window
{
    internal OrganizePagesWindow(MainViewModel model, string? preferenceFile = null)
    {
        InitializeComponent();
        DataContext = model;
        string path = preferenceFile ?? Path.Combine(AppPaths.LocalAppDataRoot, "zoom-miniaturas.txt");
        try
        {
            if (File.Exists(path) && double.TryParse(File.ReadAllText(path), NumberStyles.Float, CultureInfo.InvariantCulture,
                out double saved) && saved is >= 0.5 and <= 2) ThumbnailZoom.Value = saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Serilog.Log.Debug(ex, "Falha ao ler o tamanho das miniaturas."); }
        double initial = ThumbnailZoom.Value;
        Closed += (_, _) =>
        {
            DataContext = null;
            if (ThumbnailZoom.Value == initial) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temp, ThumbnailZoom.Value.ToString("R", CultureInfo.InvariantCulture));
                    File.Move(temp, path, true);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Serilog.Log.Debug(ex, "Falha ao salvar o tamanho das miniaturas."); }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            switch (e.Key)
            {
                case Key.Add: case Key.OemPlus: ThumbnailZoom.Value += 0.1; break;
                case Key.Subtract: case Key.OemMinus: ThumbnailZoom.Value -= 0.1; break;
                case Key.D0: case Key.NumPad0: ThumbnailZoom.Value = 1; break;
                default: return;
            }
            e.Handled = true;
        };
        Organizer.PreviewKeyDown += async (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control || e.Key is not (Key.C or Key.X or Key.V)) return;
            e.Handled = true;
            await TransferAsync(e.Key);
        };
        Organizer.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control || e.Delta == 0) return;
            ThumbnailZoom.Value += Math.Sign(e.Delta) * 0.1;
            e.Handled = true;
        };
    }

    internal Func<int?, Task>? PasteAfter { get; init; }

    private async void CopyPages(object sender, RoutedEventArgs e) => await TransferAsync(Key.C);
    private async void CutPages(object sender, RoutedEventArgs e) => await TransferAsync(Key.X);
    private async void PastePages(object sender, RoutedEventArgs e) => await TransferAsync(Key.V);

    private async Task TransferAsync(Key key)
    {
        if (DataContext is not MainViewModel { IsBusy: false, Thumbnails: { } thumbnails } model) return;
        var pages = thumbnails.SelectedDisplayPages();
        IsEnabled = false;
        try
        {
            if (key == Key.V)
            {
                if (PasteAfter is not null) await PasteAfter(pages.Count > 0 ? pages[^1] : null);
            }
            else if (pages.Count == 0) { SelectionFeedback.Text = "Selecione as páginas."; return; }
            else await model.CopySelectedPagesAsync(pages, key == Key.X, data => Clipboard.SetDataObject(data, true));
            SelectionFeedback.Text = model.StatusText;
        }
        finally { IsEnabled = true; }
    }

    private void OnRangeKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        SelectPages(sender, e);
        e.Handled = true;
    }

    private async void SetTabOrder(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel { Thumbnails: { } thumbs } model) return;
        var pages = thumbs.SelectedDisplayPages();
        await model.SetPageTabOrderAsync(pages, current =>
        {
            var dialog = new PageTabOrderWindow(pages, current) { Owner = this };
            return dialog.ShowDialog() == true ? dialog.Order : null;
        });
        SelectionFeedback.Text = model.StatusText;
    }

    private async void ExtractPages(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel { Viewer: { } viewer, Thumbnails: { } thumbnails } model) return;
        var pages = thumbnails.SelectedDisplayPages();
        if (pages.Count == 0) { SelectionFeedback.Text = "Selecione as páginas que deseja extrair."; return; }
        var options = new ExtractPagesWindow(viewer.FilePath, pages.Count, thumbnails.Items.Count) { Owner = this };
        if (options.ShowDialog() != true) return;
        IsEnabled = false;
        try
        {
            await model.ExtractSelectedPagesAsync(pages, options.Destination, options.SeparateFiles.IsChecked == true, options.RemovePages.IsChecked == true);
            SelectionFeedback.Text = model.StatusText;
        }
        finally { IsEnabled = true; }
    }

    private void SelectPages(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel { Thumbnails: { } thumbnails } || thumbnails.Items.Count == 0) return;
        var pages = thumbnails.Items.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(RangeText.Text))
        {
            var parsed = PageRangeParser.Parse(RangeText.Text, thumbnails.Items.Count);
            if (parsed.HasErrors) { SelectionFeedback.Text = parsed.Errors[0].Message; return; }
            var numbers = parsed.Pages.ToHashSet();
            pages = pages.Where(p => numbers.Contains(p.DisplayNumber));
        }
        var selected = pages.Where(p => PageFilter.SelectedIndex switch
        {
            1 => p.DisplayNumber % 2 == 1,
            2 => p.DisplayNumber % 2 == 0,
            3 => p.Rotation % 180 == 0 ? p.Width > p.Height : p.Height > p.Width,
            4 => p.Rotation % 180 == 0 ? p.Width <= p.Height : p.Height <= p.Width,
            _ => true
        }).ToArray();
        Organizer.SelectPages(selected);
        SelectionFeedback.Text = selected.Length switch { 0 => "Nenhuma página selecionada.", 1 => "1 página selecionada.", _ => $"{selected.Length} páginas selecionadas." };
    }
}
