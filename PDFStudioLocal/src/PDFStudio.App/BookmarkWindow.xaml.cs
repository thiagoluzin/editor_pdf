using System.Windows;
using PDFStudio.App.ViewModels;
using PDFStudio.DocumentModel;

namespace PDFStudio.App;

public partial class BookmarkWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly PdfBookmarkNode _bookmark;

    internal BookmarkWindow(MainViewModel vm, PdfBookmarkNode bookmark)
    {
        _vm = vm;
        _bookmark = bookmark;
        InitializeComponent();
        Width = Math.Min(430, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(460, SystemParameters.WorkArea.Height * .92);
        BookmarkTitle.Text = bookmark.Title;
        WebAddress.Text = bookmark.UriAction ?? "";
        Destination.Text = (bookmark.HasPageDestination ? bookmark.OneBasedPage : vm.Viewer!.CurrentPage).ToString();
        TargetBookmark.ItemsSource = vm.BookmarkMoveTargets(bookmark);
        Placement.IsEnabled = TargetBookmark.Items.Count > 0;
        Loaded += (_, _) => { BookmarkTitle.Focus(); BookmarkTitle.SelectAll(); };
    }

    private void PlacementChanged(object sender, RoutedEventArgs e)
    {
        if (TargetBookmark is not null) TargetBookmark.IsEnabled = Placement.SelectedIndex > 0;
    }

    private void Apply(object sender, RoutedEventArgs e)
    {
        int? page = null;
        if (ChangePage.IsChecked == true)
        {
            if (!int.TryParse(Destination.Text, out var number) || number < 1 || number > _vm.Viewer!.PageCount)
            {
                Status.Text = $"Digite uma página entre 1 e {_vm.Viewer!.PageCount}.";
                Destination.Focus();
                return;
            }
            page = number - 1;
        }
        Uri? address = null;
        if (ChangeAddress.IsChecked == true && (!Uri.TryCreate(WebAddress.Text.Trim(), UriKind.Absolute, out address) ||
            address.Scheme is not ("http" or "https" or "mailto")))
        {
            Status.Text = "Informe um endereço iniciado por https://, http:// ou mailto:.";
            WebAddress.Focus();
            return;
        }
        if (_vm.EditBookmark(_bookmark, BookmarkTitle.Text, page, (MainViewModel.BookmarkPlacement)Placement.SelectedIndex,
            TargetBookmark.SelectedItem as PdfBookmarkNode, CaptureView.IsChecked == true, address)) DialogResult = true;
        else Status.Text = string.IsNullOrWhiteSpace(BookmarkTitle.Text) ? "Digite o título do marcador." : "Escolha o marcador de referência.";
    }
}
