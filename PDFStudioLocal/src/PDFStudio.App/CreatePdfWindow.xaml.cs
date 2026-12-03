using System.Windows;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Media.Imaging;
using UglyToad.PdfPig.Writer;
using PDFStudio.UI.Merge;
using PDFStudio.App.Services;
using PDFStudio.App.ViewModels;

namespace PDFStudio.App;

/// <summary>
/// Janela modal da tela CRIAR PDF (S16). So hospeda o
/// <see cref="CreatePdfPanel"/>; todo o comportamento esta no
/// <see cref="CreatePdfViewModel"/>, que chega via DI.
/// </summary>
public partial class CreatePdfWindow : Window
{
    private DirectoryInfo? _inputFolder;
    private CancellationTokenSource? _addingOpen;
    private bool _closeAfterAdding;
    private readonly string? _viewFile;
    private readonly record struct ViewPreference(bool Grid, double CardHeight);
    private readonly ViewPreference _initialView;

    private async void AddOpenDocuments(object sender, EventArgs e)
    {
        if (Owner?.DataContext is MainViewModel source)
        {
            try { await AddOpenDocumentsAsync(source); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Adicionar PDFs abertos"); }
        }
    }

    internal async Task AddOpenDocumentsAsync(MainViewModel source)
    {
        if (_addingOpen is not null || DataContext is not CreatePdfViewModel { IsIdle: true } merge) return;
        using var cancellation = new CancellationTokenSource();
        _addingOpen = cancellation;
        MergePanel.IsEnabled = false;
        try { merge.AddInputs(await source.CaptureOpenPdfsForMergeAsync(InputFolder, cancellation.Token)); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally
        {
            _addingOpen = null;
            MergePanel.IsEnabled = true;
            if (_closeAfterAdding) Close();
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_addingOpen is null) return;
        e.Cancel = true;
        _closeAfterAdding = true;
        _addingOpen.Cancel();
    }
    private bool _capturing;
    private async void CaptureScreen(object sender, EventArgs e)
    {
        if (_capturing || DataContext is not CreatePdfViewModel { IsIdle: true } model) return;
        _capturing = true;
        var previous = WindowState;
        try
        {
            WindowState = WindowState.Minimized;
            BitmapSource capture;
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(3));
                if (!IsLoaded || WindowState != WindowState.Minimized) return;
                capture = PDFStudio.App.Services.DesktopCapture.Capture(out _);
            }
            finally { if (IsLoaded) WindowState = previous; }
            Activate();
            var region = new ScreenRegionWindow(capture) { Owner = this };
            if (region.ShowDialog() == true) model.AddFiles([region.SaveCapture(InputFolder)]);
        }
        catch (Exception ex) { if (IsLoaded) MessageBox.Show(this, ex.Message, "Capturar tela"); }
        finally { _capturing = false; }
    }
    private DirectoryInfo InputFolder => _inputFolder ??= Directory.CreateTempSubdirectory("pdfstudio-criar-");
    public CreatePdfWindow(CreatePdfViewModel viewModel, string? viewFile = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();
        DataContext = viewModel;
        _viewFile = viewFile;
        if (viewFile != null && File.Exists(viewFile))
        {
            try
            {
                if (JsonSerializer.Deserialize<ViewPreference>(File.ReadAllText(viewFile)) is { CardHeight: >= 90 and <= 220 } view)
                {
                    MergePanel.GridView = view.Grid;
                    MergePanel.CardHeight = view.CardHeight;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { Serilog.Log.Warning(ex, "Falha ao ler as preferências de combinação."); }
        }
        _initialView = new(MergePanel.GridView, MergePanel.CardHeight);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * 0.94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * 0.9);
        MinWidth = Math.Min(MinWidth, Width);
        MinHeight = Math.Min(MinHeight, Height);
    }

    private void Paste(object sender, EventArgs e)
    {
        if (DataContext is not CreatePdfViewModel { IsIdle: true } model) return;
        try
        {
            if (Clipboard.GetDataObject() is not { } data) return;
            model.AddFiles(CaptureClipboard(data, InputFolder));
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Colar na lista de criação"); }
    }

    internal static IReadOnlyList<string> CaptureClipboard(IDataObject data, DirectoryInfo folder)
    {
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
            return paths;
        var id = Guid.NewGuid().ToString("N")[..10];
        foreach (var format in new[] { "Portable Document Format", "application/pdf", "PDF" })
        {
            if (!data.GetDataPresent(format, false)) continue;
            var path = Path.Combine(folder.FullName, $"Páginas coladas {id}.pdf");
            if (SavePdfClipboard(data.GetData(format, false), path)) return [path];
        }
        BitmapSource? image = null;
        if (data.GetDataPresent("PNG", false) && data.GetData("PNG", false) is MemoryStream png)
        {
            using var snapshot = new MemoryStream(png.ToArray(), writable: false);
            image = BitmapFrame.Create(snapshot, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        }
        else if (data.GetDataPresent(DataFormats.Bitmap)) image = data.GetData(DataFormats.Bitmap) as BitmapSource;
        if (image is not null)
        {
            var path = Path.Combine(folder.FullName, $"Imagem colada {id}.png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var output = File.Open(path, FileMode.CreateNew, FileAccess.Write);
            encoder.Save(output);
            return [path];
        }
        if (data.GetDataPresent(DataFormats.UnicodeText) && data.GetData(DataFormats.UnicodeText) is string { Length: > 0 } text)
        {
            var path = Path.Combine(folder.FullName, $"Texto colado {id}.txt");
            File.WriteAllText(path, text);
            return [path];
        }
        throw new InvalidDataException("Copie uma imagem, um texto ou arquivos antes de colar.");
    }

    private static bool SavePdfClipboard(object? data, string path)
    {
        using var bytes = data is byte[] buffer ? new MemoryStream(buffer, writable: false) : null;
        var input = bytes ?? data as Stream;
        if (input is null || !input.CanRead) return false;
        long previous = input.CanSeek ? input.Position : 0;
        bool created = false, saved = false;
        try
        {
            if (input.CanSeek) input.Position = 0;
            Span<byte> header = stackalloc byte[1024];
            int count = input.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            if (header[..count].IndexOf("%PDF-"u8) < 0) return false;
            using (var output = File.Open(path, FileMode.CreateNew, FileAccess.Write))
            {
                created = true;
                output.Write(header[..count]);
                input.CopyTo(output);
            }
            saved = true;
            return true;
        }
        finally
        {
            if (input.CanSeek) input.Position = previous;
            if (created && !saved) File.Delete(path);
        }
    }

    private void InsertBlank(object sender, EventArgs e)
    {
        if (DataContext is not CreatePdfViewModel { IsIdle: true } model) return;
        try { model.AddFiles([CreateBlankPage(InputFolder)]); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Página em branco"); }
    }

    internal static string CreateBlankPage(DirectoryInfo folder)
    {
        var path = Path.Combine(folder.FullName, $"Página em branco {Guid.NewGuid():N}.pdf");
        var document = new PdfDocumentBuilder();
        document.AddPage(210 * 72 / 25.4, 297 * 72 / 25.4);
        File.WriteAllBytes(path, document.Build());
        return path;
    }

    private void AcquireScan(object sender, EventArgs e)
    {
        if (DataContext is not CreatePdfViewModel { IsIdle: true } viewModel) return;
        if (AcquireScannerImage(this, InputFolder) is { } path) viewModel.AddFiles([path]);
    }

    internal static string? AcquireScannerImage(Window owner, DirectoryInfo folder, Func<object>? createDialog = null)
    {
        object? dialog = null, image = null;
        try
        {
            var model = owner.DataContext as MainViewModel ?? owner.Owner?.DataContext as MainViewModel;
            var preset = model?.ScanPreset ?? ScannerPreset.All[0];
            dialog = createDialog?.Invoke() ?? Activator.CreateInstance(Type.GetTypeFromProgID("WIA.CommonDialog")
                ?? throw new InvalidOperationException("Digitalização WIA indisponível neste Windows."))!;
            const string tiff = "{B96B3CB1-0728-11D3-9D7B-0000F81EF32E}";
            image = ((dynamic)dialog).ShowAcquireImage(1, preset.Intent, preset.Bias, tiff, false, true, false);
            return image is null ? null : SaveAcquiredImage(image, folder);
        }
        catch (COMException ex) when ((uint)ex.HResult == 0x80210015)
        { MessageBox.Show(owner, "Conecte o scanner e confira se o driver WIA aparece no Windows.", "Digitalizar"); return null; }
        catch (Exception ex) { MessageBox.Show(owner, ex.Message, "Digitalizar"); return null; }
        finally
        {
            if (image is not null && Marshal.IsComObject(image)) Marshal.FinalReleaseComObject(image);
            if (dialog is not null && Marshal.IsComObject(dialog)) Marshal.FinalReleaseComObject(dialog);
        }
    }

    internal static string SaveAcquiredImage(object image, DirectoryInfo folder)
    {
        dynamic scan = image;
        string extension = ((string)scan.FileExtension).ToLowerInvariant();
        if (extension is not ("tiff" or "tif" or "jpeg" or "jpg" or "png" or "bmp"))
            throw new InvalidDataException("Formato de imagem não reconhecido pelo organizador.");
        var count = 1;
        string path;
        do { path = Path.Combine(folder.FullName, $"Digitalização {count++:000}.{extension}"); } while (File.Exists(path));
        scan.SaveFile(path);
        return path;
    }

    /// <summary>
    /// Fecha o view-model: cancela um merge em andamento e libera o
    /// <c>CancellationTokenSource</c>. A janela e transient no DI, entao a
    /// limpeza e feita aqui, nao pelo container.
    /// </summary>
    protected override async void OnClosed(EventArgs e)
    {
        var view = new ViewPreference(MergePanel.GridView, MergePanel.CardHeight);
        if (_viewFile != null && view != _initialView)
        {
            var temp = _viewFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_viewFile)!);
                File.WriteAllText(temp, JsonSerializer.Serialize(view));
                File.Move(temp, _viewFile, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Serilog.Log.Warning(ex, "Falha ao salvar as preferências de combinação."); }
            finally
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { Serilog.Log.Warning(ex, "Falha ao remover a preferência temporária."); }
            }
        }
        var task = (DataContext as CreatePdfViewModel)?.CreateCommand.ExecutionTask;
        if (DataContext is CreatePdfViewModel viewModel)
        {
            viewModel.Dispose();
        }

        base.OnClosed(e);
        try
        {
            var previews = MergePanel.FinishPreviewsAsync();
            await Task.WhenAll(previews, task ?? Task.CompletedTask);
        }
        catch (Exception ex) { Serilog.Log.Warning(ex, "Falha ao encerrar a criação do PDF."); }
        finally
        {
            try { _inputFolder?.Delete(true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Serilog.Log.Warning(ex, "Falha ao liberar a pasta temporária de criação."); }
        }
    }
}
