using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using PDFStudio.Core.Forms;
using PDFStudio.App.ViewModels;
using PDFStudio.DocumentModel;
using TextAlignment = System.Windows.TextAlignment;

namespace PDFStudio.App;

public partial class RichFieldWindow : Window
{
    private readonly PdfFormField _field;
    private bool _changed;
    internal string Value { get; private set; }
    internal string? Markup { get; private set; }

    internal static void EditSelectedField(Window owner, MainViewModel? vm)
    {
        if (vm is not { Viewer: { } viewer, SelectedFormField: { IsRichText: true, CanFill: true } field }) return;
        var dialog = new RichFieldWindow(field) { Owner = owner };
        PDFStudio.UI.Viewing.SpellingReview.SetPreferences(dialog, PDFStudio.UI.Viewing.SpellingReview.GetPreferences(owner));
        if (dialog.ShowDialog() == true && viewer.UpdateFormField(field, dialog.Value, false, rich: dialog.Markup))
            vm.FormFieldEditValue = field.Value;
    }

    internal RichFieldWindow(PdfFormField field)
    {
        InitializeComponent();
        _field = field;
        PDFStudio.UI.Viewing.SpellingReview.SetEnabled(Editor, field.AllowsSpelling);
        Value = field.Value;
        Markup = field.RichValue;
        Title = $"Formatar resposta · {field.AccessibleName}";
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .9);
        var defaults = RichFieldText.ResolveStyle(field.DefaultRichStyle, field);
        FamilyBox.ItemsSource = Fonts.SystemFontFamilies.Select(f => f.Source).Append(defaults.Family)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        FamilyBox.SelectedItem = defaults.Family;
        ColorBox.Text = $"#{defaults.Color.R:X2}{defaults.Color.G:X2}{defaults.Color.B:X2}";
        SizeBox.Text = defaults.Size.ToString("0.##", CultureInfo.CurrentCulture);
        var paragraph = new Paragraph { Margin = new Thickness(0) };
        Editor.Document = new FlowDocument(paragraph);
        ApplyStyle(Editor.Document, defaults);
        paragraph.TextAlignment = Alignment(defaults.Alignment);
        foreach (var item in RichFieldText.Read(Markup, Value, field.DefaultRichStyle))
        {
            var style = RichFieldText.ResolveStyle(item.Style, field);
            var lines = item.Text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0)
                {
                    paragraph = new Paragraph { Margin = new Thickness(0) };
                    Editor.Document.Blocks.Add(paragraph);
                }
                if (paragraph.Inlines.Count == 0) paragraph.TextAlignment = Alignment(style.Alignment);
                if (lines[i].Length == 0) continue;
                var run = new Run(lines[i]) { Tag = item.Style };
                ApplyStyle(run, style);
                if (style.Underline) run.TextDecorations = TextDecorations.Underline;
                paragraph.Inlines.Add(run);
            }
        }
        Editor.TextChanged += (_, _) => _changed = true;
        Editor.SelectionChanged += (_, _) =>
        {
            var selection = Editor.Selection;
            FamilyBox.SelectedItem = (selection.GetPropertyValue(TextElement.FontFamilyProperty) as FontFamily)?.Source;
            SizeBox.Text = selection.GetPropertyValue(TextElement.FontSizeProperty) is double size
                ? (size * .75).ToString("0.##", CultureInfo.CurrentCulture) : "";
            ColorBox.Text = selection.GetPropertyValue(TextElement.ForegroundProperty) is SolidColorBrush brush
                ? $"#{brush.Color.R:X2}{brush.Color.G:X2}{brush.Color.B:X2}" : "";
        };
        DataObject.AddPastingHandler(Editor, (_, e) =>
        {
            if (e.DataObject.GetDataPresent(DataFormats.UnicodeText)) e.FormatToApply = DataFormats.UnicodeText;
            else e.CancelCommand();
        });
        Loaded += (_, _) => Editor.Focus();
    }

    private static TextAlignment Alignment(int value) => value switch
    {
        1 => TextAlignment.Center, 2 => TextAlignment.Right, _ => TextAlignment.Left
    };

    private static void ApplyStyle(DependencyObject element, RichFieldStyle style)
    {
        element.SetValue(TextElement.FontFamilyProperty, new FontFamily(style.Family));
        element.SetValue(TextElement.FontSizeProperty, style.Size * 96 / 72);
        element.SetValue(TextElement.FontWeightProperty, style.Bold ? FontWeights.Bold : FontWeights.Normal);
        element.SetValue(TextElement.FontStyleProperty, style.Italic ? FontStyles.Italic : FontStyles.Normal);
        element.SetValue(TextElement.ForegroundProperty, new SolidColorBrush(Color.FromRgb(style.Color.R, style.Color.G, style.Color.B)));
    }

    private void ChangeSize(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(SizeBox.Text, out double size) || !double.IsFinite(size) || size is < 1 or > 512)
        { Message.Text = "Informe um tamanho entre 1 e 512 pontos."; return; }
        Editor.Selection.ApplyPropertyValue(TextElement.FontSizeProperty, size * 96 / 72);
        Message.Text = "";
        Editor.Focus();
    }

    private void ChangeFamily(object sender, RoutedEventArgs e)
    {
        if (FamilyBox.SelectedItem is not string family) return;
        Editor.Selection.ApplyPropertyValue(TextElement.FontFamilyProperty, new FontFamily(family));
        Editor.Focus();
    }

    private void ChangeColor(object sender, RoutedEventArgs e)
    {
        var ink = ColorBox.Text.Trim();
        if (ink.Length != 7 || ink[0] != '#' || !int.TryParse(ink.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb))
        {
            Message.Text = "Informe uma cor no formato #RRGGBB.";
            return;
        }
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        Editor.Selection.ApplyPropertyValue(TextElement.ForegroundProperty, brush);
        Message.Text = "";
        Editor.Focus();
    }

    internal bool ReadResult()
    {
        if (!_changed) return true;
        var runs = new List<RichFieldRun>();
        for (var pos = Editor.Document.ContentStart; pos != null && pos.CompareTo(Editor.Document.ContentEnd) < 0;)
        {
            var context = pos.GetPointerContext(LogicalDirection.Forward);
            if (context == TextPointerContext.Text)
            {
                var range = new TextRange(pos, pos.GetNextContextPosition(LogicalDirection.Forward)!);
                string text = range.Text;
                var css = RichFieldText.Properties((pos.Parent as FrameworkContentElement)?.Tag as string ?? _field.DefaultRichStyle);
                css["font-family"] = ((FontFamily)range.GetPropertyValue(TextElement.FontFamilyProperty)).Source;
                css["font-size"] = (((double)range.GetPropertyValue(TextElement.FontSizeProperty)) * .75).ToString("0.###",CultureInfo.InvariantCulture) + "pt";
                css["font-weight"] = ((FontWeight)range.GetPropertyValue(TextElement.FontWeightProperty)).ToOpenTypeWeight() >= 600 ? "bold" : "normal";
                css["font-style"] = (System.Windows.FontStyle)range.GetPropertyValue(TextElement.FontStyleProperty) == FontStyles.Normal ? "normal" : "italic";
                css["text-decoration"] = range.GetPropertyValue(Inline.TextDecorationsProperty) is TextDecorationCollection decor &&
                    decor.Any(d => d.Location == TextDecorationLocation.Underline) ? "underline" : "none";
                if (range.GetPropertyValue(TextElement.ForegroundProperty) is SolidColorBrush brush)
                    css["color"] = $"#{brush.Color.R:X2}{brush.Color.G:X2}{brush.Color.B:X2}";
                if (pos.Paragraph is { } paragraph)
                    css["text-align"] = paragraph.TextAlignment switch { TextAlignment.Right => "right", TextAlignment.Center => "center", _ => "left" };
                runs.Add(new(text, RichFieldText.Format(css)));
            }
            else if (context == TextPointerContext.ElementStart && pos.GetAdjacentElement(LogicalDirection.Forward) is LineBreak ||
                context == TextPointerContext.ElementEnd && pos.Parent is Paragraph { NextBlock: not null })
                runs.Add(new("\n", ""));
            pos = pos.GetNextContextPosition(LogicalDirection.Forward);
        }
        string value = string.Concat(runs.Select(r => r.Text));
        if (_field.MaxLength > 0 && value.Length > _field.MaxLength)
        { Message.Text = $"O campo permite até {_field.MaxLength} caracteres."; return false; }
        if (!_field.IsMultiline && value.Contains('\n'))
        { Message.Text = "Este campo aceita uma única linha."; return false; }
        Value = value;
        Markup = RichFieldText.Write(runs);
        return true;
    }

    private void Accept(object sender, RoutedEventArgs e) { if (ReadResult()) DialogResult = true; }
}
