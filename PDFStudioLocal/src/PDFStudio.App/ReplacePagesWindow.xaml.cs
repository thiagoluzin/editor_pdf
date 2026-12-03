using System.Windows;
using PDFStudio.Core.Merge;

namespace PDFStudio.App;

public partial class ReplacePagesWindow : Window
{
    private readonly int _originalCount, _incomingCount;
    internal PageReplacement? Selection { get; private set; }
    internal ReplacePagesWindow(int originalCount, int currentPage, string incoming, int incomingCount)
    {
        InitializeComponent();
        _originalCount = originalCount;
        _incomingCount = incomingCount;
        Existing.Content = $"Substituir as páginas do documento aberto (1 a {originalCount})";
        Incoming.Content = $"Usar as páginas de {System.IO.Path.GetFileName(incoming)} (1 a {incomingCount})";
        Dest.Text = currentPage.ToString();
        From.Text = "1";
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .92);
    }
    private void ApplySelection(object sender, RoutedEventArgs e)
    {
        try
        {
            var selection = new PageReplacement(Dest.Text, From.Text);
            selection.Resolve(_originalCount, _incomingCount);
            Selection = selection;
            DialogResult = true;
        }
        catch (ArgumentException ex) { Message.Text = ex.Message; }
    }
}
