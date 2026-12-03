using System.IO;
using System.Windows;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task ReloadKeepsUnsavedWorkOnCancelOrFailureThenOpensTheCurrentDiskVersion() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var originalTab = f.Vm.ActiveTab!;
        var writing = f.Vm.Viewer!;
        File.SetLastWriteTimeUtc(f.Source, File.GetLastWriteTimeUtc(f.Source).AddMinutes(-2));
        await f.Vm.CheckOpenFileOnDiskAsync();
        Assert.False(originalTab.HasDiskChange);
        writing.SetZoom(1.75);
        f.Vm.Thumbnails!.DuplicateCommand.Execute(null);
        File.Copy(f.Other, f.Source, true);
        await f.Vm.CheckOpenFileOnDiskAsync();
        Assert.Contains("mudou", originalTab.DiskChangeNotice);
        f.Dialogs.Answer = MessageBoxResult.No;
        await f.Vm.ReloadFileCommand.ExecuteAsync(null);
        Assert.Same(writing, f.Vm.Viewer);
        Assert.True(f.Vm.HasUnsavedEdits);
        f.Dialogs.Answer = MessageBoxResult.Yes;
        File.Move(f.Source, Path.Combine(f.Folder,"temporario.pdf"));
        await f.Vm.CheckOpenFileOnDiskAsync();
        Assert.Contains("indisponível", originalTab.DiskChangeNotice);
        await f.Vm.ReloadFileCommand.ExecuteAsync(null);
        Assert.Same(writing, f.Vm.Viewer);
        Assert.True(f.Vm.HasUnsavedEdits);
        File.Copy(f.Other, f.Source);
        await f.Vm.ReloadFileCommand.ExecuteAsync(null);
        Assert.Same(originalTab, f.Vm.ActiveTab);
        Assert.False(originalTab.HasDiskChange);
        Assert.Single(f.Vm.Tabs);
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.Equal(1, f.Vm.Viewer!.PageCount);
        Assert.Equal(1.75, f.Vm.Viewer.Zoom, 2);
        Assert.Equal(await File.ReadAllBytesAsync(f.Other), await File.ReadAllBytesAsync(f.Source));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CloseAllCanCancelThenSaveOrDiscardTheTwoEditedTabs(bool save) => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        f.Vm.Thumbnails!.DuplicateCommand.Execute(null);
        Assert.True(await f.Vm.OpenInNewTabAsync(f.Other));
        f.Vm.Thumbnails!.DuplicateCommand.Execute(null);
        f.Dialogs.Answer = MessageBoxResult.Cancel;
        await f.Vm.CloseAllTabsCommand.ExecuteAsync(null);
        Assert.Equal(2, f.Vm.Tabs.Count);
        Assert.True(f.Vm.HasUnsavedEdits);
        f.Dialogs.Answer = save ? MessageBoxResult.Yes : MessageBoxResult.No;
        await f.Vm.CloseAllTabsCommand.ExecuteAsync(null);
        Assert.Empty(f.Vm.Tabs);
        Assert.Null(f.Vm.Viewer);
        using var first = PdfDocument.Open(f.Source);
        using var second = PdfDocument.Open(f.Other);
        Assert.Equal(save ? 4 : 3, first.NumberOfPages);
        Assert.Equal(save ? 2 : 1, second.NumberOfPages);
    });
}
