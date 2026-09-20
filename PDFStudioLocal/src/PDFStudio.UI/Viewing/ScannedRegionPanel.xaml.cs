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

    private void Row_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is System.Windows.FrameworkElement { DataContext: ScannedRegionRow row }
            && DataContext is ScannedRegionPanelViewModel vm)
        {
            vm.SelecionarCommand.Execute(row);
        }
    }
}
