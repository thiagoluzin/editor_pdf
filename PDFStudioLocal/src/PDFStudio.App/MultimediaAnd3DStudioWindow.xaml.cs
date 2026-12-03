using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PDFStudio.Core.Multimedia;
using PDFStudio.Core.Printing;

namespace PDFStudio.App;

public partial class MultimediaAnd3DStudioWindow : Window
{
    private string? _activePdfPath;
    private bool _isRecordingMic;
    private string? _micTempWavPath;
    private IReadOnlyList<PdfMediaAnnotationInfo> _mediaItems = [];
    private IReadOnlyList<Pdf3DAnnotationInfo> _models3D = [];
    private readonly HashSet<string> _hiddenNodeIds = new(StringComparer.Ordinal);
    private byte[]? _last3DPngBytes;

    public string? UpdatedPdfPath { get; private set; }

    public MultimediaAnd3DStudioWindow(string? pdfPath = null, int initialTabIndex = 0)
    {
        InitializeComponent();
        _activePdfPath = string.IsNullOrWhiteSpace(pdfPath) ? null : Path.GetFullPath(pdfPath);
        SectionTabs.SelectedIndex = Math.Clamp(initialTabIndex, 0, SectionTabs.Items.Count - 1);

        var cfg = VirtualPdfPrinterService.LoadConfig();
        SpoolDirBox.Text = cfg.SpoolDirectory;
        OutputDirBox.Text = cfg.OutputDirectory;
        PrinterScriptPreviewBox.Text = VirtualPdfPrinterService.BuildWindowsPrintPortScript(cfg);

        RefreshMediaAnnotations();
        Refresh3DAnnotations();
        RefreshPrinters();
    }

    internal int SelectedTabIndex => SectionTabs.SelectedIndex;
    internal int MediaAnnotationCount => _mediaItems.Count;
    internal int Model3DCount => _models3D.Count;
    internal int InstalledPrinterCount => InstalledPrintersList.Items.Count;
    internal byte[]? LastRendered3DPngBytes => _last3DPngBytes;

    internal void SwitchToDocument(string pdfPath)
    {
        _activePdfPath = Path.GetFullPath(pdfPath);
        UpdatedPdfPath = _activePdfPath;
        RefreshMediaAnnotations();
        Refresh3DAnnotations();
    }

    internal void RefreshMediaAnnotations()
    {
        MediaAnnotationsList.Items.Clear();
        if (string.IsNullOrWhiteSpace(_activePdfPath) || !File.Exists(_activePdfPath))
        {
            _mediaItems = [];
            return;
        }

        _mediaItems = PdfMultimediaAndSoundEngine.InspectMultimedia(_activePdfPath);
        foreach (var m in _mediaItems)
        {
            var action = m.ActionType is not null ? $" -> /{m.ActionType}" : string.Empty;
            MediaAnnotationsList.Items.Add($"[p.{m.PageNumber} #{m.ObjectNumber}] /{m.Subtype}{action} — {m.Title} ({m.MediaFileName ?? "stream"})");
        }
        if (MediaAnnotationsList.Items.Count > 0)
            MediaAnnotationsList.SelectedIndex = MediaAnnotationsList.Items.Count - 1;
    }

    internal void Refresh3DAnnotations()
    {
        Model3DSelector.Items.Clear();
        View3DSelector.Items.Clear();
        ModelTreeView.ItemsSource = null;

        if (string.IsNullOrWhiteSpace(_activePdfPath) || !File.Exists(_activePdfPath))
        {
            _models3D = [];
            return;
        }

        _models3D = Pdf3DModelEngine.Inspect3DAnnotations(_activePdfPath);
        foreach (var model in _models3D)
            Model3DSelector.Items.Add($"[p.{model.PageNumber} #{model.ObjectNumber}] {model.Title} ({model.Format})");

        if (Model3DSelector.Items.Count > 0)
            Model3DSelector.SelectedIndex = 0;
    }

    internal int AddSoundToPath(string destinationPdf, byte[]? wavBytes = null, string title = "Comentário de Voz", int pageNumber = 1)
    {
        var source = EnsureActivePdf();
        int objNum = PdfMultimediaAndSoundEngine.AddSoundComment(
            source,
            destinationPdf,
            pageNumber,
            wavBytes ?? PdfMultimediaAndSoundEngine.GenerateToneWav(),
            title);
        SwitchToDocument(destinationPdf);
        return objNum;
    }

