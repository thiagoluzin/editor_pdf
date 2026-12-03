using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.Core.Forms;
using PDFStudio.DocumentModel;

namespace PDFStudio.App;

public partial class BarcodeFieldWindow : Window
{
    private readonly PageModel _page;
    private readonly HashSet<string> _names;
    private readonly IReadOnlyDictionary<string, PdfFormField> _inputs;
    internal PdfFormField? Result { get; private set; }

    internal BarcodeFieldWindow(PageModel page, ModelBounds anchor, IReadOnlyList<PdfFormField> fields, string suggested)
    {
        InitializeComponent();
        _page = page;
        _names = fields.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        _inputs = AcroFormEngine.BarcodeInputs(fields);
        Sources.ItemsSource = _inputs.Keys.Order(StringComparer.CurrentCulture).ToArray();
        Linked.IsEnabled = _inputs.Count > 0;
        int index = 1;
        if (string.IsNullOrWhiteSpace(suggested))
            do { suggested = "codigo_" + index++; } while (_names.Contains(suggested));
        FieldName.Text = suggested;
        double width = Math.Min(page.WidthPt, 216), height = Math.Min(page.HeightPt, 96);
        void Set(TextBox box, double value) => box.Text = value.ToString("0.######", CultureInfo.CurrentCulture);
        Set(LeftPt, Math.Clamp(anchor.Left, 0, page.WidthPt - width));
        Set(TopPt, Math.Clamp(page.HeightPt - anchor.Top, 0, page.HeightPt - height));
        Set(WidthPt, width);
        Set(HeightPt, height);
        MaxWidth = SystemParameters.WorkArea.Width;
        MaxHeight = SystemParameters.WorkArea.Height;
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        try
        {
            var name = FieldName.Text.Trim();
            if (name.Length == 0 || name.Length > 128 || name.Contains('.') || name.Any(char.IsControl) ||
                _names.Any(n => n == name || n.StartsWith(name + ".", StringComparison.Ordinal)))
                throw new InvalidDataException("Escolha um nome de campo único, sem pontos, com até 128 caracteres.");
            static double Number(TextBox box) => double.TryParse(box.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ? v : throw new InvalidDataException("Informe as medidas em pontos.");
            double x = Number(LeftPt), y = Number(TopPt), w = Number(WidthPt), h = Number(HeightPt);
            if (w < 8 || h < 8 || x + w > _page.WidthPt + .000001 || y + h > _page.HeightPt + .000001)
                throw new InvalidDataException("O campo deve caber na página e medir pelo menos 8 pt em cada direção.");
            var selected = Linked.IsChecked == true ? Sources.Items.Cast<string>().Where(Sources.SelectedItems.Contains).ToArray() : [];
            if (Linked.IsChecked == true ? selected.Length == 0 : Payload.Text.Length == 0)
                throw new InvalidDataException("Digite o conteúdo ou selecione os campos de origem.");
            var type = Enum.Parse<BarcodeSymbology>((string)Symbology.SelectedValue);
            var field = new PdfFormField { PageIndex = _page.PageIndex, Name = name, Kind = PdfFormFieldKind.TextField,
                Barcode = type, BarcodeSources = selected, Value = selected.Length == 0 ? Payload.Text : "",
                IsReadOnly = selected.Length != 0, Bounds = _page.DisplayToPage.TransformBounds(new(x, _page.HeightPt - y - h, w, h)),
                AppearanceRotation = _page.Rotation, BorderWidth = 0, BackgroundColor = ModelColor.White };
            field.BindBarcodeInputs(_inputs);
            PaperBarcode.Validate(type, field.Value, w, h);
            Result = field;
            DialogResult = true;
        }
        catch (InvalidDataException ex) { Feedback.Text = ex.Message; }
    }
}
