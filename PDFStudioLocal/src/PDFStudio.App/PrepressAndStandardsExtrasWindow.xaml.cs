using System.Globalization;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Signatures;

namespace PDFStudio.App;

public partial class PrepressAndStandardsExtrasWindow : Window
{
    private readonly string _sourcePdf;
    private readonly TrapPresetStore _trapStore;

    internal EInvoiceInfo? LastEInvoice { get; private set; }
    internal PreflightAuditRecord? LastAuditRecord { get; private set; }
    internal LinesToCurvesResult? LastLinesToCurvesResult { get; private set; }
    internal JdfJobSummary? LastJdfSummary { get; private set; }
    internal UsageRightsInfo? LastUsageRights { get; private set; }

    public PrepressAndStandardsExtrasWindow(
        string sourcePdf,
        TrapPresetStore? trapStore = null,
        int initialTabIndex = 0)
    {
        InitializeComponent();
        _sourcePdf = sourcePdf;
        _trapStore = trapStore ?? new TrapPresetStore();

        EInvoiceLevelChoice.SelectedValue = "BASIC";
        AuditProfileChoice.ItemsSource = PreflightDroplet.SupportedProfiles;
        AuditProfileChoice.SelectedItem = "PDF/E-1";
        JobOptionsChoice.ItemsSource = DistillerJobOptions.BuiltInPresets;
        JobOptionsChoice.SelectedIndex = 0;
        TrapPresetChoice.ItemsSource = _trapStore.LoadAll();
        TrapPresetChoice.SelectedIndex = 0;

        SectionTabs.SelectedIndex = Math.Clamp(initialTabIndex, 0, SectionTabs.Items.Count - 1);
        RefreshAllMetadata();
    }

    internal void RefreshAllMetadata()
    {
        if (!File.Exists(_sourcePdf)) return;

        TemplatesList.ItemsSource = PdfPageTemplates.ListTemplates(_sourcePdf);
        var audit = PreflightAuditTrail.TryRead(_sourcePdf);
        LastAuditRecord = audit;
        AuditStatusText.Text = audit is null
            ? "Nenhuma trilha de auditoria incorporada neste PDF."
            : $"Auditoria incorporada ({audit.Profile}): {(audit.Passed ? "Aprovado" : $"{audit.Issues.Count} ocorrência(s)")} em {audit.TimestampUtc}.";

        LastUsageRights = UsageRightsPreserver.Inspect(_sourcePdf);
        UsageRightsText.Text = LastUsageRights.HasUsageRights
            ? $"UR3 detectado ({LastUsageRights.SignatureObjectRef ?? "inline"}) · Íntegro: {LastUsageRights.ByteRangeIntact} · Permissões: {string.Join(", ", LastUsageRights.Rights)}"
            : "Este PDF não possui assinatura de direitos de uso /Perms /UR3.";
    }

    internal async Task<EInvoiceInfo> ExportEInvoiceToPathAsync(string xmlPath, string destinationPdf, string level = "BASIC", CancellationToken ct = default)
    {
        var opts = new EInvoiceOptions(xmlPath, ConformanceLevel: level);
        var info = await EInvoicePdfA3Exporter.ExportAsync(_sourcePdf, destinationPdf, opts, ct);
        LastEInvoice = info;
        StatusText.Text = $"NF-e XML '{info.FileName}' incorporada em PDF/A-3b ({info.ConformanceLevel}).";
        return info;
    }

    internal async Task<PreflightAuditRecord> EmbedAuditTrailToPathAsync(string destinationPdf, string profile, CancellationToken ct = default)
    {
        var rec = await PreflightAuditTrail.RunAndEmbedAsync(_sourcePdf, destinationPdf, profile, ct);
        LastAuditRecord = rec;
        AuditStatusText.Text = $"Auditoria incorporada ({rec.Profile}): {(rec.Passed ? "Aprovado" : $"{rec.Issues.Count} ocorrência(s)")}.";
        StatusText.Text = $"Trilha de auditoria gravada em {Path.GetFileName(destinationPdf)}.";
        return rec;
    }

    internal void DefineTemplateToPath(string destinationPdf, int pageNumber, string name)
    {
        PdfPageTemplates.DefineTemplateFromPage(_sourcePdf, destinationPdf, pageNumber, name);
        StatusText.Text = $"Modelo '{name}' (página {pageNumber}) salvo em {Path.GetFileName(destinationPdf)}.";
    }

    internal int SpawnTemplateToPath(string sourceWithTemplate, string destinationPdf, string templateName, int insertAtPage)
    {
        int total = PdfPageTemplates.SpawnTemplatePage(sourceWithTemplate, destinationPdf, templateName, insertAtPage);
        StatusText.Text = $"Modelo '{templateName}' instanciado em {Path.GetFileName(destinationPdf)} ({total} páginas).";
        return total;
    }

    internal async Task<LinesToCurvesResult> ConvertLinesToCurvesToPathAsync(string destinationPdf, double tension = 0.5, CancellationToken ct = default)
    {
        var res = await LinesToCurvesOptimizer.ConvertAsync(_sourcePdf, destinationPdf, tension, ct: ct);
        LastLinesToCurvesResult = res;
        StatusText.Text = $"{res.PolylinesConverted} polilinha(s) ({res.LineSegmentsReplaced} segmentos) convertida(s) em curvas.";
        return res;
    }

