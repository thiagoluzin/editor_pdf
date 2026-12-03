using System.IO.Compression;
using System.Printing;
using System.Windows.Xps.Packaging;
using System.Xml.Linq;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.Rendering;
using UglyToad.PdfPig.Writer;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task MixedPaperPreviewKeepsSelectedSheetSizesAndMarksAfterSaving() => Sta(async () =>
    {
        await using var f = new Fixture();
        var pdf = new PdfDocumentBuilder();
        var font = pdf.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        var sizes = new[] { (612, 792), (842, 595), (360, 480) };
        foreach (var (width, height) in sizes)
        {
            var page = pdf.AddPage(width, height);
            page.DrawRectangle(new(32, 70), 40, 20, 0, true);
            page.AddText(width.ToString(), 12, new(90, 70), font);
        }
        File.WriteAllBytes(f.Other, pdf.Build());
        await ReadQpdfAsync("--rotate=+90:3", "--set-page-labels", "1:r", "--", f.Other, f.Source);
        var original = File.ReadAllBytes(f.Source);
        var window = new PrintLayoutWindow(f.Source, f.Source);
        try
        {
            window.TrayBySize.IsChecked = true;
            window.Layout.SelectedValue = "actual";
            window.Pages.Text = "i,iii,ii,i";
            window.Reverse.IsChecked = true;
            Assert.False(window.Paper.IsEnabled);
            var options = window.ReadOptions();
            Assert.True(options.MatchPageSize);
            await window.EnsurePreviewAsync(options);
            string output = Path.Combine(f.Folder, "mistas.pdf");
            await window.SavePreviewAsAsync(output);
            using var source = new PdfiumDocumentService().Open(f.Source);
            using var saved = new PdfiumDocumentService().Open(output);
            int[] order = [0, 1, 2, 0];
            Assert.Equal(order.Length, saved.PageCount);
            for (int i = 0; i < order.Length; i++)
            {
                var size = source.GetPageSize(order[i]);
                Assert.Equal(size.Width, saved.GetPageSize(i).Width, 1);
                Assert.Equal(size.Height, saved.GetPageSize(i).Height, 1);
                using var before = source.RenderForPrint(order[i], 1);
                using var after = saved.RenderForPrint(i, 1);
                int marks = 0;
                for (int y = 4; y < before.Height; y += 8)
                    for (int x = 4; x < before.Width; x += 8)
                    {
                        bool ink = before.GetPixel(x, y).Red < 100;
                        if (ink) marks++;
                        Assert.True(ink == (after.GetPixel(x, y).Red < 100), $"Folha {i+1}, marca em ({x}, {y}).");
                    }
                Assert.True(marks > 0);
            }
            foreach (var layout in new[] { "multiple", "booklet", "poster" })
            {
                window.Layout.SelectedValue = layout;
                Assert.False(window.TrayBySize.IsEnabled);
                Assert.False(window.ReadOptions().MatchPageSize);
                Assert.True(window.Paper.IsEnabled);
            }
            window.Layout.SelectedValue = "fit";
            Assert.True(window.ReadOptions().MatchPageSize);
            window.PhysicalPages.IsChecked = true;
            window.Pages.Text = "1,3,2,1";
            window.Subset.SelectedValue = "even";
            await window.EnsurePreviewAsync(window.ReadOptions());
            string evenPath = Path.Combine(f.Folder, "pares.pdf");
            await window.SavePreviewAsAsync(evenPath);
            using var even = new PdfiumDocumentService().Open(evenPath);
            Assert.Equal(1, even.PageCount);
            Assert.Equal(source.GetPageSize(1), even.GetPageSize(0));
            window.Subset.SelectedValue = "all";
            window.TrayBySize.IsChecked = false;
            window.Paper.Text = "Letter";
            window.OrientationBox.SelectedValue = "portrait";
            await window.EnsurePreviewAsync(window.ReadOptions());
            string uniform = Path.Combine(f.Folder, "carta.pdf");
            await window.SavePreviewAsAsync(uniform);
            using var fixedSheets = new PdfiumDocumentService().Open(uniform);
            Assert.Equal(order.Length, fixedSheets.PageCount);
            for (int i = 0; i < fixedSheets.PageCount; i++)
            {
                Assert.Equal(612, fixedSheets.GetPageSize(i).Width, 1);
                Assert.Equal(792, fixedSheets.GetPageSize(i).Height, 1);
            }
            Assert.Equal(original, File.ReadAllBytes(f.Source));
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task MixedPaperJobsCarryTheSizeAndOrientationOfEachSelectedPdfPage() => Sta(async () =>
    {
        await using var f = new Fixture();
        var pdf = new PdfDocumentBuilder();
        pdf.AddPage(612, 792);
        pdf.AddPage(842, 595);
        pdf.AddPage(360, 480);
        File.WriteAllBytes(f.Source, pdf.Build());
        using var document = new PdfiumDocumentService().Open(f.Source);
        var path = Path.Combine(f.Folder, "folhas.xps");
        var job = new PrintTicket { InputBin = InputBin.AutoSelect, CopyCount = 2, Duplexing = Duplexing.TwoSidedLongEdge };
        int measured = 0;
        using (var xps = new XpsDocument(path, FileAccess.ReadWrite))
            PdfPrintService.WritePageSizedJob(XpsDocument.CreateXpsDocumentWriter(xps), document, [1, 0, 2, 1], 72, true,
                job, [new(PageMediaSizeName.NorthAmericaLetter, 816, 1056), new(PageMediaSizeName.ISOA4, 793.7, 1122.5)],
                settings => { Assert.Equal(InputBin.AutoSelect, settings.InputBin); measured++; return null; });
        Assert.Equal(3, measured);
        using var archive = ZipFile.OpenRead(path);
        var parts = archive.Entries.Where(e => e.FullName.EndsWith(".fpage")).OrderBy(e => e.FullName).ToArray();
        Assert.Equal(4, parts.Length);
        var expected = new[] { (1122.5, 793.7), (816d, 1056d), (480d, 640d), (1122.5, 793.7) };
        for (int i = 0; i < parts.Length; i++)
        {
            var page = parts[i];
            using var stream = page.Open();
            var xml = XDocument.Load(stream).Root!;
            Assert.Equal(expected[i].Item1, (double)xml.Attribute("Width")!, 1);
            Assert.Equal(expected[i].Item2, (double)xml.Attribute("Height")!, 1);
            var ticket = ReadTicket(page.FullName);
            Assert.Equal(i is 0 or 3 ? PageOrientation.Landscape : PageOrientation.Portrait, ticket.PageOrientation);
            Assert.Equal(Math.Min(expected[i].Item1, expected[i].Item2), ticket.PageMediaSize!.Width!.Value, 1);
            Assert.Equal(Math.Max(expected[i].Item1, expected[i].Item2), ticket.PageMediaSize.Height!.Value, 1);
        }
        var sequence = ReadTicket(archive.Entries.Single(e => e.FullName.EndsWith(".fdseq")).FullName);
        Assert.Equal(InputBin.AutoSelect, sequence.InputBin);
        Assert.Equal(2, sequence.CopyCount);
        Assert.Equal(Duplexing.TwoSidedLongEdge, sequence.Duplexing);

        PrintTicket ReadTicket(string part)
        {
            var dir = part[..(part.LastIndexOf('/') + 1)];
            using var rels = archive.GetEntry(dir + "_rels/" + Path.GetFileName(part) + ".rels")!.Open();
            var target = (string)XDocument.Load(rels).Root!.Elements().Single(r =>
                ((string)r.Attribute("Type")!).EndsWith("/printticket", StringComparison.OrdinalIgnoreCase)).Attribute("Target")!;
            var location = new Uri(new Uri("https://local.invalid/" + part), target).AbsolutePath.TrimStart('/');
            using var input = archive.GetEntry(location)!.Open();
            return new PrintTicket(input);
        }
    });
}
