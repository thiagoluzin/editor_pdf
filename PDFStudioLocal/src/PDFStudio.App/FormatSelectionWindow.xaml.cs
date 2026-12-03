using System.Windows;
using System.Windows.Controls;
using PDFStudio.Core.Editing;

namespace PDFStudio.App;

public partial class FormatSelectionWindow : Window
{
    internal ParagraphFormatSelection? Choice { get; private set; }
    internal FormatSelectionWindow(IReadOnlyList<FormatParagraph> paragraphs, string? selected)
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .92);
        Paragraphs.ItemsSource = paragraphs;
        var matching = string.IsNullOrEmpty(selected) ? null :
            paragraphs.FirstOrDefault(p => p.Text.Contains(selected, StringComparison.Ordinal));
        Paragraphs.SelectedItem = matching ?? paragraphs.FirstOrDefault();
        if (matching is not null)
        {
            string needle = selected!.ReplaceLineEndings(Environment.NewLine);
            int at = SourceText.Text.IndexOf(needle, StringComparison.Ordinal);
            if (at >= 0) SourceText.Select(at, needle.Length);
        }
        UpdateValue();
        Loaded += (_, _) => SourceText.Focus();
    }
    private string ActionName => ((ComboBoxItem)Format.SelectedItem).Tag.ToString()!;
    private bool AppliesToParagraph => ActionName is "line_spacing" or "left" or "center" or "right" or "justify";
    private void ChangeParagraph(object sender, SelectionChangedEventArgs e)
    {
        if (SourceText is null || Paragraphs.SelectedItem is not FormatParagraph paragraph) return;
        SourceText.Text = paragraph.Text.ReplaceLineEndings(Environment.NewLine);
        SourceText.SelectAll();
        Typeface.ItemsSource = paragraph.Fonts;
        Typeface.SelectedItem = paragraph.Runs.FirstOrDefault()?.Face ?? paragraph.Fonts.FirstOrDefault();
        if (ValueBox is not null) UpdateValue();
    }
    private void ChangeFormat(object sender, SelectionChangedEventArgs e) { if (ValueBox is not null) UpdateValue(); }
    private void UpdateValue()
    {
        ValueBox.Visibility = ActionName is "scale" or "char_spacing" or "size" or "color" or "line_spacing" ? Visibility.Visible : Visibility.Collapsed;
        Typeface.Visibility = ActionName == "font_resource" ? Visibility.Visible : Visibility.Collapsed;
        ApplyButton.Content = AppliesToParagraph ? "Aplicar ao parágrafo" : "Aplicar ao trecho";
        ValueBox.Text = ActionName switch
        {
            "scale" => "100", "line_spacing" => "120", "color" => "#000000",
            "size" => (Paragraphs.SelectedItem as FormatParagraph)?.Size.ToString("0.##") ?? "12", _ => "0"
        };
    }
    internal ParagraphFormatSelection? ReadSelection()
    {
        if (Paragraphs.SelectedItem is not FormatParagraph paragraph || (!AppliesToParagraph && SourceText.SelectionLength == 0))
        { Message.Text = "Selecione pelo menos um caractere."; return null; }
        if (ActionName == "font_resource" && Typeface.SelectedItem is not ParagraphTypeface)
        { Message.Text = "Escolha uma fonte disponível nesta página."; return null; }
        double value = 0;
        var color = ValueBox.Text.Trim();
        if (ActionName == "color" && (color.Length != 7 || color[0] != '#' || !color[1..].All(Uri.IsHexDigit)))
        { Message.Text = "Informe a cor em hexadecimal, por exemplo #2458AB."; return null; }
        if (ValueBox.Visibility == Visibility.Visible && ActionName != "color" && (!double.TryParse(ValueBox.Text, out value) ||
            !double.IsFinite(value) || (ActionName is "scale" or "size" or "line_spacing") && value <= 0))
        { Message.Text = "Informe um valor válido para a formatação."; return null; }
        int start = SourceText.Text[..SourceText.SelectionStart].ReplaceLineEndings("\n").Length;
        return new(paragraph, start, SourceText.SelectedText.ReplaceLineEndings("\n").Length, ActionName, value,
            ActionName == "color" ? color : null, (Typeface.SelectedItem as ParagraphTypeface)?.Resource);
    }
    private void ApplyFormat(object sender, RoutedEventArgs e)
    {
        Choice = ReadSelection();
        if (Choice is not null) DialogResult = true;
    }
}
