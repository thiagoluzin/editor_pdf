using System.Windows;
using Microsoft.Win32;
using PDFStudio.Core.Pdf;

namespace PDFStudio.App;

public partial class EmbeddedIndexWindow : Window
{
    private string _pdfPath;
    private EmbeddedSearchIndexPayload? _loadedIndex;

    internal EmbeddedSearchIndexPayload? LoadedIndex => _loadedIndex;
    internal IReadOnlyList<EmbeddedIndexHit> CurrentHits { get; private set; } = [];

    public EmbeddedIndexWindow(string pdfPath)
    {
        InitializeComponent();
        _pdfPath = pdfPath;
        RefreshIndexStatus();
    }

    internal void RefreshIndexStatus()
    {
        _loadedIndex = EmbeddedSearchIndex.TryRead(_pdfPath);
        if (_loadedIndex is null)
        {
            IndexStatusText.Text = "Este PDF ainda não possui um índice de pesquisa incorporado.";
            RemoveIndexButton.IsEnabled = false;
            SearchButton.IsEnabled = false;
            ResultsList.ItemsSource = Array.Empty<EmbeddedIndexHit>();
            CurrentHits = [];
        }
        else
        {
            IncludeNumbersCheck.IsChecked = _loadedIndex.IncludeNumbers;
            IgnoreShortWordsCheck.IsChecked = _loadedIndex.IgnoreShortWords;
            IndexStatusText.Text =
                $"Índice incorporado ativo: {_loadedIndex.PageCount} página(s), {_loadedIndex.InvertedTerms.Count} termo(s) único(s) (criado em {_loadedIndex.CreatedUtc}).";
            RemoveIndexButton.IsEnabled = true;
            SearchButton.IsEnabled = true;
        }
    }

    internal async Task<EmbeddedSearchIndexPayload> EmbedToPathAsync(string destinationPdf, CancellationToken ct = default)
    {
        var payload = await EmbeddedSearchIndex.EmbedIntoCopyAsync(
            _pdfPath,
            destinationPdf,
            IncludeNumbersCheck.IsChecked == true,
            IgnoreShortWordsCheck.IsChecked == true,
            ct);

        _pdfPath = destinationPdf;
        RefreshIndexStatus();
        ActionStatusText.Text = $"Índice incorporado salvo em {System.IO.Path.GetFileName(destinationPdf)}.";
        return payload;
    }

    internal async Task RemoveToPathAsync(string destinationPdf, CancellationToken ct = default)
    {
        await EmbeddedSearchIndex.RemoveFromCopyAsync(_pdfPath, destinationPdf, ct);
        _pdfPath = destinationPdf;
        RefreshIndexStatus();
        ActionStatusText.Text = $"Índice removido na cópia {System.IO.Path.GetFileName(destinationPdf)}.";
    }

    internal IReadOnlyList<EmbeddedIndexHit> ExecuteSearch(string query)
    {
        if (_loadedIndex is null) return [];
        var hits = EmbeddedSearchIndex.Search(_loadedIndex, query);
        CurrentHits = hits;
        ResultsList.ItemsSource = hits;
        ActionStatusText.Text = hits.Count == 0
            ? "Nenhuma ocorrência encontrada no índice."
            : $"{hits.Count} página(s) correspondente(s) encontrada(s).";
        return hits;
    }

    private async void EmbedIndexClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Salvar PDF com índice incorporado",
            Filter = "PDF (*.pdf)|*.pdf",
            FileName = System.IO.Path.GetFileNameWithoutExtension(_pdfPath) + "-indexado.pdf"
        };
        if (dialog.ShowDialog(this) != true) return;
        try { await EmbedToPathAsync(dialog.FileName); }
        catch (Exception ex) { ActionStatusText.Text = ex.Message; }
    }

    private async void RemoveIndexClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Salvar PDF sem índice incorporado",
            Filter = "PDF (*.pdf)|*.pdf",
            FileName = System.IO.Path.GetFileNameWithoutExtension(_pdfPath) + "-sem-indice.pdf"
        };
        if (dialog.ShowDialog(this) != true) return;
        try { await RemoveToPathAsync(dialog.FileName); }
        catch (Exception ex) { ActionStatusText.Text = ex.Message; }
    }

    private void SearchClick(object sender, RoutedEventArgs e)
    {
        ExecuteSearch(QueryBox.Text);
    }

    private void CloseClick(object sender, RoutedEventArgs e)
    {
        try { DialogResult = true; }
        catch (InvalidOperationException) { Close(); }
    }
}
