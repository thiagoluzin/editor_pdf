using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PDFStudio.App;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Merge;
using PDFStudio.Core.Pdf;
using PDFStudio.UI.Viewing;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task CombiningDocumentsPreservesBothAttachmentsWithTheSameNameAndTheirDescriptions() => Sta(async () =>
    {
        using var f = new Fixture();
        var inputs = new List<MergeItem>();
        var originals = new List<byte[]>();
        foreach (var label in new[] { "Contrato", "Adendo" })
        {
            var payload = Path.Combine(f.Folder, "recibo.txt");
            File.WriteAllText(payload, label + " nº 7");
            var input = Path.Combine(f.Folder, label + ".pdf");
            await ReadQpdfAsync(f.Other, "--add-attachment", payload, "--description=" + label, "--", input);
            inputs.Add(new MergeItem { Path = input, Kind = MergeItemKind.Pdf });
            originals.Add(File.ReadAllBytes(input));
        }
        var output = Path.Combine(f.Folder, "conjunto.pdf");
        var report = await new MergePipeline(new QpdfTool(), null, preserveStructure: true)
            .RunAsync(inputs, output, MergeOptions.A4);
        Assert.Equal(2, report.PageCount);
        var members = PdfPortfolio.ListMembers(output, default);
        Assert.Equal(2, members.Count);
        foreach (var (input, original) in inputs.Zip(originals))
        {
            var label = Path.GetFileNameWithoutExtension(input.Path);
            var item = Assert.Single(members, member => member.Description == label);
            var extracted = Path.Combine(f.Folder, label + ".txt");
            await PdfPortfolio.ExtractAsync(output, item, extracted, default);
            Assert.Equal(label + " nº 7", File.ReadAllText(extracted));
            Assert.Equal(original, File.ReadAllBytes(input.Path));
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CombiningAndInsertingLayeredPagesKeepsDefaultsInheritedGeometryAndSharedResources(bool insert) => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string text) => System.Text.Encoding.ASCII.GetBytes(text);
        const string paint = "q 8 0 0 8 23 25 cm /Im Do Q /OC /L BDC 1 0 0 rg 34 24 14 10 re f EMC BT /F 6 Tf 25 45 Td (OK) Tj ET";
        byte[] Source(int i) => PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1, B($"<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [4 0 R] /D << /Order [4 0 R] /{(i == 1 ? "ON" : "OFF")} [4 0 R] >> >> >>")),
            (2, B("<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [5 6 145 106] /CropBox [15 16 125 96] /Rotate 90 /Resources << /Properties << /L 4 0 R >> /Font << /F 5 0 R >> /XObject << /Im 7 0 R >> >> >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /Contents 6 0 R >>")), (4, B($"<< /Type /OCG /Name (Cor {i}) >>")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6, B($"<< /Length {paint.Length} >>\nstream\n{paint}\nendstream")),
            (7, [.. B("<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Length 3 >>\nstream\n"), 255, 0, 255, .. B("\nendstream")])]);
        File.WriteAllBytes(f.Source, Source(1));
        File.WriteAllBytes(f.Other, Source(2));
        var pipeline = new MergePipeline(new QpdfTool(), null, preserveStructure: true);
        var output = Path.Combine(f.Folder, "combinado.pdf");
        if (insert)
        {
            await f.Open();
            await f.Vm.InsertPageFilesAsync([f.Other], pipeline, false);
            Assert.Equal(2, f.Vm.Viewer!.PageCount);
            Assert.Equal(Source(1), File.ReadAllBytes(f.Source));
            await f.Vm.SaveCommand.ExecuteAsync(null);
            output = f.Source;
        }
        else
        {
            var inputs = new[] { f.Source, f.Other }.Select(path => new MergeItem { Path = path, Kind = MergeItemKind.Pdf }).ToArray();
            var report = await pipeline.RunAsync(inputs, output, MergeOptions.A4);
            Assert.Equal(2, report.PageCount);
            Assert.Equal(Source(1), File.ReadAllBytes(f.Source));
        }
        Assert.Equal(Source(2), File.ReadAllBytes(f.Other));
        var json = JsonNode.Parse(await ReadQpdfAsync("--json", output))!;
        var objects = json["qpdf"]![1]!;
        var pages = json["pages"]!.AsArray().Select(p => objects["obj:" + (string)p!["object"]!]!["value"]!).ToArray();
        Assert.Equal(2, pages.Length);
        foreach (var page in pages)
        {
            Assert.Equal(new[] { 15, 16, 125, 96 }, page["/CropBox"]!.AsArray().Select(n => (int)n!));
            Assert.Equal(new[] { 5, 6, 145, 106 }, page["/MediaBox"]!.AsArray().Select(n => (int)n!));
            Assert.Equal(90, (int)page["/Rotate"]!);
        }
        string Ref(int index, string kind, string key) => (string)pages[index]["/Resources"]![kind]![key]!;
        Assert.Equal(Ref(0, "/XObject", "/Im"), Ref(1, "/XObject", "/Im"));
        Assert.Equal(Ref(0, "/Font", "/F"), Ref(1, "/Font", "/F"));
        Assert.NotEqual(Ref(0, "/Properties", "/L"), Ref(1, "/Properties", "/L"));
        using var layers = await PDFStudio.Core.Pdf.PdfLayerPreview.OpenAsync(output, default);
        Assert.Equal(new[] { "Cor 1", "Cor 2" }, layers.Layers.Select(l => l.Name));
        Assert.Equal(new[] { true, false }, layers.Layers.Select(l => l.Initial));
        using var visible = SkiaSharp.SKBitmap.Decode(await layers.RenderAsync(1, [true, false], default));
        using var hidden = SkiaSharp.SKBitmap.Decode(await layers.RenderAsync(2, [true, false], default));
        using var enabled = SkiaSharp.SKBitmap.Decode(await layers.RenderAsync(2, [true, true], default));
        Assert.Contains(SkiaSharp.SKColors.Red, visible.Pixels);
        Assert.DoesNotContain(SkiaSharp.SKColors.Red, hidden.Pixels);
        Assert.Equal(visible.Pixels, enabled.Pixels);
    });

    [Fact]
    public Task DroppingExplorerFilesAfterSecondThumbnailInsertsAtThatPage() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var panel = new ThumbnailsPanel { DataContext = f.Vm.Thumbnails };
        var window = new Window { Content = panel, Width = 230, Height = 700, Left = -16000, Top = -16000,
            ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            window.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var list = (ListBox)panel.FindName("ThumbList");
            var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
            var point = item.TranslatePoint(new Point(item.ActualWidth / 2, item.ActualHeight * .75), list);
            Task? insert = null;
            panel.PageFilesDropped += (_, e) =>
            {
                Assert.Equal(2, e.Page);
                Assert.False(e.Before);
                insert = f.Vm.InsertPageFilesAsync(e.Paths, new MergePipeline(new QpdfTool()), e.Before, e.Page);
            };
            var drop = new DataObject(DataFormats.FileDrop, new[] { f.Other });
            Assert.True(panel.TryDropFiles(drop, point, false));
            Assert.Null(insert);
            Assert.True(panel.TryDropFiles(drop, point, true));
            await insert!;
            Assert.Equal(4, f.Vm.Viewer!.Pages.Count);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            using var pdf = PdfDocument.Open(f.Source);
            Assert.Contains("Amostra 01", pdf.GetPage(3).Text);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task InsertingClipboardAndFilePagesKeepsTheirOrderAndUndoesTogether(bool before) => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var original = File.ReadAllBytes(f.Source);
        var converter = new MergePipeline(new QpdfTool());
        f.Vm.Viewer!.GoToPage(2);
        var data = new DataObject(DataFormats.UnicodeText, "Trecho copiado da área de transferência.");
        var text = Assert.Single(CreatePdfWindow.CaptureClipboard(data, new DirectoryInfo(f.Folder)));
        await f.Vm.InsertPageFilesAsync([text, f.Other], converter, before);
        Assert.True(f.Vm.NextUndoDescription == "Inserir páginas", f.Dialogs.LastMessage ?? f.Vm.StatusText);
        int at = before ? 2 : 3;
        Assert.Equal(at, f.Vm.Viewer!.CurrentPage);
        Assert.Equal(5, f.Vm.Viewer.Pages.Count);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.Equal(3, f.Vm.Viewer.Pages.Count);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        using var saved = PdfDocument.Open(f.Source);
        Assert.Contains("Trecho copiado", saved.GetPage(at).Text);
        Assert.Contains("Amostra 01", saved.GetPage(at + 1).Text);
        Assert.Contains("Pagina 3 de 3", saved.GetPage(5).Text);
        var published = File.ReadAllBytes(f.Source);
        await f.Vm.InsertPageFilesAsync([Path.Combine(f.Folder, "faltando.pdf"), text], converter, false);
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.Equal(5, f.Vm.Viewer.Pages.Count);
        Assert.Equal(published, File.ReadAllBytes(f.Source));
    });
}
