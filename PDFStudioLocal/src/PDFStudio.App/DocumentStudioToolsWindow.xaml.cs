using System.IO;
using System.Windows;
using Microsoft.Win32;
using PDFStudio.Core.Ai;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Security;

namespace PDFStudio.App;

public partial class DocumentStudioToolsWindow : Window
{
    private readonly string _sourcePdf;
    private readonly AiProviderStore _aiStore;

    internal PlannedCommandAction? CurrentPlan { get; private set; }
    internal IReadOnlyList<ContractComparisonRow> LastComparison { get; private set; } = [];
    internal IReadOnlyList<ReferenceXObjectEntry> LastReferenceObjects { get; private set; } = [];

    public DocumentStudioToolsWindow(
        string sourcePdf,
        AiProviderStore? aiStore = null,
        int initialTabIndex = 0)
    {
        InitializeComponent();
        _sourcePdf = sourcePdf;
        _aiStore = aiStore ?? new AiProviderStore();

        TargetLanguageChoice.SelectedValue = "en-US";
        SectionTabs.SelectedIndex = Math.Clamp(initialTabIndex, 0, SectionTabs.Items.Count - 1);
        RefreshInspection();
    }

    internal void RefreshInspection()
    {
        if (!File.Exists(_sourcePdf)) return;

        var mip = SensitivityLabelInspector.Inspect(_sourcePdf);
        MipStatusText.Text = mip is null
            ? "Nenhum rótulo MSIP_Label_* detectado."
            : $"Rótulo ativo: {mip.LabelName} ({mip.LabelId}, {mip.Method})";

        LastReferenceObjects = PdfX5ReferenceXObjects.ListReferences(_sourcePdf);
        RefXStatusText.Text = LastReferenceObjects.Count == 0
            ? "Nenhum Reference XObject (/Ref) neste documento."
            : string.Join(Environment.NewLine, LastReferenceObjects.Select(r =>
                $"/{r.XObjectName} → {r.TargetFileName} (página {r.TargetPageIndex0Based + 1}, disponível: {r.TargetExists})"));
    }

    internal async Task<SecurityEnvelopeInfo> CreateEnvelopeToPathAsync(string destinationPdf, string subject, string password, CancellationToken ct = default)
    {
        var opts = new SecurityEnvelopeOptions(subject, Environment.UserName, "Documento protegido incluído no envelope.", password, [_sourcePdf]);
        await SecurityEnvelopeBuilder.CreateEnvelopeAsync(destinationPdf, opts, ct);
        var info = SecurityEnvelopeBuilder.Inspect(destinationPdf, ct);
        StatusText.Text = $"Envelope criado em {Path.GetFileName(destinationPdf)} ({info.AttachmentCount} anexo(s)).";
        return info;
    }

    internal SensitivityLabelInfo? ApplyMipLabelToPath(string destinationPdf, string labelId, string labelName)
    {
        SensitivityLabelInspector.ApplyLabelToCopy(_sourcePdf, destinationPdf, labelId, labelName);
        var read = SensitivityLabelInspector.Inspect(destinationPdf);
        StatusText.Text = $"Rótulo '{labelName}' aplicado em {Path.GetFileName(destinationPdf)}.";
        return read;
    }

    internal IReadOnlyList<ReferenceXObjectEntry> EmbedRefXToPath(string destinationPdf, string targetFile)
    {
        PdfX5ReferenceXObjects.EmbedReferenceXObject(_sourcePdf, destinationPdf, targetFile);
        var list = PdfX5ReferenceXObjects.ListReferences(destinationPdf);
        LastReferenceObjects = list;
        StatusText.Text = $"Reference XObject '{targetFile}' gravado em {Path.GetFileName(destinationPdf)}.";
        return list;
    }

