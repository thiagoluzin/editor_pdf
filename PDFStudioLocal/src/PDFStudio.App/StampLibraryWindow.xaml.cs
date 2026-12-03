using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using PDFStudio.Core.Annotations;
using PDFStudio.Rendering;
using PDFStudio.Storage;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App;

internal partial class StampLibraryWindow : Window
{
    private readonly StampLibrary _library;
    private readonly bool _canPlace;
    private bool _closed;
    private bool _refreshing;
    internal CustomStamp? Chosen { get; private set; }

    internal StampLibraryWindow(StampLibrary library, bool canPlace)
    {
        _library = library;
        _canPlace = canPlace;
        InitializeComponent();
        MaxWidth = SystemParameters.WorkArea.Width;
        MaxHeight = SystemParameters.WorkArea.Height;
        Closed += (_, _) => _closed = true;
        Refresh();
    }

    private void Refresh(long? category = null, long? stamp = null)
    {
        var categories = _library.Entries();
        _refreshing = true;
        try
        {
            Destination.ItemsSource = categories;
            Category.ItemsSource = categories;
            Category.SelectedValue = category ?? categories.FirstOrDefault()?.Id;
            LoadCategory(stamp);
        }
        finally { _refreshing = false; }
        if (categories.Count == 0) Status.Text = "Crie uma categoria em Organizar categorias para importar seu primeiro carimbo.";
    }

