using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PDFStudio.Core.Signatures;

namespace PDFStudio.App;

internal partial class SignatureAppearanceWindow : Window
{
    private const string StyleFilter = "Modelo de assinatura do PDF Studio|*.pdfassinatura";
    private readonly float _width, _height;
    private readonly string _reason, _location;
    private readonly string? _contact;
    private readonly DateTimeOffset _time = DateTimeOffset.UtcNow;
    private byte[]? _graphic;
    private byte[]? _thumbnail;
    private bool _updating;
    private sealed record SavedStyle(int Version, SignatureAppearance Appearance);

    internal SignatureAppearance Appearance => new(Signer.IsChecked == true, Reason.IsChecked == true, Date.IsChecked == true,
        LocationOption.IsChecked == true, Contact.IsChecked == true, Caption.Text, _graphic, Frame.IsChecked == true);

    internal SignatureAppearanceWindow(SignatureAppearance current, double width, double height, string reason, string location, string? contact)
    {
        _width = width > 0 ? (float)width : 220;
        _height = height > 0 ? (float)height : 48;
        _reason = reason;
        _location = location;
        _contact = contact;
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .90);
        Populate(current);
    }

    private void Populate(SignatureAppearance style)
    {
        var thumbnail = style.Graphic is null ? null : SignatureAppearance.CreateGraphicThumbnail(style.Graphic);
        _updating = true;
        Signer.IsChecked = style.ShowName;
        Reason.IsChecked = style.ShowReason;
        Date.IsChecked = style.ShowDate;
        LocationOption.IsChecked = style.ShowLocation;
        Contact.IsChecked = style.ShowContact;
        Frame.IsChecked = style.Frame;
        Caption.Text = style.Caption;
        _graphic = style.Graphic;
        _thumbnail = thumbnail;
        _updating = false;
        Refresh();
    }

    private void OptionsChanged(object sender, RoutedEventArgs e) => Refresh();
    private void CaptionChanged(object sender, TextChangedEventArgs e) => Refresh();
    private void Refresh()
    {
        if (_updating || !IsInitialized) return;
        try
        {
            var style = Appearance with { Graphic = _thumbnail };
            using var data = new MemoryStream(style.CreatePreview(_width, _height, "Nome do certificado", _reason, _location, _contact, _time, PDFStudio.UI.Viewing.WindowsSignatureText.Draw));
            Preview.Source = BitmapFrame.Create(data, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Feedback.Text = "";
            Apply.IsEnabled = SaveStyleButton.IsEnabled = true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or ArgumentException)
        {
            Preview.Source = null;
            Feedback.Text = ex.Message;
            Apply.IsEnabled = SaveStyleButton.IsEnabled = false;
        }
        RemoveGraphic.IsEnabled = _graphic is not null;
    }

    private void ChooseGraphic(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Imagem da assinatura|*.png;*.jpg;*.jpeg" };
        if (dialog.ShowDialog(this) == true) LoadGraphic(dialog.FileName);
    }
    internal void LoadGraphic(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length > 32 * 1024 * 1024) throw new IOException("Escolha uma imagem de até 32 MiB.");
            var bytes = new byte[checked((int)file.Length)];
            file.ReadExactly(bytes);
            _thumbnail = SignatureAppearance.CreateGraphicThumbnail(bytes);
            _graphic = bytes;
            Refresh();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { Feedback.Text = ex.Message; }
    }
    private void ClearGraphic(object sender, RoutedEventArgs e) { _graphic = _thumbnail = null; Refresh(); }
    private void Accept(object sender, RoutedEventArgs e) { Refresh(); if (Apply.IsEnabled) DialogResult = true; }
    private void OpenStyle(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = StyleFilter };
        if (dialog.ShowDialog(this) == true) LoadModel(dialog.FileName);
    }
    internal void LoadModel(string path)
    {
        try
        {
            using var input = File.OpenRead(path);
            if (input.Length > 64 * 1024 * 1024) throw new InvalidDataException("Modelo de assinatura muito grande.");
            var saved = JsonSerializer.Deserialize<SavedStyle>(input);
            if (saved is not { Version: 1, Appearance.Caption: not null }) throw new InvalidDataException("Modelo de assinatura incompatível.");
            Populate(saved.Appearance);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { Feedback.Text = ex.Message; }
    }
    private void SaveStyle(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = StyleFilter, DefaultExt = ".pdfassinatura", AddExtension = true };
        if (dialog.ShowDialog(this) == true) SaveModel(dialog.FileName);
    }
    internal void SaveModel(string path)
    {
        if (!SaveStyleButton.IsEnabled) return;
        if (!string.Equals(Path.GetExtension(path), ".pdfassinatura", StringComparison.OrdinalIgnoreCase))
        {
            Feedback.Text = "Use a extensão .pdfassinatura para salvar o modelo.";
            return;
        }
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(file, new SavedStyle(1, Appearance));
            File.Move(temp, path, true);
            Feedback.Text = "Modelo salvo.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Feedback.Text = ex.Message; }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