    internal IReadOnlyList<ContractComparisonRow> CompareWithContracts(IReadOnlyList<string> otherContracts)
    {
        var paths = new[] { _sourcePdf }.Concat(otherContracts).ToArray();
        var rows = ContractAnalyzer.CompareContracts(paths);
        LastComparison = rows;
        ContractOutputBox.Text = string.Join(Environment.NewLine,
            rows.Select(r => $"{r.Field}: {string.Join(" | ", r.ValuesPerContract)}{(r.HasDifferences ? " [DIVERGENTE]" : "")}"));
        StatusText.Text = $"Comparação de {paths.Length} contratos concluída.";
        return rows;
    }

    internal async Task<PlannedCommandAction> PlanNaturalInstructionAsync(string instruction, CancellationToken ct = default)
    {
        var provider = AiProviderFactory.Create(_aiStore.Load());
        var plan = await ConversationalCommandPlanner.PlanAsync(instruction, provider, ct);
        CurrentPlan = plan;
        ExecuteNaturalEditButton.IsEnabled = true;
        PlannedStepsText.Text = "Etapas planejadas:\n• " + string.Join("\n• ", plan.HumanSummary);
        StatusText.Text = $"{plan.HumanSummary.Count} etapa(s) planejada(s) para revisão.";
        return plan;
    }

    internal async Task<string> ExecutePlannedEditToFolderAsync(string destinationFolder, CancellationToken ct = default)
    {
        if (CurrentPlan is null) throw new InvalidOperationException("Planeje os comandos primeiro.");
        var outPdf = await ConversationalCommandPlanner.ExecuteConfirmedPlanAsync(CurrentPlan, _sourcePdf, destinationFolder, ct);
        StatusText.Text = $"Edição concluída em {Path.GetFileName(outPdf)}.";
        return outPdf;
    }

    internal async Task<TranslatedPdfResult> TranslateToPathAsync(string destinationPdf, string targetLanguage, CancellationToken ct = default)
    {
        var provider = AiProviderFactory.Create(_aiStore.Load());
        var res = await DocumentTranslator.TranslateToPdfAsync(_sourcePdf, destinationPdf, targetLanguage, provider, ct);
        StatusText.Text = $"Tradução ({targetLanguage}) gerada em {Path.GetFileName(res.OutputPath)}.";
        return res;
    }

    internal void ExportChartsToPaths(string pngPath, string? pdfPath = null)
    {
        var series = DocumentChartGenerator.ExtractSeriesFromPdf(_sourcePdf);
        if (series.Count == 0)
            series = [new ChartDataPoint("Páginas", 1)];
        DocumentChartGenerator.RenderBarChartPng(series, Path.GetFileNameWithoutExtension(_sourcePdf), pngPath);
        if (!string.IsNullOrWhiteSpace(pdfPath))
            DocumentChartGenerator.ExportChartPdf(series, Path.GetFileNameWithoutExtension(_sourcePdf), pdfPath);
        StatusText.Text = $"Gráfico gerado ({series.Count} série(s)).";
    }

    internal async Task<int> ExportPresentationToPathAsync(string destinationPdf, CancellationToken ct = default)
    {
        int count = await PresentationDeckGenerator.GenerateDeckFromPdfAsync(_sourcePdf, destinationPdf, ct);
        StatusText.Text = $"Apresentação 16:9 gerada com {count} slide(s).";
        return count;
    }

    internal IReadOnlyList<DialogueTurn> ExportAudioOverviewToWav(string wavPath)
    {
        var script = AudioOverviewGenerator.GenerateScript(_sourcePdf);
        var fullText = string.Join(" ", script.Select(t => $"{t.Speaker}: {t.Line}"));
        CreationScriptBox.Text = string.Join(Environment.NewLine, script.Select(t => $"[{t.Speaker}] {t.Line}"));

        bool synthesized = false;
        try
        {
            using var speech = new LocalSpeech();
            synthesized = speech.TrySynthesizeToWav(fullText, wavPath);
        }
        catch { }

        if (!synthesized)
            AudioOverviewGenerator.WriteFallbackAudioWav(script, wavPath);

        StatusText.Text = $"Áudio-resumo salvo em {Path.GetFileName(wavPath)}.";
        return script;
    }

