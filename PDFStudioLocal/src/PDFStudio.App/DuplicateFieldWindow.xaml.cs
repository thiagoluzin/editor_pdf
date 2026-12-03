using System.Windows;
using PDFStudio.Core.Split;
using PDFStudio.DocumentModel;

namespace PDFStudio.App;

internal partial class DuplicateFieldWindow : Window
{
    private readonly int _count;
    internal (PdfFormField Field, IReadOnlyList<int> Pages)? Result { get; private set; }
    internal DuplicateFieldWindow(int page, int count, IReadOnlyList<PdfFormField> fields, string? selected)
    {
        InitializeComponent();
        _count = count;
        FieldLabel.Content = $"Campo da página {page}";
        Field.ItemsSource = fields;
        Field.SelectedItem = fields.FirstOrDefault(f => f.DisplayName == selected) ?? fields.FirstOrDefault();
        Pages.Text = $"1-{count}";
    }
    private void Accept(object sender, RoutedEventArgs e)
    {
        var range = PageRangeParser.Parse(Pages.Text, _count);
        if (range.HasErrors) { Feedback.Text = range.Errors[0].Message; return; }
        if (Field.SelectedItem is not PdfFormField field) return;
        Result = (field, range.Pages);
        DialogResult = true;
    }
}
