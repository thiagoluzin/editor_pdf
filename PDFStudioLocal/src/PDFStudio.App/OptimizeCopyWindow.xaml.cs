using System.Windows;
using Microsoft.Win32;
using PDFStudio.Core.Pdf;

namespace PDFStudio.App;

internal partial class OptimizeCopyWindow : Window
{
    internal PdfOptimizationOptions Options => new(Flatten.IsChecked == true, FileActions.IsChecked == true, Destinations.IsChecked == true,
        (MonochromeCompression)Mono.SelectedValue, MergeFragments.IsChecked == true,
        CompressUnencoded.IsChecked == true, ConvertLzw.IsChecked == true, OptimizeContents.IsChecked == true);

    internal OptimizeCopyWindow()
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .95);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .95);
    }

    private void Accept(object sender, RoutedEventArgs e) => DialogResult = true;

    internal OptimizeCopyWindow(PdfOptimizationOptions batchOptions) : this()
    {
        Title = "Otimização em lote";
        ConfirmOptions.Content = "Aplicar ao lote";
        SetOptions(batchOptions);
    }

    private void SetOptions(PdfOptimizationOptions options)
    {
        Flatten.IsChecked = options.FlattenFields;
        FileActions.IsChecked = options.RemoveFileActions;
        Destinations.IsChecked = options.CleanDestinations;
        Mono.SelectedValue = options.Monochrome;
        MergeFragments.IsChecked = options.MergeImageFragments;
        CompressUnencoded.IsChecked = options.CompressUnencodedStreams;
        ConvertLzw.IsChecked = options.ConvertLzwStreams;
        OptimizeContents.IsChecked = options.OptimizePageContents;
        ProfileMessage.Visibility = Visibility.Collapsed;
    }

    private void UseOriginalQuality(object sender, RoutedEventArgs e) => SetOptions(new(false, false, false));
    private void UseScanProfile(object sender, RoutedEventArgs e) =>
        SetOptions(new(false, false, false, MonochromeCompression.CcittGroup4, MergeImageFragments: true));

    private const string ProfileFilter = "Perfil de otimização (*.pdfopt)|*.pdfopt";

    private void OpenProfile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Abrir perfil de otimização", Filter = ProfileFilter };
        if (dialog.ShowDialog(this) == true) LoadProfile(dialog.FileName);
    }

    internal void LoadProfile(string path)
    {
        try { SetOptions(PdfOptimizationOptions.LoadProfile(path)); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException or System.IO.InvalidDataException)
        {
            ShowProfileMessage($"Não foi possível abrir o perfil. {ex.Message}");
        }
    }

    private void SaveProfile(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = "Salvar perfil de otimização", Filter = ProfileFilter, DefaultExt = ".pdfopt" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            Options.SaveProfile(dialog.FileName);
            ShowProfileMessage($"Perfil salvo em {dialog.FileName}.");
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException)
        {
            ShowProfileMessage(ex.Message);
        }
    }

    private void ShowProfileMessage(string message)
    {
        ProfileMessage.Text = message;
        ProfileMessage.Visibility = Visibility.Visible;
    }
}
