using System.Windows;

namespace PDFStudio.App;

internal partial class PageTabOrderWindow : Window
{
    internal string? Order => Orders.SelectedValue as string;

    internal PageTabOrderWindow(IReadOnlyList<int> pages, string? current)
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .95);
        Scope.Text = pages.Count == 1 ? $"Página {pages[0]}." : $"{pages.Count} páginas selecionadas.";
        if (current is null) Scope.Text += " As páginas têm ordens diferentes.";
        Orders.SelectedValue = current;
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        if (Order is not null) DialogResult = true;
        else Orders.Focus();
    }
}