    private async void CreateEnvelopeClick(object sender, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { Title = "Salvar envelope de segurança", Filter = "PDF (*.pdf)|*.pdf", FileName = "envelope.pdf" };
        if (d.ShowDialog(this) != true) return;
        try { await CreateEnvelopeToPathAsync(d.FileName, EnvelopeSubjectBox.Text.Trim(), EnvelopePasswordBox.Text); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void ApplyMipLabelClick(object sender, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { Title = "Salvar cópia com rótulo MIP", Filter = "PDF (*.pdf)|*.pdf", FileName = "rotulado.pdf" };
        if (d.ShowDialog(this) != true) return;
        try { ApplyMipLabelToPath(d.FileName, MipLabelIdBox.Text.Trim(), MipLabelNameBox.Text.Trim()); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void EmbedRefXClick(object sender, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { Title = "Salvar cópia com Reference XObject", Filter = "PDF (*.pdf)|*.pdf", FileName = "refx5.pdf" };
        if (d.ShowDialog(this) != true) return;
        try { EmbedRefXToPath(d.FileName, RefXTargetBox.Text.Trim()); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void AnalyzeContractClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var k = ContractAnalyzer.AnalyzeContract(_sourcePdf);
            ContractOutputBox.Text =
                $"Partes: {string.Join(", ", k.Parties)}\nValores: {string.Join(", ", k.MonetaryAmounts)}\nDatas: {string.Join(", ", k.Dates)}\nCláusulas: {string.Join(", ", k.DetectedClauses)}\nForo: {k.GoverningLaw}";
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void CompareContractsClick(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Title = "Selecionar outro contrato PDF", Filter = "PDF (*.pdf)|*.pdf" };
        if (d.ShowDialog(this) != true) return;
        try { CompareWithContracts([d.FileName]); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void PlanNaturalEditClick(object sender, RoutedEventArgs e)
    {
        try { await PlanNaturalInstructionAsync(NaturalInstructionBox.Text); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void ExecuteNaturalEditClick(object sender, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog { Title = "Pasta de destino para edição" };
        if (d.ShowDialog(this) != true) return;
        try { await ExecutePlannedEditToFolderAsync(d.FolderName); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void TranslatePdfClick(object sender, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { Title = "Salvar PDF traduzido", Filter = "PDF (*.pdf)|*.pdf", FileName = "traduzido.pdf" };
        if (d.ShowDialog(this) != true) return;
        try { await TranslateToPathAsync(d.FileName, TargetLanguageChoice.SelectedValue as string ?? "en-US"); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void ExportChartClick(object sender, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { Title = "Salvar gráfico de barras PNG", Filter = "PNG (*.png)|*.png", FileName = "grafico.png" };
        if (d.ShowDialog(this) != true) return;
        try { ExportChartsToPaths(d.FileName, Path.ChangeExtension(d.FileName, ".pdf")); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void ExportPresentationClick(object sender, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { Title = "Salvar apresentação 16:9", Filter = "PDF (*.pdf)|*.pdf", FileName = "apresentacao.pdf" };
        if (d.ShowDialog(this) != true) return;
        try { await ExportPresentationToPathAsync(d.FileName); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void ExportPodcastWavClick(object sender, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { Title = "Salvar áudio-resumo WAV", Filter = "Áudio WAV (*.wav)|*.wav", FileName = "resumo-audio.wav" };
        if (d.ShowDialog(this) != true) return;
        try { ExportAudioOverviewToWav(d.FileName); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void CloseClick(object sender, RoutedEventArgs e)
    {
        try { DialogResult = true; }
        catch (InvalidOperationException) { Close(); }
    }
}
