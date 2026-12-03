using System.Windows;
using System.Windows.Input;
using PDFStudio.DocumentModel;

namespace PDFStudio.App;

public partial class CommentTextWindow : Window
{
    public CommentTextWindow(PdfAnnotationItem item)
    {
        InitializeComponent();
        Title = $"Editar comentário · Página {item.PageNumber}";
        Width = Math.Min(720, SystemParameters.WorkArea.Width * .9);
        Height = Math.Min(430, SystemParameters.WorkArea.Height * .85);
        Editor.Text = item.Text;
        AuthorBox.Text = item.Author;
        SubjectBox.Text = item.Subject;
        AuthorBox.IsReadOnly = SubjectBox.IsReadOnly = item.IsLocked || item.IsContentLocked;
        Loaded += (_, _) => { Editor.Focus(); Editor.CaretIndex = Editor.Text.Length; };
    }

    public string Comment => Editor.Text;
    private void CheckSpelling(object sender, RoutedEventArgs e) => PDFStudio.UI.Viewing.SpellingReview.Open(Editor);
    private void Apply(object sender, RoutedEventArgs e) => DialogResult = true;
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; DialogResult = true; }
        else base.OnPreviewKeyDown(e);
    }
}
