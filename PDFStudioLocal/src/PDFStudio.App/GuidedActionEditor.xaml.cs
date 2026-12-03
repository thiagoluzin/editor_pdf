using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using PDFStudio.Core.Pdf;

namespace PDFStudio.App;

internal partial class GuidedActionEditor : Window
{
    private readonly Action<GuidedAction> _save;
    public GuidedActionEditor(GuidedAction initial, Action<GuidedAction> save)
    {
        InitializeComponent();
        _save = save;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .95);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .9);
        ActionName.Text = initial.Name;
        foreach (var step in initial.Steps) Append(step);
    }

    private sealed class Row : StackPanel
    {
        internal ComboBox Kind { get; } = new() { ItemsSource = GuidedAction.Types, DisplayMemberPath = "Label", SelectedValuePath = "Id" };
        internal TextBox Argument { get; } = new() { Margin = new Thickness(0,4,0,0), TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true, MaxHeight = 115, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private CheckBox Ask { get; } = new() { Content = "Pedir o texto ao executar, para cada PDF" };
        internal Row(GuidedStep step)
        {
            Margin = new Thickness(3);
            AutomationProperties.SetName(Kind, "Tipo de etapa");
            AutomationProperties.SetName(Argument, "Texto ou código da etapa");
            Children.Add(Kind);
            Children.Add(Argument);
            Children.Add(Ask);
            Kind.SelectionChanged += (_, _) =>
            {
                Argument.Visibility = Kind.SelectedItem is GuidedStepType { UsesText: true } ? Visibility.Visible : Visibility.Collapsed;
                Ask.Visibility = Kind.SelectedItem is GuidedStepType { UsesText: true, Id: not "instruction" } ? Visibility.Visible : Visibility.Collapsed;
            };
            Kind.SelectedValue = step.Step;
            Argument.Text = step.Arg ?? "";
            Ask.IsChecked = step.Ask;
        }
        internal GuidedStep Read() => new((string)Kind.SelectedValue, Argument.Visibility == Visibility.Visible ? Argument.Text : null,
            Ask.Visibility == Visibility.Visible && Ask.IsChecked == true);
    }

    internal void Append(GuidedStep step)
    {
        var row = new Row(step);
        row.GotKeyboardFocus += (_, _) => Steps.SelectedItem = row;
        Steps.Items.Add(row);
        Steps.SelectedItem = row;
        Steps.ScrollIntoView(row);
    }
    internal GuidedAction ReadAction()
    {
        var result = new GuidedAction(ActionName.Text.Trim(), Steps.Items.Cast<Row>().Select(r => r.Read()).ToArray());
        result.Validate();
        return result;
    }
    internal void MoveSelected(int delta)
    {
        int from = Steps.SelectedIndex, to = from + delta;
        if (from < 0 || to < 0 || to >= Steps.Items.Count) return;
        var row = Steps.Items[from];
        Steps.Items.RemoveAt(from);
        Steps.Items.Insert(to, row);
        Steps.SelectedIndex = to;
        Steps.ScrollIntoView(row);
    }
    private void AddStep(object sender, RoutedEventArgs e) => Append(new("reduce_file_size"));
    private void RemoveStep(object sender, RoutedEventArgs e)
    {
        int index = Steps.SelectedIndex;
        if (index < 0) return;
        Steps.Items.RemoveAt(index);
        Steps.SelectedIndex = Math.Min(index, Steps.Items.Count - 1);
    }
    private void MoveUp(object sender, RoutedEventArgs e) => MoveSelected(-1);
    private void MoveDown(object sender, RoutedEventArgs e) => MoveSelected(1);
    private void Accept(object sender, RoutedEventArgs e)
    {
        try { _save(ReadAction()); DialogResult = true; }
        catch (Exception ex) when (ex is System.IO.InvalidDataException or System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { Status.Text = ex.Message; }
    }
}
