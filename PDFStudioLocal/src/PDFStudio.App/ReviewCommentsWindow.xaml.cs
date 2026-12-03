using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PDFStudio.Core.Annotations;

namespace PDFStudio.App;

public partial class ReviewCommentsWindow : Window
{
    private IReadOnlyList<PdfReviewComment> _comments = [];
    private readonly CancellationTokenSource _closed = new();
    private bool _ready;
    internal Task Completion { get; private set; } = Task.CompletedTask;
    internal int? SelectedPage { get; private set; }

    internal ReviewCommentsWindow(string path, Action<string>? copy = null)
    {
        InitializeComponent();
        PDFStudio.UI.Viewing.CommentTextClipboard.Register(this, copy);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .95);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .92);
        Loaded += async (_, _) => { Completion = LoadAsync(path); await Completion; };
        Closed += (_, _) => _closed.Cancel();
    }

    internal async Task LoadAsync(string path)
    {
        Message.Text = "Lendo comentários…";
        try
        {
            _comments = await PdfReviewComment.ReadAsync(path, _closed.Token);
            _closed.Token.ThrowIfCancellationRequested();
            void Populate(ComboBox box, IEnumerable<string> values)
            {
                box.ItemsSource = new[] { "Todos" }.Concat(values.Distinct().Order()).ToArray();
                box.SelectedIndex = 0;
            }
            Populate(Kind, _comments.Select(c => c.Type));
            Populate(Author, _comments.Select(c => c.Author));
            Populate(State, _comments.Select(c => c.Status));
            Populate(Color, _comments.Select(c => c.Color));
            Checkmark.ItemsSource = new[] { "Todos", "Conferidos", "Sem marca" };
            Checkmark.SelectedIndex = 0;
            _ready = true;
            Filter();
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { }
        catch (Exception ex) { Message.Text = ex.Message; }
    }

    private void Filter()
    {
        if (!_ready) return;
        static bool Match(ComboBox box, string value) => box.SelectedIndex <= 0 || Equals(box.SelectedItem, value);
        var matches = PdfReviewComment.Search(SearchText.Text);
        var previous = Results.SelectedItem as PdfReviewComment;
        var rows = _comments.Where(c => Match(Kind, c.Type) && Match(Author, c.Author) &&
            Match(State, c.Status) && Match(Color, c.Color) && (Checkmark.SelectedIndex <= 0 ||
            c.Marked == (Checkmark.SelectedIndex == 1)) &&
            matches(c.Text, c.Author, c.Type)).ToArray();
        Results.ItemsSource = rows;
        if (rows.Length > 0) Results.SelectedItem = rows.FirstOrDefault(c => ReferenceEquals(c, previous)) ?? rows[0];
        Message.Text = $"{rows.Length} de {_comments.Count}";
    }

    private void ApplyFilters(object sender, SelectionChangedEventArgs e) => Filter();
    private void QueryChanged(object sender, TextChangedEventArgs e) => Filter();
    private void FindShortcut(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F || Keyboard.Modifiers != ModifierKeys.Control) return;
        SearchText.Focus();
        SearchText.SelectAll();
        e.Handled = true;
    }
    private void Reset(object sender, RoutedEventArgs e)
    {
        SearchText.Clear();
        foreach (var box in new[] { Kind, Author, State, Color, Checkmark }) box.SelectedIndex = 0;
    }
    private void SelectComment(object sender, SelectionChangedEventArgs e) => OpenPage.IsEnabled = Results.SelectedItem is PdfReviewComment;
    private void Go(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is not PdfReviewComment comment) return;
        SelectedPage = comment.Page;
        DialogResult = true;
    }
    private void OpenRow(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Results, e.OriginalSource as DependencyObject) is DataGridRow) Go(sender, e);
    }
}
