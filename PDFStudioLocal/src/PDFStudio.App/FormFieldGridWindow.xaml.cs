using System.Globalization;
using System.Windows;
using PDFStudio.Core.Forms;
using PDFStudio.DocumentModel;

namespace PDFStudio.App;

internal partial class FormFieldGridWindow : Window
{
    private readonly ModelMatrix _matrix;
    private readonly ModelBounds _area;
    internal FieldGridSelection? Result { get; private set; }

    internal FormFieldGridWindow(int page, IReadOnlyList<PdfFormField> fields, string? selected, ModelMatrix matrix, ModelBounds area)
    {
        InitializeComponent();
        _matrix = matrix;
        _area = area;
        MaxHeight = SystemParameters.WorkArea.Height * .9;
        FieldLabel.Content = $"Campo da página {page}";
        Field.ItemsSource = fields;
        Field.SelectedItem = fields.FirstOrDefault(f => f.DisplayName == selected) ?? fields.FirstOrDefault();
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        if (Field.SelectedItem is not PdfFormField field || !int.TryParse(Rows.Text, out var rows) ||
            !int.TryParse(Columns.Text, out var cols) ||
            !double.TryParse(GapX.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var dx) ||
            !double.TryParse(GapY.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var dy))
        {
            Feedback.Text = "Informe as linhas, as colunas e os dois espaçamentos."; return;
        }
        var grid = new FieldGridSelection(field, rows, cols, dx, dy);
        try { FormFieldGrid.Positions(grid, _matrix, _area); }
        catch (ArgumentException ex) { Feedback.Text = ex.Message; return; }
        Result = grid;
        DialogResult = true;
    }
}
