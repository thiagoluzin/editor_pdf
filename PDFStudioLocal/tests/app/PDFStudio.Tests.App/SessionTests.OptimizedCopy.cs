using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using PDFStudio.App;
using PDFStudio.Core.Forms;
using PDFStudio.Core.Outlines;
using PDFStudio.Core.Pdf;
using PDFStudio.App.Services;
using PDFStudio.Batch;
using PDFStudio.UI.Batch;
using PDFStudio.Security;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    public Task OptimizerHandlesRawLzwAndInlineImagesAcrossSplitPageContents(bool compress, bool convert, bool combine) => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string text) => Encoding.ASCII.GetBytes(text);
        static byte[] Stream(string props, byte[] bytes) =>
            [.. B($"<< {props} /Length {bytes.Length} >>\nstream\n"), .. bytes, .. B("\nendstream")];
        // Small independent LZW fixture. Clear frequently so the literal codes are all nine bits.
        static byte[] EncodeLzw(byte[] data)
        {
            var bits = new List<bool>();
            void Write(int code) { for (int bit = 8; bit >= 0; bit--) bits.Add((code & (1 << bit)) != 0); }
            foreach (var chunk in data.Chunk(192)) { Write(256); foreach (byte sample in chunk) Write(sample); }
            Write(257);
            byte[] result = new byte[(bits.Count + 7) / 8];
            for (int i = 0; i < bits.Count; i++) if (bits[i]) result[i/8] |= (byte)(128 >> (i%8));
            return result;
        }
        byte[] pixels = Enumerable.Range(0, 256).Select(i => (byte)(i % 16 < 8 ? 32 : 192)).ToArray();
        byte[] lzw = EncodeLzw(pixels);
        string image = "/Type /XObject /Subtype /Image /Width 16 /Height 16 /ColorSpace /DeviceGray /BitsPerComponent 8";
        // Graphics state and a text object span the two streams.
        byte[] original = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 120 80] /Resources << /XObject << /Raw 6 0 R /Packed 7 0 R >> /Font << /F1 8 0 R >> >> /Contents [4 0 R 5 0 R] >>")),
            (4,Stream("",B("q 32 0 0 32 2 40 cm /Raw Do Q q 32 0 0 32 42 40 cm /Packed Do Q q BT /F1 12 Tf 2 10 Td\n"))),
            (5,Stream("",B($"(Amostra) Tj ET Q q 32 0 0 32 82 40 cm BI /W 16 /H 16 /BPC 8 /CS /G /F [/AHx /LZW] ID\n{Convert.ToHexString(lzw)}>\nEI Q\n"))),
            (6,Stream(image,pixels)), (7,Stream(image+" /Filter /LZWDecode",lzw)),
            (8,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"))]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var window = new OptimizeCopyWindow();
        var legacy = Path.Combine(f.Folder, "anterior.pdfopt");
        File.WriteAllText(legacy, """{"Version":1,"FlattenFields":false,"RemoveFileActions":false,"CleanDestinations":false,"Monochrome":0,"MergeImageFragments":false}""");
        window.LoadProfile(legacy);
        Assert.True(window.Options.CompressUnencodedStreams);
        Assert.True(window.Options.ConvertLzwStreams);
        Assert.False(window.Options.OptimizePageContents);
        window.CompressUnencoded.IsChecked = compress;
        window.ConvertLzw.IsChecked = convert;
        window.OptimizeContents.IsChecked = combine;
        window.Options.SaveProfile(legacy);
        window.Close();
        var saved = new OptimizeCopyWindow();
        saved.LoadProfile(legacy);
        var selected = saved.Options;
        saved.Close();
        Assert.Equal((compress,convert,combine), (selected.CompressUnencodedStreams,selected.ConvertLzwStreams,selected.OptimizePageContents));
        f.Dialogs.Destination = Path.Combine(f.Folder, "otimizado.pdf");
        await f.Vm.SaveOptimizedCopyAsync(selected);
        Assert.True(File.Exists(f.Dialogs.Destination), f.Dialogs.LastMessage ?? f.Vm.StatusText);
        var pages = JsonNode.Parse(await ReadQpdfAsync("--json", "--json-key=pages", f.Dialogs.Destination))!["pages"]!;
        var page = pages[0]!;
        Assert.Equal(combine ? 1 : 2, page["contents"]!.AsArray().Count);
        var images = page["images"]!.AsArray();
        Assert.Equal(combine ? 3 : 2, images.Count);
        bool UsesFilter(JsonNode item, string name) => item["filter"]!.AsArray().Any(filter => (string?)filter == name);
        var raw = images.Single(item => (string?)item!["name"] == "/Raw")!;
        var packed = images.Single(item => (string?)item!["name"] == "/Packed")!;
        Assert.Equal(compress, UsesFilter(raw, "/FlateDecode"));
        Assert.True(UsesFilter(packed, convert ? "/FlateDecode" : "/LZWDecode"));
        if (combine)
        {
            var extracted = images.Single(item => (string?)item!["name"] is not ("/Raw" or "/Packed"))!;
            Assert.True(UsesFilter(extracted, "/FlateDecode"));
        }
        using var source = f.Service.Open(f.Source);
        using var optimized = f.Service.Open(f.Dialogs.Destination);
        using var before = source.RenderPage(0, 2);
        using var after = optimized.RenderPage(0, 2);
        foreach (int x in new[]{4,84,164})
        {
            Assert.Equal((byte)32, before.GetPixel(x+4,32).Red);
            Assert.Equal((byte)192, before.GetPixel(x+48,32).Red);
        }
        Assert.Equal(before.Bytes, after.Bytes);
        using var searchable = UglyToad.PdfPig.PdfDocument.Open(f.Dialogs.Destination);
        Assert.Equal("Amostra", searchable.GetPage(1).Text.Trim());
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task BatchOptimizationAppliesChosenOptionsToEachCopyAndContinuesPastAnInvalidPdf() => Sta(async () =>
    {
        using var f = new Fixture();
        var collection = Directory.CreateDirectory(Path.Combine(f.Folder, "acervo")).FullName;
        var output = Directory.CreateDirectory(Path.Combine(collection, "resultado")).FullName;
        string Prepare(string source, string folder)
        {
            var model = new PDFStudio.Analysis.PdfAnalyzer().Analyze(source);
            model.Pages[0].FormFields.Add(new() { Name = "Cliente", Kind = PDFStudio.DocumentModel.PdfFormFieldKind.TextField,
                PageIndex = 0, Bounds = new(20, 100, 80, 18), Value = folder });
            var dir = Directory.CreateDirectory(Path.Combine(collection, folder));
            string path = Path.Combine(dir.FullName, "Ficha.pdf");
            new PDFStudio.Core.Editing.IncrementalPatchWriter().ApplyPageOverlaysAndOutlines(source, path, model.Pages, []);
            return path;
        }
        string first = Prepare(f.Source, "Primeiro"), second = Prepare(f.Other, "Segundo");
        string invalid = Path.Combine(Path.GetDirectoryName(first)!, "Invalido.pdf");
        File.WriteAllText(invalid, "arquivo danificado");
        string occupied = Path.Combine(output, "Ficha.pdf");
        File.WriteAllText(occupied, "resultado anterior");
        var originals = new[] { first, second }.Select(File.ReadAllBytes).ToArray();
        using var vm = new BatchViewModel(new BatchOperationFactory(new PdfProtector()), new TestBatchDialogs(output));
        vm.OperacaoEscolhida = BatchCatalog.Obter(BatchOperation.Otimizar)!;
        vm.UsarPastaDeSaida = true;
        vm.BrowseOutputCommand.Execute(null);
        vm.IncluirSubpastas = true;
        vm.AddFiles([collection]);
        bool? wasFlattened = null;
        void Choose(bool accept)
        {
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            var click = dispatcher.InvokeAsync(() =>
            {
                var dialog = System.Windows.PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>()
                    .Select(source => source.RootVisual).OfType<OptimizeCopyWindow>().Single();
                wasFlattened = dialog.Flatten.IsChecked;
                dialog.Flatten.IsChecked = accept;
                dialog.DialogResult = accept;
            }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            vm.OptimizationCommand.Execute(null);
            click.Task.GetAwaiter().GetResult();
        }
        Choose(true);
        Assert.False(wasFlattened);
        Choose(false);
        Assert.True(wasFlattened);
        await vm.RunCommand.ExecuteAsync(null);
        Assert.Contains("2 arquivo(s) concluído(s)", vm.Report);
        Assert.Contains("Invalido.pdf", vm.Report);
        Assert.Contains("1 falha(s)", vm.Report);
        Assert.Equal("resultado anterior", File.ReadAllText(occupied));
        Assert.Equal(3, Directory.GetFiles(output).Length);
        Assert.Empty(Directory.GetDirectories(output));
        foreach (var (path, index) in new[] { first, second }.Select((path, index) => (path, index)))
        {
            string saved = Path.Combine(output, $"Ficha ({index + 2}).pdf");
            Assert.Contains(saved, vm.Report);
            Assert.Empty(AcroFormEngine.ReadFields(saved));
            Assert.Single(AcroFormEngine.ReadFields(path));
            Assert.Equal(originals[index], File.ReadAllBytes(path));
            using var before = f.Service.Open(path);
            using var after = f.Service.Open(saved);
            Assert.Equal(before.PageCount, after.PageCount);
            using var originalPage = before.RenderPage(0, 1);
            using var savedPage = after.RenderPage(0, 1);
            Assert.Equal(originalPage.Bytes, savedPage.Bytes);
        }
    });

    [Theory]
    [InlineData("contíguas", false, 8)]
    [InlineData("contíguas", true, 1)]
    [InlineData("invertidas", true, 1)]
    [InlineData("espaço", true, 2)]
    [InlineData("sobreposição", true, 2)]
    [InlineData("desenho intercalado", true, 2)]
    public Task MergingScanStripsRespectsGapsOverlapsAndPaintOrder(string layout, bool merge, int expectedImages) => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        const int w = 128, h = 16, strips = 8;
        byte[] BuildScan(int stripsPerImage)
        {
            int count = strips / stripsPerImage;
            var paint = new StringBuilder();
            string resources = string.Join(" ", Enumerable.Range(0, count).Select(i => $"/Im{i} {i+5} 0 R"));
            var objects = new List<(int, byte[])>
            {
                (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
                (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
                (3,B($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 150 150] /Resources << /XObject << {resources} >> >> /Contents 4 0 R >>"))
            };
            for (int index = 0; index < count; index++)
            {
                int first = index * stripsPerImage;
                int rows = h * stripsPerImage;
                int y = (layout == "invertidas" ? first : strips - first - stripsPerImage) * h;
                if (first < 4) y += layout switch { "espaço" => 2, "sobreposição" => -2, _ => 0 };
                paint.AppendLine($"q {w} 0 0 {rows} 10 {y+10} cm /Im{index} Do Q");
                if (layout == "desenho intercalado" && first + stripsPerImage == 4) paint.AppendLine("0 0 1 rg 14 60 90 60 re f");
                byte[] rgb = new byte[w*rows*3];
                for (int row = 0; row < rows; row++)
                {
                    int strip = first + (layout == "invertidas" ? stripsPerImage - 1 - row / h : row / h);
                    for (int col = 0; col < w; col++)
                    {
                        int i = (row*w + col)*3;
                        rgb[i] = (byte)((strip*30 + col) % 255);
                        rgb[i+1] = (byte)(220-(row%h)*10);
                        rgb[i+2] = (byte)(20+strip*10);
                    }
                }
                objects.Add((5+index, [.. B($"<< /Type /XObject /Subtype /Image /Width {w} /Height {rows} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Length {rgb.Length} >>\nstream\n"),
                    .. rgb, .. B("\nendstream")]));
            }
            var ops = paint.ToString();
            objects.Insert(3,(4,B($"<< /Length {ops.Length} >>\nstream\n{ops}endstream")));
            return SyntheticPdf.Write(objects);
        }
        var original = BuildScan(1);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var window = new OptimizeCopyWindow();
        Assert.False(window.Options.MergeImageFragments);
        window.MergeFragments.IsChecked = merge;
        var options = window.Options;
        window.Close();
        var output = Path.Combine(f.Folder, "digitalizacao.pdf");
        f.Dialogs.Destination = output;
        await f.Vm.SaveOptimizedCopyAsync(options);
        Assert.True(File.Exists(output), f.Dialogs.LastMessage ?? f.Vm.StatusText);
        var inventory = JsonNode.Parse(await ReadQpdfAsync("--json", "--json-key=pages", output));
        var images = inventory!["pages"]![0]!["images"]!.AsArray();
        Assert.Equal(expectedImages, images.Count);
        Assert.All(images, image => Assert.Equal(w, (int)image!["width"]!));
        Assert.Equal(h*strips, images.Sum(image => (int)image!["height"]!));
        using var source = f.Service.Open(f.Source);
        using var saved = f.Service.Open(output);
        using var before = source.RenderPage(0, 1);
        using var after = saved.RenderPage(0, 1);
        Assert.NotEqual(before.GetPixel(26, 26), before.GetPixel(26, 70));
        Assert.Equal(before.Bytes, after.Bytes);
        // At high zoom the renderer interpolates across former strip boundaries.
        // Compare with a separately authored scan at the intended image dimensions.
        var masterPath = Path.Combine(f.Folder, "matriz.pdf");
        File.WriteAllBytes(masterPath, BuildScan(strips / expectedImages));
        using var master = f.Service.Open(masterPath);
        using var enlarged = saved.RenderPage(0, 2);
        using var reference = master.RenderPage(0, 2);
        Assert.Equal(reference.Bytes, enlarged.Bytes);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Theory]
    [InlineData(MonochromeCompression.CcittGroup4, "/CCITTFaxDecode")]
    [InlineData(MonochromeCompression.Jbig2Lossless, "/JBIG2Decode")]
    public Task MonochromeOptimizationPreservesEveryDigitAndWritesTheSelectedLosslessCodec(MonochromeCompression mode, string filter) => Sta(async () =>
    {
        using var f = new Fixture();
        const int width = 512, height = 256, stride = width / 8;
        byte[] image = Enumerable.Repeat((byte)255, stride * height).ToArray();
        string[] digits = ["111101101101111", "010110010010111", "111001111100111", "111001111001111", "101101111001001",
            "111100111001111", "111100111101111", "111001010010010", "111101111101111", "111101111001111"];
        var random = new Random(120);
        for (int line = 8; line < height - 10; line += 14)
            for (int left = 7; left < width - 8; left += 9)
            {
                var digit = digits[random.Next(10)];
                for (int dy = 0; dy < 10; dy++)
                    for (int dx = 0; dx < 6; dx++)
                        if (digit[dy / 2 * 3 + dx / 2] == '1')
                            image[(line + dy) * stride + (left + dx) / 8] &= (byte)~(128 >> ((left + dx) % 8));
            }
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        const string paint = "q 512 0 0 256 0 0 cm /Scan Do Q";
        var original = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 512 256] /Resources << /XObject << /Scan 4 0 R >> >> /Contents 5 0 R >>")),
            (4,[.. B($"<< /Type /XObject /Subtype /Image /Width 512 /Height 256 /ColorSpace /DeviceGray /BitsPerComponent 1 /Length {image.Length} >>\nstream\n"),
                .. image, .. B("\nendstream")]),
            (5,B($"<< /Length {paint.Length} >>\nstream\n{paint}\nendstream"))]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var window = new OptimizeCopyWindow();
        window.ScanPreset.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
        Assert.Equal(new PdfOptimizationOptions(false, false, false, MonochromeCompression.CcittGroup4, true), window.Options);
        window.Mono.SelectedValue = mode;
        window.Destinations.IsChecked = true;
        string profile = Path.Combine(f.Folder, "Digitalização.pdfopt");
        window.Options.SaveProfile(profile);
        window.Close();
        var next = new OptimizeCopyWindow();
        next.LoadProfile(profile);
        var options = next.Options;
        Assert.Equal(new PdfOptimizationOptions(false, false, true, mode, true), options);
        var invalid = Path.Combine(f.Folder, "incompatível.pdfopt");
        var json = JsonNode.Parse(File.ReadAllText(profile))!;
        json["Version"] = 5;
        File.WriteAllText(invalid, json.ToJsonString());
        next.LoadProfile(invalid);
        Assert.Contains("incompatível", next.ProfileMessage.Text);
        Assert.Equal(options, next.Options);
        Assert.Throws<IOException>(() => options.SaveProfile(f.Source));
        next.Close();
        f.Dialogs.Destination = Path.Combine(f.Folder, "digitalizado.pdf");
        await f.Vm.SaveOptimizedCopyAsync(options);
        Assert.True(File.Exists(f.Dialogs.Destination), f.Dialogs.LastMessage ?? f.Vm.StatusText);
        var list = JsonNode.Parse(await ReadQpdfAsync("--json", "--json-key=pages", f.Dialogs.Destination))!;
        var scan = Assert.Single(list["pages"]![0]!["images"]!.AsArray())!;
        Assert.Contains(filter, scan["filter"]!.AsArray().Select(item => (string?)item));
        Assert.Equal(width, (int)scan["width"]!);
        Assert.Equal(height, (int)scan["height"]!);
        Assert.True(new FileInfo(f.Dialogs.Destination).Length < original.Length);
        using var doc = f.Service.Open(f.Dialogs.Destination);
        using var bitmap = doc.RenderPage(0, 1);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                bool white = (image[y * stride + x / 8] & (128 >> (x % 8))) != 0;
                Assert.Equal(white ? SkiaSharp.SKColors.White : SkiaSharp.SKColors.Black, bitmap.GetPixel(x, y));
            }
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    public Task OptimizingACopyKeepsVisibleFieldInkAndOnlyRemovesTheChosenLinks(bool flatten, bool external, bool clean) => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string text) => Encoding.ASCII.GetBytes(text);
        static byte[] Link(string target, int x) => B($"<< /Type /Annot /Subtype /Link /Rect [{x} 5 {x+20} 18] /Border [0 0 0] {target} >>");
        const string appearance = "0 0.7 0 rg 0 0 70 20 re f 0 g BT /F1 12 Tf 4 5 Td (Lia) Tj ET";
        byte[] original = SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /Outlines 13 0 R /AcroForm << /Fields [4 0 R 5 0 R] /DR << /Font << /F1 7 0 R >> >> /DA (/F1 12 Tf 0 g) >> /Names << /Dests << /Names [(Ativo) [3 0 R /Fit] (SemUso) [3 0 R /Fit]] >> >> >>")),
            (2, B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 145] /Resources << >> /Annots [4 0 R 5 0 R 8 0 R 9 0 R 10 0 R 11 0 R 12 0 R] >>")),
            (4, B("<< /Type /Annot /Subtype /Widget /FT /Tx /T (Cliente) /V (Lia) /Rect [10 50 80 70] /F 4 /AP << /N 6 0 R >> >>")),
            (5, B("<< /Type /Annot /Subtype /Widget /FT /Tx /T (Oculto) /V (Lia) /Rect [110 50 180 70] /F 6 /AP << /N 6 0 R >> >>")),
            (6, B($"<< /Type /XObject /Subtype /Form /BBox [0 0 70 20] /Resources << /Font << /F1 7 0 R >> >> /Length {appearance.Length} >>\nstream\n{appearance}\nendstream")),
            (7, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (8, B("<< /Type /Annot /Subtype /Text /Rect [205 95 225 115] /Contents (Conferir cadastro) /F 4 >>")),
            (9, Link("/A << /S /GoToR /F (apendice.pdf) /D [0 /Fit] >>", 5)),
            (10, Link("/A << /S /URI /URI (https://example.org/guia) >>", 55)),
            (11, Link("/Dest (Ativo)", 105)), (12, Link("/Dest (Inexistente)", 155)),
            (13,B("<< /Type /Outlines /First 14 0 R /Last 15 0 R /Count 3 >>")),
            (14,B("<< /Title (Pasta) /Parent 13 0 R /First 16 0 R /Last 16 0 R /Count 1 /Next 15 0 R /Dest (MarcadorAusente) >>")),
            (15,B("<< /Title (Manual local) /Parent 13 0 R /Prev 14 0 R /A << /S /GoToR /F (guia-remoto.pdf) /D [0 /Fit] >> >>")),
            (16,B("<< /Title (Cadastro) /Parent 14 0 R /Dest [3 0 R /Fit] >>"))
        ]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var vm = f.Vm;
        string openedPath = vm.Viewer!.FilePath;
        var options = new OptimizeCopyWindow();
        Assert.Equal(new PdfOptimizationOptions(false, false, false), options.Options);
        options.Flatten.IsChecked = flatten;
        options.FileActions.IsChecked = external;
        options.Destinations.IsChecked = clean;
        var chosen = options.Options;
        options.Close();
        vm.NewBookmarkTitle = "Edição pendente";
        vm.AddBookmarkCommand.Execute(null);
        f.Dialogs.Destination = openedPath;
        await vm.SaveOptimizedCopyAsync(chosen);
        Assert.Contains("aberto", vm.StatusText);
        string output = Path.Combine(f.Folder, "publicado.pdf");
        f.Dialogs.Destination = output;
        await vm.SaveOptimizedCopyAsync(chosen);
        Assert.True(File.Exists(output), f.Dialogs.LastMessage ?? vm.StatusText);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        Assert.True(vm.HasUnsavedEdits);
        Assert.Contains(PdfOutlineEngine.ReadBookmarks(output), b => b.Title == "Edição pendente");
        Assert.Equal(flatten ? 0 : 2, AcroFormEngine.ReadFields(output).Count);
        using var before = f.Service.Open(f.Source);
        using var after = f.Service.Open(output);
        using var expected = before.RenderPage(0, 1);
        using var actual = after.RenderPage(0, 1);
        Assert.True(expected.GetPixel(64, 82).Green > 100 && expected.GetPixel(64, 82).Red < 5);
        Assert.Equal(SkiaSharp.SKColors.White, expected.GetPixel(164, 82));
        for (int y = 72; y < 98; y++)
            for (int x = 5; x < 185; x++)
                Assert.Equal(expected.GetPixel(x,y), actual.GetPixel(x,y));
        var inventory = JsonNode.Parse(await ReadQpdfAsync("--json", "--json-key=qpdf", "--json-key=pages", output))!;
        var entries = inventory["qpdf"]![1]!;
        JsonNode Resolve(JsonNode item) => item is JsonValue ? entries["obj:" + item]!["value"]! : item;
        var page = Resolve(inventory["pages"]![0]!["object"]!);
        var note = Assert.Single(Resolve(page["/Annots"]!).AsArray().Select(item => Resolve(item!)),
            item => (string?)item["/Subtype"] == "/Text");
        Assert.Equal("u:Conferir cadastro", (string?)note["/Contents"]);
        Assert.Equal(0, ((int?)note["/F"] ?? 0) & (64 | 128));
        var objects = entries.ToJsonString();
        Assert.Contains("https://example.org/guia", objects);
        Assert.Contains("u:Ativo", objects);
        Assert.Equal(!external, objects.Contains("apendice.pdf", StringComparison.Ordinal));
        Assert.Equal(!external, objects.Contains("guia-remoto.pdf", StringComparison.Ordinal));
        Assert.Equal(!clean, objects.Contains("Inexistente", StringComparison.Ordinal));
        Assert.Equal(!clean, objects.Contains("SemUso", StringComparison.Ordinal));
        Assert.Equal(!clean, objects.Contains("MarcadorAusente", StringComparison.Ordinal));
        Assert.Contains(PdfOutlineEngine.ReadBookmarks(output), b => b.Title == "Cadastro" && b.PageIndex == 0);
    });
}
