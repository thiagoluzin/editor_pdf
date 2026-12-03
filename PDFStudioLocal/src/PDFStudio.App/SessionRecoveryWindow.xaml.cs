using System.Windows;
using System.Windows.Controls;
using PDFStudio.Storage;

namespace PDFStudio.App;

public partial class SessionRecoveryWindow : Window
{
    public SessionRecoveryWindow(IReadOnlyList<SessionRecoveryEntry> entries)
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .92);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .85);
        Drafts.ItemsSource = entries;
        Drafts.SelectedIndex = entries.Count > 0 ? 0 : -1;
        Recover.IsEnabled = Drafts.SelectedItem is not null;
    }

    public IReadOnlyList<SessionRecoveryEntry> SelectedDrafts { get; private set; } = [];
    private void SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        Recover.IsEnabled = Drafts.SelectedItems.Count != 0;
    private void RecoverClick(object sender, RoutedEventArgs e)
    {
        SelectedDrafts = Drafts.SelectedItems.Cast<SessionRecoveryEntry>().ToArray();
        DialogResult = true;
    }
}