    internal int AddScreenToPath(string destinationPdf, string mediaFilePath, string mimeType = "video/mp4", string title = "Vídeo Legado", int pageNumber = 1)
    {
        var source = EnsureActivePdf();
        int objNum = PdfMultimediaAndSoundEngine.AddScreenRenditionAnnotation(
            source,
            destinationPdf,
            pageNumber,
            mediaFilePath,
            mimeType,
            title);
        SwitchToDocument(destinationPdf);
        return objNum;
    }

    internal int AddRichMediaToPath(string destinationPdf, string mediaFilePath, string title = "RichMedia", byte[]? posterPng = null, int pageNumber = 1)
    {
        var source = EnsureActivePdf();
        int objNum = PdfMultimediaAndSoundEngine.AddRichMediaAnnotation(
            source,
            destinationPdf,
            pageNumber,
            mediaFilePath,
            title,
            posterPngBytes: posterPng);
        SwitchToDocument(destinationPdf);
        return objNum;
    }

    internal int AddActionToPath(string destinationPdf, string actionSubtype, string title = "Ação Multimídia", int? target3DObjNum = null, int pageNumber = 1)
    {
        var source = EnsureActivePdf();
        int objNum = PdfMultimediaAndSoundEngine.AddMediaAction(
            source,
            destinationPdf,
            pageNumber,
            actionSubtype,
            title,
            target3DAnnotObjNum: target3DObjNum);
        SwitchToDocument(destinationPdf);
        return objNum;
    }

    internal string RenderPosterToPath(int index, string outputPngPath)
    {
        var source = EnsureActivePdf();
        var item = _mediaItems[index];
        var path = PdfMultimediaAndSoundEngine.RenderPosterPng(source, item.ObjectNumber, outputPngPath);
        PosterPreviewImage.Source = LoadBitmapImage(File.ReadAllBytes(path));
        return path;
    }

    internal string ExtractMediaToDirectory(int index, string outputDir)
    {
        var source = EnsureActivePdf();
        var item = _mediaItems[index];
        return PdfMultimediaAndSoundEngine.ExtractMediaForPlayback(source, item.ObjectNumber, outputDir);
    }

    internal int EmbedMinimal3DToPath(string destinationPdf, string modelName = "PecaMecanica", IReadOnlyList<string>? parts = null, int pageNumber = 1)
    {
        var source = EnsureActivePdf();
        var u3d = Pdf3DModelEngine.CreateMinimalU3DModel(modelName, parts);
        int objNum = Pdf3DModelEngine.Add3DAnnotation(source, destinationPdf, pageNumber, u3d, modelName);
        SwitchToDocument(destinationPdf);
        return objNum;
    }

    internal void SetNodeVisibility(string nodeId, bool visible)
    {
        if (visible) _hiddenNodeIds.Remove(nodeId);
        else _hiddenNodeIds.Add(nodeId);

        if (ModelTreeView.ItemsSource is IEnumerable<ModelTreeNodeVm> roots)
        {
            foreach (var r in roots)
                SyncVisibilityFlag(r, nodeId, visible);
        }
        RenderCurrent3DViewport();
    }

    internal Task<IReadOnlyList<SpoolConversionResult>> ProcessSpoolToResultsAsync(string spoolDir, string outputDir)
    {
        SpoolDirBox.Text = spoolDir;
        OutputDirBox.Text = outputDir;
        var cfg = new PdfPrinterQueueConfig("FolioForge PDF Printer", spoolDir, outputDir);
        PrinterScriptPreviewBox.Text = VirtualPdfPrinterService.BuildWindowsPrintPortScript(cfg);
        return VirtualPdfPrinterService.ProcessSpoolFolderAsync(cfg);
    }

    private string EnsureActivePdf()
    {
        if (string.IsNullOrWhiteSpace(_activePdfPath) || !File.Exists(_activePdfPath))
            throw new InvalidOperationException("Abra um PDF primeiro para adicionar anotações multimídia ou 3D.");
        return _activePdfPath;
    }

