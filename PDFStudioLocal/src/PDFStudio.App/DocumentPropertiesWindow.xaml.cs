using PDFStudio.Security;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using PDFStudio.Analysis;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;

namespace PDFStudio.App;

public partial class DocumentPropertiesWindow : Window
{
    private readonly string _source;
    private readonly string _file;
    private readonly bool _blockRiskyAttachments;
    private bool _requestedAttachments;
    private bool _requestedHistory;
    private readonly CancellationTokenSource _historyCancellation = new();
    private PdfPrintPreferences? _initialPrintSettings;
    private int _printPageCount;
    internal PdfPrintPreferences? ChangedPrintSettings { get; private set; }

    public DocumentPropertiesWindow(string source, string file, PdfDocumentModel? model, bool showMembers = false, bool blockRiskyAttachments = true)
    {
        _source = source;
        _file = file;
        _blockRiskyAttachments = blockRiskyAttachments;
        InitializeComponent();
        Closed += (_, _) => { _historyCancellation.Cancel(); _historyCancellation.Dispose(); };
        if (showMembers) Sections.SelectedItem = AttachmentsTab;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * 0.92);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * 0.88);
        Loaded += (_, _) => PropertiesLoaded = LoadPropertiesAsync();
        async Task LoadPropertiesAsync()
        {
            Details.Text = "Lendo propriedades…";
            try
            {
                (Details.Text, Advanced.Text, _initialPrintSettings, _printPageCount) = await Task.Run(() => ReadProperties(source, file));
                if (_historyCancellation.IsCancellationRequested) return;
                PresetDuplex.SelectedValue = _initialPrintSettings.Duplex ?? "";
                PresetCopies.Text = _initialPrintSettings.Copies?.ToString() ?? "";
                PresetPages.Text = _initialPrintSettings.Pages;
                PresetActual.IsChecked = _initialPrintSettings.ActualSize;
                PresetTray.IsChecked = _initialPrintSettings.PickTrayBySize;
                PrintSettings.IsEnabled = true;
                var token = _historyCancellation.Token;
                string[] fonts;
                try
                {
                    var inventory = await PdfDocumentFont.ReadAsync(source, token);
                    fonts = inventory.Select(f => FormatFont(f.Name, f.Type, f.Encoding, f.Embedded, f.Subset, f.Substitute)).ToArray();
                }
                catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception)
                {
                    var analysis = model ?? await Task.Run(() => new PdfAnalyzer().Analyze(source, token), token);
                    fonts = analysis.Pages.SelectMany(p => p.Resources.Fonts.Values)
                        .Concat(analysis.AllTextObjects.Select(t => t.Font).OfType<FontInfo>())
                        .Select(f => FormatFont(f.BaseFont, f.Subtype, f.Encoding, f.IsEmbedded, f.IsSubset, null)).Distinct().Order().ToArray();
                }
                FontList.ItemsSource = fonts.Length == 0 ? new[] { "Nenhuma fonte identificada." } : fonts;
            }
            catch (OperationCanceledException) when (_historyCancellation.IsCancellationRequested) { }
            catch (Exception ex) { Details.Text += Environment.NewLine + ex.Message; }
        }
    }

    private static string FormatFont(string name, string type, string encoding, bool embedded, bool subset, string? substitute) =>
        $"{name} · {type} · {(embedded ? (subset ? "subconjunto incorporado" : "incorporada") : "externa")}" +
        (string.IsNullOrWhiteSpace(encoding) ? "" : $" · {encoding}") +
        (embedded || string.IsNullOrWhiteSpace(substitute) ? "" : $" · Substituição no PdfCraft incluído: {substitute}");

    internal Task PropertiesLoaded { get; private set; } = Task.CompletedTask;
    private Task _sectionLoads = Task.CompletedTask;
    internal Task Completion => Task.WhenAll(PropertiesLoaded, _sectionLoads);
    internal static string ReadDescription(string source, string displayPath) => ReadProperties(source, displayPath).Description;

    private void ApplyPrintSettings(object sender, RoutedEventArgs e)
    {
        int? copies = null;
        if (!string.IsNullOrWhiteSpace(PresetCopies.Text))
        {
            if (!int.TryParse(PresetCopies.Text, out int count) || count is < 1 or > 999)
            { PresetStatus.Text = "Informe de 1 a 999 cópias."; return; }
            copies = count;
        }
        string pages = PresetPages.Text.Trim();
        if (pages.Length > 0)
        {
            var parsed = PDFStudio.Core.Split.PageRangeParser.Parse(pages, _printPageCount);
            if (parsed.HasErrors) { PresetStatus.Text = parsed.Errors[0].Message; return; }
            pages = parsed.Normalized;
        }
        var duplex = PresetDuplex.SelectedValue as string;
        var next = new PdfPrintPreferences(string.IsNullOrEmpty(duplex) ? null : duplex,
            copies, PresetActual.IsChecked == true, PresetTray.IsChecked == true, pages);
        ChangedPrintSettings = next == _initialPrintSettings ? null : next;
        Close();
    }

    private static (string Description, string Advanced, PdfPrintPreferences PrintSettings, int PageCount) ReadProperties(string source, string displayPath)
    {
        using var inputStream = File.OpenRead(source);
        using var pdf = PdfDocument.Open(inputStream, PdfReadOptions.Create());
        var info = pdf.Information;
        var lines = new[] { Path.GetFileName(displayPath), $"PDF {pdf.Version.ToString(CultureInfo.InvariantCulture)} · {pdf.NumberOfPages} página(s)",
            $"Título: {info.Title}", $"Autor: {info.Author}", $"Assunto: {info.Subject}", $"Palavras-chave: {info.Keywords}",
            $"Criado com: {info.Creator}", $"Produtor: {info.Producer}", $"Criação: {info.CreationDate}", $"Modificação: {info.ModifiedDate}" };
        var properties = PdfFileProperties.Read(pdf, inputStream.Length);
        var page = FormattableString.CurrentCulture($"Primeira página    {properties.FirstPageWidth:0.##} × {properties.FirstPageHeight:0.##} pt    ({properties.FirstPageWidth * 25.4 / 72:0.##} × {properties.FirstPageHeight * 25.4 / 72:0.##} mm)");
        var detail = new[] { $"Arquivo    {displayPath}", $"Tamanho desta revisão    {properties.Bytes:N0} bytes", page,
            $"Rotação da primeira página    {properties.Rotation}°", $"Idioma    {properties.Language ?? "Não informado"}",
            $"Árvore de estrutura    {(properties.HasStructureTree ? "Presente" : "Ausente")}",
            $"Criptografia    {(properties.IsEncrypted ? "Sim" : "Não")}",
            $"Árvore de arquivos incorporados    {(properties.HasEmbeddedFiles ? "Presente" : "Ausente")}",
            $"Disposição inicial    {properties.PageLayout ?? "Padrão do leitor"}" };
        return (string.Join(Environment.NewLine, lines.Where(s => !s.EndsWith(": ", StringComparison.Ordinal))),
            string.Join(Environment.NewLine, detail), PdfPrintPreferences.Read(pdf), pdf.NumberOfPages);
    }

    private PdfPortfolio.Contents? _portfolio;

    private void OnSectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var task = LoadSectionAsync(e);
        if (!task.IsCompletedSuccessfully) _sectionLoads = Task.WhenAll(_sectionLoads, task);
    }

    private async Task LoadSectionAsync(SelectionChangedEventArgs e)
    {
        if (e.OriginalSource == Sections && HistoryTab?.IsSelected == true && !_requestedHistory)
        {
            _requestedHistory = true;
            HistoryStatus.Text = "Lendo as revisões desta cópia…";
            try
            {
                var revisions = await PdfFileHistory.ListAsync(_source, _historyCancellation.Token);
                HistoryList.ItemsSource = revisions;
                HistoryList.SelectedIndex = revisions.Count - 1;
                HistoryStatus.Text = revisions.Count == 0 ? "Nenhuma revisão identificada." : "";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { HistoryStatus.Text = ex.Message; _requestedHistory = false; }
            return;
        }
        if (_requestedAttachments || e.OriginalSource != Sections || AttachmentsTab?.IsSelected != true) return;
        _requestedAttachments = true;
        AttachmentStatus.Text = "Lendo anexos…";
        try
        {
            var token = _historyCancellation.Token;
            var contents = await Task.Run(() => PdfPortfolio.ReadContents(_source, token), token);
            _portfolio = contents;
            if (contents.Folders.Count > 0)
            {
                FolderFilter.ItemsSource = new[] { "Todas as pastas", "Raiz do portfólio" }.Concat(contents.Folders);
                FolderFilter.Visibility = Visibility.Visible;
                FolderFilter.SelectedIndex = 0;
            }
            AttachmentStatus.Text = contents.Members.Count == 0 ? "Este PDF não contém anexos no catálogo." : string.Empty;
            AttachmentList.ItemsSource = contents.Members;
            AttachmentList.SelectedItem = contents.Members.FirstOrDefault(m => m.Key == contents.InitialKey) ?? contents.Members.FirstOrDefault();
            ShowTiles.IsChecked = contents.Tiles;
            ShowTiles.Visibility = contents.Members.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (_historyCancellation.IsCancellationRequested) { }
        catch (Exception ex) { AttachmentStatus.Text = ex.Message; }
    }

    private void OnRevisionSelected(object sender, SelectionChangedEventArgs e) =>
        ViewHistoryButton.IsEnabled = HistoryList.SelectedItem is PdfFileRevision;

    private void ShowRevision(object sender, RoutedEventArgs e)
    {
        if (HistoryList.SelectedItem is PdfFileRevision revision)
            new AttachmentPreviewWindow($"Revisão {revision.Number} · {Path.GetFileName(_file)}",
                (path, token) => PdfFileHistory.CopyForPreviewAsync(_source, revision, path, token)) { Owner = this }.ShowDialog();
    }

    private void OnFolderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_portfolio is null || FolderFilter.SelectedIndex < 0) return;
        var folder = FolderFilter.SelectedIndex == 1 ? "" : FolderFilter.SelectedItem as string;
        AttachmentList.ItemsSource = FolderFilter.SelectedIndex == 0 ? _portfolio.Members :
            _portfolio.Members.Where(m => m.Folder == folder).ToArray();
        if (AttachmentList.Items.Count > 0) AttachmentList.SelectedIndex = 0;
    }

    private void OnViewChanged(object sender, RoutedEventArgs e)
    {
        var tiles = ShowTiles.IsChecked == true;
        AttachmentList.ItemsPanel = (ItemsPanelTemplate)AttachmentList.FindResource(tiles ? "TilePanel" : "DetailsPanel");
        AttachmentList.ItemTemplate = (DataTemplate)AttachmentList.FindResource(tiles ? "TileTemplate" : "DetailsTemplate");
    }

    private void OnAttachmentDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject clicked && ItemsControl.ContainerFromElement(AttachmentList, clicked) is ListBoxItem && PreviewButton.IsEnabled)
            PreviewAttachment(sender, e);
    }

    private void OnAttachmentKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !PreviewButton.IsEnabled) return;
        e.Handled = true;
        PreviewAttachment(sender, e);
    }

    private void OnAttachmentSelected(object sender, SelectionChangedEventArgs e)
    {
        var item = AttachmentList.SelectedItem as PdfPortfolio.Member;
        ExportButton.IsEnabled = item is not null;
        if (item is null)
        {
            PreviewButton.IsEnabled = false;
            return;
        }
        var trust = AttachmentTrustPolicy.Evaluate(item.Name, _blockRiskyAttachments);
        PreviewButton.IsEnabled = AttachmentTrustPolicy.IsPreviewablePdf(item.Name, _blockRiskyAttachments);
        if (trust.IsBlocked) AttachmentStatus.Text = trust.Reason;
        else if (AttachmentStatus.Text.Contains("bloqueada", StringComparison.OrdinalIgnoreCase)) AttachmentStatus.Text = string.Empty;
    }

    private void PreviewAttachment(object sender, RoutedEventArgs e)
    {
        if (AttachmentList.SelectedItem is not PdfPortfolio.Member member) return;
        var trust = AttachmentTrustPolicy.Evaluate(member.Name, _blockRiskyAttachments);
        if (trust.IsBlocked)
        {
            AttachmentStatus.Text = trust.Reason;
            return;
        }
        if (!AttachmentTrustPolicy.IsPreviewablePdf(member.Name, _blockRiskyAttachments))
        {
            AttachmentStatus.Text = "A pré-visualização só está disponível para anexos PDF.";
            return;
        }
        new AttachmentPreviewWindow(_source, member, _blockRiskyAttachments) { Owner = this }.ShowDialog();
    }

    private async void ExportAttachment(object sender, RoutedEventArgs e)
    {
        if (AttachmentList.SelectedItem is not PdfPortfolio.Member attachment) return;
        var name = string.Concat(Path.GetFileName(attachment.Name).Split(Path.GetInvalidFileNameChars()));
        var picker = new SaveFileDialog { FileName = string.IsNullOrWhiteSpace(name) ? "anexo" : name, OverwritePrompt = true };
        if (picker.ShowDialog(this) != true) return;
        var path = Path.GetFullPath(picker.FileName);
        if (new[] { _file, _source }.Any(p => string.Equals(Path.GetFullPath(p), path, StringComparison.OrdinalIgnoreCase)))
        {
            AttachmentStatus.Text = "Escolha um nome diferente do PDF aberto.";
            return;
        }
        try
        {
            await PdfPortfolio.ExtractAsync(_source, attachment, path, CancellationToken.None);
            AttachmentStatus.Text = $"Anexo salvo em {path}";
        }
        catch (Exception ex) { AttachmentStatus.Text = ex.Message; }
    }
}
