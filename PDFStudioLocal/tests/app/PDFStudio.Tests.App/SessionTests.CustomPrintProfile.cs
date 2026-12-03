using System.IO;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.Analysis;
using PDFStudio.App;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task SavedPrintProfileInspectsSizeFontAndActualRotatedImageResolution() => Sta(async () =>
    {
        using var f = new Fixture();
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PDFStudioLocal.slnx"))) dir = dir.Parent;
        var source = Path.Combine(dir!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/rotated-preflight-image.pdf");
        var profile = new PrintInspectionProfile { Name = "Folheto", MinimumImagePpi = 100, MinimumTextPt = 8,
            PageWidthMm = 76.2, PageHeightMm = 101.6, RequireEmbeddedFonts = false };
        var path = Path.Combine(f.Folder, "perfil.json");
        profile.Save(path);
        var loaded = PrintInspectionProfile.Load(path);
        Assert.Equal(profile, loaded);
        Assert.Empty(loaded.Inspect(source));
        var strict = loaded with { RequireEmbeddedFonts = true, PageWidthMm = 210, PageHeightMm = 297,
            MinimumImagePpi = 200, MinimumTextPt = 12 };
        var issues = strict.Inspect(source);
        Assert.Equal(4, issues.Count);
        Assert.Contains(issues, line => line.Contains("100 ppi"));
        Assert.Contains(issues, line => line.Contains("Helvetica"));
        Assert.Contains(issues, line => line.Contains("8 pt"));
        Assert.Throws<InvalidDataException>(() => (loaded with { MinimumImagePpi = -1 }).Save(path));
        Assert.Equal(profile, PrintInspectionProfile.Load(path));
        var window = new PrintInspectionWindow(source) { ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        try
        {
            var run = Assert.IsType<Button>(window.FindName("Run"));
            run.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var export = Assert.IsType<Button>(window.FindName("Export"));
            var until = DateTime.UtcNow.AddSeconds(25);
            while (!export.IsEnabled && DateTime.UtcNow < until) await Task.Delay(40);
            var report = Assert.IsType<TextBox>(window.FindName("Report")).Text;
            Assert.True(export.IsEnabled, report);
            Assert.Contains("100 ppi", report);
            Assert.Contains("Helvetica", report);
            var presets = (ComboBox)window.FindName("Presets");
            presets.SelectedIndex = 2;
            Assert.False(export.IsEnabled);
            var images = Assert.IsType<PrintInspectionProfile>(presets.SelectedItem);
            Assert.Equal(300, images.MinimumImagePpi);
            Assert.False(images.RequireEmbeddedFonts);
            run.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            until = DateTime.UtcNow.AddSeconds(25);
            while (!export.IsEnabled && DateTime.UtcNow < until) await Task.Delay(40);
            var findings = images.Inspect(source);
            Assert.Single(findings);
            var result = new PrintInspectionReport("Folheto & capa.pdf", images, findings);
            var display = ((TextBox)window.FindName("Report")).Text;
            Assert.Contains(findings[0], display);
            Assert.DoesNotContain("Helvetica", display);
            var objectTab = (TabItem)window.FindName("ObjectTab");
            Assert.True(objectTab.IsEnabled);
            objectTab.IsSelected = true;
            var tree = (TreeView)window.FindName("Findings");
            window.UpdateLayout();
            var group = Assert.IsType<PrintFindingGroup>(Assert.Single(tree.Items.Cast<object>()));
            Assert.Equal("Página 1", group.Title);
            var finding = Assert.Single(group.Findings);
            Assert.Equal(findings[0], finding.ReportLine);
            var page = (TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(group);
            page.IsExpanded = true;
            window.UpdateLayout();
            var item = (TreeViewItem)page.ItemContainerGenerator.ContainerFromItem(finding);
            item.IsSelected = true;
            var details = ((TextBlock)window.FindName("ObjectDetails")).Text;
            Assert.Contains("Objeto " + finding.ObjectId, details);
            Assert.Contains("Fluxo de origem " + finding.StreamId, details);
            Assert.Contains("Posição no PDF", details);
            Assert.True(finding.Bounds is { Width: > 0, Height: > 0 });
            var previewTab = (TabItem)window.FindName("PreviewTab");
            Assert.True(previewTab.IsEnabled);
            previewTab.IsSelected = true;
            window.UpdateLayout();
            var preview = (Image)window.FindName("ObjectPreview");
            until = DateTime.UtcNow.AddSeconds(20);
            while (preview.Source is null && DateTime.UtcNow < until) await Task.Delay(30);
            var bitmap = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(preview.Source);
            Assert.Equal(144, bitmap.PixelWidth);
            Assert.Equal(288, bitmap.PixelHeight);
            using var document = f.Service.Open(source);
            using var full = document.RenderForPrint(0, 4, null, default);
            var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
            var fullPixels = full.Bytes;
            for (int row = 0; row < bitmap.PixelHeight; row++)
                Assert.True(fullPixels.AsSpan((464 + row) * full.RowBytes + 256 * 4, bitmap.PixelWidth * 4)
                    .SequenceEqual(pixels.AsSpan(row * bitmap.PixelWidth * 4, bitmap.PixelWidth * 4)));
            Assert.InRange(pixels[(144 * 144 + 72) * 4], (byte)120, (byte)135);
            ((TextBox)window.FindName("ImagePpi")).Text = "90";
            Assert.False(export.IsEnabled);
            Assert.False(objectTab.IsEnabled);
            Assert.False(previewTab.IsEnabled);
            Assert.Null(preview.Source);
            Assert.Empty(tree.Items);
            foreach (var suffix in new[] {".txt", ".xml", ".pdf"})
                result.Save(Path.Combine(f.Folder, "inspeção" + suffix));
            Assert.Contains(findings[0], File.ReadAllText(Path.Combine(f.Folder, "inspeção.txt")));
            var xml = System.Xml.Linq.XDocument.Load(Path.Combine(f.Folder, "inspeção.xml"));
            Assert.Equal("Folheto & capa.pdf", (string?)xml.Root!.Attribute("documento"));
            Assert.Equal(findings[0], xml.Descendants("ocorrencia").Single().Value);
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(Path.Combine(f.Folder, "inspeção.pdf"));
            Assert.Contains("100 ppi", pdf.GetPage(1).Text);
            Assert.Contains("Folheto & capa.pdf", pdf.GetPage(1).Text);
        }
        finally { window.Close(); }
    });
}
