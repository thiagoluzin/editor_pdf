using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.Core.Pdf;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task PrintInspectorOffersColorSettingsForArchiveAndPressCopies() => Sta(async () =>
    {
        await using var f = new Fixture();
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var window = new PDFStudio.App.MainWindow(f.Vm, services) { Left = -16000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            f.Vm.OpenInspectorTabCommand.Execute("Seguranca");
            window.OutputIntentOptions.IsExpanded = true;
            window.PrintCopyFormat.SelectedItem = PDFStudio.Core.Compliance.PrintCopyExporter.FastWebView;
            Assert.Equal(System.Windows.Visibility.Collapsed, window.OutputIntentOptions.Visibility);
            window.PrintCopyFormat.SelectedItem = "PDF/A-2b";
            window.UpdateLayout();
            Assert.True(window.OutputIccPath.IsVisible);
            window.OutputIccPath.Text = "Papel.icc";
            window.OutputIdentifier.Text = "Gráfica";
            window.PrintCondition.Text = "Prova de capa";
            Assert.Equal(("Papel.icc", "Gráfica", "Prova de capa"),
                (f.Vm.OutputProfilePath, f.Vm.OutputConditionIdentifier, f.Vm.OutputCondition));
            window.PrintCopyFormat.SelectedItem = "PDF/X-4";
            Assert.True(window.OutputIccPath.IsVisible);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("PDF/A-2b", "a98.icc", 3)]
    [InlineData("PDF/A-2b", "sgray.icc", 1)]
    [InlineData("PDF/A-3b", "default_cmyk.icc", 4)]
    [InlineData("PDF/X-1a:2001", "default_cmyk.icc", 4)]
    [InlineData("PDF/X-4", "a98.icc", 3)]
    [InlineData("PDF/X-3:2002", "sgray.icc", 1)]
    public Task ChosenIccAndPrintingConditionAreEmbeddedInTheExportedCopy(string format, string file, int channels) => Sta(async () =>
    {
        await using var f = new Fixture();
        await f.Open();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var path = Directory.EnumerateFiles(Path.Combine(root!.FullName, "native", "ghostscript"), file, SearchOption.AllDirectories).Single();
        var original = File.ReadAllBytes(f.Source);
        var vm = f.Vm;
        vm.SelectedPrintFormat = format;
        vm.OutputProfilePath = path;
        vm.OutputConditionIdentifier = "Prova (nº 2)";
        vm.OutputCondition = "Papel fosco · São Luís";
        var output = Path.Combine(f.Folder, "Prova.pdf");
        f.Dialogs.Destination = output;
        await vm.ExportPrintCopyCommand.ExecuteAsync(null);
        Assert.True(File.Exists(output), f.Dialogs.LastMessage ?? vm.StatusText);
        var inventory = System.Text.Json.Nodes.JsonNode.Parse(await ReadQpdfAsync("--json", "--json-key=qpdf",
            "--json-stream-data=inline", "--decode-level=generalized", output))!["qpdf"]![1]!;
        var rootObject = inventory["obj:" + inventory["trailer"]!["value"]!["/Root"]]!["value"]!;
        var intent = inventory["obj:" + rootObject["/OutputIntents"]![0]]!["value"]!;
        Assert.Equal("u:" + vm.OutputConditionIdentifier, (string?)intent["/OutputConditionIdentifier"]);
        Assert.Equal("u:" + vm.OutputCondition, (string?)intent["/OutputCondition"]);
        var stream = inventory["obj:" + intent["/DestOutputProfile"]]!["stream"]!;
        Assert.Equal(channels, (int?)stream["dict"]!["/N"]);
        Assert.Equal(File.ReadAllBytes(path), Convert.FromBase64String((string)stream["data"]!));
        using (var doc = PdfDocument.Open(output))
        {
            Assert.Equal(3, doc.NumberOfPages);
            Assert.Contains("Amostra", doc.GetPage(1).Text);
        }
        if (format.StartsWith("PDF/A", StringComparison.Ordinal))
            Assert.True(PDFStudio.Core.Compliance.PdfAEngine.Validate(output, format).IsCompliant);
        else Assert.Empty(PDFStudio.Core.Compliance.PrintPreflight.Inspect(output, format));
        var previous = File.ReadAllBytes(output);
        vm.SelectedPrintFormat = "PDF/X-1a:2001";
        vm.OutputProfilePath = Path.Combine(Path.GetDirectoryName(path)!, "srgb.icc");
        await vm.ExportPrintCopyCommand.ExecuteAsync(null);
        Assert.Contains("espaço de cor", f.Dialogs.LastMessage);
        Assert.Equal(previous, File.ReadAllBytes(output));
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task DeclaredStandardsFollowMetadataAndStaySeparateFromValidation() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var vm = f.Vm;
        var original = File.ReadAllBytes(f.Source);
        await vm.EditXmpAsync(_ => """
            <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"
                xmlns:a="http://www.aiim.org/pdfa/ns/id/" xmlns:u="http://www.aiim.org/pdfua/ns/id/"
                xmlns:x="http://www.npes.org/pdfx/ns/id/">
              <rdf:Description rdf:about="outra-foto" a:part="1" />
              <rdf:Description rdf:about="" a:part="4" a:conformance="F"/>
              <rdf:Description rdf:about=""><u:part>2</u:part><u:rev>2024</u:rev><x:GTS_PDFXVersion>PDF/X-4</x:GTS_PDFXVersion></rdf:Description>
            </rdf:RDF>
            """);
        await f.WaitForAnalysis();
        await vm.InspectDeclaredStandardsCommand.ExecuteAsync(null);
        Assert.Contains("PDF/A-4f (XMP)", vm.DeclaredStandardsText);
        Assert.Contains("PDF/UA-2:2024 (XMP)", vm.DeclaredStandardsText);
        Assert.Contains("PDF/X-4 (XMP)", vm.DeclaredStandardsText);
        Assert.DoesNotContain("PDF/A-1", vm.DeclaredStandardsText);
        Assert.Empty(vm.PdfAStatusText);
        vm.SelectedValidationProfile = "PDF/X-4";
        await vm.ValidatePdfAComplianceCommand.ExecuteAsync(null);
        Assert.Contains("condição de impressão", vm.PdfAStatusText);
        Assert.Contains("PDF/X-4 (XMP)", vm.DeclaredStandardsText);
        var tab = vm.ActiveTab;
        Assert.True(await vm.OpenInNewTabAsync(f.Other));
        Assert.Empty(vm.DeclaredStandardsText);
        await vm.InspectDeclaredStandardsCommand.ExecuteAsync(null);
        Assert.Contains("Nenhuma identificação", vm.DeclaredStandardsText);
        vm.SelectTabCommand.Execute(tab);
        await vm.InspectDeclaredStandardsCommand.ExecuteAsync(null);
        Assert.Contains("PDF/UA-2", vm.DeclaredStandardsText);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public Task ValidatingAccessibleFiguresChecksAlternativeTextForTheSelectedEdition(int part) => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] Bytes(string value) => System.Text.Encoding.ASCII.GetBytes(value);
        static byte[] Stream(string content, string dictionary = "") =>
            Bytes($"<< {dictionary} /Length {content.Length} >>\nstream\n{content}\nendstream");
        string revision = part == 2 ? "pdfuaid:rev=\"2024\"" : "";
        string ns = part == 2 ? "/NS 9 0 R" : "";
        string xmp = $"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:pdfuaid="http://www.aiim.org/pdfua/ns/id/" pdfuaid:part="{part}" {revision}
              xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title><rdf:Alt><rdf:li xml:lang="x-default">Azul</rdf:li></rdf:Alt></dc:title>
            </rdf:Description></rdf:RDF></x:xmpmeta>
            """;
        async Task Check(bool hasDescription)
        {
            var objects = new List<(int, byte[])>
            {
                (1,Bytes("<< /Type /Catalog /Pages 2 0 R /Lang (pt-BR) /MarkInfo << /Marked true >> /ViewerPreferences << /DisplayDocTitle true >> /Metadata 4 0 R /StructTreeRoot 5 0 R >>")),
                (2,Bytes("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
                (3,Bytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 60 60] /Resources << >> /Contents 7 0 R /StructParents 0 /Tabs /S >>")),
                (4,Stream(xmp, "/Type /Metadata /Subtype /XML")),
                (5,Bytes($"<< /Type /StructTreeRoot /K [8 0 R] /ParentTree << /Nums [0 [6 0 R]] >> {(part == 2 ? "/Namespaces [9 0 R]" : "")} >>")),
                (6,Bytes($"<< /Type /StructElem /S /Figure {(hasDescription ? "/Alt (Quadrado azul)" : "")} /Pg 3 0 R /K 0 /P 8 0 R {ns} >>")),
                (7,Stream("/Figure << /MCID 0 >> BDC 0 0 1 rg 10 10 40 40 re f EMC")),
                (8,Bytes($"<< /Type /StructElem /S /Document /P 5 0 R /K [6 0 R] {ns} >>"))
            };
            if (part == 2) objects.Add((9,Bytes("<< /Type /Namespace /NS (http://iso.org/pdf2/ssn) >>")));
            var path = Path.Combine(f.Folder, hasDescription ? "com-descricao.pdf" : "sem-descricao.pdf");
            File.WriteAllBytes(path, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write(objects, part == 2 ? "2.0" : "1.7"));
            Assert.True(await f.Vm.OpenInNewTabAsync(path));
            await f.WaitForAnalysis();
            f.Vm.SelectedValidationProfile = $"PDF/UA-{part}";
            await f.Vm.InspectDeclaredStandardsCommand.ExecuteAsync(null);
            Assert.Contains($"PDF/UA-{part}", f.Vm.DeclaredStandardsText);
            await f.Vm.ValidatePdfAComplianceCommand.ExecuteAsync(null);
            if (hasDescription) Assert.Equal($"PDF/UA-{part} validado pelo veraPDF.", f.Vm.PdfAStatusText);
            else Assert.Contains("Figure", f.Vm.PdfAStatusText, StringComparison.OrdinalIgnoreCase);
        }
        await Check(true);
        await Check(false);
    });

    [Fact]
    public Task ValidationFindingsFollowTheActiveProfileTabAndRevision() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var vm = f.Vm;
        vm.SelectedValidationProfile = "PDF/X-4";
        await vm.ValidatePdfAComplianceCommand.ExecuteAsync(null);
        Assert.Contains("PDF/X-4", vm.PdfAStatusText);
        vm.SelectedValidationProfile = "PDF/X-3:2002";
        Assert.Empty(vm.PdfAStatusText);
        var outstanding = vm.ValidatePdfAComplianceCommand.ExecuteAsync(null);
        vm.SelectedValidationProfile = "PDF/X-4";
        await outstanding;
        Assert.Empty(vm.PdfAStatusText);
        await vm.ValidatePdfAComplianceCommand.ExecuteAsync(null);
        Assert.Contains("PDF/X-4", vm.PdfAStatusText);
        vm.NewBookmarkTitle = "Revisão";
        vm.AddBookmarkCommand.Execute(null);
        Assert.Empty(vm.PdfAStatusText);
        await vm.ValidatePdfAComplianceCommand.ExecuteAsync(null);
        Assert.Contains("PDF/X-4", vm.PdfAStatusText);
        var original = vm.ActiveTab;
        Assert.True(await vm.OpenInNewTabAsync(f.Other));
        Assert.Empty(vm.PdfAStatusText);
        await vm.ValidatePdfAComplianceCommand.ExecuteAsync(null);
        Assert.Contains("PDF/X-4", vm.PdfAStatusText);
        vm.SelectTabCommand.Execute(original);
        Assert.Empty(vm.PdfAStatusText);
    });

    [Fact]
    public Task ReproducibleExportKeepsExactlyTheSameBytesAcrossOutputPaths() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var original = File.ReadAllBytes(f.Source);
        var vm = f.Vm;
        vm.SelectedPrintFormat = PDFStudio.Core.Compliance.PrintCopyExporter.Deterministic;
        async Task<byte[]> Export(string filename)
        {
            string file = Path.Combine(f.Folder, filename);
            f.Dialogs.Destination = file;
            await vm.ExportPrintCopyCommand.ExecuteAsync(null);
            return File.ReadAllBytes(file);
        }
        var first = await Export("contrato A.pdf");
        Assert.Equal(first, await Export("contrato B.pdf"));
        vm.NewBookmarkTitle = "Correção incorporada";
        vm.AddBookmarkCommand.Execute(null);
        var changed = await Export("contrato editado.pdf");
        Assert.False(first.SequenceEqual(changed));
        Assert.Contains(PDFStudio.Core.Outlines.PdfOutlineEngine.ReadBookmarks(Path.Combine(f.Folder, "contrato editado.pdf")),
            b => b.Title == "Correção incorporada");
        Assert.True(vm.HasUnsavedEdits);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task FastWebViewExportsTheOpenRevisionWithoutChangingTheSource() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var original = File.ReadAllBytes(f.Source);
        var target = Path.Combine(f.Folder, "publicacao.pdf");
        f.Dialogs.Destination = target;
        f.Vm.SelectedPrintFormat = PDFStudio.Core.Compliance.PrintCopyExporter.FastWebView;
        await f.Vm.ExportPrintCopyCommand.ExecuteAsync(null);
        var bytes = File.ReadAllBytes(target);
        Assert.Contains("/Linearized", System.Text.Encoding.ASCII.GetString(bytes, 0, Math.Min(1024, bytes.Length)));
        using var check = PdfDocument.Open(target);
        using var reference = PdfDocument.Open(f.Source);
        for (int i = 1; i <= reference.NumberOfPages; i++)
            Assert.Equal(reference.GetPage(i).Text, check.GetPage(i).Text);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        var previous = bytes;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PDFStudio.Core.Compliance.PrintCopyExporter.ExportAsync(
            f.Source, target, PDFStudio.Core.Compliance.PrintCopyExporter.FastWebView, null, new(true)));
        Assert.Equal(previous, File.ReadAllBytes(target));
    });

    [Fact]
    public Task OverprintProofAndWarningsMatchExportedPlatesAndDistinguishPureAndRichBlack() => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string text) => System.Text.Encoding.ASCII.GetBytes(text);
        static byte[] Stream(string text) => B($"<< /Length {text.Length} >>\nstream\n{text}\nendstream");
        var original = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 5 0 R] /MediaBox [0 0 144 72] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /ExtGState << /OP << /Type /ExtGState /op true /OPM 1 >> >> /ColorSpace << /Spot [/Separation /Especial /DeviceCMYK << /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0 0 1 0] /N 1 >>] >> >> >>")),
            (4,Stream("1 0 0 0 k 0 0 60 72 re f q /OP gs 0 1 0 0 k 20 0 20 72 re f Q " +
                      "0 1 0 0 k 40 0 20 72 re f 0 0 0 1 k 60 0 20 72 re f " +
                      "0.3 0 0 1 k 80 0 20 72 re f 0.2 0 0 0.5 k 100 0 20 72 re f " +
                      "/Spot cs 1 scn 120 0 20 72 re f q /OP gs 0 0 0 1 k 120 0 20 72 re f Q")),
            (5,B("<< /Type /Page /Parent 2 0 R /Contents 6 0 R /Resources <<>> >>")),
            (6,Stream("0 0 0 1 k 0 0 144 72 re f"))
        ]);
        File.WriteAllBytes(f.Source, original);
        var window = new PDFStudio.App.OutputPreviewWindow(f.Source, 1) { Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        try
        {
            async Task Ready()
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                while (!window.Controls.IsEnabled) await Task.Delay(20, timeout.Token);
                Assert.True(window.Proof.Source is BitmapSource, window.Reading.Text);
            }
            static Color Sample(BitmapSource image, int x)
            {
                var bitmap = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
                var data = new byte[4];
                bitmap.CopyPixels(new System.Windows.Int32Rect(x * image.PixelWidth / 144, image.PixelHeight / 2, 1, 1), data, 4, 0);
                return Color.FromArgb(data[3], data[2], data[1], data[0]);
            }
            Color Display(int x) => Sample((BitmapSource)window.Proof.Source, x);
            string ReadingAt(int x)
            {
                var image = (BitmapSource)window.Proof.Source;
                return window.InkAt(image.PixelWidth * (image.PixelHeight / 2) + x * image.PixelWidth / 144);
            }
            await Ready();
            var simulatedComposite = Display(30);
            window.Plates.SelectedItem = "Cyan";
            var output = await ColorSeparations.ExportAsync(f.Source, f.Folder, "revisão.pdf", 150);
            using (var stream = File.OpenRead(Path.Combine(output, "pagina-0001(Cyan).tif")))
            {
                var plate = new TiffBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                foreach (int x in new[] { 10, 30, 50, 70, 90, 110, 130 })
                    Assert.Equal(Sample(plate, x), Display(x));
            }
            Assert.Equal(Colors.Black, Display(30));
            window.SimulateOverprint.IsChecked = false;
            await Ready();
            Assert.Equal("Cyan", window.Plates.SelectedItem);
            Assert.Equal(Colors.White, Display(30));
            window.Plates.SelectedIndex = 0;
            Assert.NotEqual(simulatedComposite, Display(30));
            window.WarnOverprint.IsChecked = true;
            await Ready();
            Assert.Equal(Colors.Orange, Display(30));
            Assert.Equal(Colors.Orange, Display(130));
            Assert.NotEqual(Colors.Orange, Display(50));
            window.SimulateOverprint.IsChecked = true;
            await Ready();
            Assert.Equal(Colors.Orange, Display(30));
            window.RichBlack.IsChecked = true;
            Assert.Equal(Colors.DarkViolet, Display(90));
            Assert.Contains("Preto composto", ReadingAt(90));
            Assert.DoesNotContain("Preto composto", ReadingAt(130));
            Assert.Contains("Sobreimpressão", ReadingAt(130));
            Assert.NotEqual(Colors.DarkViolet, Display(70));
            Assert.NotEqual(Colors.DarkViolet, Display(110));
            window.BlackCutoff.Text = "45";
            Assert.Equal(Colors.DarkViolet, Display(110));
            window.Threshold.Text = "110";
            window.OverLimit.IsChecked = true;
            var overlap = Enumerable.Range(22, 15).Select(Display).Distinct().ToArray();
            Assert.Contains(Colors.Red, overlap);
            Assert.Contains(Colors.Orange, overlap);
            Assert.Contains("Excesso de tinta", ReadingAt(30));
            Assert.Contains("Sobreimpressão", ReadingAt(30));
            window.BlackCutoff.Text = "101";
            Assert.Contains("0 a 100%", window.Reading.Text);
            window.BlackCutoff.Text = "45";
            Assert.DoesNotContain("0 a 100%", window.Reading.Text);
            window.Next.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Ready();
            Assert.NotEqual(Colors.Orange, Display(30));
            Assert.NotEqual(Colors.DarkViolet, Display(90));
            Assert.Equal(original, File.ReadAllBytes(f.Source));
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task OutputPreviewMeasuresSpotAndProcessInkAndShowsCoverageLimit() => Sta(async () =>
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var source = Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/spot-process.pdf");
        var window = new PDFStudio.App.OutputPreviewWindow(source, 1) { ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        try
        {
            var display = Assert.IsType<System.Windows.Controls.Image>(window.FindName("Proof"));
            var plates = Assert.IsType<System.Windows.Controls.ComboBox>(window.FindName("Plates"));
            var status = Assert.IsType<System.Windows.Controls.TextBlock>(window.FindName("Reading"));
            var limit = DateTime.UtcNow.AddSeconds(20);
            while (display.Source is null && DateTime.UtcNow < limit && status.Text.Contains("Preparando")) await Task.Delay(40);
            Assert.True(display.Source is BitmapSource, status.Text);
            var bitmap = (BitmapSource)display.Source;
            var cyan = 56 * bitmap.PixelWidth + 32;
            var spot = 56 * bitmap.PixelWidth + 186;
            Assert.Contains("Cyan 100%", window.InkAt(cyan));
            Assert.Contains("Total CMYK 100%", window.InkAt(cyan));
            Assert.Contains("TintaEspecial 100%", window.InkAt(spot));
            Assert.Contains("Total CMYK 0%", window.InkAt(spot));
            plates.SelectedItem = "Cyan";
            Assert.Equal(PixelFormats.Gray8, ((BitmapSource)display.Source).Format);
            ((System.Windows.Controls.TextBox)window.FindName("Threshold")).Text = "80";
            ((System.Windows.Controls.CheckBox)window.FindName("OverLimit")).IsChecked = true;
            var pixel = new byte[4];
            ((BitmapSource)display.Source).CopyPixels(new System.Windows.Int32Rect(32, 56, 1, 1), pixel, 4, 0);
            Assert.Equal(new byte[] { 0, 0, 255, 255 }, pixel);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("PDF/A-2b", "PDF/A", "http://www.aiim.org/pdfa/ns/id/")]
    [InlineData("PDF/X-4", "PDF/X", "http://www.npes.org/pdfx/ns/id/")]
    public Task RemovingStandardIdentificationKeepsThePageColorProfileAndOtherMetadata(string format, string standard, string identifier) => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var profile = Path.Combine(root!.FullName, "native/ghostscript/iccprofiles/default_cmyk.icc");
        var identified = Path.Combine(f.Folder, "identificado.pdf");
        await PDFStudio.Core.Compliance.PrintCopyExporter.ExportAsync(f.Source, identified, format, profile, default);
        if (standard == "PDF/A")
        {
            await f.Vm.OpenFileAsync(identified);
            Assert.True(f.Vm.IsArchiveReadOnly);
            f.Vm.SelectedValidationProfile = "PDF/UA-1";
            await f.Vm.ValidateDeclaredArchiveAsync();
            Assert.Equal("PDF/A-2b validado pelo veraPDF.", f.Vm.PdfAStatusText);
            Assert.Equal("PDF/UA-1", f.Vm.SelectedValidationProfile);
        }
        var xmp = PdfXmpPacket.Parse(PdfXmpPacket.Read(identified)!);
        System.Xml.Linq.XNamespace rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        System.Xml.Linq.XNamespace ua = "http://www.aiim.org/pdfua/ns/id/";
        xmp.Descendants(rdf + "Description").First().SetAttributeValue(ua + "part", "1");
        string source = Path.Combine(f.Folder, "entrada.pdf");
        PdfXmpPacket.Write(identified, source, xmp.ToString(), default);
        await f.Vm.OpenFileAsync(source);
        await f.WaitForAnalysis();
        var original = File.ReadAllBytes(source);
        static bool HasId(string path, string ns)
        {
            var xml = PdfXmpPacket.Parse(PdfXmpPacket.Read(path)!);
            return xml.Descendants().Any(e => e.Name.NamespaceName == ns || e.Attributes().Any(a => a.Name.NamespaceName == ns));
        }
        Assert.True(HasId(source, identifier));
        if (standard == "PDF/A")
        {
            Assert.True(f.Vm.IsArchiveReadOnly);
            await f.Vm.EnableArchiveEditingAsync();
            await f.WaitForAnalysis();
        }
        f.Vm.NewBookmarkTitle = "Revisão do contrato";
        f.Vm.AddBookmarkCommand.Execute(null);
        await f.Vm.RemoveStandardIdentificationAsync(standard);
        Assert.Contains("removida", f.Vm.StatusText);
        Assert.False(HasId(f.Vm.Viewer!.SourcePath, identifier));
        await f.Vm.UndoCommand.ExecuteAsync(null);
        await f.WaitForAnalysis();
        Assert.True(HasId(f.Vm.Viewer!.SourcePath, identifier));
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.WaitForAnalysis();
        string saved = Path.Combine(f.Folder, "publicado.pdf");
        f.Dialogs.Destination = saved;
        await f.Vm.SaveAsCommand.ExecuteAsync(null);
        Assert.True(File.Exists(saved), f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.False(HasId(saved, identifier));
        Assert.True(HasId(saved, ua.NamespaceName));
        Assert.Equal(original, File.ReadAllBytes(source));
        Assert.Contains(PDFStudio.Core.Outlines.PdfOutlineEngine.ReadBookmarks(saved), b => b.Title == "Revisão do contrato");
        using var pdf = PdfDocument.Open(saved);
        using var reference = PdfDocument.Open(source);
        using var display = f.Service.Open(saved);
        using var before = f.Service.Open(source);
        for (int page = 0; page < pdf.NumberOfPages; page++)
        {
            Assert.Equal(reference.GetPage(page + 1).Text, pdf.GetPage(page + 1).Text);
            using var ink = display.RenderPage(page, 1);
            using var priorInk = before.RenderPage(page, 1);
            Assert.Equal(priorInk.Bytes, ink.Bytes);
        }
        static async Task<string> ReadProfile(string path)
        {
            var objects = System.Text.Json.Nodes.JsonNode.Parse(await ReadQpdfAsync("--json", "--json-key=qpdf",
                "--decode-level=all", "--json-stream-data=inline", path))!["qpdf"]![1]!;
            System.Text.Json.Nodes.JsonNode Resolve(System.Text.Json.Nodes.JsonNode item) =>
                item is System.Text.Json.Nodes.JsonValue ? objects["obj:" + item]!["value"]! : item;
            var catalog = Resolve(objects["trailer"]!["value"]!["/Root"]!);
            var intent = Resolve(Assert.Single(Resolve(catalog["/OutputIntents"]!).AsArray())!);
            var stream = objects["obj:" + intent["/DestOutputProfile"]]!["stream"]!;
            return (string)stream["data"]!;
        }
        Assert.Equal(await ReadProfile(source), await ReadProfile(saved));
        if (standard == "PDF/X") Assert.DoesNotContain("/GTS_PDFXVersion", await ReadQpdfAsync("--json", saved));
    });

    [Theory]
    [InlineData("PDF/A-1b")]
    [InlineData("PDF/A-2b")]
    [InlineData("PDF/A-3b")]
    [InlineData("PDF/X-1a:2001")]
    [InlineData("PDF/X-3:2002")]
    [InlineData("PDF/X-4")]
    public Task ExportWithEmbeddedOutputProfile(string format) => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var profile = Path.Combine(root!.FullName, "native/ghostscript/iccprofiles/default_cmyk.icc");
        var result = Path.Combine(f.Folder, "Cópia (revisão).pdf");
        var original = File.ReadAllBytes(f.Source);
        await PDFStudio.Core.Compliance.PrintCopyExporter.ExportAsync(f.Source, result, format, profile, default);
        using var doc = UglyToad.PdfPig.PdfDocument.Open(result);
        Assert.Equal(3, doc.NumberOfPages);
        Assert.NotEmpty(doc.GetPage(1).Text);
        var inspect = new System.Diagnostics.ProcessStartInfo(new PDFStudio.Core.Editing.QpdfTool().ExecutablePath!)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            ArgumentList = { "--json", result }
        };
        using var qpdf = System.Diagnostics.Process.Start(inspect)!;
        var contents = await qpdf.StandardOutput.ReadToEndAsync();
        await qpdf.WaitForExitAsync();
        Assert.Equal(0, qpdf.ExitCode);
        Assert.Contains("/OutputIntents", contents);
        Assert.Contains("/DestOutputProfile", contents);
        if (format.StartsWith("PDF/X", StringComparison.Ordinal))
        {
            Assert.Contains("/GTS_PDFX", contents);
            Assert.Contains(format, contents);
            Assert.Empty(PDFStudio.Core.Compliance.PrintPreflight.Inspect(result, format));
            Assert.NotEmpty(PDFStudio.Core.Compliance.PrintPreflight.Inspect(f.Source, format));
        }
        else
        {
            Assert.True(await f.Vm.OpenInNewTabAsync(result));
            await f.WaitForAnalysis();
            f.Vm.SelectedValidationProfile = format;
            await f.Vm.ValidatePdfAComplianceCommand.ExecuteAsync(null);
            Assert.Equal($"{format} validado pelo veraPDF.", f.Vm.PdfAStatusText);
            f.Vm.SelectedValidationProfile = format == "PDF/A-1b" ? "PDF/A-3b" : "PDF/A-1b";
            await f.Vm.ValidatePdfAComplianceCommand.ExecuteAsync(null);
            Assert.DoesNotContain("validado pelo veraPDF", f.Vm.PdfAStatusText);
            Assert.Contains("part", f.Vm.PdfAStatusText, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task SeparateProcessAndSpotInksWithRealCoverage() => Sta(async () =>
    {
        using var fixture = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var source = Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/spot-process.pdf");
        var output = await ColorSeparations.ExportAsync(source, fixture.Folder, "cores.pdf", 150);
        Assert.Equal(6, Directory.GetFiles(output, "*.tif").Length);
        var cyan = Read("Cyan");
        var black = Read("Black");
        var spot = Read("TintaEspecial");
        Assert.True(cyan[40] < 10 && cyan[232] > 245);
        Assert.True(black[140] < 10 && black[40] > 245);
        Assert.True(spot[232] < 10 && spot[40] > 245);
        Assert.All(Read("Magenta"), pixel => Assert.True(pixel > 245));
        Assert.All(Read("Yellow"), pixel => Assert.True(pixel > 245));
        var second = await ColorSeparations.ExportAsync(source, fixture.Folder, "cores.pdf", 150);
        Assert.NotEqual(output, second);
        Assert.True(File.Exists(Path.Combine(output, "pagina-0001.tif")));

        byte[] Read(string color)
        {
            using var stream = File.OpenRead(Path.Combine(output, $"pagina-0001({color}).tif"));
            var frame = new TiffBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            var gray = new FormatConvertedBitmap(frame, PixelFormats.Gray8, null, 0);
            var row = new byte[gray.PixelWidth];
            gray.CopyPixels(new System.Windows.Int32Rect(0, 70, gray.PixelWidth, 1), row, row.Length, 0);
            return row;
        }
    });
}
