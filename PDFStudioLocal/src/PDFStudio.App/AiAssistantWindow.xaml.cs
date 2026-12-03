using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PDFStudio.Core.Ai;

namespace PDFStudio.App;

public sealed class MutableAltTextSuggestion
{
    public int PageNumber { get; init; }
    public int FigureIndex { get; init; }
    public string ContextSnippet { get; init; } = "";
    public string SuggestedAltText { get; set; } = "";
    public bool Approved { get; set; }
}

public sealed class MutableRedactionSuggestion
{
    public int PageNumber { get; init; }
    public string Category { get; init; } = "";
    public string MatchedText { get; init; } = "";
    public string Reason { get; init; } = "";
    public bool Approved { get; set; }
}

public partial class AiAssistantWindow : Window
{
    private readonly string? _sourcePdf;
    private readonly AiProviderStore _store;

    internal ObservableCollection<MutableAltTextSuggestion> AltTextItems { get; } = [];
    internal ObservableCollection<MutableRedactionSuggestion> RedactionItems { get; } = [];

    public AiAssistantWindow(string? sourcePdf = null, AiProviderStore? store = null, int initialTabIndex = 0)
    {
        InitializeComponent();
        _sourcePdf = sourcePdf;
        _store = store ?? new AiProviderStore();

        ProviderKindChoice.ItemsSource = AiProviderSettings.SupportedKinds;
        AltTextList.ItemsSource = AltTextItems;
        RedactionList.ItemsSource = RedactionItems;

        var settings = _store.Load();
        EnableAiCheck.IsChecked = settings.Enabled;
        ProviderKindChoice.SelectedItem = settings.ProviderKind;
        EndpointUrlBox.Text = settings.EndpointUrl;
        ModelNameBox.Text = settings.ModelName;
        ApiKeyEnvBox.Text = settings.ApiKeyEnvVar ?? "";

        bool hasPdf = !string.IsNullOrWhiteSpace(_sourcePdf) && File.Exists(_sourcePdf);
        SuggestAltTextButton.IsEnabled = hasPdf;
        ApplyAltTextButton.IsEnabled = hasPdf;
        SuggestRedactionsButton.IsEnabled = hasPdf;
        ApplyRedactionsButton.IsEnabled = hasPdf;

        SectionTabs.SelectedIndex = Math.Clamp(initialTabIndex, 0, SectionTabs.Items.Count - 1);
        UpdateEndpointInputs();
    }

    internal AiProviderSettings SaveProviderSettings()
    {
        var kind = ProviderKindChoice.SelectedItem as string ?? "Off";
        bool enabled = EnableAiCheck.IsChecked == true;
        if (enabled && kind == "Off")
        {
            kind = "LocalHeuristic";
            ProviderKindChoice.SelectedItem = kind;
        }

        var updated = new AiProviderSettings(
            enabled,
            kind,
            EndpointUrlBox.Text.Trim(),
            ModelNameBox.Text.Trim(),
            ApiKeyEnvBox.Text.Trim());
        _store.Save(updated);
        var effective = _store.Load();
        StatusText.Text = effective.Enabled
            ? $"Provedor de IA salvo: {effective.ProviderKind}."
            : "Provedor de IA desativado.";
        return effective;
    }

