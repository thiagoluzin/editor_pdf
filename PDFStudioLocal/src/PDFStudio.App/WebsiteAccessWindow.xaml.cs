using System.Windows;
using System.Windows.Controls;
using PDFStudio.App.Services;

namespace PDFStudio.App;

internal partial class WebsiteAccessWindow : Window
{
    private sealed record Rule(string Origin, WebsiteDecision Decision)
    {
        public string Label => $"{(Decision == WebsiteDecision.Allow ? "Permitido" : "Bloqueado")} · {Origin}";
    }

    private readonly DocumentHistory _history;
    private bool _loading;

    internal WebsiteAccessWindow(DocumentHistory history)
    {
        _history = history;
        InitializeComponent();
        Reload();
    }

    private void Reload()
    {
        _loading = true;
        try
        {
            var settings = PdfWebsiteAccess.Read(_history.Read().WebsiteAccess);
            Mode.SelectedIndex = (int)settings.Mode;
            SiteEntry.IsEnabled = Sites.IsEnabled = settings.Mode == WebsiteDecision.Ask;
            Sites.ItemsSource = settings.Sites.Where(p => p.Value is WebsiteDecision.Allow or WebsiteDecision.Block)
                .OrderBy(p => p.Key).Select(p => new Rule(p.Key, p.Value)).ToArray();
            Remove.IsEnabled = false;
        }
        finally { _loading = false; }
    }

    private void Update(Action<PdfWebsiteAccess> change)
    {
        Feedback.Text = _history.UpdateWebsiteAccess(change) ? "" : "Não foi possível salvar a preferência neste computador.";
        Reload();
    }

    private void ChangeMode(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && IsLoaded && Mode.SelectedIndex is >= 0 and <= 2)
            Update(settings => settings.Mode = (WebsiteDecision)Mode.SelectedIndex);
    }

    private void AllowSite(object sender, RoutedEventArgs e) => SetSite(WebsiteDecision.Allow);
    private void BlockSite(object sender, RoutedEventArgs e) => SetSite(WebsiteDecision.Block);
    private void SetSite(WebsiteDecision decision)
    {
        if (!Uri.TryCreate(Address.Text.Trim(), UriKind.Absolute, out var address) ||
            PdfWebsiteAccess.Origin(address) is not { } origin || address.UserInfo.Length != 0)
        {
            Feedback.Text = "Informe um endereço http ou https com o nome do site, sem usuário ou senha.";
            return;
        }
        Update(settings => settings.Sites[origin] = decision);
    }

    private void SelectSite(object sender, SelectionChangedEventArgs e) => Remove.IsEnabled = Sites.IsEnabled && Sites.SelectedItem is Rule;
    private void RemoveSite(object sender, RoutedEventArgs e)
    {
        if (Sites.SelectedItem is Rule rule) Update(settings => settings.Sites.Remove(rule.Origin));
    }
}
