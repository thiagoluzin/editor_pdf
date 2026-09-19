using System.Windows;
using System.Windows.Controls;
using PDFStudio.App.ViewModels;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App;

/// <summary>
/// S20b (T7): hospeda o painel de pre-processamento da S18. A escolha do
/// perfil sai daqui e vira o <see cref="PreprocessOptions"/> do OCR da pagina —
/// a unica amarracao entre a tela e o <c>Recognize</c>.
/// </summary>
public partial class ImagePreprocessWindow : Window
{
    /// <summary>O view-model do painel, para a janela principal ler a escolha.</summary>
    public ImagePreprocessViewModel ViewModel { get; }

    public ImagePreprocessWindow()
    {
        InitializeComponent();

        ViewModel = new ImagePreprocessViewModel();
        var painel = Content is DockPanel raiz ? raiz.Children.OfType<ImagePreprocessPanel>().FirstOrDefault() : null;
        if (painel is not null)
        {
            painel.DataContext = ViewModel;
        }
    }
}
