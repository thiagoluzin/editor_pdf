using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.Core.Compare;
using PDFStudio.Core.Signatures;

namespace PDFStudio.App;

public partial class SignedRevisionsWindow : Window
{
    private readonly string _source, _current, _title;
    private readonly EutlTrustList? _initialEutlList;
    private readonly CancellationTokenSource _cancel = new();
    private CancellationTokenSource? _loadCancel;
    private Task _working = Task.CompletedTask;
    private bool _closing;
    private bool _ready;

    public SignedRevisionsWindow(string source, string current, string title, SignatureVerificationOptions? initialOptions = null)
    {
        InitializeComponent();
        (_source, _current, _title) = (source, current, title);
        _initialEutlList = initialOptions?.EutlList;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .93);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .9);
        var options = initialOptions ?? SignatureVerificationOptions.Default;
        VerificationTimeChoice.SelectedValue = options.Mode.ToString();
        if (options.CustomTime.HasValue)
            CustomVerificationTimeBox.Text = options.CustomTime.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        CustomVerificationTimeBox.Visibility = options.Mode == SignatureVerificationTimeMode.Custom
            ? Visibility.Visible
            : Visibility.Collapsed;
        _ready = true;
        Loaded += (_, _) => _working = LoadSignatures();
        Closing += FinishWork;
        Closed += (_, _) =>
        {
            _loadCancel?.Cancel();
            _loadCancel?.Dispose();
            _cancel.Dispose();
        };
    }

    private void VerificationTimeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CustomVerificationTimeBox is null) return;
        bool isCustom = Equals(VerificationTimeChoice.SelectedValue, SignatureVerificationTimeMode.Custom.ToString());
        CustomVerificationTimeBox.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
        if (isCustom && string.IsNullOrWhiteSpace(CustomVerificationTimeBox.Text))
            CustomVerificationTimeBox.Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        if (_ready && !_closing && !isCustom)
            _working = LoadSignatures();
    }

    private void ReverifyClick(object sender, RoutedEventArgs e)
    {
        if (!_closing) _working = LoadSignatures();
    }

    private bool TryBuildVerificationOptions(out SignatureVerificationOptions options)
    {
        options = new SignatureVerificationOptions(EutlList: _initialEutlList);
        if (!Enum.TryParse<SignatureVerificationTimeMode>(VerificationTimeChoice.SelectedValue as string, out var mode))
            return true;
        if (mode != SignatureVerificationTimeMode.Custom)
        {
            options = new SignatureVerificationOptions(mode, EutlList: _initialEutlList);
            return true;
        }
        var raw = CustomVerificationTimeBox.Text.Trim();
        if (DateTimeOffset.TryParse(raw, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out var parsed) ||
            DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out parsed))
        {
            options = new SignatureVerificationOptions(SignatureVerificationTimeMode.Custom, parsed, _initialEutlList);
            return true;
        }
        return false;
    }

    private async Task LoadSignatures()
    {
        if (!TryBuildVerificationOptions(out var options))
        {
            Status.Text = "Informe uma data e hora válidas para reverificar (ex.: 2026-06-01 12:00).";
            CustomVerificationTimeBox.Focus();
            CustomVerificationTimeBox.SelectAll();
            return;
        }

        _loadCancel?.Cancel();
        _loadCancel?.Dispose();
        var runCancel = CancellationTokenSource.CreateLinkedTokenSource(_cancel.Token);
        _loadCancel = runCancel;

        Status.Text = "Verificando os certificados e a integridade dos dados…";
        try
        {
            var list = await Task.Run(() => PdfDigitalSigner.VerifyPdfSignatures(_source, options, runCancel.Token), runCancel.Token);
            if (_closing || runCancel.IsCancellationRequested) return;
            Signatures.ItemsSource = list.OrderBy(s => s.RevisionLength).ToList();
            Signatures.SelectedIndex = list.Count > 0 ? 0 : -1;
            Status.Text = list.Count == 0 ? "Nenhuma assinatura encontrada." : "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!runCancel.IsCancellationRequested) Status.Text = ex.Message;
        }
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ViewRevision.IsEnabled = CompareRevision.IsEnabled = Signatures.SelectedItem is PdfSignatureVerificationResult { IsValid: true };

    private void ViewClick(object sender, RoutedEventArgs e)
    {
        if (Signatures.SelectedItem is not PdfSignatureVerificationResult selected) return;
        new AttachmentPreviewWindow("Revisão assinada · " + selected.FieldName,
            (path, token) => Task.Run(() => PdfDigitalSigner.CopySignedRevision(_source, selected, path, token), token))
            { Owner = this }.ShowDialog();
    }

    private void CompareClick(object sender, RoutedEventArgs e)
    {
        if (Signatures.SelectedItem is PdfSignatureVerificationResult selected) _working = Compare(selected);
    }

    private async Task Compare(PdfSignatureVerificationResult selected)
    {
        IsEnabled = false;
        Status.Text = "Comparando texto e aparência das páginas…";
        var directory = Directory.CreateTempSubdirectory("pdfstudio-revisao-");
        var signed = Path.Combine(directory.FullName, "Revisão assinada.pdf");
        try
        {
            var report = await Task.Run(() =>
            {
                PdfDigitalSigner.CopySignedRevision(_source, selected, signed, _cancel.Token);
                return DocumentCompareEngine.CompareRawFiles(_current, signed);
            }, _cancel.Token);
            if (_closing) return;
            Status.Text = report.Summary;
            new ComparisonWindow(_current, _title, signed, report) { Owner = this }.ShowDialog();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { File.Delete(signed); directory.Delete(); IsEnabled = true; }
    }

    private async void FinishWork(object? sender, CancelEventArgs e)
    {
        if (_working.IsCompleted) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        _cancel.Cancel();
        await _working;
        Close();
    }
}
