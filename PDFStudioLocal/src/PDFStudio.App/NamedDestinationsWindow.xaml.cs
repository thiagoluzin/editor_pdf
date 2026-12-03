using System.Windows;
using System.Windows.Controls;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App;

public partial class NamedDestinationsWindow : Window
{
    private readonly PdfViewerViewModel _viewer;
    private readonly CancellationTokenSource _closing = new();
    private IReadOnlyList<PdfNamedDestination> _names = [];
    public NamedDestinationsWindow(PdfViewerViewModel viewer)
    {
        _viewer = viewer;
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            Status.Text = "Lendo destinos…";
            try
            {
                _names = await viewer.ListDestinationsAsync(_closing.Token);
                if (!_closing.IsCancellationRequested) RefreshList();
            }
            catch (OperationCanceledException) when (_closing.IsCancellationRequested) { }
            catch (Exception ex) { Status.Text = ex.Message; }
        };
        Closed += (_, _) => { _closing.Cancel(); _closing.Dispose(); };
    }
    private void RefreshList()
    {
        var matches = _names.Where(n => n.Name.Contains(Filter.Text, StringComparison.CurrentCultureIgnoreCase)).ToList();
        Destinations.ItemsSource = matches;
        if (matches.Count > 0) Destinations.SelectedIndex = 0;
        Status.Text = matches.Count switch { 0 => "Nenhum destino encontrado.", 1 => "1 destino", _ => $"{matches.Count} destinos" };
    }
    private void UpdateFilter(object sender, TextChangedEventArgs e) { if (IsLoaded) RefreshList(); }
    private void ChangeSelection(object sender, SelectionChangedEventArgs e) => Go.IsEnabled = Destinations.SelectedItem is PdfNamedDestination;
    private async void OpenSelected(object sender, RoutedEventArgs e)
    {
        if (Destinations.SelectedItem is not PdfNamedDestination selected || !Go.IsEnabled) return;
        Go.IsEnabled = false;
        try
        {
            if (await _viewer.GoToNamedDestinationAsync(selected)) { if (IsVisible) Close(); }
            else Status.Text = "O destino não está mais disponível.";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { if (IsVisible) Go.IsEnabled = true; }
    }
}
