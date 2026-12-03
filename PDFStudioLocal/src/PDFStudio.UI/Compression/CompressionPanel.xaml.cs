using System.Windows.Controls;
using System.Windows;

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
        SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Height < 560;
            ContentScroll.VerticalScrollBarVisibility = compact ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            PreviewRow.Height = compact ? new GridLength(190) : new GridLength(1, GridUnitType.Star);
        };
    }
}
