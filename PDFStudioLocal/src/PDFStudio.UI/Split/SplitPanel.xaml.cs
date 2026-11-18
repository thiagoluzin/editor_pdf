using System.Windows.Controls;

namespace PDFStudio.UI.Split;

/// <summary>
/// Painel reutilizável de divisão de PDF. Todo o comportamento fica em <see cref="SplitViewModel"/>.
/// </summary>
public partial class SplitPanel : UserControl
{
    public SplitPanel()
    {
        InitializeComponent();
    }
}
