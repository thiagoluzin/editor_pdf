using System.Windows.Controls;
using System.Windows;

namespace PDFStudio.UI.Split;

/// <summary>
/// Painel reutilizável de divisão de PDF. Todo o comportamento fica em <see cref="SplitViewModel"/>.
/// </summary>
public partial class SplitPanel : UserControl
{
    public SplitPanel()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 620;
            bool scroll = narrow || e.NewSize.Height < 580;
            Settings.VerticalScrollBarVisibility = scroll ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            var star = new GridLength(1, GridUnitType.Star);
            PreviewRow.Height = scroll ? new GridLength(narrow ? 340 : 200) : star;
            ResultRow.Height = narrow ? star : new GridLength(0);
            Grid.SetColumnSpan(PartsPreview, narrow ? 3 : 1);
            Grid.SetColumnSpan(Results, narrow ? 3 : 1);
            Grid.SetColumn(Results, narrow ? 0 : 2);
            Grid.SetRow(Results, narrow ? 1 : 0);
        };
    }
}
