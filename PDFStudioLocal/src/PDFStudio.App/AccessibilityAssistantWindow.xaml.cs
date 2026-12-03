using System.ComponentModel;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using PDFStudio.Core.Compliance;
using UglyToad.PdfPig;

namespace PDFStudio.App;

public partial class AccessibilityAssistantWindow : Window
{
    private readonly string _source;
    private readonly Func<string, string?>? _chooseDestination;
    private readonly CancellationTokenSource _cancel = new();
    private int _step = 1;
    private Task _work = Task.CompletedTask;
    private bool _closing;

    internal int CurrentStep => _step;
    internal Task CurrentWork => _work;

    internal AccessibilityAssistantWindow(string source, Func<string, string?>? chooseDestination = null)
    {
        InitializeComponent();
        _source = Path.GetFullPath(source);
        _chooseDestination = chooseDestination;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * 0.92);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * 0.90);

        LanguageBox.ItemsSource = new[] { "pt-BR", "en-US", "es-ES", "fr-FR", "de-DE" };
        LanguageBox.Text = "pt-BR";

        try
        {
            using var pdf = PdfDocument.Open(_source);
            var existingTitle = pdf.Information.Title;
            TitleBox.Text = !string.IsNullOrWhiteSpace(existingTitle)
                ? existingTitle
                : Path.GetFileNameWithoutExtension(_source);
        }
        catch
        {
            TitleBox.Text = Path.GetFileNameWithoutExtension(_source);
        }

        UpdateStepUi();
        Closing += OnClosing;
        Closed += (_, _) => _cancel.Dispose();
    }

    internal void GoToStep(int step)
    {
        _step = Math.Clamp(step, 1, 3);
        UpdateStepUi();
    }

    private void UpdateStepUi()
    {
        Step1Panel.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step2Panel.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Step3Panel.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;

        PrevStepButton.IsEnabled = _step > 1;
        NextStepButton.IsEnabled = _step < 3;

        (StepHeaderText.Text, StepDescriptionText.Text) = _step switch
        {
            1 => ("Passo 1 de 3 · Idioma e título", "Defina o idioma principal para leitores de tela e o título exibido na barra da janela."),
            2 => ("Passo 2 de 3 · Estrutura e ordem de leitura", "Escolha a geração automática de tags e o alinhamento da ordem de tabulação com a estrutura lógica."),
            _ => ("Passo 3 de 3 · Verificação e cópia acessível", "Inspecione os itens de acessibilidade e salve a cópia configurada sem alterar o documento original.")
        };
    }

    private void PrevStepClick(object sender, RoutedEventArgs e) => GoToStep(_step - 1);
    private void NextStepClick(object sender, RoutedEventArgs e) => GoToStep(_step + 1);

    private void CheckNowClick(object sender, RoutedEventArgs e) => _work = RunDiagnosticAsync(_source);

    private async Task RunDiagnosticAsync(string targetPath)
    {
        SetBusy(true, "Executando diagnóstico de acessibilidade…");
        try
        {
            var report = await Task.Run(() => AccessibilityFileCheck.RunAsync(targetPath, null, null, _cancel.Token), _cancel.Token);
            if (_closing) return;
            var results = report["results"]?.AsArray();
            if (results is null || results.Count == 0)
            {
                DiagnosticText.Text = "Nenhum achado retornado pelo verificador local.";
            }
            else
            {
                DiagnosticText.Text = string.Join(Environment.NewLine, results.Select(item =>
                {
                    var name = item?["rule"]?.GetValue<string>() ?? item?["id"]?.GetValue<string>() ?? "Regra";
                    var status = item?["status"]?.GetValue<string>() ?? "";
                    var detail = item?["message"]?.GetValue<string>() ?? "";
                    return string.IsNullOrWhiteSpace(detail) ? $"[{status}] {name}" : $"[{status}] {name}: {detail}";
                }));
            }
            StatusText.Text = "Diagnóstico concluído.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally
        {
            if (!_closing)
                SetBusy(false, StatusText.Text);
        }
    }

    private void ApplyClick(object sender, RoutedEventArgs e)
    {
        var suggested = Path.Combine(
            Path.GetDirectoryName(_source) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.GetFileNameWithoutExtension(_source) + "-acessivel.pdf");
        string? destination = _chooseDestination is not null
            ? _chooseDestination(suggested)
            : AskDestination(suggested);
        if (string.IsNullOrWhiteSpace(destination)) return;

        bool autoTag = AutoTagCheck.IsChecked == true;
        bool tabOrder = TabOrderCheck.IsChecked == true;
        string language = string.IsNullOrWhiteSpace(LanguageBox.Text) ? "pt-BR" : LanguageBox.Text.Trim();
        string title = string.IsNullOrWhiteSpace(TitleBox.Text) ? Path.GetFileNameWithoutExtension(_source) : TitleBox.Text.Trim();
        _work = ApplyAssistantAsync(destination, autoTag, tabOrder, language, title);
    }

    private async Task ApplyAssistantAsync(string destination, bool autoTag, bool tabOrder, string language, string title)
    {
        SetBusy(true, "Aplicando configurações de acessibilidade…");
        try
        {
            await Task.Run(() => AccessibilitySetup.ApplyAsync(_source, destination, autoTag, tabOrder, language, title, _cancel.Token), _cancel.Token);
            if (_closing) return;

            GoToStep(3);
            await RunDiagnosticAsync(destination);
            StatusText.Text = $"Cópia acessível salva em {Path.GetFileName(destination)}.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally
        {
            if (!_closing)
                SetBusy(false, StatusText.Text);
        }
    }

    private void SetBusy(bool busy, string message)
    {
        StatusText.Text = message;
        ApplyButton.IsEnabled = !busy;
        CheckNowButton.IsEnabled = !busy;
        PrevStepButton.IsEnabled = !busy && _step > 1;
        NextStepButton.IsEnabled = !busy && _step < 3;
    }

    private string? AskDestination(string suggested)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Salvar cópia acessível",
            Filter = "Documento PDF|*.pdf",
            FileName = Path.GetFileName(suggested),
            InitialDirectory = Path.GetDirectoryName(suggested)
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        _closing = true;
        if (_work.IsCompleted) return;
        e.Cancel = true;
        if (!_cancel.IsCancellationRequested) _cancel.Cancel();
        await _work;
        Close();
    }
}
