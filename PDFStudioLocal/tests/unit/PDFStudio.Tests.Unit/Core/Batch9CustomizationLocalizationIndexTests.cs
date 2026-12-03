using System.Text;
using System.Text.Json;
using PDFStudio.Core.Configuration;
using PDFStudio.Core.Localization;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Shell;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig;
using Xunit;

namespace PDFStudio.Tests.Unit.Core;

public sealed class Batch9CustomizationLocalizationIndexTests
{
    private static byte[] BuildTwoPagePdf(string page1Text, string page2Text)
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        string p1 = $"BT /F1 12 Tf 36 220 Td ({page1Text}) Tj ET";
        string p2 = $"BT /F1 12 Tf 36 220 Td ({page2Text}) Tj ET";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 7 0 R >> >> /Contents 5 0 R >>")),
            (4, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 7 0 R >> >> /Contents 6 0 R >>")),
            (5, B($"<< /Length {p1.Length} >>\nstream\n{p1}\nendstream")),
            (6, B($"<< /Length {p2.Length} >>\nstream\n{p2}\nendstream")),
            (7, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
        ]);
    }

    [Fact]
    public void FluentCatalogParsesTermsAttributesMultilineOverlaysAndRtlLocales()
    {
        var catalog = FluentCatalog.Parse("pt-BR", """
            # Comentário ignorado
            -brand = PDF Studio Custom
            welcome = Bem-vindo ao { -brand }
                na edição offline
            item.tooltip = Dica para { $user }
            """);

        Assert.True(catalog.TryFormat("welcome", null, out var welcome));
        Assert.Equal("Bem-vindo ao PDF Studio Custom na edição offline", welcome);

        Assert.True(catalog.TryFormat("item.tooltip", new Dictionary<string, object?> { ["user"] = "Ana" }, out var tip));
        Assert.Equal("Dica para Ana", tip);

        Assert.True(LocalizationCatalog.IsRightToLeftLocale("ar"));
        Assert.True(LocalizationCatalog.IsRightToLeftLocale("ar-SA"));
        Assert.True(LocalizationCatalog.IsRightToLeftLocale("he"));
        Assert.False(LocalizationCatalog.IsRightToLeftLocale("pt-BR"));
        Assert.False(LocalizationCatalog.IsRightToLeftLocale("en-US"));

        Assert.Equal("File", LocalizationCatalog.GetString("en-US", "menu-file"));
        Assert.Equal("5 página(s)", LocalizationCatalog.GetString("fr-FR", "status-pages", new Dictionary<string, object?> { ["count"] = 5 }));
        Assert.Equal("non-existent-key", LocalizationCatalog.GetString("en-US", "non-existent-key"));

        var tempDir = Directory.CreateTempSubdirectory("pdfstudio-ftl-");
        try
        {
            File.WriteAllText(Path.Combine(tempDir.FullName, "pt-BR.ftl"), "custom-banner = Banner Localizado\n", Encoding.UTF8);
            int loaded = LocalizationCatalog.LoadOverlayDirectory(tempDir.FullName);
            Assert.Equal(1, loaded);
            Assert.Equal("Banner Localizado", LocalizationCatalog.GetString("pt-BR", "custom-banner"));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void PreferenceSchemaValidatesBoundsChoicesAndExportsJsonSchema()
    {
        var schema = PreferenceSchemaDocument.Default;
        var jsField = schema.FindField("js_enabled")!;
        var dpiField = schema.FindField("default_image_dpi")!;
        var pvField = schema.FindField("protected_view_mode")!;

        Assert.True(PreferenceSchemaDocument.Validate(jsField, "false").IsValid);
        Assert.Equal(false, PreferenceSchemaDocument.Validate(jsField, "false").NormalizedValue);

        Assert.True(PreferenceSchemaDocument.Validate(dpiField, 300).IsValid);
        Assert.False(PreferenceSchemaDocument.Validate(dpiField, 10).IsValid);
        Assert.False(PreferenceSchemaDocument.Validate(dpiField, 9999).IsValid);
        Assert.False(PreferenceSchemaDocument.Validate(dpiField, "abc").IsValid);

        var validChoice = PreferenceSchemaDocument.Validate(pvField, "allfiles");
        Assert.True(validChoice.IsValid);
        Assert.Equal("AllFiles", validChoice.NormalizedValue);
        Assert.False(PreferenceSchemaDocument.Validate(pvField, "InvalidMode").IsValid);

        var exported = schema.ExportJsonSchema();
        Assert.NotNull(exported["properties"]?["js_enabled"]);
        Assert.Equal("boolean", (string?)exported["properties"]!["js_enabled"]!["type"]);
    }

    [Fact]
    public void AdminPreferencesPolicyEnforcesLockedKeysAndResolvesPrecedence()
    {
        var policy = AdminPreferencesPolicy.ParseJson("""
            {
              "policyName": "Corp Baseline",
              "defaults": {
                "recent_count": 12,
                "default_image_dpi": 200
              },
              "locked": {
                "js_enabled": false,
                "protected_view_mode": "AllFiles"
              }
            }
            """);

        var userOverrides = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase)
        {
            ["default_image_dpi"] = JsonSerializer.SerializeToElement(600),
            ["js_enabled"] = JsonSerializer.SerializeToElement(true)
        };

        var resolved = AdminPreferencesPolicy.ResolveAll(PreferenceSchemaDocument.Default, userOverrides, policy)
            .ToDictionary(r => r.Field.Key, StringComparer.OrdinalIgnoreCase);

        Assert.Equal(12, resolved["recent_count"].Value);
        Assert.Equal(PreferenceValueSource.AdminDefault, resolved["recent_count"].Source);

        Assert.Equal(600, resolved["default_image_dpi"].Value);
        Assert.Equal(PreferenceValueSource.User, resolved["default_image_dpi"].Source);

        Assert.Equal(false, resolved["js_enabled"].Value);
        Assert.True(resolved["js_enabled"].IsLocked);
        Assert.Equal(PreferenceValueSource.AdminLocked, resolved["js_enabled"].Source);

        var (updated, errors, ignoredLocked) = AdminPreferencesPolicy.MergeUserEdits(
            PreferenceSchemaDocument.Default,
            userOverrides,
            new Dictionary<string, object?>
            {
                ["js_enabled"] = true,
                ["recent_count"] = 18
            },
            policy);

        Assert.Empty(errors);
        Assert.Contains("js_enabled", ignoredLocked);
        Assert.False(updated.ContainsKey("js_enabled"));
        Assert.Equal(18, updated["recent_count"].GetInt32());
    }

    [Fact]
    public async Task CustomCommandAndToolSetStoresPersistAndExecuteOnPdfCopy()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-custom-");
        try
        {
            var sourcePdf = Path.Combine(dir.FullName, "sample.pdf");
            File.WriteAllBytes(sourcePdf, BuildTwoPagePdf("Pagina Um", "Pagina Dois"));

            var cmdStore = new CustomCommandStore(Path.Combine(dir.FullName, "cmds.json"));
            var cmd = new CustomCommandDefinition("cmd-title", "Aplicar Título Padrão", "Metadados", "set_title", "Título Unitário");
            cmdStore.Save(cmd);
            Assert.Single(cmdStore.LoadAll());

            var exportCmds = Path.Combine(dir.FullName, "cmds-export.json");
            cmdStore.ExportToFile(exportCmds);
            Assert.True(cmdStore.Delete("cmd-title"));
            Assert.Empty(cmdStore.LoadAll());
            cmdStore.ImportFromFile(exportCmds);
            Assert.Single(cmdStore.LoadAll());

            var outDir = Directory.CreateDirectory(Path.Combine(dir.FullName, "out")).FullName;
            var resultPdf = await CustomCommandStore.ExecuteOnCopyAsync(cmd, sourcePdf, outDir);
            Assert.True(File.Exists(resultPdf));
            using (var doc = PdfDocument.Open(resultPdf))
                Assert.Equal("Título Unitário", doc.Information.Title);

            var setStore = new CustomToolSetStore(Path.Combine(dir.FullName, "sets.json"));
            var initial = setStore.LoadState();
            Assert.True(initial.Sets.Count >= 2);

            var customSet = new CustomToolSet("auditoria", "Auditoria PDF", "Ferramentas de auditoria", ["arlington-validate", "protect-pdf"]);
            setStore.SaveSet(customSet);
            var activeState = setStore.SetActiveSet("auditoria");
            Assert.Equal("auditoria", activeState.ActiveSetId);

            var exportSet = Path.Combine(dir.FullName, "auditoria.json");
            setStore.ExportSet("auditoria", exportSet);
            setStore.DeleteSet("auditoria");
            Assert.Null(setStore.LoadState().ActiveSetId);
            setStore.ImportSet(exportSet);
            Assert.Contains(setStore.LoadState().Sets, s => s.Id == "auditoria");
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task EmbeddedSearchIndexEmbedsReadsQueriesAndRemovesCleanly()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-index-");
        try
        {
            var sourcePdf = Path.Combine(dir.FullName, "docs.pdf");
            var indexedPdf = Path.Combine(dir.FullName, "docs-indexed.pdf");
            var cleanedPdf = Path.Combine(dir.FullName, "docs-cleaned.pdf");

            File.WriteAllBytes(sourcePdf, BuildTwoPagePdf("Contrato Confidencial 2026 Ok", "Fatura Mensal Ok Referencia"));
            Assert.Null(EmbeddedSearchIndex.TryRead(sourcePdf));

            var noNums = EmbeddedSearchIndex.BuildFromPdf(sourcePdf, includeNumbers: false, ignoreShortWords: true);
            Assert.False(noNums.InvertedTerms.ContainsKey("2026"));
            Assert.False(noNums.InvertedTerms.ContainsKey("ok"));
            Assert.True(noNums.InvertedTerms.ContainsKey("contrato"));

            var embedded = await EmbeddedSearchIndex.EmbedIntoCopyAsync(sourcePdf, indexedPdf, includeNumbers: true, ignoreShortWords: false);
            Assert.Equal(2, embedded.PageCount);
            Assert.True(embedded.InvertedTerms.ContainsKey("2026"));

            var readBack = EmbeddedSearchIndex.TryRead(indexedPdf);
            Assert.NotNull(readBack);
            Assert.Equal(2, readBack!.PageCount);

            var hits = EmbeddedSearchIndex.Search(readBack, "Fatura", matchCase: true, wholeWords: true);
            Assert.Single(hits);
            Assert.Equal(2, hits[0].PageNumber);
            Assert.Equal(1, hits[0].MatchCount);

            Assert.Empty(EmbeddedSearchIndex.Search(readBack, "fatura", matchCase: true));
            Assert.Single(EmbeddedSearchIndex.Search(readBack, "fatura", matchCase: false));

            await EmbeddedSearchIndex.RemoveFromCopyAsync(indexedPdf, cleanedPdf);
            Assert.Null(EmbeddedSearchIndex.TryRead(cleanedPdf));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
