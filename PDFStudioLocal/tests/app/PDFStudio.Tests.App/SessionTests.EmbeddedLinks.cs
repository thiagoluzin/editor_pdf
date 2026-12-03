using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PDFStudio.App;
using PDFStudio.Core.Pdf;
using PDFStudio.Tests.Unit.Support;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task EmbeddedLinksOpenTheRequestedAttachmentPageAndReturnToTheParentAfterSaving() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        var child = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /Names << /Dests << /Names [(Capitulo) [4 0 R /XYZ 20 130 1.75]] >> >> >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 200 200] /Resources << >> >>")),
            (3,B("<< /Type /Page /Parent 2 0 R >>")), (4,B("<< /Type /Page /Parent 2 0 R /Annots [5 0 R] >>")),
            (5,B("<< /Type /Annot /Subtype /Link /Rect [0 0 200 200] /A << /S /GoToE /D [0 /Fit] /T << /R /P >> >> >>"))]);
        var original = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [(chave) 4 0 R] >> >> >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << >> /Annots [6 0 R 7 0 R] >>")),
            (4,B("<< /Type /Filespec /F (volume.pdf) /EF << /F 5 0 R >> >>")),
            (5,[..B($"<< /Type /EmbeddedFile /Length {child.Length} >>\nstream\n"), ..child, ..B("\nendstream")]),
            (6,B("<< /Type /Annot /Subtype /Link /Rect [5 165 100 198] /A << /S /GoToE /D (Capitulo) /T << /R /C /P 0 /A (Volume) >> >> >>")),
            (7,B("<< /Type /Annot /Subtype /FileAttachment /Rect [1 1 8 8] /FS 4 0 R /NM (Volume) >>"))]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var vm = f.Vm;
        await vm.AddEmbeddedLinkAsync((_, members) => (new Rect(.3,.3,.4,.4), members.Single(), 3));
        Assert.Contains("2 página(s)", vm.StatusText);
        Assert.False(vm.HasUnsavedEdits);
        await vm.AddEmbeddedLinkAsync((frame, members) =>
        {
            var picker = new ScreenRegionWindow(frame) { Left = -16000, ShowInTaskbar = false };
            picker.ConfigureEmbeddedLink(members);
            Assert.False(picker.AcceptButton.IsEnabled);
            var member = Assert.IsType<PdfPortfolio.Member>(picker.EmbeddedFile.SelectedItem);
            Assert.Equal("volume.pdf", member.Name);
            picker.SelectArea(new(frame.PixelWidth * .3,frame.PixelHeight * .3), new(frame.PixelWidth * .7,frame.PixelHeight * .7));
            picker.EmbeddedPage.Text = "2";
            picker.Close();
            return (picker.SelectedFraction, member, 2);
        });
        Assert.Null(f.Dialogs.LastMessage);
        var preview = await vm.Viewer!.ReadLinkAsync(0,.5,.5);
        Assert.NotNull(preview?.Embedded);
        await vm.UndoCommand.ExecuteAsync(null);
        Assert.Null(await vm.Viewer!.ReadLinkAsync(0,.5,.5));
        await vm.RedoCommand.ExecuteAsync(null);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.HasUnsavedEdits, vm.StatusText);
        var root = vm.Viewer!;
        var target = Assert.IsType<EmbeddedPdfLink>((await root.ReadLinkAsync(0,.5,.5))?.Embedded);
        Assert.Equal("chave", Assert.Single(target.Steps).Key);
        var annotated = Assert.IsType<EmbeddedPdfLink>((await root.ReadLinkAsync(0,.2,.08))?.Embedded);
        Assert.Equal("Volume", Assert.Single(annotated.Steps).AnnotationName);
        using var lease = root.RetainCurrentRevision();
        var reader = new EmbeddedReaderWindow(root.SourcePath, "Principal", target) { Left = -16000, ShowInTaskbar = false };
        var dialog = reader.Dispatcher.InvokeAsync(reader.RunAsync);
        string? extracted = null;
        async Task<PdfViewerViewModel> Ready(string title)
        {
            await WaitFor(() => reader.Reader.IsEnabled && (reader.Title == title || reader.Status.Text.Length > 0));
            Assert.Equal("", reader.Status.Text);
            return Assert.IsType<PdfViewerViewModel>(reader.DataContext);
        }
        try
        {
            var opened = await Ready("volume.pdf");
            extracted = opened.SourcePath;
            Assert.Equal(child, File.ReadAllBytes(extracted));
            Assert.Equal(2, opened.CurrentPage);
            var parent = Assert.IsType<EmbeddedPdfLink>((await opened.ReadLinkAsync(1,.5,.5))?.Embedded);
            reader.FollowEmbedded(null, parent);
            Assert.Equal(1, (await Ready("Principal")).CurrentPage);
            Assert.False(File.Exists(extracted));
            reader.FollowEmbedded(null, annotated);
            var chapter = await Ready("volume.pdf");
            Assert.Equal(2, chapter.CurrentPage);
            Assert.Equal(175, chapter.ZoomPercent);
            extracted = chapter.SourcePath;
            reader.FollowEmbedded(null, new EmbeddedPdfLink([new(false, Key: "ausente")], 0, "/Fit", null, null));
            await WaitFor(() => reader.Reader.IsEnabled);
            Assert.Contains("não foi encontrado", reader.Status.Text);
            Assert.Same(chapter, reader.DataContext);
            Assert.Equal(2, chapter.CurrentPage);
        }
        finally
        {
            reader.Close();
            await (await dialog);
        }
        Assert.False(File.Exists(extracted));
        Assert.Same(root, vm.Viewer);
    });
}