    private void CategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing) Change(() => LoadCategory(null));
    }
    private void LoadCategory(long? stamp)
    {
        var category = Category.SelectedItem as StampEntry;
        CategoryName.Text = category?.Name ?? "";
        Stamps.ItemsSource = category == null ? null : _library.Entries(category.Id);
        if (stamp.HasValue) Stamps.SelectedValue = stamp;
        else Stamps.SelectedIndex = 0;
        UpdateStamp();
    }

    private void StampChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing) Change(UpdateStamp);
    }
    private void UpdateStamp()
    {
        var stamp = Stamps.SelectedItem as StampEntry;
        Place.IsEnabled = stamp != null && _canPlace;
        SaveStamp.IsEnabled = RemoveStamp.IsEnabled = stamp != null;
        StampName.Text = stamp?.Name ?? "";
        Destination.SelectedValue = Category.SelectedValue;
        Preview.Source = stamp != null && _library.Preview(stamp.Id) is { } bytes ? Bitmap(bytes) : null;
    }

    private static BitmapSource Bitmap(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        var frame = BitmapFrame.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        frame.Freeze();
        return frame;
    }

    private void Change(Action action)
    {
        try { Status.Text = ""; action(); }
        catch (SqliteException ex) when (ex.SqliteExtendedErrorCode == 2067) { Status.Text = "Já existe um item com esse nome na categoria ou na lista de categorias."; }
        catch (SqliteException ex) when (ex.SqliteExtendedErrorCode == 787) { Status.Text = "A categoria precisa existir e estar vazia para ser excluída."; }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
    private void CreateCategory(object sender, RoutedEventArgs e) => Change(() => Refresh(_library.AddCategory(CategoryName.Text)));
    private void RenameCategory(object sender, RoutedEventArgs e) => Change(() =>
    {
        if (Category.SelectedValue is long id) { _library.RenameCategory(id, CategoryName.Text); Refresh(id); }
    });
    private void RemoveCategory(object sender, RoutedEventArgs e) => Change(() =>
    {
        if (Category.SelectedValue is long id) { _library.DeleteEmptyCategory(id); Refresh(); }
    });
    private void EditStamp(object sender, RoutedEventArgs e) => Change(() =>
    {
        if (Stamps.SelectedValue is long stamp && Destination.SelectedValue is long category)
        { _library.EditStamp(stamp, category, StampName.Text); Refresh(category, stamp); }
    });
    private void DeleteStamp(object sender, RoutedEventArgs e) => Change(() =>
    {
        if (Stamps.SelectedItem is not StampEntry stamp || Category.SelectedValue is not long category) return;
        if (MessageBox.Show(this, $"Excluir “{stamp.Name}” da biblioteca?", Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        _library.DeleteStamp(stamp.Id);
        Refresh(category);
    });
    private void UseStamp(object sender, RoutedEventArgs e) => Change(() =>
    {
        if (_canPlace && Stamps.SelectedValue is long stamp) { Chosen = _library.Read(stamp); DialogResult = true; }
    });
    private async void Browse(object sender, RoutedEventArgs e)
    {
        if (Category.SelectedValue == null) { Status.Text = "Crie uma categoria antes de importar."; return; }
        var dialog = new OpenFileDialog { Filter = "Imagem ou página de PDF|*.png;*.jpg;*.jpeg;*.pdf" };
        if (dialog.ShowDialog(this) == true) await ImportAsync(dialog.FileName);
    }

    internal async Task ImportAsync(string path)
    {
        if (Category.SelectedValue is not long category || !Editor.IsEnabled) return;
        int page = 1;
        if (Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase) && (!int.TryParse(ImportPage.Text, out page) || page < 1))
        { Status.Text = "Informe a página do PDF a importar."; return; }
        Editor.IsEnabled = Place.IsEnabled = false;
        Status.Text = "Preparando carimbo…";
        try
        {
            var (art, preview) = await Task.Run(() => ReadArt(path, page));
            if (!_closed) Change(() => Refresh(category, _library.Import(category, art, preview)));
        }
        catch (Exception ex) { if (!_closed) Status.Text = ex.Message; }
        finally { if (!_closed) { Editor.IsEnabled = true; Place.IsEnabled = _canPlace && Stamps.SelectedItem != null; } }
    }

    private static (CustomStamp, byte[]) ReadArt(string path, int page)
    {
        var format = Path.GetExtension(path).ToLowerInvariant();
        BitmapSource preview;
        double ratio;
        byte[] content;
        if (format == ".pdf")
        {
            var dir = Directory.CreateTempSubdirectory("pdfstudio-importar-carimbo-");
            try
            {
                string single = Path.Combine(dir.FullName, "pagina.pdf");
                CustomStamp.ExtractArtwork(path, page, single);
                using var doc = new PdfiumDocumentService().Open(single);
                if (doc.PageCount != 1) throw new InvalidDataException("Escolha uma página existente.");
                var size = doc.GetPageSize(0);
                ratio = size.Width / size.Height;
                using var thumb = PdfiumDocumentService.RenderThumbnail(single, 0, 240, true, default);
                preview = SkiaBitmapConverter.ToBitmapSource(thumb);
                content = File.ReadAllBytes(single);
            }
            finally { dir.Delete(true); }
        }
        else
        {
            if (format is not (".png" or ".jpg" or ".jpeg")) throw new InvalidDataException("Escolha uma imagem PNG, JPEG ou um PDF.");
            content = File.ReadAllBytes(path);
            var frame = Bitmap(content);
            format = frame is BitmapFrame { Decoder: PngBitmapDecoder } ? ".png" :
                frame is BitmapFrame { Decoder: JpegBitmapDecoder } ? ".jpg" : throw new InvalidDataException("Imagem PNG ou JPEG inválida.");
            ratio = (double)frame.PixelWidth / frame.PixelHeight;
            double scale = Math.Min(1, 240d / Math.Max(frame.PixelWidth, frame.PixelHeight));
            preview = new TransformedBitmap(frame, new System.Windows.Media.ScaleTransform(scale, scale));
        }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(preview));
        using var output = new MemoryStream();
        encoder.Save(output);
        string name = Path.GetFileNameWithoutExtension(path);
        if (format == ".pdf") name += $" · pág. {page}";
        return (new(name, format, ratio, content), output.ToArray());
    }
}
