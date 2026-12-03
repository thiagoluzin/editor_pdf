using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PDFStudio.Core.Annotations;
using PDFStudio.Core.Branding;
using PDFStudio.DocumentModel;

namespace PDFStudio.App;

internal partial class CommentPropertiesBar : UserControl
{
    private const string ColorLabel = "Cor", FillLabel = "Preenchimento", OpacityLabel = "Opacidade (%)",
        WidthLabel = "Espessura (pt)", FontLabel = "Fonte (pt)";
    private PdfAnnotationItem? _item;
    internal Func<PdfAnnotationItem, CommentAppearance, Task>? SaveChange { get; set; }
    internal Task CurrentWork { get; private set; } = Task.CompletedTask;
    public CommentPropertiesBar() => InitializeComponent();

    internal void Select(PdfAnnotationItem? item)
    {
        var previous = PropertyBox.SelectedItem as string;
        _item = item;
        bool enabled = CommentAppearance.Editable(item);
        Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        if (!enabled) return;
        var options = new List<string>();
        if (item!.Kind != PdfAnnotationKind.Stamp) options.Add(ColorLabel);
        options.Add(OpacityLabel);
        if (CommentAppearance.HasWidth(item)) options.Add(WidthLabel);
        if (CommentAppearance.HasFill(item)) options.Add(FillLabel);
        if (item.Kind == PdfAnnotationKind.FreeText) options.Add(FontLabel);
        PropertyBox.ItemsSource = options;
        PropertyBox.SelectedItem = previous != null && options.Contains(previous) ? previous : options[0];
        LoadValue();
    }

    private void ChooseProperty(object sender, SelectionChangedEventArgs e) => LoadValue();
    private void LoadValue()
    {
        if (_item == null || PropertyBox.SelectedItem is not string key) return;
        Swatches.Visibility = key is ColorLabel or FillLabel ? Visibility.Visible : Visibility.Collapsed;
        ValueBox.Text = key switch
        {
            ColorLabel => _item.Color.ToString(), FillLabel => _item.InteriorColor?.ToString() ?? "Sem cor",
            WidthLabel => _item.InkWidth.ToString("G", CultureInfo.CurrentCulture),
            FontLabel => _item.FontSizePt.ToString("G", CultureInfo.CurrentCulture),
            _ => (_item.Opacity * 100).ToString("G", CultureInfo.CurrentCulture)
        };
        ValueBox.ToolTip = key switch { FillLabel => "#RRGGBB ou Sem cor", ColorLabel => "#RRGGBB", _ => key };
        ErrorText.Text = "";
    }
    private void ApplySwatch(object? sender, EventArgs e) { ValueBox.Text = Swatches.SelectedColor.ToString(); Start(); }
    private void ApplyValue(object sender, RoutedEventArgs e) => Start();
    private void ValueKey(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; Start(); } }
    private void Start()
    {
        if (CurrentWork.IsCompleted && _item != null && SaveChange != null) CurrentWork = Apply(_item, SaveChange);
    }
    private async Task Apply(PdfAnnotationItem item, Func<PdfAnnotationItem, CommentAppearance, Task> save)
    {
        string value = ValueBox.Text.Trim();
        string key = (string)PropertyBox.SelectedItem;
        ErrorText.Text = "";
        CommentAppearance change;
        if (key == FillLabel && string.Equals(value, "Sem cor", StringComparison.CurrentCultureIgnoreCase))
            change = new(Fill: "none");
        else if (key is ColorLabel or FillLabel)
        {
            if (CustomIconGenerator.ParseHexColor(value) is not { Alpha: 255 } rgb)
            { ErrorText.Text = "Informe uma cor no formato #RRGGBB."; return; }
            var color = new ModelColor(255, rgb.Red, rgb.Green, rgb.Blue);
            change = key == ColorLabel ? new(Color: color) : new(Fill: color.ToString());
        }
        else
        {
            if (!double.TryParse(value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ||
                !double.IsFinite(number) || number < 0 || key == OpacityLabel && number > 100 ||
                key == FontLabel && number is (< 1 or > 400))
            { ErrorText.Text = key == OpacityLabel ? "Informe uma opacidade entre 0 e 100%." :
                  key == FontLabel ? "Informe um tamanho de 1 a 400 pontos." : "Informe uma espessura em pontos."; return; }
            change = key switch { WidthLabel => new(Width: number), FontLabel => new(FontSize: number), _ => new(Opacity: number / 100) };
        }
        IsEnabled = false;
        try { await save(item, change); }
        finally { IsEnabled = true; }
    }
}
