using System.Windows;
using Mat = OpenCvSharp.Mat;
using PDFStudio.Imaging;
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

    public ImagePreprocessWindow(Mat source, PreprocessProfile profile, bool cleanupOnly = false)
    {
        InitializeComponent();

        ViewModel = new ImagePreprocessViewModel(cleanupOnly);
        if (cleanupOnly)
        {
            Title = "Limpar imagem digitalizada";
            ApplyButton.Content = "Aplicar à imagem";
        }
        DataContext = ViewModel;
        ViewModel.SelectedProfile = ViewModel.Profiles.Single(p => p.Value == profile);
        ViewModel.SetSource(source);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .94);
        Loaded += async (_, _) => await ViewModel.ApplyAsync();
        Closed += (_, _) => ViewModel.Dispose();
    }

    private void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
}
