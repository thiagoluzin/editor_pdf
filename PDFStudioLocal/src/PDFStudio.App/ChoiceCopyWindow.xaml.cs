using System.Windows;
using System.Windows.Controls;
using PDFStudio.Core.Forms;
using PDFStudio.DocumentModel;

namespace PDFStudio.App;

internal partial class ChoiceCopyWindow : Window
{
    private readonly PdfFormField _source;
    private readonly Dictionary<string,int> _limits;
    internal ChoiceCopyRule? Rule { get; private set; }

    internal ChoiceCopyWindow(PdfFormField source, IEnumerable<PdfFormField> fields)
    {
        _source = source;
        _limits = AcroFormEngine.ChoiceCopyTargets(fields).ToDictionary(g => g.Key,
            g => g.Select(f => f.MaxLength).Where(limit => limit > 0).DefaultIfEmpty(0).Min());
        InitializeComponent();
        Title = $"Mudança de seleção · {source.Name}";
        Width = Math.Min(Width,SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height,SystemParameters.WorkArea.Height * .9);
        Target.ItemsSource = _limits.Keys.Order(StringComparer.CurrentCulture).ToArray();
        Target.SelectedItem = source.ChoiceCopy?.TargetName;
        Mode.SelectedIndex = source.ChoiceCopy is { } rule ? rule.UseExportValue ? 2 : 1 : 0;
    }

    private void Refresh(object sender, SelectionChangedEventArgs e)
    {
        if (Apply == null || Target == null || Status == null) return;
        Target.IsEnabled = Mode.SelectedIndex > 0;
        Status.Text = "";
        if (Target.IsEnabled && Target.SelectedItem is not string)
            Status.Text = _limits.Count == 0 ? "Adicione um campo de texto editável ao formulário." : "Escolha o campo que receberá a resposta.";
        else if (Target.IsEnabled && Target.SelectedItem is string name &&
                 !new ChoiceCopyRule(name,Mode.SelectedIndex == 2).Fits(_source.Choices,_limits[name]))
            Status.Text = $"Uma das opções ultrapassa o limite de {_limits[name]} caracteres do destino.";
        Apply.IsEnabled = Status.Text.Length == 0;
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        Rule = Mode.SelectedIndex > 0 ? new ChoiceCopyRule((string)Target.SelectedItem,Mode.SelectedIndex == 2) : null;
        DialogResult = true;
    }
}
