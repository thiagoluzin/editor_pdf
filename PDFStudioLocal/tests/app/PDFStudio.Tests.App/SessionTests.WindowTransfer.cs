using System.IO;
using System.Windows;
using PDFStudio.App;
using PDFStudio.App.ViewModels;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task DroppingPdfsOpensTabsAndReselectsAnAlreadyEditedDocument() => Sta(async () =>
    {
        using var f = new Fixture();
        var data = new DataObject(DataFormats.FileDrop, new[] { f.Source, f.Other, f.Source });
        Assert.Empty(MainWindow.DroppedPdfFiles(new DataObject(DataFormats.UnicodeText, f.Source)));
        await f.Vm.OpenDroppedPdfFilesAsync(MainWindow.DroppedPdfFiles(data));
        Assert.Equal(2, f.Vm.Tabs.Count);
        await f.WaitForAnalysis();
        var edited = f.Vm.ActiveTab!;
        var viewer = f.Vm.Viewer!;
        var original = File.ReadAllBytes(f.Other);
        f.Vm.NewBookmarkTitle = "Revisado";
        f.Vm.AddBookmarkCommand.Execute(null);
        Assert.True(edited.IsDirty);
        await f.Vm.OpenDroppedPdfFilesAsync([f.Source, f.Other]);
        Assert.Equal(2, f.Vm.Tabs.Count);
        Assert.Same(edited, f.Vm.ActiveTab);
        Assert.Same(viewer, f.Vm.Viewer);
        Assert.True(edited.IsDirty);
        Assert.Equal(original, File.ReadAllBytes(f.Other));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(edited.IsDirty);
        Assert.Contains(f.Vm.Bookmarks, bookmark => bookmark.Title == "Revisado");
    });

    [Fact]
    public Task MoveTabAcrossWindowsPreservesDraftHistoryAndBackgroundDocument() => Sta(async () =>
    {
        using var source = new Fixture();
        using var destination = new Fixture();
        await source.Vm.OpenFileAsync(source.Other);
        await destination.Open();
        Assert.True(await source.Vm.OpenInNewTabAsync(source.Source));
        await source.WaitForAnalysis();
        var tab = source.Vm.ActiveTab!;
        var viewer = source.Vm.Viewer!;
        var disk = File.ReadAllBytes(source.Source);
        viewer.IsInsertMode = true;
        Assert.True(viewer.BeginInsertDrag(0, 30 * viewer.Zoom, 70 * viewer.Zoom));
        Assert.True(viewer.EndInsertDrag(0, 270 * viewer.Zoom, 104 * viewer.Zoom));
        viewer.Pages[0].InlineEdit!.Text = "Texto na nova janela";
        Assert.True(await source.Vm.MoveTabToWindowAsync(tab, destination.Vm));
        Assert.Same(tab, destination.Vm.ActiveTab);
        Assert.Same(viewer, destination.Vm.Viewer);
        Assert.Equal("Texto na nova janela", viewer.Pages[0].InlineEdit!.Text);
        Assert.Equal(source.Other, source.Vm.Viewer!.FilePath);
        Assert.Single(source.Vm.Tabs);
        Assert.Equal(2, destination.Vm.Tabs.Count);
        Assert.Equal(disk, File.ReadAllBytes(source.Source));
        await destination.Vm.SaveCommand.ExecuteAsync(null);
        using (var saved = PdfDocument.Open(source.Source))
            Assert.Contains("Texto na nova janela", saved.GetPage(1).Text);
        Assert.True(destination.Vm.UndoCommand.CanExecute(null));
        Assert.True(await destination.Vm.MoveTabToWindowAsync(tab, source.Vm));
        source.Vm.UndoCommand.Execute(null);
        Assert.True(source.Vm.HasUnsavedEdits);
        await source.Vm.SaveCommand.ExecuteAsync(null);
        using var undone = PdfDocument.Open(source.Source);
        Assert.DoesNotContain("Texto na nova janela", undone.GetPage(1).Text);
    });

    [Fact]
    public Task MovingLastTabAndClosingItsWindowKeepsCopiedObjectsAvailable() => Sta(async () =>
    {
        using var clipboard = new PageClipboardStore();
        using var source = new Fixture(clipboard: clipboard);
        using var destination = new Fixture(clipboard: clipboard);
        await source.Open();
        string label = string.Empty;
        await source.Vm.CopyPageObjectsAsync((_, objects) =>
        {
            var item = objects.First(obj => obj.Kind == "text");
            label = item.Label;
            return new([item], false);
        });
        Assert.True(destination.Vm.HasCopiedPageObjects);
        Assert.True(await source.Vm.MoveTabToWindowAsync(source.Vm.ActiveTab!, destination.Vm));
        Assert.Empty(source.Vm.Tabs);
        Assert.Null(source.Vm.Viewer);
        await source.Vm.DisposeAsync();
        Assert.True(await destination.Vm.OpenInNewTabAsync(destination.Other));
        await destination.Vm.PastePageObjectsAsync((_, _, _) => new(new ModelPoint(220, 300), true));
        Assert.Equal("Colar objetos", destination.Vm.NextUndoDescription);
        await destination.Vm.SaveCommand.ExecuteAsync(null);
        using var saved = PdfDocument.Open(destination.Other);
        Assert.Contains(string.Concat(label.Where(c => !char.IsWhiteSpace(c))),
            string.Concat(saved.GetPage(1).Text.Where(c => !char.IsWhiteSpace(c))));
    });
}
