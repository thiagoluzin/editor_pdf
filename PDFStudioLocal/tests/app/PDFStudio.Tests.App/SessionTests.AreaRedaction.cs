using System.IO;
using PDFStudio.Core.Redaction;
using PDFStudio.App;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.Rendering;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private static async Task CloseRedactionWindowAsync(AreaRedactionWindow window)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        window.Close();
        if (window.IsVisible)
        {
            // A second close while the preview is cancelling must still wait for its PDF handle.
            window.Close();
            Assert.True(window.IsVisible);
        }
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
    [Fact]
    public Task CompressionPreviewAndOutputUseThePendingRedactionEvenWhenTheOriginalIsNotSaved() => Sta(async () =>
    {
        using var f = new Fixture();
        const string secret = "CONTA-6921";
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Courier);
        builder.AddPage(225, 140).AddText(secret, 15, new(30, 72), font);
        File.WriteAllBytes(f.Source, builder.Build());
        var original = File.ReadAllBytes(f.Source);
        await f.Open();
        f.Vm.SelectedRedactionPreset = RedactionPreset.Custom;
        f.Vm.RedactionSearchText = secret;
        f.Vm.RedactSensitiveDataCommand.Execute(null);
        Assert.True(f.Vm.HasUnsavedEdits);
        var output = Path.Combine(f.Folder, "comprimido.pdf");
        string? revision = null, identity = null;
        int images = 0;
        SKColor? previewPixel = null;
        Task? dialog = null;
        f.Vm.OpenCompressionRequested += (_, _) => dialog = f.Vm.WithCompressionRevisionAsync(async (path, display, pages) =>
        {
            revision = path;
            identity = display;
            images = pages[0].ImageObjects.Count;
            var service = new PDFStudio.App.Services.CompressionService(f.Service, new PDFStudio.Compression.CompressionWriter(), new PDFStudio.Compression.PdfImageStreamSizer());
            using var preview = service.Renderizar(path, 0, default);
            previewPixel = preview.GetPixel(45, 62);
            await Task.Run(() => service.Comprimir(path, pages, output, PDFStudio.Compression.CompressionProfile.Balanced, default));
        });
        f.Dialogs.Answer = MessageBoxResult.No;
        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)f.Vm.CompressCommand).ExecuteAsync(null);
        Assert.NotNull(dialog);
        await dialog;
        Assert.Equal(f.Vm.Viewer!.FilePath, identity);
        Assert.True(images > 0, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.Equal(SKColors.Black, previewPixel);
        Assert.True(File.Exists(output), f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.False(File.Exists(revision));
        using var pdf = PdfDocument.Open(output);
        Assert.DoesNotContain(secret, pdf.GetPage(1).Text);
        using var image = f.Service.Open(output);
        using var pixels = image.RenderPage(0, 1);
        Assert.Equal(SKColors.Black, pixels.GetPixel(45, 62));
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        Assert.True(f.Vm.HasUnsavedEdits);
    });

    [Fact]
    public Task AddingArchiveMetadataAlsoAppliesPendingRedactionsWithoutRestoringTheSensitiveTitle() => Sta(async () =>
    {
        using var f = new Fixture();
        const string secret = "CLIENTE-7432";
        var document = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = document.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Courier);
        var page = document.AddPage(225, 140);
        page.AddText(secret, 15, new(30, 72), font);
        page.AddText("RECIBO", 12, new(22, 110), font);
        document.DocumentInformation.Title = secret;
        var original = document.Build();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        f.Vm.SelectedRedactionPreset = RedactionPreset.Custom;
        f.Vm.RedactionSearchText = secret;
        f.Vm.RedactSensitiveDataCommand.Execute(null);
        Assert.True(f.Vm.HasUnsavedEdits);
        string output = Path.Combine(f.Folder, secret + ".pdf");
        f.Dialogs.Destination = output;
        await f.Vm.ConvertToPdfAComplianceCommand.ExecuteAsync(null);
        Assert.True(File.Exists(output), f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        var xmp = PDFStudio.Core.Pdf.PdfXmpPacket.Read(output);
        Assert.NotNull(xmp);
        var metadata = System.Xml.Linq.XDocument.Parse(xmp);
        System.Xml.Linq.XNamespace pdfa = "http://www.aiim.org/pdfa/ns/id/";
        Assert.Equal("2", Assert.Single(metadata.Descendants(pdfa + "part")).Value);
        Assert.Equal("B", Assert.Single(metadata.Descendants(pdfa + "conformance")).Value.ToUpperInvariant());
        var objects = System.Text.Json.Nodes.JsonNode.Parse(await ReadQpdfAsync("--json", "--json-key=qpdf", output))!["qpdf"]![1]!.AsObject();
        System.Text.Json.Nodes.JsonNode? Resolve(System.Text.Json.Nodes.JsonNode? item) =>
            item is System.Text.Json.Nodes.JsonValue ? objects["obj:" + item]?["value"] : item;
        var catalog = Resolve(objects["trailer"]!["value"]!["/Root"]);
        var intents = Assert.IsType<System.Text.Json.Nodes.JsonArray>(Resolve(catalog!["/OutputIntents"]));
        var intent = Resolve(Assert.Single(intents));
        var profile = (string?)intent!["/DestOutputProfile"];
        Assert.False(string.IsNullOrWhiteSpace(profile));
        Assert.NotNull(objects["obj:" + profile]!["stream"]);
        Assert.DoesNotContain(secret, xmp);
        using var pdf = PdfDocument.Open(output);
        Assert.DoesNotContain(secret, pdf.GetPage(1).Text);
        Assert.DoesNotContain(secret, pdf.Information.Title ?? "");
        using var render = new PdfiumDocumentService().Open(output);
        using var image = render.RenderPage(0, 1);
        Assert.Equal(SKColors.Black, image.GetPixel(45, 62));
    });

    [Fact]
    public Task RedactionOptionsStayReachableWithThePageVisibleOnASmallWindow() => Sta(async () =>
    {
        using var f = new Fixture();
        var window = new AreaRedactionWindow(f.Source, f.Source, 0, [f.Source])
            { Width = 365, Height = 420, Left = -18000, ShowInTaskbar = false };
        window.Show();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            while (window.PageImage.Source == null) await Task.Delay(20, deadline.Token);
            window.AppearanceOptions.IsExpanded = window.WholePagesOptions.IsExpanded = window.SearchOptions.IsExpanded = true;
            window.UpdateLayout();
            Assert.True(window.OptionsScroll.ScrollableHeight > 0);
            Assert.True(window.PageViewport.ActualHeight > 90);
            window.MarkTextButton.BringIntoView();
            await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            Assert.True(window.OptionsScroll.VerticalOffset > 0);
            Assert.True(window.PublishButton.ActualWidth > 0);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task CustomRedactionCodesRoundTripAndEachMarkedPageKeepsItsOwnReason() => Sta(async () =>
    {
        using var f = new Fixture();
        var original = File.ReadAllBytes(f.Source);
        var selector = new RedactionCodesWindow(RedactionCodesWindow.Foia, []);
        string setPath = Path.Combine(f.Folder, "motivos.txt");
        var window = new AreaRedactionWindow(f.Source, f.Source, 0, [f.Source]) { Left = -18000, ShowInTaskbar = false };
        window.Show();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        async Task Ready()
        {
            while (!window.MarkPagesButton.IsEnabled) await Task.Delay(20, deadline.Token);
        }
        try
        {
            selector.Preset.SelectedIndex = 2;
            Assert.Contains("(k)(3)", selector.Codes);
            selector.CodeLines.Text = "SIG-A\nPESSOAL-B\nSIG-A";
            selector.ExportSet(setPath);
            selector.Preset.SelectedIndex = 1;
            selector.ImportSet(setPath);
            Assert.Equal(new[] { "SIG-A", "PESSOAL-B" }, selector.Codes);
            selector.CodeList.SelectedItems.Add("PESSOAL-B");
            selector.CodeList.SelectedItems.Add("SIG-A");
            window.UseCodes(selector.Codes, selector.SelectedCodes);
            await Ready();
            window.PageRange.Text = "1";
            window.MarkPagesButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Ready();
            selector.CodeList.SelectedItems.Remove("SIG-A");
            window.UseCodes(selector.Codes, selector.SelectedCodes);
            window.PageRange.Text = "2";
            window.MarkPagesButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Ready();
            Assert.Equal(new[] { "SIG-A · PESSOAL-B", "PESSOAL-B" }, window.ActiveAreas.Select(a => a.CodeCaption));
            var areas = window.ActiveAreas.ToArray();
            await Task.Run(() => RedactedPdfPublication.PublishAreas(f.Source, f.Other, areas, deadline.Token));
            using var result = PdfDocument.Open(f.Other);
            Assert.Equal("SIG-A · PESSOAL-B", result.GetPage(1).Text);
            Assert.Equal("PESSOAL-B", result.GetPage(2).Text);
            Assert.Empty(result.GetPage(1).GetImages());
            Assert.Empty(result.GetPage(2).GetImages());
            Assert.Single(result.GetPage(3).GetImages());
            Assert.Equal(original, File.ReadAllBytes(f.Source));
        }
        finally
        {
            while (window.ActiveAreas.Any())
            {
                await Ready();
                window.UndoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            await Ready();
            window.Close();
            selector.Close();
        }
    });

    [Fact]
    public Task OpaqueRedactionWithLabelsRemovesUnderlyingVectorsAnnotationsFormValuesAndStructureText() => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string s) => System.Text.Encoding.ASCII.GetBytes(s);
        string content = "/Span << /MCID 0 /ActualText (SIGILO-REAL) >> BDC 0 0.7 0 rg 0 0 200 160 re f EMC";
        File.WriteAllBytes(f.Source, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R] >> /StructTreeRoot 8 0 R /MarkInfo << /Marked true >> >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 160] /Resources << >> /StructParents 0 /Contents 4 0 R /Annots [5 0 R 6 0 R] >>")),
            (4, B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
            (5, B("<< /Type /Annot /Subtype /Text /Rect [60 60 70 70] /Contents (SIGILO-NOTA) /P 3 0 R >>")),
            (6, B("<< /Type /Annot /Subtype /Widget /FT /Tx /T (SIGILO-CAMPO) /V (SIGILO-VALOR) /Rect [70 60 110 90] /P 3 0 R >>")),
            (7, B("<< /Type /StructElem /S /Span /P 8 0 R /Pg 3 0 R /K 0 /Alt (SIGILO-ALTERNATIVO) >>")),
            (8, B("<< /Type /StructTreeRoot /K [7 0 R] /ParentTree << /Nums [0 [7 0 R]] >> >>"))
        ]));
        byte[] original = File.ReadAllBytes(f.Source);
        var appearance = new RedactionAppearance(new SKColor(25, 53, 92, 35), "RESTRITO", true);
        var area = new RedactedPdfPublication.Area(0, .2, .2, .8, .8);
        await Task.Run(() => RedactedPdfPublication.PublishAreas(f.Source, f.Other, [area], default, null, appearance));
        using var clean = PdfDocument.Open(f.Other);
        var page = clean.GetPage(1);
        Assert.Empty(page.GetAnnotations());
        Assert.Empty(page.Letters);
        Assert.Null(clean.Structure.Trailer.PreviousCrossReferenceOffset);
        Assert.DoesNotContain("StructTreeRoot", clean.Structure.Catalog.CatalogDictionary.Data.Keys);
        Assert.DoesNotContain("AcroForm", clean.Structure.Catalog.CatalogDictionary.Data.Keys);
        Assert.DoesNotContain("SIGILO-", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(f.Other)));
        Assert.True(Assert.Single(page.GetImages()).TryGetPng(out var png));
        using var bitmap = SKBitmap.Decode(png);
        var background = bitmap.GetPixel(bitmap.Width / 10, bitmap.Height / 2);
        Assert.True(background.Green > 150 && background.Red < 10);
        var fill = bitmap.GetPixel((int)(bitmap.Width * .21), (int)(bitmap.Height * .21));
        Assert.InRange(fill.Red, 23, 27);
        Assert.InRange(fill.Blue, 89, 95);
        bool captionAt(double start, double end)
        {
            for (int y = (int)(bitmap.Height * start); y < bitmap.Height * end; y++)
            for (int x = (int)(bitmap.Width * .2); x < bitmap.Width * .8; x++)
            {
                var dot = bitmap.GetPixel(x, y);
                if (dot.Red > 230 && dot.Green > 230 && dot.Blue > 230) return true;
            }
            return false;
        }
        Assert.True(captionAt(.2, .49));
        Assert.True(captionAt(.51, .8));
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task AutomaticRedactionKeepsTextBetweenRepeatedMatchesInItsOriginalPosition() => Sta(async () =>
    {
        using var f = new Fixture();
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        var page = builder.AddPage(450, 120);
        page.AddText("INICIO 00011122233 PUBLICO 12.ABC.345/01DE-35 FINAL", 13, new(15, 75), font);
        File.WriteAllBytes(f.Source, builder.Build());
        var original = File.ReadAllBytes(f.Source);
        var areas = PdfTextRegionSearch.FindPattern(f.Source, RedactionPreset.AllSensitiveBrazil, "", 0, false, default);
        Assert.True(areas.Count >= 2);
        var model = new PDFStudio.Analysis.PdfAnalyzer().Analyze(f.Source);
        await Task.Run(() => PDFStudio.Core.Automation.ActionWizardEngine.Execute(f.Source, f.Other, model.Pages,
            new("Tarjar", "", [new(PDFStudio.Core.Automation.ActionWizardStepKind.TrueRedactionCpfEmail)])));
        using var output = PdfDocument.Open(f.Other);
        Assert.Empty(output.GetPage(1).Letters);
        Assert.True(Assert.Single(output.GetPage(1).GetImages()).TryGetPng(out var png));
        using var final = SKBitmap.Decode(png);
        using var doc = new PdfiumDocumentService().Open(f.Source);
        using var before = doc.RenderPage(0, 300d / 72);
        foreach (var word in new[] { "INICIO", "PUBLICO", "FINAL", "00011122233", "12.ABC.345/01DE-35" })
        {
            var rect = Assert.Single(Assert.Single(PdfTextRegionSearch.Find(f.Source, word, 0, true, default)).Rectangles);
            bool personal = char.IsDigit(word[0]);
            for (int y = (int)Math.Ceiling(rect.Y * final.Height); y < (int)((rect.Y + rect.Height) * final.Height); y++)
            for (int x = (int)Math.Ceiling(rect.X * final.Width); x < (int)((rect.X + rect.Width) * final.Width); x++)
                Assert.Equal(personal ? SKColors.Black : before.GetPixel(x, y), final.GetPixel(x, y));
        }
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task BrazilianPatternMarksEveryOccurrenceAndKeepsOnlyTheRequestedSuffix() => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var sample = Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/redaction-searchable.pdf");
        var encoding = System.Text.Encoding.Latin1;
        var content = encoding.GetString(File.ReadAllBytes(sample)).Replace("PUBLIC DATA", "00011122233").Replace("SEGREDO 4827", "99988877766 ");
        File.WriteAllBytes(f.Source, encoding.GetBytes(content));
        var window = new AreaRedactionWindow(f.Source, f.Source, 0, [f.Source]) { Left = -20000, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        try
        {
            var mark = (Button)window.FindName("MarkTextButton");
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (!mark.IsEnabled) await Task.Delay(20, deadline.Token);
            var picker = (ComboBox)window.FindName("PatternPicker");
            picker.SelectedItem = picker.Items.Cast<ComboBoxItem>().Single(v => Equals(v.Tag, "Cpf"));
            ((TextBox)window.FindName("KeepSuffix")).Text = "4";
            mark.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            while (!mark.IsEnabled) await Task.Delay(20, deadline.Token);
            var marks = window.ActiveAreas.ToArray();
            Assert.Equal(2, marks.Length);
            var expected = new[] { "00011122233", "99988877766" }.SelectMany(value =>
                PdfTextRegionSearch.Find(f.Source, value, 4, true, default).SelectMany(RedactedPdfPublication.Area.FromMatch)).ToArray();
            Assert.Equal(expected, marks);
            await Task.Run(() => RedactedPdfPublication.PublishAreas(f.Source, f.Other, marks, deadline.Token));
            using var output = PdfDocument.Open(f.Other);
            Assert.Empty(output.GetPage(1).Letters);
            var image = Assert.Single(output.GetPage(1).GetImages());
            Assert.True(image.TryGetPng(out var png));
            using var bitmap = SKBitmap.Decode(png);
            foreach (var area in marks)
                Assert.Equal(SKColors.Black, bitmap.GetPixel((int)(bitmap.Width * (area.Left + area.Right) / 2),
                    (int)(bitmap.Height * (area.Top + area.Bottom) / 2)));
        }
        finally
        {
            var undo = (Button)window.FindName("UndoButton");
            if (undo.IsEnabled) undo.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await CloseRedactionWindowAsync(window);
        }
    });

    [Fact]
    public Task BatchRedactionPublishesOnlyMatchingDocumentsFromTheSelectedFolder() => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var sample = Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/redaction-searchable.pdf");
        string sources = Directory.CreateDirectory(Path.Combine(f.Folder, "recebidos")).FullName;
        string published = Path.Combine(f.Folder, "publicados");
        foreach (string name in new[] { "a.pdf", "b.pdf" }) File.Copy(sample, Path.Combine(sources, name));
        File.Copy(f.Other, Path.Combine(sources, "outro.pdf"));
        var request = new PDFStudio.Batch.BatchRequest(PDFStudio.Batch.BatchOperation.TarjarTexto, [sources], published, TextoParaTarjar: "SEGREDO");
        Assert.Empty(PDFStudio.Batch.BatchValidator.Bloqueios(request));
        Assert.NotEmpty(PDFStudio.Batch.BatchValidator.Bloqueios(request with { TextoParaTarjar = "" }));
        var plan = PDFStudio.Batch.BatchPlanner.Plan(request.Arquivos, request.Operacao, published);
        var execute = new PDFStudio.App.Services.BatchOperationFactory(new PDFStudio.Security.PdfProtector()).Criar(request);
        var report = await PDFStudio.Batch.BatchRunner.RunAsync(plan.Items, execute);
        Assert.Equal(2, report.Concluidos);
        Assert.Contains("Nenhuma ocorrência", Assert.Single(report.Falhas).Motivo);
        Assert.False(File.Exists(Path.Combine(published, "outro.pdf")));
        foreach (string name in new[] { "a.pdf", "b.pdf" })
        {
            Assert.Equal(File.ReadAllBytes(sample), File.ReadAllBytes(Path.Combine(sources, name)));
            using var clean = PdfDocument.Open(Path.Combine(published, name));
            Assert.Empty(clean.GetPage(1).Letters);
            var picture = Assert.Single(clean.GetPage(1).GetImages());
            Assert.True(picture.TryGetPng(out var png));
            using var pixels = SKBitmap.Decode(png);
            var rect = Assert.Single(PdfTextRegionSearch.Find(sample, "SEGREDO", 0, false, default)).Rectangles[0];
            Assert.Equal(SKColors.Black, pixels.GetPixel((int)((rect.X + rect.Width / 2) * pixels.Width), (int)((rect.Y + rect.Height / 2) * pixels.Height)));
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task MarkTextCanKeepTheLastFourCharactersOnNormalAndRotatedPages(bool rotated) => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var sample = Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/redaction-searchable.pdf");
        if (rotated)
        {
            var pages = new PDFStudio.Core.Editing.PageSequence(1);
            pages.ApplyRotate([pages.Visible[0].Id], 1);
            new PDFStudio.Core.Editing.IncrementalPatchWriter().Apply(sample, f.Source, [], pages);
        }
        else File.Copy(sample, f.Source, true);
        var window = new AreaRedactionWindow(f.Source, f.Source, 0, [f.Source]) { Left = -20000, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        var mark = (Button)window.FindName("MarkTextButton");
        var undo = (Button)window.FindName("UndoButton");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            while (!mark.IsEnabled) await Task.Delay(20, timeout.Token);
            ((TextBox)window.FindName("SearchPhrase")).Text = "segredo 4827";
            ((TextBox)window.FindName("KeepSuffix")).Text = "4";
            mark.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            while (!mark.IsEnabled) await Task.Delay(20, timeout.Token);
            var areas = window.ActiveAreas.ToArray();
            Assert.True(areas.Length > 0, ((TextBlock)window.FindName("Status")).Text);
            await Task.Run(() => RedactedPdfPublication.PublishAreas(f.Source, f.Other, areas, timeout.Token));
            using var output = PdfDocument.Open(f.Other);
            Assert.Empty(output.GetPage(1).Letters);
            var image = Assert.Single(output.GetPage(1).GetImages());
            Assert.True(image.TryGetPng(out var png));
            using var actual = SKBitmap.Decode(png);
            using var reader = new PdfiumDocumentService().Open(f.Source);
            using var expected = reader.RenderPage(0, 300d / 72);
            foreach (var term in new[] { "SEGREDO", "827", "PUBLIC DATA" })
            {
                var rect = Assert.Single(PdfTextRegionSearch.Find(f.Source, term, 0, false, timeout.Token)).Rectangles.First();
                var colors = new HashSet<SKColor>();
                for (int y = (int)Math.Ceiling(rect.Y * actual.Height) + 1; y < (rect.Y + rect.Height) * actual.Height - 1; y++)
                    for (int x = (int)Math.Ceiling(rect.X * actual.Width) + 1; x < (rect.X + rect.Width) * actual.Width - 1; x++)
                    {
                        var color = actual.GetPixel(x, y);
                        colors.Add(color);
                        Assert.Equal(term == "SEGREDO" ? SKColors.Black : expected.GetPixel(x, y), color);
                    }
                if (term != "SEGREDO") Assert.True(colors.Count > 1, term);
            }
        }
        finally
        {
            if (undo.IsEnabled) undo.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await CloseRedactionWindowAsync(window);
        }
    });

    [Fact]
    public Task WholePagesAreMarkedTogetherAndPublishWithoutSourceTextImagesOrOcr() => Sta(async () =>
    {
        using var f = new Fixture();
        var original = File.ReadAllBytes(f.Source);
        var window = new AreaRedactionWindow(f.Source, f.Source, 0, [f.Source]) { Left = -20000, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        async Task Click(string name)
        {
            var button = (Button)window.FindName(name);
            while (!button.IsEnabled) await Task.Delay(20, timeout.Token);
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }
        try
        {
            var range = (TextBox)window.FindName("PageRange");
            range.Text = "1, 9";
            await Click("MarkPagesButton");
            Assert.Empty(window.ActiveAreas);
            range.Text = "1, 3";
            await Click("MarkPagesButton");
            Assert.Equal(new[] { 0, 2 }, window.ActiveAreas.Select(a => a.PageIndex));
            await Click("UndoButton");
            Assert.Empty(window.ActiveAreas);
            await Click("RedoButton");
            var areas = window.ActiveAreas.ToArray();
            Assert.Equal(2, areas.Length);
            var recognized = new List<int>();
            await Task.Run(() => RedactedPdfPublication.PublishAreas(f.Source, f.Other, areas, timeout.Token, (bitmap, page, token) =>
            {
                recognized.Add(page);
                return new PDFStudio.DocumentModel.OcrPage { PageIndex = page, BitmapWidth = bitmap.Width, BitmapHeight = bitmap.Height, Objects = [] };
            }));
            Assert.Equal(new[] { 1 }, recognized);
            using var result = new PdfiumDocumentService().Open(f.Other);
            using var parsed = PdfDocument.Open(f.Other);
            foreach (int i in new[] { 0, 2 })
            {
                Assert.Empty(parsed.GetPage(i + 1).Letters);
                Assert.Empty(parsed.GetPage(i + 1).GetImages());
                using var pixels = result.RenderPage(i, 1);
                Assert.All(pixels.Pixels.Distinct(), c => Assert.Equal(SKColors.Black, c));
            }
            Assert.Single(parsed.GetPage(2).GetImages());
            Assert.Equal(original, File.ReadAllBytes(f.Source));
        }
        finally
        {
            if (window.ActiveAreas.Any()) await Click("UndoButton");
            await CloseRedactionWindowAsync(window);
        }
    });

    [Fact]
    public Task SearchableRedactionRecognizesOnlyBurnedPixelsAndDiscardsOverlappingOcrResults() => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var source = Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/redaction-searchable.pdf");
        using var engine = new PDFStudio.OCR.RapidOcrEngine(PDFStudio.OCR.OcrModelSet.FromDirectory(Path.Combine(root.FullName, "models/ocr")),
            new PDFStudio.OCR.OcrEngineOptions { IntraOpThreads = 1, InterOpThreads = 1 });
        await Task.Run(() => RedactedPdfPublication.PublishAreas(source, f.Other, [new(0, 0.01, 0.6, .99, .98)], default,
            (bmp, page, token) =>
            {
                Assert.Equal(SKColors.Black, bmp.GetPixel(bmp.Width / 2, (int)(bmp.Height * .8)));
                var actual = engine.Recognize(bmp, page, ct: token);
                Assert.Contains(actual.Objects, o => o.Text.Contains("PUBLIC"));
                var crossing = new PDFStudio.DocumentModel.OCRObject { Id = "cross", PageIndex = 0, Text = "EXCLUIR",
                    X = 12, Y = bmp.Height * .55, Width = 200, Height = bmp.Height * .1 };
                return new PDFStudio.DocumentModel.OcrPage { PageIndex = page, Objects = [.. actual.Objects, crossing],
                    BitmapWidth = actual.BitmapWidth, BitmapHeight = actual.BitmapHeight };
            }));
        using var pdf = PdfDocument.Open(f.Other);
        Assert.Null(pdf.Structure.Trailer.PreviousCrossReferenceOffset);
        Assert.Contains("PUBLIC", pdf.GetPage(1).Text);
        Assert.DoesNotContain("EXCLUIR", pdf.GetPage(1).Text);
        Assert.DoesNotContain("SEGREDO", pdf.GetPage(1).Text);
        Assert.DoesNotContain("4827", pdf.GetPage(1).Text);
    });

    [Fact]
    public Task DrawnRedactionBurnsTheRegionIntoTheEmbeddedImageAndPreservesOtherPages() => Sta(async () =>
    {
        using var f = new Fixture();
        var original = File.ReadAllBytes(f.Source);
        var area = new RedactedPdfPublication.Area(1, 0.34, 0.27, 0.65, 0.72);
        await Task.Run(() => RedactedPdfPublication.PublishAreas(f.Source, f.Other, [area], default));
        using (var parsed = PdfDocument.Open(f.Other))
        {
            Assert.Equal(3, parsed.NumberOfPages);
            Assert.Null(parsed.Structure.Trailer.PreviousCrossReferenceOffset);
            using var source = new PdfiumDocumentService().Open(f.Source);
            for (var i = 0; i < 3; i++)
            {
                var page = parsed.GetPage(i + 1);
                Assert.Empty(page.Letters);
                var image = Assert.Single(page.GetImages());
                Assert.True(image.TryGetPng(out var png));
                using var pixels = SKBitmap.Decode(png!);
                using var reference = source.RenderPage(i, 300.0 / 72);
                var center = pixels.GetPixel(pixels.Width / 2, pixels.Height / 2);
                Assert.Equal(i == 1 ? SKColors.Black : reference.GetPixel(reference.Width / 2, reference.Height / 2), center);
                Assert.Equal(reference.GetPixel(reference.Width / 20, reference.Height / 2), pixels.GetPixel(pixels.Width / 20, pixels.Height / 2));
            }
        }
        var previous = File.ReadAllBytes(f.Other);
        Assert.Throws<ArgumentOutOfRangeException>(() => RedactedPdfPublication.PublishAreas(f.Source, f.Other, [area with { PageIndex = 3 }], default));
        Assert.Throws<OperationCanceledException>(() => RedactedPdfPublication.PublishAreas(f.Source, f.Other, [area], new(true)));
        Assert.Equal(previous, File.ReadAllBytes(f.Other));
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });
}
