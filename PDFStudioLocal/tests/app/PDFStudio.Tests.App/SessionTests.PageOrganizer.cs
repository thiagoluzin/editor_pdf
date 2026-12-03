using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PDFStudio.App;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Merge;
using PDFStudio.UI.Viewing;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task DraggingThumbnailsBetweenWindowsCopiesSelectedPagesWithPendingTextAndUndo() => Sta(async () =>
    {
        using var source = new Fixture();
        using var target = new Fixture();
        var pdf = new PdfDocumentBuilder();
        var font = pdf.AddStandard14Font(Standard14Font.Helvetica);
        foreach (string title in new[] { "Contrato", "Anexo", "Recibo" })
            pdf.AddPage(200, 300).AddText(title, 14, new(20, 200), font);
        var original = pdf.Build();
        File.WriteAllBytes(source.Source, original);
        File.WriteAllBytes(target.Source, original);
        await source.Open();
        await target.Open();
        var from = new ThumbnailsPanel { DataContext = source.Vm.Thumbnails };
        var to = new ThumbnailsPanel { DataContext = target.Vm.Thumbnails };
        Window Host(ThumbnailsPanel panel) => new() { Content = panel, Width = 230, Height = 700,
            Left = -16000, Top = -16000, ShowActivated = false, ShowInTaskbar = false };
        var left = Host(from);
        var right = Host(to);
        try
        {
            left.Show();
            right.Show();
            right.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var viewer = source.Vm.Viewer!;
            viewer.IsEditMode = true;
            viewer.SelectAdjacentObject(1);
            viewer.EditSelectedTextCommand.Execute(null);
            viewer.TextDraft!.Text = "Revisado";
            from.SelectPages(source.Vm.Thumbnails!.Items.Where(p => p.DisplayNumber != 2).ToArray());
            var list = (ListBox)to.FindName("ThumbList");
            var first = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            var point = first.TranslatePoint(new Point(first.ActualWidth / 2, first.ActualHeight * .75), list);
            Task? insertion = null;
            to.DocumentPagesDropped += (_, e) =>
            {
                Assert.Same(from, e.Source);
                Assert.Equal(new[] { 1, 3 }, e.Pages);
                Assert.Equal(1, e.Page);
                Assert.False(e.Before);
                insertion = target.Vm.InsertDraggedPagesAsync(source.Vm, e.Pages, e.Page, e.Before, new MergePipeline(new QpdfTool()));
            };
            IDataObject? payload = null;
            from.DragSelectedPages(data =>
            {
                payload = data;
                Assert.True(to.TryDropDocumentPages(data, point, false));
                Assert.Null(insertion);
                Assert.True(to.TryDropDocumentPages(data, point, true));
            });
            Assert.NotNull(insertion);
            Assert.False(to.TryDropDocumentPages(payload!, point, true));
            await insertion;
            Assert.Equal(5, target.Vm.Viewer!.PageCount);
            await target.Vm.UndoCommand.ExecuteAsync(null);
            Assert.Equal(3, target.Vm.Viewer!.PageCount);
            await target.Vm.RedoCommand.ExecuteAsync(null);
            await target.Vm.SaveCommand.ExecuteAsync(null);
            using var saved = PdfDocument.Open(target.Source);
            Assert.Equal(new[] { "Contrato", "Revisado", "Recibo", "Anexo", "Recibo" }, saved.GetPages().Select(p => p.Text));
            Assert.Equal(original, File.ReadAllBytes(source.Source));
            Assert.True(source.Vm.HasUnsavedEdits);
        }
        finally { right.Close(); left.Close(); }
    });

    [Fact]
    public Task CuttingAndPastingPagesBetweenDocumentsCarriesPendingTextAndPreservesTheSourceOnClipboardFailure() => Sta(async () =>
    {
        using var source = new Fixture();
        var doc = new PdfDocumentBuilder();
        var font = doc.AddStandard14Font(Standard14Font.Helvetica);
        foreach (string title in new[] { "Contrato", "Anexo", "Recibo" })
            doc.AddPage(200, 300).AddText(title, 14, new(20, 200), font);
        var original = doc.Build();
        File.WriteAllBytes(source.Source, original);
        await source.Open();
        var model = source.Vm;
        var thumbs = model.Thumbnails!;
        bool published = false;
        await model.CopySelectedPagesAsync([1, 2, 3], true, _ => published = true);
        Assert.False(published);
        await model.CopySelectedPagesAsync([1], true, _ => throw new IOException("ocupada"));
        Assert.Contains("seleção continua", model.StatusText);
        Assert.Equal(3, thumbs.Items.Count);
        Assert.False(model.HasUnsavedEdits);

        var viewer = model.Viewer!;
        viewer.IsEditMode = true;
        viewer.SelectAdjacentObject(1);
        viewer.EditSelectedTextCommand.Execute(null);
        viewer.TextDraft!.Text = "Revisado";
        IDataObject? clipboard = null;
        await model.CopySelectedPagesAsync([3, 1], true, data => clipboard = data);
        Assert.Equal(1, Assert.Single(thumbs.Items).PageIndex);
        Assert.Equal(original, File.ReadAllBytes(source.Source));
        Assert.True(clipboard!.GetDataPresent("application/pdf", false));
        Assert.True(clipboard.GetDataPresent("Portable Document Format", false));
        model.UndoCommand.Execute(null);
        Assert.Equal(3, thumbs.Items.Count);

        using var target = new Fixture();
        File.WriteAllBytes(target.Source, original);
        await target.Open();
        var copied = CreatePdfWindow.CaptureClipboard(clipboard, new DirectoryInfo(target.Folder));
        await target.Vm.InsertPageFilesAsync(copied, new MergePipeline(new QpdfTool()), false, 2);
        Assert.Equal(5, target.Vm.Viewer!.PageCount);
        await target.Vm.SaveCommand.ExecuteAsync(null);
        using var saved = PdfDocument.Open(target.Source);
        Assert.Equal(new[] { "Contrato", "Anexo", "Revisado", "Recibo", "Recibo" }, saved.GetPages().Select(p => p.Text));
        Assert.Equal(original, File.ReadAllBytes(source.Source));
    });

    [Fact]
    public Task ExtractingSelectedPagesIncludesUnsavedOrderAndDeletesOnlyAfterEveryFileWasWritten() => Sta(async () =>
    {
        using var f = new Fixture();
        var doc = new PdfDocumentBuilder();
        var font = doc.AddStandard14Font(Standard14Font.Helvetica);
        for (int n = 1; n <= 4; n++) doc.AddPage(200, 300).AddText($"Folha {n}", 14, new(20, 200), font);
        File.WriteAllBytes(f.Source, doc.Build());
        await f.Open();
        byte[] original = File.ReadAllBytes(f.Source);
        var thumbnails = f.Vm.Thumbnails!;
        foreach (var item in thumbnails.Items) item.IsSelected = item.DisplayNumber == 4;
        thumbnails.MoveSelectionTo(0);
        string destination = Path.Combine(f.Folder, "Contrato.pdf");
        string first = Path.Combine(f.Folder, "Contrato (página 1).pdf"), third = Path.Combine(f.Folder, "Contrato (página 3).pdf");
        File.WriteAllText(third, "anterior");
        await f.Vm.ExtractSelectedPagesAsync([1, 3], destination, true, true);
        Assert.Equal(4, thumbnails.Items.Count);
        Assert.False(File.Exists(first));
        Assert.Equal("anterior", File.ReadAllText(third));
        File.Delete(third);
        await f.Vm.ExtractSelectedPagesAsync([3, 1], destination, false, false);
        using (var joined = PdfDocument.Open(destination))
            Assert.Equal(new[] { "Folha 4", "Folha 2" }, joined.GetPages().Select(p => p.Text));
        await f.Vm.ExtractSelectedPagesAsync([1, 3], destination, true, true);
        using (var a = PdfDocument.Open(first)) Assert.Equal("Folha 4", Assert.Single(a.GetPages()).Text);
        using (var b = PdfDocument.Open(third)) Assert.Equal("Folha 2", Assert.Single(b.GetPages()).Text);
        Assert.Equal(new[] { 0, 2 }, thumbnails.Items.Select(p => p.PageIndex));
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        f.Vm.UndoCommand.Execute(null);
        Assert.Equal(4, thumbnails.Items.Count);
        f.Vm.RedoCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        using var saved = PdfDocument.Open(f.Source);
        Assert.Equal(new[] { "Folha 1", "Folha 3" }, saved.GetPages().Select(p => p.Text));
    });

    [Fact]
    public Task OrganizingInTheThumbnailGridReflowsAtNarrowWidthsAndSavesTheSelectedPagesInOrder() => Sta(async () =>
    {
        using var f = new Fixture();
        var doc = new PdfDocumentBuilder();
        var font = doc.AddStandard14Font(Standard14Font.Helvetica);
        for (int i = 1; i <= 42; i++) doc.AddPage(i % 2 == 0 ? 350 : 230, 280).AddText($"Folha {i}", 13, new(15, 180), font);
        File.WriteAllBytes(f.Source, doc.Build());
        await f.Open();
        var thumbs = f.Vm.Thumbnails!;
        string preference = Path.Combine(f.Folder, "miniaturas.txt");
        var window = new OrganizePagesWindow(f.Vm, preference) { Width = 800, Height = 490, Left = -16000, Top = -16000, ShowInTaskbar = false, ShowActivated = false };
        var list = (ListBox)window.Organizer.FindName("ThumbList");
        Point Location(int index) => ((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(index)).TranslatePoint(default, list);
        async Task Settle() { window.UpdateLayout(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); window.UpdateLayout(); }
        try
        {
            window.Show();
            await Settle();
            Assert.Equal(Location(0).Y, Location(3).Y, 2);
            Assert.True(Location(3).X > Location(0).X);
            Assert.True(Descendants<ListBoxItem>(list).Count() < 30);
            window.ThumbnailZoom.Value = 2;
            await Settle();
            Assert.True(Location(2).Y > Location(0).Y);
            window.ThumbnailZoom.Value = 1;
            await Settle();
            void Select(string range, int filter)
            {
                window.RangeText.Text = range;
                window.PageFilter.SelectedIndex = filter;
                window.ApplySelection.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Select("1-4,40-42", 2);
            Assert.Equal(new[] { 2, 4, 40, 42 }, thumbs.SelectedDisplayPages());
            Select("1-99", 0);
            Assert.Equal(new[] { 2, 4, 40, 42 }, thumbs.SelectedDisplayPages());
            Assert.Contains("99", window.SelectionFeedback.Text);
            Select("1-5", 1);
            Assert.Equal(new[] { 1, 3, 5 }, thumbs.SelectedDisplayPages());
            Select("", 3);
            Assert.Equal(Enumerable.Range(1, 21).Select(p => 2 * p), thumbs.SelectedDisplayPages());
            thumbs.RotateClockwiseCommand.Execute(null);
            Select("", 4);
            Assert.Equal(42, thumbs.SelectedDisplayPages().Count);
            f.Vm.UndoCommand.Execute(null);
            Select("2,4", 0);
            window.Width = 385;
            await Settle();
            Assert.True(Location(2).Y > Location(0).Y);
            Assert.Equal(Location(0).X, Location(2).X, 2);
            list.SelectedItems.Clear();
            list.SelectedItems.Add(thumbs.Items[1]);
            list.SelectedItems.Add(thumbs.Items[3]);
            Assert.Equal(new[] { 2, 4 }, thumbs.SelectedDisplayPages());
            thumbs.MoveSelectionTo(0);
            await Settle();
            Assert.Equal(new[] { 1, 3, 0, 2 }, thumbs.Items.Take(4).Select(p => p.PageIndex));
            f.Vm.UndoCommand.Execute(null);
            Assert.Equal(0, thumbs.Items[0].PageIndex);
            f.Vm.RedoCommand.Execute(null);
            list.ScrollIntoView(thumbs.Items[40]);
            await Settle();
            Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(40));
            window.ThumbnailZoom.Value = 1.5;
        }
        finally { window.Close(); }
        var nextWindow = new OrganizePagesWindow(f.Vm, preference);
        Assert.Equal(1.5, nextWindow.ThumbnailZoom.Value);
        nextWindow.Close();
        await f.Vm.SaveCommand.ExecuteAsync(null);
        using var final = PdfDocument.Open(f.Source);
        Assert.Equal(42, final.NumberOfPages);
        Assert.Equal(new[] { "Folha 2", "Folha 4", "Folha 1", "Folha 3" }, Enumerable.Range(1, 4).Select(n => final.GetPage(n).Text));
    });
}
