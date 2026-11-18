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
            "Publicação LGPD Segura",
            "Redação Real de CPF/CNPJ/E-mail + Cabeçalho/Rodapé + Metadados PDF/A-2b",
            [
                new(ActionWizardStepKind.TrueRedactionCpfEmail),
                new(ActionWizardStepKind.HeaderFooter, "Documento Sanitizado — Pág. {page}/{total}"),
                new(ActionWizardStepKind.PdfA2bMetadata),
            ]),
        new(
            "Arquivamento Definitivo (Flatten + PDF/A)",
            "Achata campos preenchidos no conteúdo e aplica conformidade PDF/A-2b",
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
        ITextEngine? textEngine = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(preset);

        var working = Path.Combine(Path.GetTempPath(), $"pdfstudio-aw-{Guid.NewGuid():N}.pdf");
        File.Copy(sourcePath, working, overwrite: true);

        try
        {
            var stepsRan = 0;
            var needPdfA = false;
            var needSign = false;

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
                        var matches = PdfRedactionEngine.FindCandidates(pages, RedactionPreset.AllSensitiveBrazil);
                        if (matches.Count > 0)
                        {
                            new ApplyRedactionCommand(matches).Execute();
                        }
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

            if (pages.Any(p => p.Annotations.Count > 0 || p.FormFields.Any(f => f.IsModified)))
            {
                writer.ApplyPageOverlaysAndOutlines(working, working, pages, null, false, permitirPerdaDeAssinatura: true);
            }

            if (needPdfA)
            {
                PdfAEngine.ApplyPdfA2bComplianceMetadata(working, working, Path.GetFileNameWithoutExtension(outputPath));
            }

            if (needSign && certificate is not null)
            {
                PdfDigitalSigner.SignPdf(working, working, certificate, reason: $"Action Wizard: {preset.Name}");
            }

            var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.Move(working, outputPath, overwrite: true);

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
