using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Controls;
using System.IO.Compression;
using System.Xml.Linq;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.App.ViewModels;
using PDFStudio.Core.Editing;
using PDFStudio.OCR;
using SkiaSharp;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private static byte[] ExportSampleWithScan()
    {
        var builder = new PdfDocumentBuilder();
        var normal = builder.AddStandard14Font(Standard14Font.Helvetica);
        var bold = builder.AddStandard14Font(Standard14Font.HelveticaBold);
        var first = builder.AddPage(300, 150);
        first.AddText("Relatorio", 24, new(18, 110), bold);
        first.AddText("Entrada *literal*", 12, new(18, 74), normal);
        builder.AddPage(300, 150).AddText("FORA", 14, new(18, 75), normal);
        var last = builder.AddPage(300, 150);
        using var image = new SKBitmap(600, 300);
        using var canvas = new SKCanvas(image);
        using var face = SKTypeface.FromFamilyName("Arial");
        using var font = new SKFont(face, 52);
        using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        canvas.Clear(SKColors.White);
        canvas.DrawText("CONTRATO", 25, 148, SKTextAlign.Left, font, ink);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        last.AddPng(png.ToArray(), new PdfRectangle(0, 0, 300, 150));
        return builder.Build();
    }

    [Fact]
    public Task MarkdownExportKeepsPendingTextEscapesMarkupAndRecognizesOnlySelectedScans() => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] baseline = ExportSampleWithScan();
        File.WriteAllBytes(f.Source, baseline);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        viewer.SelectAdjacentObject(1);
        viewer.EditSelectedTextCommand.Execute(null);
        viewer.TextDraft!.Text = "Revisado";
        Assert.True(f.Vm.RecognizeScansOnExport);
        await f.Vm.ExportDocumentPagesAsync(new("md", "1,3"), f.Folder);
        var result = Directory.GetFiles(f.Folder, "*.md", SearchOption.AllDirectories);
        Assert.True(result.Length == 1, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        string text = File.ReadAllText(result[0]);
        Assert.DoesNotContain("FORA", text);
        Assert.DoesNotContain("Relatorio", text);
        Assert.Contains("Revisado", text);
        Assert.Contains(@"\*literal\*", text);
        Assert.Contains("---", text);
        Assert.Contains("CONTRATO", text);
        Assert.True(text.IndexOf("Revisado", StringComparison.Ordinal) < text.IndexOf("CONTRATO", StringComparison.Ordinal));
        Assert.True(f.Vm.HasUnsavedEdits);
        Assert.Equal(baseline, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task ScannedTextExportsAsEditableWordAndPowerPointWithoutChangingThePdf() => Sta(async () =>
    {
        using var f = new Fixture();
        var bytes = ExportSampleWithScan();
        File.WriteAllBytes(f.Source, bytes);
        await using var model = new MainViewModel(f.Service, f.Dialogs, f.Dialogs, f.Dialogs, new PDFStudio.Office.OfficeExportPipeline(),
            new EditableCopyPreparer(new QpdfTool()), dialogs: f.Dialogs);
        await model.OpenFileAsync(f.Source);
        foreach (bool word in new[] { true, false })
        {
            string destination = Path.Combine(f.Folder, word ? "editavel.docx" : "editavel.pptx");
            f.Dialogs.OfficeDestination = destination;
            await (word ? model.ExportWordCommand : model.ExportPowerPointEditableCommand).ExecuteAsync(null);
            Assert.True(File.Exists(destination), f.Dialogs.LastMessage ?? model.StatusText);
            using var zip = ZipFile.OpenRead(destination);
            var entries = word ? new[] { zip.GetEntry("word/document.xml")! } :
                zip.Entries.Where(e => e.FullName.StartsWith("ppt/slides/slide") && e.FullName.EndsWith(".xml")).ToArray();
            var words = entries.SelectMany(entry =>
            {
                using var stream = entry.Open();
                return XDocument.Load(stream).Descendants().Where(n => n.Name.LocalName == "t").Select(n => n.Value).ToArray();
            }).ToArray();
            Assert.Contains(words, v => v.Contains("CONTRATO"));
            Assert.Contains(words, v => v.Contains("FORA"));
        }
        Assert.False(model.HasUnsavedEdits);
        Assert.Equal(bytes, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task ExportingWithOcrKeepsThePriorOutputOnCancelAndExcludesPendingRedactions() => Sta(async () =>
    {
        using var f = new Fixture();
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach (string title in new[] { "Relatorio", "FORA", "CONTRATO" })
            builder.AddPage(280, 150).AddText(title, 24, new(20, 80), font);
        var bytes = builder.Build();
        File.WriteAllBytes(f.Source, bytes);
        await f.Open();
        string existing = Directory.CreateDirectory(Path.Combine(f.Folder, "source - TXT")).FullName;
        string prior = Path.Combine(existing, "texto.txt");
        File.WriteAllText(prior, "Versão aprovada");
        var pending = f.Vm.ExportDocumentPagesAsync(new("txt"), f.Folder);
        Assert.True(f.Vm.OcrCancelCommand.CanExecute(null));
        f.Vm.OcrCancelCommand.Execute(null);
        await pending;
        Assert.Contains("cancelada", f.Vm.StatusText);
        Assert.Equal("Versão aprovada", File.ReadAllText(prior));
        Assert.False(Directory.Exists(existing + " (2)"));
        f.Vm.SelectedRedactionPreset = PDFStudio.Core.Redaction.RedactionPreset.Custom;
        f.Vm.RedactionSearchText = "Relatorio";
        f.Vm.RedactSensitiveDataCommand.Execute(null);
        Assert.True(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        await f.Vm.ExportDocumentPagesAsync(new("txt", "1,3"), f.Folder);
        string output = File.ReadAllText(Path.Combine(existing + " (2)", "texto.txt"));
        Assert.DoesNotContain("Relatorio", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("FORA", output);
        Assert.Contains("CONTRATO", output);
        Assert.True(f.Vm.HasUnsavedEdits);
        Assert.Equal(bytes, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task ExportRemembersOcrOptOutAndPreservesManuallyCorrectedScanText() => Sta(async () =>
    {
        using var files = new Fixture();
        var preferences = Path.Combine(files.Folder, "preferencias.json");
        using (var first = new Fixture(new DocumentHistory(preferences)))
            first.Vm.RecognizeScansOnExport = false;
        using var reopened = new Fixture(new DocumentHistory(preferences));
        Assert.False(reopened.Vm.RecognizeScansOnExport);
        File.WriteAllBytes(reopened.Source, ExportSampleWithScan());
        await reopened.Open();
        await reopened.Vm.ExportDocumentPagesAsync(new("txt", "1,3"), reopened.Folder);
        var text = File.ReadAllText(Assert.Single(Directory.GetFiles(reopened.Folder, "texto.txt", SearchOption.AllDirectories)));
        Assert.Contains("Relatorio", text);
        Assert.DoesNotContain("CONTRATO", text);

        new IncrementalPatchWriter().ApplySearchableLayer(reopened.Source, files.Source,
            [new SearchablePageText(2, [new(12, 70, 140, 20, "REVISAO MANUAL")])]);
        var original = File.ReadAllBytes(files.Source);
        await files.Open();
        files.Vm.RecognizeScansOnExport = true;
        await files.Vm.ExportDocumentPagesAsync(new("txt", "3"), files.Folder);
        var reviewed = File.ReadAllText(Assert.Single(Directory.GetFiles(files.Folder, "texto.txt", SearchOption.AllDirectories)));
        Assert.Equal("REVISAO MANUAL", reviewed.Trim());
        Assert.Equal(original, File.ReadAllBytes(files.Source));
    });

    [Fact]
    public Task ScannedTableExportsToAnExcelSheetWithEditableNumericCells() => Sta(async () =>
    {
        using var f = new Fixture();
        using var raster = new SKBitmap(1000, 440);
        using var canvas = new SKCanvas(raster);
        using var typeface = SKTypeface.FromFamilyName("Arial");
        using var font = new SKFont(typeface, 42);
        using var ink = new SKPaint { IsAntialias = true, Color = SKColors.Black };
        string[][] rows = [["ITEM", "QTDE", "TOTAL"], ["ALFA", "150", "300"], ["BETA", "250", "500"], ["GAMA", "350", "700"]];
        canvas.Clear(SKColors.White);
        for (int row = 0; row < rows.Length; row++)
            for (int col = 0; col < rows[row].Length; col++)
                canvas.DrawText(rows[row][col], 35 + 330 * col, 80 + 90 * row, SKTextAlign.Left, font, ink);
        using var png = raster.Encode(SKEncodedImageFormat.Png, 100);
        var builder = new PdfDocumentBuilder();
        builder.AddPage(500, 220).AddPng(png.ToArray(), new PdfRectangle(0, 0, 500, 220));
        var source = builder.Build();
        File.WriteAllBytes(f.Source, source);
        await using var model = new MainViewModel(f.Service, f.Dialogs, f.Dialogs, f.Dialogs, new PDFStudio.Office.OfficeExportPipeline(),
            new EditableCopyPreparer(new QpdfTool()), dialogs: f.Dialogs);
        await model.OpenFileAsync(f.Source);
        string target = Path.Combine(f.Folder, "tabela.xlsx");
        f.Dialogs.OfficeDestination = target;
        await model.ExportExcelCommand.ExecuteAsync(null);
        Assert.True(File.Exists(target), f.Dialogs.LastMessage ?? model.StatusText);
        using var zip = ZipFile.OpenRead(target);
        using var xml = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var cells = XDocument.Load(xml).Descendants().Where(n => n.Name.LocalName == "c")
            .ToDictionary(n => (string)n.Attribute("r")!);
        Assert.Equal(12, cells.Count);
        for (int row = 0; row < rows.Length; row++)
        {
            for (int col = 0; col < rows[row].Length; col++)
            {
                var cell = cells[$"{(char)('A' + col)}{row + 1}"];
                Assert.Equal(rows[row][col], cell.Value);
                if (row > 0 && col > 0) Assert.True((string?)cell.Attribute("t") is null or "n");
            }
        }
        Assert.Equal(source, File.ReadAllBytes(f.Source));
    });

    [Theory]
    [InlineData("html")]
    [InlineData("rtf")]
    public Task FormattedExportRecognizesAnUnsavedDuplicateScanAtItsNewPageNumber(string format) => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] source = ExportSampleWithScan();
        File.WriteAllBytes(f.Source, source);
        await f.Open();
        f.Vm.Thumbnails!.SelectedIndex = 2;
        f.Vm.Thumbnails.DuplicateCommand.Execute(null);
        Assert.Equal(4, f.Vm.CurrentRevisionPageCount);
        await f.Vm.ExportDocumentPagesAsync(new(format, "4"), f.Folder);
        var outputs = Directory.GetFiles(f.Folder, "*." + format, SearchOption.AllDirectories);
        Assert.True(outputs.Length == 1, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        string content;
        if (format == "html")
            content = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(outputs[0]), "<[^>]*>", ""));
        else
        {
            using var file = File.OpenRead(outputs[0]);
            var flow = new System.Windows.Documents.FlowDocument();
            var range = new System.Windows.Documents.TextRange(flow.ContentStart, flow.ContentEnd);
            range.Load(file, DataFormats.Rtf);
            content = range.Text;
        }
        Assert.Contains("CONTRATO", content);
        Assert.DoesNotContain("FORA", content);
        Assert.Equal(source, File.ReadAllBytes(f.Source));
        Assert.True(f.Vm.HasUnsavedEdits);
    });

    [Fact]
    public Task ExportingASignedScanRecognizesTextAndPreservesTheOriginalSignature() => Sta(async () =>
    {
        using var f = new Fixture();
        File.WriteAllBytes(f.Other, ExportSampleWithScan());
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=Teste de exportação", key,
            System.Security.Cryptography.HashAlgorithmName.SHA256);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1));
        PDFStudio.Core.Signatures.PdfDigitalSigner.SignPdf(f.Other, f.Source, cert, pageIndex: 1);
        var signed = File.ReadAllBytes(f.Source);
        await f.Open();
        await f.Vm.SignatureCheck;
        await f.Vm.ExportDocumentPagesAsync(new("txt", "3"), f.Folder);
        var files = Directory.GetFiles(f.Folder, "*.txt", SearchOption.AllDirectories);
        Assert.True(files.Length == 1, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.Contains("CONTRATO", File.ReadAllText(files[0]));
        Assert.Equal(signed, File.ReadAllBytes(f.Source));
        Assert.True(Assert.Single(PDFStudio.Core.Signatures.PdfDigitalSigner.VerifyPdfSignatures(f.Source)).IsValid);
        Assert.False(f.Vm.HasUnsavedEdits);
    });

    [Fact]
    public Task RefusedReportPublicationRestoresThePreviousWordFileAndExportCanBeRetried() => Sta(async () =>
    {
        using var f = new Fixture();
        await using var model = new MainViewModel(f.Service, f.Dialogs, f.Dialogs, f.Dialogs, new PDFStudio.Office.OfficeExportPipeline(),
            new EditableCopyPreparer(new QpdfTool()), dialogs: f.Dialogs);
        await model.OpenFileAsync(f.Source);
        string target = Path.Combine(f.Folder, "anterior.docx");
        byte[] previous = [1, 4, 7];
        File.WriteAllBytes(target, previous);
        f.Dialogs.OfficeDestination = target;
        using (var locked = File.Open(target + ".relatorio.txt", FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await model.ExportWordCommand.ExecuteAsync(null);
            Assert.Contains("Falha", model.StatusText);
            Assert.Equal(previous, File.ReadAllBytes(target));
        }
        await model.ExportWordCommand.ExecuteAsync(null);
        using var package = ZipFile.OpenRead(target);
        Assert.NotNull(package.GetEntry("word/document.xml"));
        Assert.NotEmpty(File.ReadAllText(target + ".relatorio.txt"));
        Assert.Empty(Directory.GetDirectories(f.Folder, ".pdfstudio-office-*"));
    });

    [Fact]
    public Task ExportSettingsRememberResolutionPerFormatWithoutReusingThePreviousPageRange() => Sta(async () =>
    {
        using var f = new Fixture();
        var history = new DocumentHistory(Path.Combine(f.Folder, "preferencias.json"));
        await f.Open();
        PageExportWindow Pick(string format, Action<PageExportWindow> configure)
        {
            var window = new PageExportWindow(3, history, true, OcrRecognitionProfile.Default, _ => f.Folder)
                { Left = -16000, ShowActivated = false, ShowInTaskbar = false };
            window.Loaded += (_, _) =>
            {
                window.Format.SelectedItem = window.Format.Items.Cast<ComboBoxItem>().Single(i => Equals(i.Tag, format));
                configure(window);
                Descendants<Button>(window).Single(b => b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            Assert.True(window.ShowDialog());
            return window;
        }
        var jpg = Pick("jpeg", w => { w.Dpi.Text = "72"; w.Quality.Text = "38"; w.PageRange.Text = "2"; });
        await f.Vm.ExportDocumentPagesAsync(jpg.Options!, f.Folder);
        var exported = Assert.Single(Directory.GetFiles(f.Folder, "*.jpg", SearchOption.AllDirectories));
        using var bitmap = SKBitmap.Decode(exported);
        using var pdf = f.Service.Open(f.Source);
        Assert.Equal((int)Math.Ceiling(pdf.GetPageSize(1).Width), bitmap.Width);
        Pick("png", w => { Assert.Equal("150", w.Dpi.Text); w.Dpi.Text = "144"; });
        var next = Pick("jpeg", w => { Assert.Equal("72", w.Dpi.Text); Assert.Equal("38", w.Quality.Text); Assert.Equal("", w.PageRange.Text); });
        Assert.Equal(38, next.Options!.Quality);
        Pick("md", w => { Assert.True(w.TextOptions.IsVisible); Assert.False(w.RasterOptions.IsVisible); });
        Assert.Empty(history.Read().ExportSettings["jpeg"].Pages);
    });

    [Fact]
    public Task ExtractingEmbeddedImagesKeepsJpegBytesAndFiltersByPageAndOriginalSize() => Sta(async () =>
    {
        using var f = new Fixture();
        var doc = new PdfDocumentBuilder();
        using var photo = new SkiaSharp.SKBitmap(24, 16);
        photo.Erase(SkiaSharp.SKColors.Brown);
        using var encoded = photo.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 78);
        var bytes = encoded.ToArray();
        var box = new PdfRectangle(10, 10, 130, 70);
        var first = doc.AddPage(200, 150).AddJpeg(bytes, box);
        using var tiny = new SkiaSharp.SKBitmap(3, 3);
        tiny.Erase(SkiaSharp.SKColors.Red);
        using var png = tiny.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        doc.AddPage(200, 150).AddPng(png.ToArray(), box);
        var last = doc.AddPage(200, 150);
        last.AddJpeg(first, box);
        last.AddPng(png.ToArray(), box);
        var original = doc.Build();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        await f.Vm.ExportDocumentPagesAsync(new("images", "1-3", MinimumImageSize: 5), f.Folder);
        var output = Assert.Single(Directory.GetDirectories(f.Folder, "* - Imagens incorporadas"));
        var exported = Assert.Single(Directory.GetFiles(output));
        Assert.Equal(".jpg", Path.GetExtension(exported));
        Assert.Equal(bytes, File.ReadAllBytes(exported));
        await f.Vm.ExportDocumentPagesAsync(new("images", "2"), f.Folder);
        var second = Assert.Single(Directory.GetDirectories(f.Folder, "* - Imagens incorporadas (2)"));
        using var extracted = SkiaSharp.SKBitmap.Decode(Assert.Single(Directory.GetFiles(second)));
        Assert.Equal((3, 3), (extracted.Width, extracted.Height));
        Assert.Equal(SkiaSharp.SKColors.Red, extracted.GetPixel(1, 1));
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task FormattedHtmlAndRtfIncludeSelectedEditedPagesAndKeepColorAndAccents() => Sta(async () =>
    {
        using var f = new Fixture();
        var doc = new PdfDocumentBuilder();
        var font = doc.AddStandard14Font(Standard14Font.HelveticaBold);
        var first = doc.AddPage(200, 180);
        first.SetTextAndFillColor(220, 20, 80);
        first.AddText("Anterior", 13, new PdfPoint(15, 90), font);
        using var picture = new SkiaSharp.SKBitmap(12, 8);
        picture.Erase(SkiaSharp.SKColors.Teal);
        using var png = picture.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        first.AddPng(png.ToArray(), new PdfRectangle(15, 12, 45, 32));
        doc.AddPage(200, 180).AddText("Ignorar", 13, new PdfPoint(15, 90), font);
        var embedded = doc.AddTrueTypeFont(File.ReadAllBytes(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arialbd.ttf")));
        doc.AddPage(200, 180).AddText("Revisão final", 13, new PdfPoint(15, 90), embedded);
        var baseline = doc.Build();
        File.WriteAllBytes(f.Source, baseline);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        viewer.SelectAdjacentObject(1);
        viewer.EditSelectedTextCommand.Execute(null);
        viewer.TextDraft!.Text = "Atual";
        foreach (var format in new[] { "html", "rtf" })
        {
            await f.Vm.ExportDocumentPagesAsync(new(format, "1,3"), f.Folder);
            var result = Directory.GetFiles(f.Folder, "*." + format, SearchOption.AllDirectories);
            Assert.True(result.Length == 1, f.Dialogs.LastMessage ?? f.Vm.StatusText);
            var content = File.ReadAllText(result[0]);
            if (format == "html")
            {
                Assert.Contains("data:image/", content);
                Assert.Contains("#dc1450", content, StringComparison.OrdinalIgnoreCase);
                var body = System.Text.RegularExpressions.Regex.Match(content, @"<body[^>]*>([\s\S]*)</body>", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                Assert.True(body.Success);
                content = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(body.Groups[1].Value, "<[^>]*>", ""));
                Assert.Contains("Revisão final", content);
            }
            else
            {
                Assert.Contains(@"\red220\green20\blue80", content);
                using var file = File.OpenRead(result[0]);
                var rtf = new System.Windows.Documents.FlowDocument();
                var range = new System.Windows.Documents.TextRange(rtf.ContentStart, rtf.ContentEnd);
                range.Load(file, System.Windows.DataFormats.Rtf);
                content = range.Text;
                Assert.Contains("Revisão final", content);
            }
            Assert.Contains("Atual", content);
            Assert.DoesNotContain("Ignorar", content);
            Assert.DoesNotContain("Anterior", content);
        }
        Assert.Equal(baseline, File.ReadAllBytes(f.Source));
        Assert.True(f.Vm.HasUnsavedEdits);
    });

    [Fact]
    public Task ExportingSelectedPagesAsPngJpegTiffAndTextUsesCurrentTypingAndPreservesPriorFiles() => Sta(async () =>
    {
        using var f = new Fixture();
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        builder.AddPage(220, 160).AddText("Nome do autor", 12, new PdfPoint(20, 100), font);
        builder.AddPage(180, 120).AddText("Folha intermediaria", 12, new PdfPoint(20, 80), font);
        builder.AddPage(260, 140).AddText("Folha final", 12, new PdfPoint(20, 80), font);
        var source = builder.Build();
        File.WriteAllBytes(f.Source, source);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        viewer.SelectAdjacentObject(1);
        viewer.EditSelectedTextCommand.Execute(null);
        viewer.TextDraft!.Text = "SOL";
        var output = Directory.CreateDirectory(Path.Combine(f.Folder, "exportados"));
        foreach (string format in new[] { "png", "jpeg", "tiff", "txt" })
        {
            await f.Vm.ExportDocumentPagesAsync(new(format, "1,3", 72), output.FullName);
            var folder = Assert.Single(output.GetDirectories("source - " + format.ToUpperInvariant()));
            if (format == "txt")
            {
                var text = File.ReadAllText(Assert.Single(folder.GetFiles()).FullName);
                Assert.Contains("SOL", text);
                Assert.Contains("Folha final", text);
                Assert.DoesNotContain("Nome do autor", text);
                Assert.DoesNotContain("intermediaria", text);
            }
            else
            {
                var dimensions = folder.GetFiles().Select(file =>
                {
                    using var stream = file.OpenRead();
                    var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    Assert.Equal(format switch { "png" => typeof(PngBitmapDecoder), "tiff" => typeof(TiffBitmapDecoder),
                        _ => typeof(JpegBitmapDecoder) }, decoder.GetType());
                    var frame = Assert.Single(decoder.Frames);
                    return (frame.PixelWidth, frame.PixelHeight);
                }).OrderBy(size => size.PixelWidth).ToArray();
                Assert.Equal([(220, 160), (260, 140)], dimensions);
            }
        }
        var first = Assert.Single(output.GetDirectories("source - TXT")).GetFiles().Single();
        File.WriteAllText(first.FullName, "Preservar minha cópia");
        await f.Vm.ExportDocumentPagesAsync(new("txt", "3"), output.FullName);
        Assert.Equal("Preservar minha cópia", File.ReadAllText(first.FullName));
        Assert.Single(output.GetDirectories("source - TXT (2)"));
        Assert.Equal(source, File.ReadAllBytes(f.Source));
        Assert.True(f.Vm.HasUnsavedEdits);
    });
}
