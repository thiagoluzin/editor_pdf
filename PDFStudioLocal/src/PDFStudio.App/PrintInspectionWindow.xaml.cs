using System.Globalization;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PDFStudio.Analysis;
using PDFStudio.Core.Compliance;
using PDFStudio.App.Services;
using PDFStudio.Rendering;

namespace PDFStudio.App;

public sealed record PrintFindingGroup(string Title, IReadOnlyList<PrintFinding> Findings);

public partial class PrintInspectionWindow : Window
{
    private readonly string _source;
    private readonly string _original;
    private readonly string? _revisionOutput;
    private string _current;
    private readonly List<PrintBoxIssue> _changes = [];
    private DirectoryInfo? _workspace;
    internal Task CurrentWork => _work;
    internal bool Accepted { get; private set; }
    private readonly CancellationTokenSource _cancel = new();
    private PrintInspectionReport? _report;
    private Task _work = Task.CompletedTask;
    private bool _closing;
    private readonly string _profileFolder;
    private PrintProfileFile _profileFile = new(new PrintInspectionProfile());
    private sealed record ImportedProfile(string Id, PrintProfileFile File)
    {
        public string Label => $"{File.Rules.Name} · {Id[..8]}";
    }

    public PrintInspectionWindow(string source, string? original = null, string? revisionOutput = null, string? profileFolder = null)
    {
        InitializeComponent();
        _source = _current = source;
        _original = original ?? source;
        _revisionOutput = revisionOutput;
        _profileFolder = profileFolder ?? Path.Combine(PDFStudio.Core.AppPaths.LocalAppDataRoot, "print-profiles");
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * 0.92);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * 0.92);
        PdfX.ItemsSource = new[] { "Sem perfil PDF/X" }.Concat(PrintPreflight.Profiles);
        var single = new PrintInspectionProfile { RequireEmbeddedFonts = false, MinimumImagePpi = 0 };
        Presets.ItemsSource = new[] { new PrintInspectionProfile(),
            single with { Name = "Incorporação das fontes", RequireEmbeddedFonts = true },
            single with { Name = "Imagens de impressão (300 ppi)", MinimumImagePpi = 300 },
            single with { Name = "Legibilidade (8 pt)", MinimumTextPt = 8 },
            single with { Name = "Formato A4 retrato", PageWidthMm = 210, PageHeightMm = 297 },
            single with { Name = "Caixas de acabamento e sangria", BoxRules = PrintBoxRule.All } }
            .Concat(PrintPreflight.Profiles.Select(x => single with
            {
                Name = x, PdfXProfile = x,
                BoxRules = PrintBoxRule.SetTrim | PrintBoxRule.PreferTrim | PrintBoxRule.ClipToMedia
            })).ToArray();
        Presets.SelectedIndex = 0;
        LoadLibrary();
        Settings.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) => ClearResults()));
        Settings.AddHandler(CheckBox.CheckedEvent, new RoutedEventHandler((_, _) => ClearResults()));
        Settings.AddHandler(CheckBox.UncheckedEvent, new RoutedEventHandler((_, _) => ClearResults()));
        PdfX.SelectionChanged += (_, _) => ClearResults();
        Closing += WaitForWork;
        Closed += (_, _) => { _cancel.Dispose(); _workspace?.Delete(true); };
    }

    private void ChoosePreset(object sender, SelectionChangedEventArgs e)
    {
        if (Presets.SelectedItem is not PrintInspectionProfile profile) return;
        ImportedProfiles.SelectedIndex = -1;
        SelectFile(new PrintProfileFile(profile));
    }

    private void SelectFile(PrintProfileFile file)
    {
        _profileFile = file;
        Populate(file.Rules);
        UpdateLockControls();
        ProfileStatus.Text = file.IsLocked ? "Perfil bloqueado. Você pode verificar o documento com estas regras." : "";
        ClearResults();
    }

    private void ChooseImported(object sender, SelectionChangedEventArgs e)
    {
        if (ImportedProfiles.SelectedItem is not ImportedProfile selected) return;
        Presets.SelectedIndex = -1;
        SelectFile(selected.File);
    }

    private void LoadLibrary()
    {
        if (!Directory.Exists(_profileFolder)) return;
        try
        {
            foreach (var path in Directory.EnumerateFiles(_profileFolder, "*.json").Order())
            {
                try
                {
                    var file = PrintProfileFile.Open(path);
                    var id = file.Revision();
                    if (Path.GetFileNameWithoutExtension(path) == id) ImportedProfiles.Items.Add(new ImportedProfile(id, file));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException) { continue; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ProfileStatus.Text = ex.Message; }
        LibraryPanel.Visibility = ImportedProfiles.HasItems ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void ImportProfileFile(string path)
    {
        var file = PrintProfileFile.Open(path);
        var id = file.Revision();
        Directory.CreateDirectory(_profileFolder);
        file.Save(Path.Combine(_profileFolder, id + ".json"));
        var item = ImportedProfiles.Items.OfType<ImportedProfile>().FirstOrDefault(p => p.Id == id);
        if (item == null) { item = new(id, file); ImportedProfiles.Items.Add(item); }
        LibraryPanel.Visibility = Visibility.Visible;
        if (Equals(ImportedProfiles.SelectedItem, item)) SelectFile(item.File);
        else ImportedProfiles.SelectedItem = item;
    }

    private void UpdateLockControls()
    {
        ProfileName.IsReadOnly = _profileFile.IsLocked;
        RuleFields.IsEnabled = !_profileFile.IsLocked;
        Confirmation.Visibility = _profileFile.IsLocked ? Visibility.Collapsed : Visibility.Visible;
        LockAction.Content = _profileFile.IsLocked ? "Desbloquear" : "Bloquear";
        LockOptions.Header = _profileFile.IsLocked ? "Desbloquear edição do perfil" : "Bloquear edição do perfil";
        LockOptions.IsExpanded = false;
        ProfilePassword.Clear();
        ConfirmPassword.Clear();
    }

    private void ChangeLock(object sender, RoutedEventArgs e)
    {
        try
        {
            var password = ProfilePassword.Password;
            if (!_profileFile.IsLocked && password != ConfirmPassword.Password)
                throw new ArgumentException("A confirmação precisa ser igual à senha.");
            _profileFile = _profileFile.IsLocked ? _profileFile.Unlock(password) : _profileFile.WithRules(ReadProfile()).Lock(password);
            Presets.SelectedIndex = ImportedProfiles.SelectedIndex = -1;
            UpdateLockControls();
            ProfileStatus.Text = _profileFile.IsLocked ? "Edição bloqueada. Exporte o perfil para salvar o bloqueio." :
                "Edição desbloqueada. Exporte o perfil para salvar suas alterações.";
        }
        catch (Exception ex) { ProfileStatus.Text = ex.Message; }
        finally { ProfilePassword.Clear(); ConfirmPassword.Clear(); }
    }

    private void ClearResults()
    {
        Report.Clear();
        _report = null;
        Export.IsEnabled = false;
        Results.SelectedIndex = 0;
        Findings.ItemsSource = null;
        ObjectTab.IsEnabled = false;
        ObjectDetails.Text = string.Empty;
        PreviewTab.IsEnabled = false;
        ObjectPreview.Source = null;
        FixSelected.IsEnabled = false;
        RunFixes.IsEnabled = _revisionOutput != null && BoxRules() != PrintBoxRule.None;
    }

    private void Populate(PrintInspectionProfile p)
    {
        ProfileName.Text = p.Name;
        PdfX.SelectedIndex = p.PdfXProfile is null ? 0 : PdfX.Items.IndexOf(p.PdfXProfile);
        Embed.IsChecked = p.RequireEmbeddedFonts;
        ImagePpi.Text = p.MinimumImagePpi.ToString(CultureInfo.CurrentCulture);
        TextPt.Text = p.MinimumTextPt.ToString(CultureInfo.CurrentCulture);
        WidthMm.Text = p.PageWidthMm.ToString(CultureInfo.CurrentCulture);
        HeightMm.Text = p.PageHeightMm.ToString(CultureInfo.CurrentCulture);
        Tolerance.Text = p.PageToleranceMm.ToString(CultureInfo.CurrentCulture);
        SetTrim.IsChecked = p.BoxRules.HasFlag(PrintBoxRule.SetTrim);
        PreferTrim.IsChecked = p.BoxRules.HasFlag(PrintBoxRule.PreferTrim);
        ClipBoxes.IsChecked = p.BoxRules.HasFlag(PrintBoxRule.ClipToMedia);
        SetBleed.IsChecked = p.BoxRules.HasFlag(PrintBoxRule.SetBleed);
    }
    private PrintBoxRule BoxRules() =>
        (SetTrim.IsChecked == true ? PrintBoxRule.SetTrim : 0) | (PreferTrim.IsChecked == true ? PrintBoxRule.PreferTrim : 0) |
        (ClipBoxes.IsChecked == true ? PrintBoxRule.ClipToMedia : 0) | (SetBleed.IsChecked == true ? PrintBoxRule.SetBleed : 0);

    private PrintInspectionProfile ReadProfile() => _profileFile.IsLocked ? _profileFile.Rules : new()
    {
        Name = ProfileName.Text.Trim(), PdfXProfile = PdfX.SelectedIndex > 0 ? PdfX.SelectedItem as string : null,
        RequireEmbeddedFonts = Embed.IsChecked == true, MinimumImagePpi = Number(ImagePpi), MinimumTextPt = Number(TextPt),
        PageWidthMm = Number(WidthMm), PageHeightMm = Number(HeightMm), PageToleranceMm = Number(Tolerance), BoxRules = BoxRules()
    };
    private static double Number(TextBox input)
    {
        if (double.TryParse(input.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) ||
            double.TryParse(input.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return value;
        throw new FormatException("Valor inválido em " + System.Windows.Automation.AutomationProperties.GetName(input) + ".");
    }

    private void OpenProfile(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "Perfil de impressão (*.json)|*.json" };
        if (picker.ShowDialog(this) != true) return;
        try { ImportProfileFile(picker.FileName); }
        catch (Exception ex) { ProfileStatus.Text = ex.Message; }
    }

    private void SaveProfile(object sender, RoutedEventArgs e)
    {
        var picker = new SaveFileDialog { Filter = "Perfil de impressão (*.json)|*.json", FileName = "Perfil de impressão.json" };
        if (picker.ShowDialog(this) != true) return;
        try { ExportProfileFile(picker.FileName); ProfileStatus.Text = "Perfil exportado."; }
        catch (Exception ex) { ProfileStatus.Text = ex.Message; }
    }

    internal void ExportProfileFile(string path) => _profileFile.WithRules(ReadProfile()).Save(path);

    private void Inspect(object sender, RoutedEventArgs e)
    {
        if (_work.IsCompleted) _work = InspectAsync();
    }

    private void FixAll(object sender,RoutedEventArgs e)
    {
        if (_work.IsCompleted && _revisionOutput != null) _work = InspectAsync(true);
    }
    private void FixOne(object sender,RoutedEventArgs e)
    {
        if (_work.IsCompleted && _revisionOutput != null && Findings.SelectedItem is PrintFinding { Correction: { } issue })
            _work = InspectAsync(true,issue);
    }
    private void AcceptCorrections(object sender,RoutedEventArgs e)
    {
        if (!_work.IsCompleted || _current == _source || _revisionOutput == null) return;
        try
        {
            File.Move(_current,_revisionOutput);
            Accepted = true;
            Close();
        }
        catch (IOException ex) { Report.Text = ex.Message; }
    }

    private async Task InspectAsync(bool fix = false, PrintBoxIssue? selected = null)
    {
        ClearResults();
        Settings.IsEnabled = Export.IsEnabled = AcceptFixes.IsEnabled = false;
        Report.Text = "Verificando as páginas…";
        string? candidate = null;
        try
        {
            var profile = ReadProfile();
            var token = _cancel.Token;
            var input = _current;
            IReadOnlyList<PrintBoxIssue> changes = [];
            if (fix)
            {
                profile.Validate();
                _workspace ??= Directory.CreateTempSubdirectory("pdfstudio-prova-");
                candidate = Path.Combine(_workspace.FullName,Guid.NewGuid().ToString("N") + ".pdf");
                changes = await Task.Run(() => PrintBoxCorrections.Apply(input,candidate,profile.BoxRules,selected,token),token);
                if (changes.Any(c => c.Rule != PrintBoxRule.None)) input = candidate;
            }
            var issues = await Task.Run(() => profile.InspectObjects(input,token),token);
            if (_cancel.IsCancellationRequested) return;
            if (input != _current)
            {
                if (_current != _source) File.Delete(_current);
                _current = input;
                candidate = null;
                _changes.AddRange(changes.Where(c => c.Rule != PrintBoxRule.None));
            }
            _report = new PrintInspectionReport(Path.GetFileName(_original), profile, issues.Select(i => i.ReportLine).ToArray(), _changes.ToArray());
            Findings.ItemsSource = issues.GroupBy(i => i.Page)
                .Select(group => new PrintFindingGroup(group.Key is { } page ? $"Página {page}" : "Documento", group.ToArray())).ToArray();
            ObjectTab.IsEnabled = issues.Count > 0;
            Report.Text = _report.Text.ReplaceLineEndings(Environment.NewLine);
            Export.IsEnabled = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Report.Text = ex.Message; }
        finally
        {
            if (candidate != null) File.Delete(candidate);
            Settings.IsEnabled = true;
            AcceptFixes.IsEnabled = _current != _source;
        }
    }

    private void SelectFinding(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        ObjectPreview.Source = null;
        FixSelected.IsEnabled = _revisionOutput != null && e.NewValue is PrintFinding { Correction: not null };
        PreviewTab.IsEnabled = e.NewValue is PrintFinding { Page: > 0, Bounds: { IsEmpty: false } };
        if (e.NewValue is not PrintFinding { ObjectId: { } id } issue) { ObjectDetails.Text = ""; return; }
        var lines = new List<string> { $"Objeto {id}" };
        if (!string.IsNullOrEmpty(issue.StreamId)) lines.Add($"Fluxo de origem {issue.StreamId}");
        if (issue.Bounds is { } box)
            lines.Add($"Posição no PDF ({box.Left:0.##}, {box.Bottom:0.##}) pt · tamanho {box.Width:0.##} × {box.Height:0.##} pt");
        ObjectDetails.Text = string.Join(Environment.NewLine, lines);
    }

    private void ShowPreview(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource == Results && PreviewTab?.IsSelected == true && _work.IsCompleted && ObjectPreview.Source is null &&
            Findings.SelectedItem is PrintFinding { Page: { } number, Bounds: { } box } finding)
            _work = RenderObjectAsync(number, box, finding);
    }

    private async Task RenderObjectAsync(int number, PDFStudio.DocumentModel.ModelBounds box, PrintFinding finding)
    {
        PreviewStatus.Text = $"Página {number} · Objeto {finding.ObjectId}";
        Results.IsEnabled = Settings.IsEnabled = false;
        try
        {
            var token = _cancel.Token;
            var image = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                using var pdf = new PdfiumDocumentService().Open(_current);
                var size = pdf.GetPageSize(number - 1);
                var bounds = new Rect(box.Left, size.Height - box.Top, box.Width, box.Height);
                bounds.Intersect(new Rect(0, 0, size.Width, size.Height));
                if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
                    throw new InvalidDataException("O objeto fica fora da área visível da página.");
                var area = new Rect(bounds.Left / size.Width, bounds.Top / size.Height, bounds.Width / size.Width, bounds.Height / size.Height);
                double dpi = Math.Min(288, 72 * 1200 / Math.Max(bounds.Width, bounds.Height));
                return PdfPrintService.RenderSelection(pdf, number - 1, dpi, new PagePrintArea(area, 0));
            }, token);
            if (!token.IsCancellationRequested) ObjectPreview.Source = image;
        }
        catch (OperationCanceledException) when (_cancel.IsCancellationRequested) { }
        catch (Exception ex) { PreviewStatus.Text = ex.Message; }
        finally { Results.IsEnabled = Settings.IsEnabled = true; }
    }

    private async void WaitForWork(object? sender, CancelEventArgs e)
    {
        if (_work.IsCompleted) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        _cancel.Cancel();
        await _work;
        Close();
    }

    private void SaveReport(object sender, RoutedEventArgs e)
    {
        if (_report is null) return;
        var picker = new SaveFileDialog { Filter = "Documento PDF (*.pdf)|*.pdf|Relatório XML (*.xml)|*.xml|Texto (*.txt)|*.txt", FileName = "Verificação de impressão", AddExtension = true };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            if (new[] { _source, _original }.Any(path =>
                string.Equals(Path.GetFullPath(picker.FileName), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Escolha um nome diferente do documento em verificação.");
            _report.Save(picker.FileName);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Title); }
    }
}
