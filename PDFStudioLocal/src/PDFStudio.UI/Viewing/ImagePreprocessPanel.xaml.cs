using System.Windows.Controls;

namespace PDFStudio.UI.Viewing;

/// <summary>
/// Painel de preview lado a lado (antes/depois) do pré-processamento — S18.
/// Sem lógica: o contrato proíbe regra de negócio em code-behind.
/// </summary>
public partial class ImagePreprocessPanel : UserControl
{
    public ImagePreprocessPanel()
    {
        InitializeComponent();
    }
}