    internal async Task<IReadOnlyList<MutableAltTextSuggestion>> GenerateAltTextSuggestionsAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_sourcePdf))
            throw new InvalidOperationException("Abra um PDF primeiro.");
        var provider = AiProviderFactory.Create(_store.Load());
        var list = await AltTextSuggestionService.SuggestForPdfAsync(_sourcePdf, provider, ct);
        AltTextItems.Clear();
        foreach (var item in list)
        {
            AltTextItems.Add(new MutableAltTextSuggestion
            {
                PageNumber = item.PageNumber,
                FigureIndex = item.FigureIndex,
                ContextSnippet = item.ContextSnippet,
                SuggestedAltText = item.SuggestedAltText,
                Approved = item.Approved
            });
        }
        StatusText.Text = $"{AltTextItems.Count} sugestão(ões) de texto alternativo gerada(s). Aprove as desejadas antes de aplicar.";
        return AltTextItems.ToArray();
    }

    internal async Task ApplyApprovedAltTextsToPathAsync(string destinationPdf, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_sourcePdf))
            throw new InvalidOperationException("Abra um PDF primeiro.");
        var payload = AltTextItems
            .Select(i => new AltTextSuggestion(i.PageNumber, i.FigureIndex, i.ContextSnippet, i.SuggestedAltText, i.Approved))
            .ToArray();
        await AltTextSuggestionService.ApplyApprovedAltTextsAsync(_sourcePdf, destinationPdf, payload, ct);
        StatusText.Text = $"Textos alternativos aprovados salvos em {Path.GetFileName(destinationPdf)}.";
    }

    internal async Task<IReadOnlyList<MutableRedactionSuggestion>> GenerateRedactionSuggestionsAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_sourcePdf))
            throw new InvalidOperationException("Abra um PDF primeiro.");
        var provider = AiProviderFactory.Create(_store.Load());
        var list = await RedactionAiSuggestionService.SuggestForPdfAsync(_sourcePdf, provider, ct);
        RedactionItems.Clear();
        foreach (var item in list)
        {
            RedactionItems.Add(new MutableRedactionSuggestion
            {
                PageNumber = item.PageNumber,
                Category = item.Category,
                MatchedText = item.MatchedText,
                Reason = item.Reason,
                Approved = item.Approved
            });
        }
        StatusText.Text = $"{RedactionItems.Count} sugestão(ões) de tarja detectada(s). Aprove os itens antes de aplicar.";
        return RedactionItems.ToArray();
    }

    internal async Task ApplyApprovedRedactionsToPathAsync(string destinationPdf, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_sourcePdf))
            throw new InvalidOperationException("Abra um PDF primeiro.");
        var payload = RedactionItems
            .Select(i => new RedactionSuggestion(i.PageNumber, i.Category, i.MatchedText, i.Reason, i.Approved))
            .ToArray();
        await RedactionAiSuggestionService.ApplyApprovedRedactionsAsync(_sourcePdf, destinationPdf, payload, ct);
        StatusText.Text = $"Tarjas aprovadas aplicadas em {Path.GetFileName(destinationPdf)}.";
    }

    private void ProviderEnabledChanged(object sender, RoutedEventArgs e) => UpdateEndpointInputs();
    private void ProviderKindChanged(object sender, SelectionChangedEventArgs e) => UpdateEndpointInputs();

    private void UpdateEndpointInputs()
    {
        if (EndpointUrlBox is null || ProviderKindChoice is null) return;
        bool isHttp = string.Equals(ProviderKindChoice.SelectedItem as string, "OpenAiCompatibleEndpoint", StringComparison.Ordinal);
        EndpointUrlBox.IsEnabled = isHttp;
        ApiKeyEnvBox.IsEnabled = isHttp;
    }

    private void SaveProviderClick(object sender, RoutedEventArgs e)
    {
        try { SaveProviderSettings(); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void SuggestAltTextClick(object sender, RoutedEventArgs e)
    {
        try { await GenerateAltTextSuggestionsAsync(); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void ApplyAltTextClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Salvar cópia com textos alternativos",
            Filter = "PDF (*.pdf)|*.pdf",
            FileName = Path.GetFileNameWithoutExtension(_sourcePdf ?? "documento") + "-alttext.pdf"
        };
        if (dialog.ShowDialog(this) != true) return;
        try { await ApplyApprovedAltTextsToPathAsync(dialog.FileName); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void SuggestRedactionsClick(object sender, RoutedEventArgs e)
    {
        try { await GenerateRedactionSuggestionsAsync(); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void ApplyRedactionsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Salvar cópia tarjada",
            Filter = "PDF (*.pdf)|*.pdf",
            FileName = Path.GetFileNameWithoutExtension(_sourcePdf ?? "documento") + "-tarjado-ia.pdf"
        };
        if (dialog.ShowDialog(this) != true) return;
        try { await ApplyApprovedRedactionsToPathAsync(dialog.FileName); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void CloseClick(object sender, RoutedEventArgs e)
    {
        try { DialogResult = true; }
        catch (InvalidOperationException) { Close(); }
    }
}