    internal async Task<string> ApplyJobOptionsToPathAsync(string destinationPdf, DistillerJobOptionsPreset preset, CancellationToken ct = default)
    {
        var outPath = await DistillerJobOptions.ApplyToCopyAsync(_sourcePdf, destinationPdf, preset, ct);
        StatusText.Text = $"Predefinição '{preset.Name}' aplicada em {Path.GetFileName(outPath)}.";
        return outPath;
    }

    internal TrapPreset SaveAndEmbedTrapPresetToPath(string destinationPdf, TrapPreset preset)
    {
        _trapStore.Save(preset);
        TrapPresetChoice.ItemsSource = _trapStore.LoadAll();
        TrapPresetChoice.SelectedItem = preset;
        TrapPresetStore.ApplyPresetMetadataToCopy(_sourcePdf, destinationPdf, preset);
        StatusText.Text = $"Predefinição de trapping '{preset.Name}' incorporada em {Path.GetFileName(destinationPdf)}.";
        return preset;
    }

    internal JdfJobSummary LoadJdfFile(string jdfPath)
    {
        var summary = JdfJobReader.LoadFile(jdfPath);
        LastJdfSummary = summary;
        JdfDetailsBox.Text =
            $"JobID: {summary.JobId}\nNome: {summary.DescriptiveName}\nCópias: {summary.Copies}\nLados: {summary.Sides}\nMídia: {summary.MediaDimension}\nArquivos: {string.Join(", ", summary.RunListFiles)}";
        StatusText.Text = $"JDF '{summary.DescriptiveName}' carregado.";
        return summary;
    }

    private void BrowseXmlClick(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Title = "Selecionar XML da fatura", Filter = "XML (*.xml)|*.xml" };
        if (d.ShowDialog(this) == true) EInvoiceXmlBox.Text = d.FileName;
    }

    private async void ExportEInvoiceClick(object sender, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { Title = "Salvar PDF/A-3 com XML", Filter = "PDF (*.pdf)|*.pdf", FileName = "fatura-pdfa3.pdf" };
        if (d.ShowDialog(this) != true) return;
        try { await ExportEInvoiceToPathAsync(EInvoiceXmlBox.Text.Trim(), d.FileName, EInvoiceLevelChoice.SelectedValue as string ?? "BASIC"); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void EmbedAuditClick(object sender, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { Title = "Salvar PDF com auditoria", Filter = "PDF (*.pdf)|*.pdf", FileName = "auditado.pdf" };
        if (d.ShowDialog(this) != true) return;
        try { await EmbedAuditTrailToPathAsync(d.FileName, AuditProfileChoice.SelectedItem as string ?? "PDF/E-1"); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void DefineTemplateClick(object sender, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { Title = "Salvar PDF com modelo de página", Filter = "PDF (*.pdf)|*.pdf", FileName = "com-modelo.pdf" };
        if (d.ShowDialog(this) != true) return;
        try
        {
            int p = int.TryParse(TemplatePageBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 1;
            DefineTemplateToPath(d.FileName, p, TemplateNameBox.Text.Trim());
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void SpawnTemplateClick(object sender, RoutedEventArgs e)
    {
        if (TemplatesList.SelectedItem is not PageTemplateEntry entry) return;
        var d = new SaveFileDialog { Title = "Salvar PDF com página instanciada", Filter = "PDF (*.pdf)|*.pdf", FileName = "instanciado.pdf" };
        if (d.ShowDialog(this) != true) return;
        try { SpawnTemplateToPath(_sourcePdf, d.FileName, entry.Name, int.MaxValue); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void LinesToCurvesClick(object sender, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { Title = "Salvar PDF com polilinhas suavizadas", Filter = "PDF (*.pdf)|*.pdf", FileName = "curvas.pdf" };
        if (d.ShowDialog(this) != true) return;
        try
        {
            double tension = double.TryParse(CurveTensionBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var t) ? t : 0.5;
            await ConvertLinesToCurvesToPathAsync(d.FileName, tension);
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void ApplyJobOptionsClick(object sender, RoutedEventArgs e)
    {
        if (JobOptionsChoice.SelectedItem is not DistillerJobOptionsPreset preset) return;
        var d = new SaveFileDialog { Title = "Salvar cópia com .joboptions", Filter = "PDF (*.pdf)|*.pdf", FileName = "joboptions.pdf" };
        if (d.ShowDialog(this) != true) return;
        try { await ApplyJobOptionsToPathAsync(d.FileName, preset); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void EmbedTrapPresetClick(object sender, RoutedEventArgs e)
    {
        if (TrapPresetChoice.SelectedItem is not TrapPreset preset) return;
        var d = new SaveFileDialog { Title = "Salvar cópia com predefinição de trapping", Filter = "PDF (*.pdf)|*.pdf", FileName = "trapping.pdf" };
        if (d.ShowDialog(this) != true) return;
        try { SaveAndEmbedTrapPresetToPath(d.FileName, preset); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void OpenJdfClick(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Title = "Abrir definição JDF", Filter = "JDF (*.jdf;*.xml)|*.jdf;*.xml" };
        if (d.ShowDialog(this) != true) return;
        try { LoadJdfFile(d.FileName); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void CloseClick(object sender, RoutedEventArgs e)
    {
        try { DialogResult = true; }
        catch (InvalidOperationException) { Close(); }
    }
}
