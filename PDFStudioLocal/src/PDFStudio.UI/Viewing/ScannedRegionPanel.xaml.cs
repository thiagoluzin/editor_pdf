using System.Windows.Input;
using System.Windows.Controls;

namespace PDFStudio.UI.Viewing;

/// <summary>
/// O painel de regiões da página escaneada (S20c, F9). Toda a lógica mora na
/// <see cref="ScannedRegionPanelViewModel"/>; aqui só o clique da linha.
/// </summary>
public partial class ScannedRegionPanel : UserControl
{
    public ScannedRegionPanel()
    {
        InitializeComponent();
    }

    private void ExpandEditor(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is ScannedRegionPanelViewModel { HasSelectedRegion: true } vm)
            new ScannedLineWindow(vm) { Owner = System.Windows.Window.GetWindow(this) }.ShowDialog();
    }

    private void Row_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is System.Windows.FrameworkElement { DataContext: ScannedRegionRow row }
            && DataContext is ScannedRegionPanelViewModel vm)
        {
            if (!row.IsSelected) vm.SelecionarCommand.Execute(row);
            if (e.ClickCount == 2) ExpandEditor(sender, e);
        }
    }
}
