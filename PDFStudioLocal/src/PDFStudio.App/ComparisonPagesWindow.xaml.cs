using System.IO;
using System.Windows;
using PDFStudio.Core.Compare;
using PDFStudio.Core.Split;
using PDFStudio.OCR;

namespace PDFStudio.App;

internal partial class ComparisonPagesWindow : Window
{
    private readonly int _currentCount, _otherCount;
    internal ComparisonRanges? Selection { get; private set; }

    internal ComparisonPagesWindow(string current, int currentCount, string other, int otherCount, OcrRecognitionProfile? language = null)
    {
        (_currentCount, _otherCount) = (currentCount, otherCount);
        InitializeComponent();
        MaxWidth = SystemParameters.WorkArea.Width * .94;
        MaxHeight = SystemParameters.WorkArea.Height * .92;
        CurrentLabel.Content = $"Documento atual · {Path.GetFileName(current)} ({currentCount} pág.)";
        OtherLabel.Content = $"Arquivo comparado · {Path.GetFileName(other)} ({otherCount} pág.)";
        RecognitionLanguage.ItemsSource = OcrRecognitionProfile.All;
        RecognitionLanguage.SelectedItem = language ?? OcrRecognitionProfile.Default;
        CurrentRange.Text = $"1-{currentCount}";
        OtherRange.Text = $"1-{otherCount}";
        Loaded += (_, _) => { CurrentRange.Focus(); CurrentRange.SelectAll(); };
    }

    private void ValidateSelection(object sender, RoutedEventArgs e)
    {
        if (CompareButton is null) return;
        var current = PageRangeParser.Parse(CurrentRange.Text, _currentCount);
        var other = PageRangeParser.Parse(OtherRange.Text, _otherCount);
        Selection = current.HasErrors || other.HasErrors ? null : new(current.Normalized, other.Normalized,
            Scanned.IsChecked == true ? (OcrRecognitionProfile)RecognitionLanguage.SelectedItem : null);
        CompareButton.IsEnabled = Selection is not null;
        Feedback.Text = current.HasErrors ? "Documento atual · " + current.Errors[0].Message
            : other.HasErrors ? "Arquivo comparado · " + other.Errors[0].Message
            : current.Pages.Count != other.Pages.Count ? $"{Math.Abs(current.Pages.Count - other.Pages.Count)} página(s) sem par aparecerão como adicionadas ou removidas." : "";
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        if (Selection is not null) DialogResult = true;
    }
}