    private void AddSoundClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _ = EnsureActivePdf();
            var pick = new OpenFileDialog { Title = "Selecionar áudio WAV (ou cancelar para gerar tom)", Filter = "Áudio WAV (*.wav)|*.wav" };
            byte[] wavBytes = pick.ShowDialog(this) == true ? File.ReadAllBytes(pick.FileName) : PdfMultimediaAndSoundEngine.GenerateToneWav();
            var save = new SaveFileDialog { Title = "Salvar PDF com comentário de áudio", Filter = "PDF (*.pdf)|*.pdf", FileName = "com-audio.pdf" };
            if (save.ShowDialog(this) != true) return;
            AddSoundToPath(save.FileName, wavBytes);
            StatusText.Text = $"Comentário de áudio gravado em {Path.GetFileName(save.FileName)}.";
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void ToggleMicRecordingClick(object sender, RoutedEventArgs e)
    {
        if (!OperatingSystem.IsWindows())
        {
            StatusText.Text = "Gravação por microfone disponível apenas no Windows.";
            return;
        }

        if (!_isRecordingMic)
        {
            _micTempWavPath = Path.Combine(Path.GetTempPath(), $"pdfstudio-mic-{Guid.NewGuid():N}.wav");
            if (!TryMciCommand("open new type waveaudio alias pdfstudio_mic") ||
                !TryMciCommand("record pdfstudio_mic"))
            {
                TryMciCommand("close pdfstudio_mic");
                StatusText.Text = "Microfone indisponível neste dispositivo; usando gerador de tom local.";
                return;
            }
            _isRecordingMic = true;
            RecordMicButton.Content = "Parar e Anexar";
            StatusText.Text = "Gravando áudio do microfone… clique novamente para salvar no PDF.";
        }
        else
        {
            TryMciCommand("stop pdfstudio_mic");
            bool saved = _micTempWavPath is not null && TryMciCommand($"save pdfstudio_mic \"{_micTempWavPath}\"");
            TryMciCommand("close pdfstudio_mic");
            _isRecordingMic = false;
            RecordMicButton.Content = "Gravar Microfone";

            try
            {
                if (saved && File.Exists(_micTempWavPath!) && new FileInfo(_micTempWavPath!).Length > 44 && !string.IsNullOrWhiteSpace(_activePdfPath))
                {
                    var save = new SaveFileDialog { Title = "Salvar PDF com gravação de microfone", Filter = "PDF (*.pdf)|*.pdf", FileName = "gravacao-voz.pdf" };
                    if (save.ShowDialog(this) == true)
                    {
                        AddSoundToPath(save.FileName, File.ReadAllBytes(_micTempWavPath!), "Nota de Voz");
                        StatusText.Text = "Gravação incorporada como anotação /Sound.";
                    }
                }
                else
                {
                    StatusText.Text = "Gravação finalizada.";
                }
            }
            finally
            {
                if (_micTempWavPath is not null && File.Exists(_micTempWavPath))
                {
                    try { File.Delete(_micTempWavPath); } catch { }
                }
            }
        }
    }

    private void AddScreenClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _ = EnsureActivePdf();
            var pick = new OpenFileDialog { Title = "Selecionar vídeo ou áudio (/Screen Rendition)", Filter = "Mídia (*.mp4;*.wav;*.mp3;*.mov;*.webm)|*.mp4;*.wav;*.mp3;*.mov;*.webm|Todos (*.*)|*.*" };
            if (pick.ShowDialog(this) != true) return;
            var save = new SaveFileDialog { Title = "Salvar PDF com mídia legada", Filter = "PDF (*.pdf)|*.pdf", FileName = "com-screen-rendition.pdf" };
            if (save.ShowDialog(this) != true) return;
            AddScreenToPath(save.FileName, pick.FileName);
            StatusText.Text = "Anotação /Screen com /Rendition incorporada.";
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void AddRichMediaClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _ = EnsureActivePdf();
            var pick = new OpenFileDialog { Title = "Selecionar arquivo para RichMedia", Filter = "Mídia (*.mp4;*.wav;*.mp3;*.u3d;*.prc)|*.mp4;*.wav;*.mp3;*.u3d;*.prc|Todos (*.*)|*.*" };
            if (pick.ShowDialog(this) != true) return;
            var save = new SaveFileDialog { Title = "Salvar PDF com RichMedia e pôster", Filter = "PDF (*.pdf)|*.pdf", FileName = "com-richmedia.pdf" };
            if (save.ShowDialog(this) != true) return;
            AddRichMediaToPath(save.FileName, pick.FileName);
            StatusText.Text = "Anotação /RichMedia com pôster /AP /N incorporada.";
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void AddMediaActionClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _ = EnsureActivePdf();
            var save = new SaveFileDialog { Title = "Salvar PDF com ação multimídia", Filter = "PDF (*.pdf)|*.pdf", FileName = "com-acao-midia.pdf" };
            if (save.ShowDialog(this) != true) return;
            int? target3d = _models3D.Count > 0 ? _models3D[0].ObjectNumber : null;
            AddActionToPath(save.FileName, target3d.HasValue ? "GoTo3DView" : "Sound", target3DObjNum: target3d);
            StatusText.Text = "Ação multimídia adicionada à página 1.";
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void MediaSelectionChanged(object sender, SelectionChangedEventArgs e) => RenderSelectedPoster();
    private void RenderPosterClick(object sender, RoutedEventArgs e) => RenderSelectedPoster();

