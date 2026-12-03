using System.Windows;
using System.Windows.Controls;
using PDFStudio.Core.Forms;
using PDFStudio.DocumentModel;

namespace PDFStudio.App;

internal partial class FormFieldLayoutWindow : Window
{
    internal FieldLayoutSelection? Result { get; private set; }
    internal FormFieldLayoutWindow(int page, IReadOnlyList<PdfFormField> fields)
    {
        InitializeComponent();
        FieldsLabel.Content = $"Selecione os campos da página {page}";
        Fields.ItemsSource = fields;
        Operation.ItemsSource = new Dictionary<FieldArrangement, string> {
            [FieldArrangement.Left] = "Alinhar à esquerda", [FieldArrangement.Right] = "Alinhar à direita",
            [FieldArrangement.Top] = "Alinhar ao topo", [FieldArrangement.Bottom] = "Alinhar à base",
            [FieldArrangement.CenterX] = "Centralizar na horizontal", [FieldArrangement.CenterY] = "Centralizar na vertical",
            [FieldArrangement.HorizontalGaps] = "Distribuir o espaço horizontal", [FieldArrangement.VerticalGaps] = "Distribuir o espaço vertical",
            [FieldArrangement.Width] = "Igualar larguras", [FieldArrangement.Height] = "Igualar alturas", [FieldArrangement.Size] = "Igualar tamanhos"
        };
        Operation.SelectedIndex = 0;
    }
    private void UpdateAnchor(object sender, SelectionChangedEventArgs e)
    {
        if (Anchor is null) return;
        var prior = Anchor.SelectedItem;
        Anchor.ItemsSource = Fields.SelectedItems.Cast<PdfFormField>().ToArray();
        Anchor.SelectedItem = prior;
        if (Anchor.SelectedIndex < 0) Anchor.SelectedIndex = 0;
        bool gaps = Operation.SelectedValue is FieldArrangement.HorizontalGaps or FieldArrangement.VerticalGaps;
        Anchor.Visibility = AnchorLabel.Visibility = gaps ? Visibility.Collapsed : Visibility.Visible;
        Feedback.Text = gaps ? "Os dois campos das extremidades mantêm a posição." : "";
    }
    private void Accept(object sender, RoutedEventArgs e)
    {
        var fields = Fields.SelectedItems.Cast<PdfFormField>().ToArray();
        var operation = (FieldArrangement)Operation.SelectedValue;
        int minimum = operation is FieldArrangement.HorizontalGaps or FieldArrangement.VerticalGaps ? 3 : 2;
        if (fields.Length < minimum) { Feedback.Text = $"Selecione pelo menos {minimum} campos."; return; }
        Result = new((PdfFormField)Anchor.SelectedItem, fields, operation);
        DialogResult = true;
    }
}
