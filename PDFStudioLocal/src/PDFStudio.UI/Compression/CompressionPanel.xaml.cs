using System.Windows.Controls;

namespace PDFStudio.UI.Compression;

/// <summary>
/// Diálogo de compressão (S24). Só a ponte com a view: a estimativa, o aviso de
/// degradação e o relatório medido estão em <see cref="CompressionViewModel"/> e,
/// por trás dele, no motor <c>PDFStudio.Compression</c>.
/// </summary>
public partial class CompressionPanel : UserControl
{
    public CompressionPanel()
    {
        InitializeComponent();
    }
}
