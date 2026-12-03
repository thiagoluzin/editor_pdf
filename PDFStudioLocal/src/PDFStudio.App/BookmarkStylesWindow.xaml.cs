using System.Windows;
using PDFStudio.Core.Outlines;

namespace PDFStudio.App;

internal partial class BookmarkStylesWindow : Window
{
    internal sealed class Option(HeadingStyle style)
    {
        public HeadingStyle Style { get; } = style;
        public string Description => Style.Font + (Style.Bold ? " · negrito" : "") + (Style.Italic ? " · itálico" : "");
        public int Level { get; set; }
    }
    internal IReadOnlyList<HeadingStyle> Levels { get; private set; } = [];

    internal BookmarkStylesWindow(IReadOnlyList<HeadingStyle> styles)
    {
        InitializeComponent();
        Styles.ItemsSource = styles.Select(s => new Option(s)).ToArray();
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        var chosen = Styles.Items.Cast<Option>().Where(o => o.Level > 0).OrderBy(o => o.Level).ToArray();
        if (chosen.Length == 0 || !chosen.Select(o => o.Level).SequenceEqual(Enumerable.Range(1, chosen.Length)))
        {
            Feedback.Text = "Escolha um estilo por nível, começando pelo nível 1 e sem pular números.";
            return;
        }
        Levels = chosen.Select(o => o.Style).ToArray();
        DialogResult = true;
    }
}
