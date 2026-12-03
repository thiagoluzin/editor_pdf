using System.Windows;
using PDFStudio.Core.Pdf;

namespace PDFStudio.App;

internal partial class GuidedStepPrompt : Window
{
    public bool StopBatch { get; private set; }
    internal GuidedStepPrompt(string source, GuidedStep step)
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .95);
        SourceFile.Text = source;
        bool instruction = step.Step == "instruction";
        Message.Text = instruction ? step.Arg : GuidedAction.Types.First(t => t.Id == step.Step).Label;
        Answer.Visibility = instruction ? Visibility.Collapsed : Visibility.Visible;
        Answer.Text = instruction ? "" : step.Arg ?? "";
        Continue.IsEnabled = instruction || !string.IsNullOrWhiteSpace(Answer.Text);
        Loaded += (_, _) => { if (!instruction) { Answer.Focus(); Answer.SelectAll(); } };
    }
    private void UpdateContinue(object sender, RoutedEventArgs e)
    {
        if (Continue != null) Continue.IsEnabled = Answer.Visibility != Visibility.Visible || !string.IsNullOrWhiteSpace(Answer.Text);
    }
    private void Confirm(object sender, RoutedEventArgs e) => DialogResult = true;
    private void CancelAll(object sender, RoutedEventArgs e) { StopBatch = true; DialogResult = false; }
}
