using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Diagnostics;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private static byte[] BuildTransparentPdfForSession()
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string content = "BT /F1 14 Tf 36 220 Td (Transparencia Teste) Tj ET /GS1 gs 0.8 0.2 0.2 rg 36 60 120 80 re f";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 5 0 R >> /ExtGState << /GS1 6 0 R >> >> /Contents 4 0 R >>")),
            (4, B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6, B("<< /Type /ExtGState /CA 0.5 /ca 0.5 /BM /Multiply >>")),
        ]);
    }

    private static byte[] BuildTwoLayerPdfForSession()
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string content =
            "/OC /L1 BDC\nBT /F1 14 Tf 36 240 Td (Texto Visivel) Tj ET\nEMC\n" +
            "/OC /L2 BDC\nBT /F1 14 Tf 36 180 Td (Texto Oculto) Tj ET\nEMC";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [6 0 R 7 0 R] /D << /Order [6 0 R 7 0 R] /ON [6 0 R] /OFF [7 0 R] >> >> >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 5 0 R >> /Properties << /L1 6 0 R /L2 7 0 R >> >> /Contents 4 0 R >>")),
            (4, B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6, B("<< /Type /OCG /Name (Camada Visivel) >>")),
            (7, B("<< /Type /OCG /Name (Camada Oculta) >>")),
        ]);
    }
    [Fact]
    public Task PerformanceBudgetsMeetTier1DesktopTargetsForOpenRenderSearchAndSave() => Sta(async () =>
    {
        await using var f = new Fixture();
        var thresholds = new PerformanceBudgetThresholds(
            MaxOpenMs: 8000,
            MaxFirstRenderMs: 4000,
            MaxSearchMs: 4000,
            MaxSaveMs: 8000);

        var openMetric = await PerformanceBudgets.MeasureAsync("Abrir documento", thresholds.MaxOpenMs, () => f.Open());
        var renderMetric = PerformanceBudgets.Measure("Renderizar primeira página", thresholds.MaxFirstRenderMs, () =>
        {
            using var service = new PdfiumDocumentService().Open(f.Source);
            using var bitmap = service.RenderPage(0, 1.0);
            Assert.True(bitmap.Width > 0 && bitmap.Height > 0);
        });
        var searchMetric = await PerformanceBudgets.MeasureAsync("Pesquisar texto", thresholds.MaxSearchMs, async () =>
        {
            f.Vm.SearchText = "página";
            await f.Vm.SearchCommand.ExecuteAsync(null);
        });
        var saveMetric = await PerformanceBudgets.MeasureAsync("Salvar alteração incremental", thresholds.MaxSaveMs, async () =>
        {
            f.Vm.NewBookmarkTitle = "Orçamento";
            f.Vm.AddBookmarkCommand.Execute(null);
            Assert.True(f.Vm.SaveCommand.CanExecute(null));
            await f.Vm.SaveCommand.ExecuteAsync(null);
        });

        var report = new PerformanceBudgetReport([openMetric, renderMetric, searchMetric, saveMetric]);
        Assert.True(report.AllWithinBudget, report.Summary);
    });

    [Fact]
    public Task FlattenerPreviewWindowInspectsAndFlattensTransparencyWithoutChangingSource() => Sta(async () =>
    {
        using var f = new Fixture();
        var transparentSource = Path.Combine(f.Folder, "com-transparencia.pdf");
        var flattenedOutput = Path.Combine(f.Folder, "sem-transparencia.pdf");
        var sourceBytes = BuildTransparentPdfForSession();
        await File.WriteAllBytesAsync(transparentSource, sourceBytes);

        var window = new FlattenerPreviewWindow(transparentSource, _ => flattenedOutput)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -20000
        };
        window.Show();
        try
        {
            await WaitFor(() => window.FlattenCopyButton.IsEnabled && window.FindingsList.Items.Count >= 1);
            Assert.Contains("objeto(s) com transparência", window.SummaryText.Text);

            window.ResolutionChoice.SelectedItem = 300;
            window.FlattenCopyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            await WaitFor(() => File.Exists(flattenedOutput) && window.FlattenCopyButton.IsEnabled &&
                window.StatusText.Text.Contains("Transparências achatadas"));
            Assert.False(TransparencyFlattener.Inspect(flattenedOutput).HasTransparency);
            Assert.Equal(sourceBytes, await File.ReadAllBytesAsync(transparentSource));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task LayerPreviewWindowDiscardsHiddenLayersAndFlattensVisibleLayersToCopy() => Sta(async () =>
    {
        using var f = new Fixture();
        var layeredSource = Path.Combine(f.Folder, "duas-camadas.pdf");
        var flattenedOutput = Path.Combine(f.Folder, "camadas-limpas.pdf");
        var sourceBytes = BuildTwoLayerPdfForSession();
        await File.WriteAllBytesAsync(layeredSource, sourceBytes);

        var window = new LayerPreviewWindow(layeredSource, 1, _ => flattenedOutput)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -20000
        };
        window.Show();
        try
        {
            await WaitFor(() => window.DiscardHiddenLayersButton.IsEnabled && window.Preview.Source is not null);
            window.DiscardHiddenLayersButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            await WaitFor(() => File.Exists(flattenedOutput) && window.Status.Text.Contains("Camadas ocultas descartadas"));
            using var doc = PdfDocument.Open(flattenedOutput);
            var text = doc.GetPage(1).Text;
            Assert.Contains("Texto Visivel", text);
            Assert.DoesNotContain("Texto Oculto", text);
            Assert.Equal(sourceBytes, await File.ReadAllBytesAsync(layeredSource));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task ColorLanguageConvertAndCatalogPreferencesPersistAndApplyToPrintAndOcr() => Sta(async () =>
    {
        await using var scope = new Fixture();
        var history = new DocumentHistory(Path.Combine(scope.Folder, "history.json"));
        await using var f = new Fixture(history);
        await f.Open();

        var preferences = new DocumentPreferencesWindow(history) { Left = -16000, ShowInTaskbar = false };
        preferences.Loaded += (_, _) =>
        {
            preferences.Categories.SelectedItem = preferences.ColorManagementTab;
            preferences.WorkingRgbChoice.SelectedItem = "Adobe RGB (1998)";
            preferences.WorkingCmykChoice.SelectedItem = "Coated FOGRA39";
            preferences.WorkingGrayChoice.SelectedItem = "Dot Gain 20%";
            preferences.RenderingIntentChoice.SelectedValue = ColorRenderingIntent.Perceptual.ToString();
            preferences.BlackPointCompCheck.IsChecked = false;

            preferences.Categories.SelectedItem = preferences.LanguageTab;
            preferences.UiLanguageChoice.SelectedValue = "en-US";
            preferences.DefaultDocLanguageChoice.SelectedValue = "en-US";
            preferences.DefaultOcrLanguageChoice.SelectedValue = "eng";

            preferences.Categories.SelectedItem = preferences.ConvertTab;
            preferences.ConvertImageFormatChoice.SelectedItem = "JPEG";
            preferences.ConvertImageDpiBox.Text = "200";
            preferences.ConvertJpegQualityBox.Text = "92";
            preferences.ConvertOfficeModeChoice.SelectedValue = "Editable";
            preferences.ConvertPreserveBookmarksCheck.IsChecked = false;

            preferences.Categories.SelectedItem = preferences.SearchTab;
            preferences.CatalogAutoUpdateCheck.IsChecked = false;
            preferences.CatalogIncludeNumbersCheck.IsChecked = false;
            preferences.CatalogIgnoreShortWordsCheck.IsChecked = true;
            preferences.CatalogMaxWordsBox.Text = "4500";

            preferences.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        Assert.True(preferences.ShowDialog());

        Assert.Equal("Adobe RGB (1998)", f.Vm.ColorManagementDefaults.WorkingRgbProfile);
        Assert.Equal("Coated FOGRA39", f.Vm.ColorManagementDefaults.WorkingCmykProfile);
        Assert.Equal(ColorRenderingIntent.Perceptual, f.Vm.ColorManagementDefaults.RenderingIntent);
        Assert.False(f.Vm.ColorManagementDefaults.BlackPointCompensation);

        Assert.Equal("en-US", f.Vm.LanguageDefaults.UiLanguage);
        Assert.Equal("en-US", f.Vm.LanguageDefaults.DefaultDocumentLanguage);
        Assert.Equal("eng", f.Vm.LanguageDefaults.DefaultOcrLanguage);
        Assert.Equal("en", f.Vm.OcrLanguage.Id);

        Assert.Equal("JPEG", f.Vm.ConvertDefaults.DefaultImageFormat);
        Assert.Equal(200, f.Vm.ConvertDefaults.DefaultImageDpi);
        Assert.Equal(92, f.Vm.ConvertDefaults.JpegQuality);
        Assert.Equal("Editable", f.Vm.ConvertDefaults.DefaultOfficeMode);
        Assert.False(f.Vm.ConvertDefaults.PreserveBookmarks);

        Assert.False(f.Vm.CatalogDefaults.AutoUpdateIndex);
        Assert.False(f.Vm.CatalogDefaults.IncludeNumbers);
        Assert.True(f.Vm.CatalogDefaults.IgnoreShortWords);
        Assert.Equal(4500, f.Vm.CatalogDefaults.MaxWordsPerPage);

        var reloaded = new DocumentHistory(Path.Combine(scope.Folder, "history.json")).Read();
        Assert.Equal("Coated FOGRA39", reloaded.ColorManagement.WorkingCmykProfile);
        Assert.Equal("eng", reloaded.Language.DefaultOcrLanguage);
        Assert.Equal(92, reloaded.Convert.JpegQuality);
        Assert.Equal(4500, reloaded.Catalog.MaxWordsPerPage);

        var exported = Path.Combine(f.Folder, "pdfa-cor-gerenciada.pdf");
        await PrintCopyExporter.ExportAsync(
            f.Source, exported, "PDF/A-2b", null, default, null,
            f.Vm.ColorManagementDefaults.RenderingIntent,
            f.Vm.ColorManagementDefaults.BlackPointCompensation);
        Assert.True(PdfAEngine.Validate(exported, "PDF/A-2b").IsCompliant);
    });

    [Fact]
    public Task UserGuideWindowSearchesChaptersAndDisplaysLiveKeyboardReference() => Sta(async () =>
    {
        await using var f = new Fixture();
        await f.Open();

        using var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services)
        {
            Left = -16000,
            Top = -16000,
            ShowActivated = false,
            ShowInTaskbar = false,
            Opacity = 0
        };
        try
        {
            main.Show();
            var shortcuts = main.ReadShortcuts();
            Assert.NotEmpty(shortcuts);
            Assert.Contains(shortcuts, r => r.Keys == "F1" || r.Action.Contains("Guia"));

            var guide = new UserGuideWindow(shortcuts)
            {
                ShowActivated = false,
                ShowInTaskbar = false,
                Left = -20000
            };
            guide.Show();
            try
            {
                Assert.True(guide.GuideChaptersList.Items.Count >= 9);
                Assert.NotEmpty(guide.ChapterContentText.Text);
                Assert.Equal(shortcuts.Count, guide.GuideShortcutsList.Items.Count);

                guide.GuideFilterBox.Text = "PAdES";
                Assert.True(guide.GuideChaptersList.Items.Count >= 1);
                Assert.All(guide.GuideChaptersList.Items.OfType<UserGuideWindow.GuideChapter>(),
                    ch => Assert.Contains("PAdES", ch.Title + ch.Summary + ch.Body, StringComparison.OrdinalIgnoreCase));

                guide.GuideFilterBox.Text = "Ctrl+F";
                Assert.True(guide.GuideShortcutsList.Items.Count >= 1);
            }
            finally
            {
                guide.Close();
            }
        }
        finally
        {
            main.Close();
        }
    });

    [Fact]
    public Task LocalAssistantSummarizesAndAnswersQuestionsWithClickablePageCitations() => Sta(async () =>
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string p1 = "BT /F1 12 Tf 40 700 Td (Introducao geral do contrato) Tj ET";
        const string p2 = "BT /F1 12 Tf 40 700 Td (Clausula Arbitragem Exclusiva RJ) Tj ET";

        await using var f = new Fixture();
        await File.WriteAllBytesAsync(f.Source, SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 800] /Resources << /Font << /F1 7 0 R >> >> /Contents 5 0 R >>")),
            (4, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 800] /Resources << /Font << /F1 7 0 R >> >> /Contents 6 0 R >>")),
            (5, B($"<< /Length {p1.Length} >>\nstream\n{p1}\nendstream")),
            (6, B($"<< /Length {p2.Length} >>\nstream\n{p2}\nendstream")),
            (7, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
        ]));

        await f.Open();
        await f.WaitForAnalysis();

        f.Vm.AssistantQuestionText = string.Empty;
        f.Vm.GenerateLocalSummaryCommand.Execute(null);
        Assert.Contains("Resumo Local Offline", f.Vm.LocalSummaryText);
        Assert.Equal(2, f.Vm.SummaryCitations.Count);

        f.Vm.AssistantQuestionText = "Arbitragem Exclusiva";
        f.Vm.GenerateLocalSummaryCommand.Execute(null);
        Assert.Contains("Respostas locais encontradas", f.Vm.LocalSummaryText);
        var citation = Assert.Single(f.Vm.SummaryCitations);
        Assert.Equal(2, citation.OneBasedPageNumber);

        f.Vm.NavigateToCitationCommand.Execute(citation);
        Assert.Equal(2, f.Vm.Viewer!.CurrentPage);
    });
}
