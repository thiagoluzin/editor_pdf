using System.Security.Cryptography.X509Certificates;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Forms;
using PDFStudio.Core.PageStamping;
using PDFStudio.Core.Redaction;
using PDFStudio.Core.Signatures;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Automation;

public enum ActionWizardStepKind
{
    Watermark = 0,
    HeaderFooter = 1,
    BatesNumbering = 2,
    PrepareForm = 3,
    FlattenForms = 4,
    TrueRedactionCpfEmail = 5,
    PdfA2bMetadata = 6,
    DigitalSignPfx = 7,
}

public sealed record ActionWizardStep(ActionWizardStepKind Kind, string? Parameter = null);

public sealed record ActionWizardPreset(
    string Name,
    string Description,
    IReadOnlyList<ActionWizardStep> Steps);

public sealed record ActionWizardReport(
    string PresetName,
    int StepsExecuted,
    int PagesProcessed,
    string OutputPath,
    string Summary);

/// <summary>
/// Motor do Action Wizard (Fase 7): executa sequências configuradas estilo Acrobat Pro em um único pipeline.
/// </summary>
public static class ActionWizardEngine
{
    public static IReadOnlyList<ActionWizardPreset> BuiltInPresets { get; } =
    [
        new(
            "Preparar Processo Jurídico",
            "Marca d'água processual + Numeração Bates sequencial + Metadados PDF/A-2b",
            [
                new(ActionWizardStepKind.Watermark, "CÓPIA PROCESSUAL"),
                new(ActionWizardStepKind.BatesNumbering, "PROC-"),
                new(ActionWizardStepKind.PdfA2bMetadata),
            ]),
        new(
            "Publicação com tarjas",
            "Detecta padrões em texto nativo e publica páginas como imagens, sem texto pesquisável, anexos ou campos interativos.",
            [
                new(ActionWizardStepKind.TrueRedactionCpfEmail),
                new(ActionWizardStepKind.HeaderFooter, "Documento Sanitizado — Pág. {page}/{total}"),
                new(ActionWizardStepKind.PdfA2bMetadata),
            ]),
        new(
            "Arquivamento (achatar e adicionar metadados)",
            "Achata campos preenchidos e adiciona metadados para PDF/A-2b. A conformidade exige validação independente.",
            [
                new(ActionWizardStepKind.FlattenForms),
                new(ActionWizardStepKind.PdfA2bMetadata),
            ]),
    ];

    public static ActionWizardReport Execute(
        string sourcePath,
        string outputPath,
        IReadOnlyList<PageModel> pages,
        ActionWizardPreset preset,
        X509Certificate2? certificate = null,
        ITextEngine? textEngine = null,
        string? documentTitle = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(preset);

        var working = Path.Combine(Path.GetTempPath(), $"pdfstudio-aw-{Guid.NewGuid():N}.pdf");
        try
        {
            File.Copy(sourcePath, working);
            var stepsRan = 0;
            var needPdfA = false;
            var needSign = false;
            var redact = preset.Steps.Any(s => s.Kind == ActionWizardStepKind.TrueRedactionCpfEmail);
            if (redact) RedactedPdfPublication.RequireSearchablePages(pages);

            foreach (var step in preset.Steps)
            {
                switch (step.Kind)
                {
                    case ActionWizardStepKind.Watermark:
                        foreach (var (page, item) in PageStampingEngine.BuildWatermarkItems(
                            pages,
                            new WatermarkOptions(step.Parameter ?? "CONFIDENCIAL")))
                        {
                            page.Annotations.Add(item);
                        }
                        stepsRan++;
                        break;

                    case ActionWizardStepKind.HeaderFooter:
                        foreach (var (page, item) in PageStampingEngine.BuildHeaderFooterItems(
                            pages,
                            new HeaderFooterOptions(null, null, null, null, step.Parameter ?? "Página {page} de {total}", null)))
                        {
                            page.Annotations.Add(item);
                        }
                        stepsRan++;
                        break;

                    case ActionWizardStepKind.BatesNumbering:
                        foreach (var (page, item) in PageStampingEngine.BuildBatesItems(
                            pages,
                            new BatesOptions(Prefix: step.Parameter ?? "DOC-")))
                        {
                            page.Annotations.Add(item);
                        }
                        stepsRan++;
                        break;

                    case ActionWizardStepKind.PrepareForm:
                        foreach (var field in AcroFormEngine.PrepareFormFields(pages))
                        {
                            if (field.PageIndex >= 0 && field.PageIndex < pages.Count)
                            {
                                pages[field.PageIndex].FormFields.Add(field);
                            }
                        }
                        stepsRan++;
                        break;

                    case ActionWizardStepKind.FlattenForms:
                        foreach (var page in pages)
                        {
                            foreach (var f in page.FormFields)
                            {
                                f.IsFlattened = true;
                            }
                        }
                        stepsRan++;
                        break;

                    case ActionWizardStepKind.TrueRedactionCpfEmail:
                        // Locate final glyphs after all text edits and overlays have been written.
                        stepsRan++;
                        break;

                    case ActionWizardStepKind.PdfA2bMetadata:
                        needPdfA = true;
                        stepsRan++;
                        break;

                    case ActionWizardStepKind.DigitalSignPfx:
                        if (certificate is not null)
                        {
                            needSign = true;
                            stepsRan++;
                        }
                        break;
                }
            }

            var writer = new IncrementalPatchWriter();
            var plans = EditPlanBuilder.CollectDirtyPlans(pages, textEngine ?? new TextEngine());
            if (plans.Count > 0)
            {
                writer.Apply(working, working, plans, null, permitirPerdaDeAssinatura: true);
            }

            if (pages.Any(p => p.HasOverlayChanges))
            {
                writer.ApplyPageOverlaysAndOutlines(working, working, pages, null, false, permitirPerdaDeAssinatura: true);
            }

            if (redact || pages.Any(p => p.Annotations.Any(a => a.Kind == PdfAnnotationKind.Redaction)))
            {
                var marks = pages.SelectMany(p => p.Annotations)
                    .Where(a => a.Kind == PdfAnnotationKind.Redaction).ToList();
                if (marks.Any(a => a.RedactedTerms.Count == 0))
                    throw new InvalidOperationException("Publicação cancelada. A remoção dos termos precisa ser verificada.");
                var terms = marks.SelectMany(a => a.RedactedTerms).Distinct().ToArray();
                RedactedPdfPublication.Rewrite(working, terms, redact);
            }
            else if (needPdfA)
            {
                PdfAEngine.ApplyPdfA2bComplianceMetadata(working, working, documentTitle ?? Path.GetFileNameWithoutExtension(outputPath));
            }

            if (needSign && certificate is not null)
            {
                PdfDigitalSigner.SignPdf(working, working, certificate, reason: $"Action Wizard: {preset.Name}");
            }

            var dir = Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
            var publish = Path.Combine(dir.FullName, $".pdfstudio-{Guid.NewGuid():N}.tmp");
            try
            {
                using (var input = File.OpenRead(working))
                using (var target = new FileStream(publish, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    input.CopyTo(target);
                    target.Flush(flushToDisk: true);
                }
                File.Move(publish, outputPath, overwrite: true);
            }
            finally { File.Delete(publish); }

            return new ActionWizardReport(
                preset.Name,
                stepsRan,
                pages.Count,
                outputPath,
                $"Action Wizard '{preset.Name}': {stepsRan} etapa(s) aplicadas em {pages.Count} página(s).");
        }
        finally
        {
            try { if (File.Exists(working)) File.Delete(working); } catch { }
        }
    }
}
