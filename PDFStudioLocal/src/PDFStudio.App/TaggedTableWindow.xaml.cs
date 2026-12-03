using System.Windows;
using PDFStudio.Core.Compliance;

namespace PDFStudio.App;

internal partial class TaggedTableWindow : Window
{
    private readonly TaggedTableEditor _editor;
    private readonly Func<string,CancellationToken,Task<string>> _readContent;
    private readonly CancellationTokenSource _close = new();
    internal Task Reading { get; private set; } = Task.CompletedTask;
    private bool _loading;
    internal TaggedTableEditor.Change? Result { get; private set; }
    internal TaggedPdfSession.Tag? ConvertToBlocks { get; private set; }
    internal TaggedTableWindow(TaggedTableEditor editor, string? preferred, Func<string,CancellationToken,Task<string>> readContent)
    {
        _editor = editor;
        _readContent = readContent;
        InitializeComponent();
        MaxWidth = SystemParameters.WorkArea.Width;
        MaxHeight = SystemParameters.WorkArea.Height;
        CellChoice.ItemsSource = editor.Cells;
        CellChoice.SelectedItem = editor.Cells.FirstOrDefault(c => c.Reference == preferred) ?? editor.Cells.FirstOrDefault();
        Closed += async (_,_) => { _close.Cancel(); await Reading; _close.Dispose(); };
    }
    private void SelectCell(object sender,RoutedEventArgs e)
    {
        if (CellChoice.SelectedItem is not TaggedTableEditor.Cell cell) return;
        _loading = true;
        CellText.Visibility = Visibility.Collapsed;
        Kind.SelectedIndex = cell.IsHeader ? 1 : 0;
        Scope.SelectedValue = cell.Scope;
        if (Scope.SelectedIndex < 0) Scope.SelectedIndex = 0;
        Rows.Text = cell.RowSpan.ToString();
        CellId.Text = cell.IdentifierText;
        Columns.Text = cell.ColSpan.ToString();
        var headings = _editor.AvailableHeaders(cell);
        Headings.ItemsSource = headings;
        foreach (var header in headings.Where(h => h.Identifier != null && cell.Headers.Contains(h.Identifier)))
            Headings.SelectedItems.Add(header);
        _loading = false;
        Edited(this,e);
    }
    private async void ShowContent(object sender,RoutedEventArgs e)
    {
        if (!Reading.IsCompleted || CellChoice.SelectedItem is not TaggedTableEditor.Cell cell) return;
        ReadContent.IsEnabled = false;
        Reading = ReadAsync();
        await Reading;
        async Task ReadAsync()
        {
            try
            {
                var text = await _readContent(cell.Reference,_close.Token);
                if (!_close.IsCancellationRequested && ReferenceEquals(CellChoice.SelectedItem,cell))
                {
                    CellText.Text = text.Length == 0 ? "Célula sem texto marcado." : text;
                    CellText.Visibility = Visibility.Visible;
                }
            }
            catch (OperationCanceledException) when (_close.IsCancellationRequested) { }
            catch (Exception ex) { Error.Text = ex.Message; }
            finally { ReadContent.IsEnabled = true; }
        }
    }
    private string[] SelectedHeaders() => Headings.SelectedItems.Cast<TaggedTableEditor.Cell>().Select(c => c.Reference).ToArray();
    private void Edited(object sender,RoutedEventArgs e)
    {
        if (_loading || Headings == null || CellChoice.SelectedItem is not TaggedTableEditor.Cell cell) return;
        Scope.IsEnabled = Kind.SelectedIndex == 1;
        var initial = _editor.AvailableHeaders(cell).Where(h => h.Identifier != null && cell.Headers.Contains(h.Identifier)).Select(h => h.Reference).ToHashSet();
        CellChoice.IsEnabled = Kind.SelectedIndex == (cell.IsHeader ? 1 : 0) && cell.Scope == (string?)Scope.SelectedValue &&
            Rows.Text == cell.RowSpan.ToString() && Columns.Text == cell.ColSpan.ToString() && CellId.Text == cell.IdentifierText && initial.SetEquals(SelectedHeaders());
        LayoutTable.IsEnabled = CellChoice.IsEnabled;
        Error.Text = "";
    }
    private void ConvertTable(object sender,RoutedEventArgs e)
    {
        if (CellChoice.SelectedItem is not TaggedTableEditor.Cell cell) return;
        ConvertToBlocks = _editor.TableOf(cell);
        DialogResult = true;
    }
    private void SaveCell(object sender,RoutedEventArgs e)
    {
        if (CellChoice.SelectedItem is not TaggedTableEditor.Cell cell) return;
        if (!int.TryParse(Rows.Text,out int rows) || rows < 1 || !int.TryParse(Columns.Text,out int columns) || columns < 1)
        { Error.Text = "Informe números inteiros positivos para as linhas e as colunas ocupadas."; return; }
        bool isHeader = Kind.SelectedIndex == 1;
        var change = new TaggedTableEditor.Change(cell.Reference,isHeader,isHeader ? (string?)Scope.SelectedValue : null,rows,columns,SelectedHeaders(),CellId.Text);
        try { _editor.ValidateLinks(change); }
        catch (ArgumentException ex) { Error.Text = ex.Message; return; }
        Result = change;
        DialogResult = true;
    }
}
