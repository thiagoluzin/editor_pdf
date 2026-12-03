using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.Core.Configuration;
using PDFStudio.Core.Localization;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Shell;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task LocalizationCatalogAndRtlUiSwitchWindowFlowDirection() => Sta(async () =>
    {
        var tempDir = Directory.CreateTempSubdirectory("pdfstudio-rtl-");
        using var services = new ServiceCollection().BuildServiceProvider();
        var history = new DocumentHistory(Path.Combine(tempDir.FullName, "history.json"));

        await using var f = new Fixture(history);
        var main = new MainWindow(f.Vm, services)
        {
            Width = 760, Height = 560, Left = -16000, ShowInTaskbar = false, ShowActivated = false
        };
        try
        {
            main.Show();
            Assert.Equal(FlowDirection.LeftToRight, main.FlowDirection);

            var initialLang = history.Read().Language;
            var arabicAuto = new LanguagePreferences("ar", "ar", "por", "Auto");
            Assert.True(history.SetDocumentPreferences(
                null, null,
                language: (initialLang, arabicAuto)));

            Assert.Equal("ar", LocalizationCatalog.CurrentLocale);
            Assert.Equal("ملف", LocalizationCatalog.GetCurrentString("menu-file"));
            Assert.Equal(FlowDirection.RightToLeft, main.FlowDirection);

            var ptBrAuto = new LanguagePreferences("pt-BR", "pt-BR", "por", "Auto");
            Assert.True(history.SetDocumentPreferences(
                null, null,
                language: (arabicAuto, ptBrAuto)));

            Assert.Equal("pt-BR", LocalizationCatalog.CurrentLocale);
            Assert.Equal("Arquivo", LocalizationCatalog.GetCurrentString("menu-file"));
            Assert.Equal(FlowDirection.LeftToRight, main.FlowDirection);

            var forcedRtl = new LanguagePreferences("pt-BR", "pt-BR", "por", "RTL");
            Assert.True(history.SetDocumentPreferences(
                null, null,
                language: (ptBrAuto, forcedRtl)));
            Assert.Equal(FlowDirection.RightToLeft, main.FlowDirection);
        }
        finally
        {
            LocalizationCatalog.SetLocale("pt-BR");
            main.Close();
            tempDir.Delete(recursive: true);
        }
    });

    [Fact]
    public Task SchemaPreferencesDialogGeneratesControlsAndEnforcesAdminPolicy() => Sta(async () =>
    {
        var tempDir = Directory.CreateTempSubdirectory("pdfstudio-schema-");
        try
        {
            var history = new DocumentHistory(Path.Combine(tempDir.FullName, "history.json"));
            var policyPath = Path.Combine(tempDir.FullName, "admin-preferences.json");
            File.WriteAllText(policyPath, """
                {
                  "policyName": "Empresa Padrão",
                  "defaults": {
                    "recent_count": 12
                  },
                  "locked": {
                    "js_enabled": false
                  }
                }
                """);

            var window = new DocumentPreferencesWindow(history, policyPath)
            {
                Left = -16000, ShowInTaskbar = false, ShowActivated = false
            };
            window.Show();
            try
            {
                Assert.True(window.SchemaControls.ContainsKey("js_enabled"));
                Assert.True(window.SchemaControls.ContainsKey("recent_count"));
                Assert.True(window.SchemaControls.ContainsKey("default_image_dpi"));

                var jsBox = Assert.IsType<CheckBox>(window.SchemaControls["js_enabled"]);
                Assert.False(jsBox.IsEnabled);
                Assert.False(jsBox.IsChecked == true);

                var recentBox = Assert.IsType<TextBox>(window.SchemaControls["recent_count"]);
                Assert.Equal("12", recentBox.Text);

                var dpiBox = Assert.IsType<TextBox>(window.SchemaControls["default_image_dpi"]);
                dpiBox.Text = "600";

                Assert.True(window.CommitChangesForTesting());

                var saved = history.ReadSchemaPreferences();
                Assert.Equal(600, saved["default_image_dpi"].GetInt32());
                Assert.False(saved.ContainsKey("js_enabled"));

                var effective = AdminPreferencesPolicy.ResolveAll(
                    PreferenceSchemaDocument.Default,
                    saved,
                    window.LoadedAdminPolicy);
                Assert.Equal(false, effective.Single(e => e.Field.Key == "js_enabled").Value);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    });

    [Fact]
    public Task CustomCommandsAndToolSetsWindowExecutesCommandAndActivatesToolbarSet() => Sta(async () =>
    {
        var tempDir = Directory.CreateTempSubdirectory("pdfstudio-cmd-win-");
        using var services = new ServiceCollection().BuildServiceProvider();
        var history = new DocumentHistory(Path.Combine(tempDir.FullName, "history.json"));
        await using var f = new Fixture(history);

        var main = new MainWindow(f.Vm, services)
        {
            Width = 860, Height = 620, Left = -16000, ShowInTaskbar = false, ShowActivated = false
        };
        try
        {
            main.Show();
            await f.Vm.OpenFileAsync(f.Source);

            var cmdStore = new CustomCommandStore(Path.Combine(tempDir.FullName, "custom-commands.json"));
            var setStore = new CustomToolSetStore(Path.Combine(tempDir.FullName, "custom-tool-sets.json"));
            var outFolder = Directory.CreateDirectory(Path.Combine(tempDir.FullName, "out")).FullName;

            var window = new CustomCommandsWindow(
                f.Source,
                cmdStore,
                setStore,
                set => main.ApplyCustomToolSet(set))
            {
                Left = -16000, ShowInTaskbar = false, ShowActivated = false
            };
            window.Show();
            try
            {
                window.CommandNameBox.Text = "Definir Título Padrão";
                window.CommandCategoryBox.Text = "Metadados";
                window.StepTypeChoice.SelectedValue = "set_title";
                window.DefaultParamBox.Text = "Relatorio Lote 9";
                var savedCmd = window.SaveCurrentCommand();
                Assert.Equal("set_title", savedCmd.StepType);

                var generatedPdf = await window.ExecuteCurrentCommandToFolderAsync(outFolder);
                Assert.True(File.Exists(generatedPdf));
                using (var doc = PdfDocument.Open(generatedPdf))
                    Assert.Equal("Relatorio Lote 9", doc.Information.Title);

                window.ToolSetsList.SelectedIndex = -1;
                window.ToolSetNameBox.Text = "Barra Segurança Lote 9";
                window.ToolSetDescBox.Text = "Ferramentas de segurança e validação";
                window.ToolSetIdsBox.Text = "certificate-security\narlington-validate";
                window.SaveCurrentToolSet();
                var activated = window.ActivateSelectedOrCurrentToolSet();

                Assert.Equal(2, activated.ToolIds.Count);
                Assert.Equal(2, main.PinnedToolButtons.Count);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            main.Close();
            tempDir.Delete(recursive: true);
        }
    });

    [Fact]
    public Task EmbeddedSearchIndexWindowEmbedsQueriesAndRemovesIndex() => Sta(async () =>
    {
        var tempDir = Directory.CreateTempSubdirectory("pdfstudio-embidx-win-");
        try
        {
            static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
            string p1 = "BT /F1 12 Tf 36 220 Td (Contrato Alpha Pagina Um) Tj ET";
            string p2 = "BT /F1 12 Tf 36 220 Td (Fatura Beta Pagina Dois) Tj ET";
            var sourcePdf = Path.Combine(tempDir.FullName, "src.pdf");
            var indexedPdf = Path.Combine(tempDir.FullName, "indexed.pdf");
            var cleanedPdf = Path.Combine(tempDir.FullName, "cleaned.pdf");

            File.WriteAllBytes(sourcePdf, SyntheticPdf.Write([
                (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
                (2, B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] >>")),
                (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 7 0 R >> >> /Contents 5 0 R >>")),
                (4, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 7 0 R >> >> /Contents 6 0 R >>")),
                (5, B($"<< /Length {p1.Length} >>\nstream\n{p1}\nendstream")),
                (6, B($"<< /Length {p2.Length} >>\nstream\n{p2}\nendstream")),
                (7, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            ]));

            var window = new EmbeddedIndexWindow(sourcePdf)
            {
                Left = -16000, ShowInTaskbar = false, ShowActivated = false
            };
            window.Show();
            try
            {
                Assert.Null(window.LoadedIndex);

                var payload = await window.EmbedToPathAsync(indexedPdf);
                Assert.Equal(2, payload.PageCount);
                Assert.NotNull(window.LoadedIndex);
                Assert.True(window.SearchButton.IsEnabled);

                var hits = window.ExecuteSearch("Fatura");
                Assert.Single(hits);
                Assert.Equal(2, hits[0].PageNumber);
                Assert.Single(window.CurrentHits);

                await window.RemoveToPathAsync(cleanedPdf);
                Assert.Null(window.LoadedIndex);
                Assert.Null(EmbeddedSearchIndex.TryRead(cleanedPdf));
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    });
}
