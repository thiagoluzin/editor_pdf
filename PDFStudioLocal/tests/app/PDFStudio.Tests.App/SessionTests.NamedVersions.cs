using System.IO;
using System.IO.Compression;
using PDFStudio.Storage;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task UndoingASameLengthDocumentRevisionRestoresPrintedLabelsPageSizeAndText() => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string v) => System.Text.Encoding.ASCII.GetBytes(v);
        void Write(string path, string prefix, int width)
        {
            string paint = $"BT /F1 12 Tf 25 120 Td ({prefix}) Tj ET";
            File.WriteAllBytes(path, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
                (1,B($"<< /Type /Catalog /Pages 2 0 R /PageLabels << /Nums [0 << /S /D /P ({prefix}-) >>] >> >>")),
                (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
                (3,B($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} 220] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")),
                (4,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
                (5,B($"<< /Length {paint.Length} >>\nstream\n{paint}\nendstream"))]));
        }
        Write(f.Source, "Contrato", 220);
        Write(f.Other, "Anexo", 360);
        await f.Open();
        var store = new DocumentVersions(f.Source, Path.Combine(f.Folder, "versoes"));
        var other = await store.CaptureAsync(f.Other, "Anexo", default);
        Assert.True(await f.Vm.RestoreNamedVersionAsync(store, other, default));
        async Task Check(string label, int width)
        {
            Assert.Equal(label + "-1", f.Vm.PageAddress);
            Assert.Equal(label + "-1 (1)", f.Vm.Thumbnails!.Items[0].Caption);
            Assert.Equal(width, f.Vm.Viewer!.PageSizes[0].Width);
            f.Vm.SearchText = label;
            await f.Vm.SearchCommand.ExecuteAsync(null);
            Assert.Equal(1, f.Vm.MatchCount);
        }
        await Check("Anexo", 360);
        await f.Vm.UndoCommand.ExecuteAsync(null);
        await Check("Contrato", 220);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await Check("Anexo", 360);
    });

    [Fact]
    public Task UndoHistoryListsChangesAcrossSavingAndCanReturnToTheSelectedStep() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        f.Vm.NewBookmarkTitle = "Primeiro";
        f.Vm.AddBookmarkCommand.Execute(null);
        string bookmark = f.Vm.NextUndoDescription!;
        await f.Vm.SaveCommand.ExecuteAsync(null);
        f.Vm.Thumbnails!.RotateClockwiseCommand.Execute(null);
        string rotation = f.Vm.NextUndoDescription!;
        Assert.Equal(new[] { rotation, bookmark }, f.Vm.ReadUndoHistory());
        await f.Vm.UndoThroughAsync(2);
        Assert.Empty(f.Vm.ReadUndoHistory());
        Assert.DoesNotContain(f.Vm.Bookmarks, b => b.Title == "Primeiro");
        await f.Vm.RedoCommand.ExecuteAsync(null);
        Assert.Contains(f.Vm.Bookmarks, b => b.Title == "Primeiro");
        Assert.Equal(rotation, f.Vm.NextRedoDescription);
    });

    [Fact]
    public Task NamedVersionRecoversTypingAfterClosingTheEditorAndRestoresInOneUndo() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        string shelf = Path.Combine(f.Folder, "versoes");
        var store = new DocumentVersions(f.Source, shelf);
        var original = File.ReadAllBytes(f.Source);
        var viewer = f.Vm.Viewer!;
        viewer.IsInsertMode = true;
        Assert.True(viewer.BeginInsertDrag(0, 30 * viewer.Zoom, 70 * viewer.Zoom));
        Assert.True(viewer.EndInsertDrag(0, 240 * viewer.Zoom, 108 * viewer.Zoom));
        viewer.TextDraft!.Text = "Conferência final";
        var proof = await f.Vm.SaveNamedVersionAsync(store, "Antes da revisão", default);
        Assert.NotNull(proof);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        await f.Vm.DisposeAsync();
        using var next = new Fixture();
        await next.Vm.OpenFileAsync(f.Source);
        await next.WaitForAnalysis();
        var reopened = new DocumentVersions(f.Source, shelf);
        Assert.Empty(new DocumentVersions(next.Source, shelf).List());
        var selected = Assert.Single(reopened.List());
        Assert.Equal(proof.Id, selected.Id);
        Assert.Equal("Antes da revisão", selected.Name);
        string exported = Path.Combine(f.Folder, "guardada.pdf");
        await reopened.ExtractAsync(selected.Id, exported, default);
        using (var pdf = PdfDocument.Open(exported)) Assert.Contains("Conferência final", pdf.GetPage(1).Text);
        Assert.True(await next.Vm.RestoreNamedVersionAsync(reopened, selected, default));
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        Assert.Equal("Restaurar versão: Antes da revisão", next.Vm.NextUndoDescription);
        await next.Vm.UndoCommand.ExecuteAsync(null);
        Assert.False(next.Vm.HasUnsavedEdits);
        await next.Vm.RedoCommand.ExecuteAsync(null);
        await next.Vm.SaveCommand.ExecuteAsync(null);
        using (var saved = PdfDocument.Open(f.Source)) Assert.Contains("Conferência final", saved.GetPage(1).Text);
        reopened.Delete(selected.Id);
        Assert.Empty(reopened.List());
        using var copy = PdfDocument.Open(exported);
        Assert.Equal(3, copy.NumberOfPages);
    });

    [Fact]
    public Task AlteredNamedVersionCannotReplaceTheExportDestination() => Sta(async () =>
    {
        using var f = new Fixture();
        var shelf = Path.Combine(f.Folder, "versoes");
        var store = new DocumentVersions(f.Source, shelf);
        var entry = await store.CaptureAsync(f.Source, "Conferência", default);
        string archive = Directory.GetFiles(shelf, "*.pdfversion", SearchOption.AllDirectories).Single();
        byte[] damaged = File.ReadAllBytes(f.Source);
        damaged[6] ^= 1;
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
        {
            zip.GetEntry("document.pdf")!.Delete();
            using var stream = zip.CreateEntry("document.pdf").Open();
            stream.Write(damaged);
        }
        var untouched = File.ReadAllBytes(f.Other);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ExtractAsync(entry.Id, f.Other, default));
        Assert.Equal(untouched, File.ReadAllBytes(f.Other));
    });
}