    private void RenderSelectedPoster()
    {
        if (_activePdfPath is null || MediaAnnotationsList.SelectedIndex < 0 || MediaAnnotationsList.SelectedIndex >= _mediaItems.Count)
            return;

        var tempPng = Path.Combine(Path.GetTempPath(), $"pdfstudio-poster-{Guid.NewGuid():N}.png");
        try
        {
            RenderPosterToPath(MediaAnnotationsList.SelectedIndex, tempPng);
            StatusText.Text = $"Pôster de '{_mediaItems[MediaAnnotationsList.SelectedIndex].Title}' atualizado.";
        }
        finally
        {
            if (File.Exists(tempPng))
            {
                try { File.Delete(tempPng); } catch { }
            }
        }
    }

    private void PlayOrExtractClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (MediaAnnotationsList.SelectedIndex < 0 || MediaAnnotationsList.SelectedIndex >= _mediaItems.Count) return;
            var outDir = Path.Combine(Path.GetTempPath(), "pdfstudio-playback");
            var mediaPath = ExtractMediaToDirectory(MediaAnnotationsList.SelectedIndex, outDir);
            if (OperatingSystem.IsWindows() && Path.GetExtension(mediaPath).Equals(".wav", StringComparison.OrdinalIgnoreCase))
            {
                PlaySoundW(mediaPath, nint.Zero, 0x00020001u); // SND_FILENAME | SND_ASYNC
                StatusText.Text = $"Reproduzindo áudio extraído: {Path.GetFileName(mediaPath)}";
            }
            else
            {
                Process.Start(new ProcessStartInfo(mediaPath) { UseShellExecute = true });
                StatusText.Text = $"Mídia extraída e aberta pelo reprodutor do sistema: {Path.GetFileName(mediaPath)}";
            }
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void VerifyPreservationClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var src = EnsureActivePdf();
            var pick = new OpenFileDialog { Title = "Selecionar PDF regravado para comparar preservação", Filter = "PDF (*.pdf)|*.pdf" };
            if (pick.ShowDialog(this) != true) return;
            var report = PdfMultimediaAndSoundEngine.VerifyPreservationRoundTrip(src, pick.FileName);
            StatusText.Text = report.AllPreserved
                ? $"Preservação 100% íntegra ({report.OutputMediaCount} mídia(s), {report.Output3DCount} 3D)."
                : $"Divergências detectadas: {string.Join("; ", report.Differences)}";
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void Embed3DClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var src = EnsureActivePdf();
            var pick = new OpenFileDialog { Title = "Selecionar modelo 3D (ou cancelar para modelo U3D de exemplo)", Filter = "Modelos 3D (*.u3d;*.prc)|*.u3d;*.prc|Todos (*.*)|*.*" };
            byte[] modelBytes = pick.ShowDialog(this) == true ? File.ReadAllBytes(pick.FileName) : Pdf3DModelEngine.CreateMinimalU3DModel("ConjuntoIndustrial");
            var save = new SaveFileDialog { Title = "Salvar PDF com anotação 3D", Filter = "PDF (*.pdf)|*.pdf", FileName = "com-modelo-3d.pdf" };
            if (save.ShowDialog(this) != true) return;
            Pdf3DModelEngine.Add3DAnnotation(src, save.FileName, 1, modelBytes, "Modelo 3D");
            SwitchToDocument(save.FileName);
            StatusText.Text = "Anotação /3D incorporada com vistas Isométrica, Frontal e Superior.";
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void Model3DSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Model3DSelector.SelectedIndex < 0 || Model3DSelector.SelectedIndex >= _models3D.Count)
            return;

        _hiddenNodeIds.Clear();
        var model = _models3D[Model3DSelector.SelectedIndex];
        View3DSelector.Items.Clear();
        foreach (var v in model.Views)
            View3DSelector.Items.Add(v.ExternalName);
        if (View3DSelector.Items.Count > 0)
            View3DSelector.SelectedIndex = 0;

        ModelTreeView.ItemsSource = new[] { BuildTreeVm(model.ModelTreeRoot) };
        RenderCurrent3DViewport();
    }

    private void View3DSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Model3DSelector.SelectedIndex < 0 || Model3DSelector.SelectedIndex >= _models3D.Count) return;
        if (View3DSelector.SelectedIndex < 0) return;
        var model = _models3D[Model3DSelector.SelectedIndex];
        if (View3DSelector.SelectedIndex < model.Views.Count)
        {
            var view = model.Views[View3DSelector.SelectedIndex];
            YawSlider.Value = view.YawDegrees;
            PitchSlider.Value = view.PitchDegrees;
            SelectRenderMode(view.RenderMode);
        }
        RenderCurrent3DViewport();
    }

    private void CameraOrModeChanged(object sender, RoutedEventArgs e) => RenderCurrent3DViewport();

    private void RenderCurrent3DViewport()
    {
        if (Model3DSelector is null || Viewport3DImage is null || YawSlider is null || PitchSlider is null ||
            RenderModeSelector is null || View3DSelector is null ||
            Model3DSelector.SelectedIndex < 0 || Model3DSelector.SelectedIndex >= _models3D.Count)
            return;

        var model = _models3D[Model3DSelector.SelectedIndex];
        var mode = (RenderModeSelector.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "SolidWireframe";
        var viewName = View3DSelector.SelectedItem?.ToString() ?? model.DefaultViewName;
        var state = new Pdf3DRenderState(mode, YawSlider.Value, PitchSlider.Value, 1.0, _hiddenNodeIds, viewName);
        _last3DPngBytes = Pdf3DModelEngine.Render3DPreviewPngBytes(model, state);
        Viewport3DImage.Source = LoadBitmapImage(_last3DPngBytes);
    }

    private void RefreshPrintersClick(object sender, RoutedEventArgs e) => RefreshPrinters();

    internal void RefreshPrinters()
    {
        InstalledPrintersList.Items.Clear();
        var printers = VirtualPdfPrinterService.ListInstalledPrinters();
        foreach (var p in printers)
        {
            var tags = new List<string>();
            if (p.IsDefault) tags.Add("Padrão");
            if (p.IsVirtualPdfPrinter) tags.Add("PDF Virtual");
            var suffix = tags.Count > 0 ? $" [{string.Join(", ", tags)}]" : string.Empty;
            InstalledPrintersList.Items.Add($"{p.Name}{suffix}");
        }
        if (printers.Count == 0)
            InstalledPrintersList.Items.Add("Nenhuma impressora retornada pelo spooler Windows; use a fila de spool local abaixo.");
    }

    private async void ProcessSpoolClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var results = await ProcessSpoolToResultsAsync(SpoolDirBox.Text.Trim(), OutputDirBox.Text.Trim());
            int ok = results.Count(r => r.Success);
            StatusText.Text = results.Count == 0
                ? "Nenhum trabalho pendente na pasta de spool."
                : $"{ok}/{results.Count} trabalho(s) da fila convertidos para PDF.";
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void PrintExternalFileClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var pick = new OpenFileDialog
            {
                Title = "Imprimir arquivo para PDF local",
                Filter = "Imprimíveis (*.ps;*.eps;*.prn;*.png;*.jpg;*.txt;*.csv)|*.ps;*.eps;*.prn;*.png;*.jpg;*.txt;*.csv|Todos (*.*)|*.*"
            };
            if (pick.ShowDialog(this) != true) return;
            var save = new SaveFileDialog
            {
                Title = "Salvar PDF impresso",
                Filter = "PDF (*.pdf)|*.pdf",
                FileName = Path.GetFileNameWithoutExtension(pick.FileName) + ".pdf"
            };
            if (save.ShowDialog(this) != true) return;
            var res = await VirtualPdfPrinterService.PrintExternalFileToPdfAsync(pick.FileName, save.FileName);
            StatusText.Text = $"{res.Message} ({res.ConversionEngine})";
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void CopyScriptClick(object sender, RoutedEventArgs e)
    {
        var cfg = new PdfPrinterQueueConfig("FolioForge PDF Printer", SpoolDirBox.Text.Trim(), OutputDirBox.Text.Trim());
        var script = VirtualPdfPrinterService.BuildWindowsPrintPortScript(cfg);
        PrinterScriptPreviewBox.Text = script;
        Clipboard.SetText(script);
        StatusText.Text = "Script PowerShell copiado para a área de transferência.";
    }

    private void CloseClick(object sender, RoutedEventArgs e)
    {
        try { DialogResult = UpdatedPdfPath is not null; }
        catch (InvalidOperationException) { Close(); }
    }

    private void SelectRenderMode(string mode)
    {
        foreach (var obj in RenderModeSelector.Items)
        {
            if (obj is ComboBoxItem item && string.Equals(item.Content?.ToString(), mode, StringComparison.OrdinalIgnoreCase))
            {
                RenderModeSelector.SelectedItem = item;
                break;
            }
        }
    }

    private ModelTreeNodeVm BuildTreeVm(Pdf3DNode node)
    {
        var vm = new ModelTreeNodeVm(node.Id, $"{node.Name} [{node.Kind}]", node.IsVisible, OnTreeNodeToggled);
        foreach (var child in node.Children)
            vm.Children.Add(BuildTreeVm(child));
        return vm;
    }

    private void OnTreeNodeToggled(ModelTreeNodeVm node, bool visible)
    {
        if (visible) _hiddenNodeIds.Remove(node.Id);
        else _hiddenNodeIds.Add(node.Id);
        RenderCurrent3DViewport();
    }

    private static void SyncVisibilityFlag(ModelTreeNodeVm node, string targetId, bool visible)
    {
        if (node.Id == targetId) node.SetVisibleSilent(visible);
        foreach (var child in node.Children)
            SyncVisibilityFlag(child, targetId, visible);
    }

    private static BitmapImage LoadBitmapImage(byte[] bytes)
    {
        var img = new BitmapImage();
        using var ms = new MemoryStream(bytes);
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = ms;
        img.EndInit();
        img.Freeze();
        return img;
    }

    private static bool TryMciCommand(string command) => mciSendStringW(command, null, 0, nint.Zero) == 0;

    [DllImport("winmm.dll", EntryPoint = "mciSendStringW", CharSet = CharSet.Unicode)]
    private static extern int mciSendStringW(string command, StringBuilder? returnString, int returnLength, nint hwndCallback);

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW", CharSet = CharSet.Unicode)]
    private static extern bool PlaySoundW(string? pszSound, nint hmod, uint fdwSound);

    private sealed class ModelTreeNodeVm : INotifyPropertyChanged
    {
        private bool _isVisible;
        private readonly Action<ModelTreeNodeVm, bool> _onToggled;

        public ModelTreeNodeVm(string id, string displayLabel, bool isVisible, Action<ModelTreeNodeVm, bool> onToggled)
        {
            Id = id;
            DisplayLabel = displayLabel;
            _isVisible = isVisible;
            _onToggled = onToggled;
        }

        public string Id { get; }
        public string DisplayLabel { get; }
        public ObservableCollection<ModelTreeNodeVm> Children { get; } = [];
        public event PropertyChangedEventHandler? PropertyChanged;

        public bool IsVisible
        {
            get => _isVisible;
            set
            {
                if (_isVisible == value) return;
                _isVisible = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsVisible)));
                _onToggled(this, value);
            }
        }

        internal void SetVisibleSilent(bool visible)
        {
            if (_isVisible == visible) return;
            _isVisible = visible;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsVisible)));
        }
    }
}
