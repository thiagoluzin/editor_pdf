using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;
using Microsoft.Extensions.DependencyInjection;
using System.Windows.Input;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task ChangingBookmarkActionsBetweenPageAndWebsiteKeepsTheBranchAndSurvivesUndoAndReopening() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string text) => System.Text.Encoding.ASCII.GetBytes(text);
        var original = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /Outlines 4 0 R >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << >> >>")),
            (4,B("<< /Type /Outlines /First 5 0 R /Last 5 0 R /Count 2 >>")),
            (5,B("<< /Title (Guia) /Dest [3 0 R /Fit] /F 2 /C [1 0 0] /Count 1 /First 6 0 R /Last 6 0 R /Parent 4 0 R >>")),
            (6,B("<< /Title (Contato) /Parent 5 0 R /A << /S /URI /URI (mailto:caixa@example.org) >> >>"))]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var vm = f.Vm;
        var dialog = new PDFStudio.App.BookmarkWindow(vm, vm.Bookmarks[0]) { Left = -16000, ShowInTaskbar = false };
        dialog.Loaded += (_, _) =>
        {
            dialog.ChangeAddress.IsChecked = true;
            dialog.WebAddress.Text = "endereço incompleto";
            dialog.ApplyButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Assert.True(dialog.IsVisible);
            Assert.False(vm.HasUnsavedEdits);
            dialog.WebAddress.Text = "https://café.example/edição?vol=1";
            dialog.ApplyButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        };
        Assert.True(dialog.ShowDialog());
        const string target = "https://xn--caf-dma.example/edi%C3%A7%C3%A3o?vol=1";
        Assert.Equal(target, vm.Bookmarks[0].UriAction);
        await vm.UndoCommand.ExecuteAsync(null);
        Assert.True(vm.Bookmarks[0].HasPageDestination);
        await vm.RedoCommand.ExecuteAsync(null);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.HasUnsavedEdits, vm.StatusText);
        Assert.False(vm.Bookmarks[0].HasPageDestination);
        Assert.Equal(target, vm.Bookmarks[0].UriAction);
        Assert.Equal("mailto:caixa@example.org", vm.Bookmarks[1].UriAction);
        Assert.Equal(2, vm.Bookmarks[1].Level);
        using (var pdf = PdfDocument.Open(f.Source))
        {
            var root = Assert.IsType<DictionaryToken>(pdf.Structure.GetObject(new(vm.Bookmarks[0].SourceObjectNumber, 0))!.Data);
            Assert.False(root.Data.ContainsKey("Dest"));
            Assert.Equal(2, Assert.IsType<NumericToken>(root.Data["F"]).Int);
            Assert.True(root.Data.ContainsKey("C"));
            Assert.Equal("URI", Assert.IsType<NameToken>(Assert.IsType<DictionaryToken>(root.Data["A"]).Data["S"]).Data);
        }
        Assert.True(vm.EditBookmark(vm.Bookmarks[0], "Guia", 0, PDFStudio.App.ViewModels.MainViewModel.BookmarkPlacement.Keep, null));
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.True(vm.Bookmarks[0].HasPageDestination);
        Assert.Null(vm.Bookmarks[0].UriAction);
        Assert.Equal("mailto:caixa@example.org", vm.Bookmarks[1].UriAction);
    });

    [Fact]
    public Task BookmarkActionsResolveWebAndRemotePdfDestinationsWithoutChangingTheSource() => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string text) => System.Text.Encoding.ASCII.GetBytes(text);
        var source = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /Outlines 4 0 R /URI << /Base (https://example.invalid/guias/) >> >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] /Resources << >> >>")),
            (4, B("<< /Type /Outlines /First 5 0 R /Last 9 0 R /Count 5 >>")),
            (5, B("<< /Title (Web) /Parent 4 0 R /Next 6 0 R /A << /S /URI /URI (indice) >> >>")),
            (6, B("<< /Title (Volume) /Parent 4 0 R /Next 7 0 R /A << /S /GoToR /F 10 0 R /D [1 /XYZ 30 150 2] >> >>")),
            (7, B("<< /Title (Secao) /Parent 4 0 R /Next 8 0 R /A << /S /GoToR /F (outro.pdf) /D (Detalhe) >> >>")),
            (8, B("<< /Title (Abrir) /Parent 4 0 R /Next 9 0 R /A << /S /Launch /Win << /F (volume.pdf) >> >> >>")),
            (9, B("<< /Title (Video) /Parent 4 0 R /A << /S /Movie >> >>")),
            (10, B("<< /Type /Filespec /F (outro.pdf) /UF (volume.pdf) >>"))]);
        File.WriteAllBytes(f.Source, source);
        File.WriteAllBytes(f.Other, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /Names << /Dests << /Names [(Detalhe) [3 0 R /XYZ 10 200 1.75]] >> >> >>")),
            (2, B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 300 400] /Resources << >> >>")),
            (3, B("<< /Type /Page /Parent 2 0 R >>")), (4, B("<< /Type /Page /Parent 2 0 R >>"))]));
        await f.Open();
        var vm = f.Vm;
        var sourceTab = vm.ActiveTab!;
        var marks = vm.Bookmarks.ToArray();
        Assert.All(marks, m => Assert.False(m.HasPageDestination));
        Uri? requested = null;
        PDFStudio.DocumentModel.BookmarkFileDestination? file = null;
        vm.BookmarkLinkRequested += (_, address) => requested = address;
        vm.BookmarkFileRequested += (_, destination) => file = destination;
        vm.NavigateToBookmarkCommand.Execute(marks[0]);
        Assert.Equal("https://example.invalid/guias/indice", requested?.AbsoluteUri);
        vm.NavigateToBookmarkCommand.Execute(marks[1]);
        Assert.Equal("volume.pdf", file?.FileName);
        Assert.Same(sourceTab, vm.ActiveTab);
        await vm.FollowBookmarkFileAsync(file!, f.Other);
        Assert.Equal(2, vm.Viewer!.CurrentPage);
        Assert.Equal(200, vm.Viewer.ZoomPercent);
        vm.Viewer.UpdateViewport(0, 80, 120);
        var remoteView = PDFStudio.DocumentModel.PdfDestinationView.Parse(vm.Viewer.CaptureBookmarkView())!;
        Assert.Equal(30, remoteView.Coordinates[0]!.Value, 3);
        Assert.Equal(150, remoteView.Coordinates[1]!.Value, 3);
        vm.SelectTabCommand.Execute(sourceTab);
        vm.NavigateToBookmarkCommand.Execute(marks[2]);
        Assert.Equal("Detalhe", file?.NamedDestination);
        await vm.FollowBookmarkFileAsync(file!, f.Other);
        Assert.Equal(1, vm.Viewer!.CurrentPage);
        Assert.Equal(175, vm.Viewer.ZoomPercent);
        vm.SelectTabCommand.Execute(sourceTab);
        vm.NavigateToBookmarkCommand.Execute(marks[3]);
        Assert.Equal("volume.pdf", file?.FileName);
        Assert.Equal(0, file?.PageIndex);
        vm.NavigateToBookmarkCommand.Execute(marks[4]);
        Assert.Contains("Movie", vm.StatusText);
        Assert.Equal(2, vm.Tabs.Count);
        Assert.False(vm.HasUnsavedEdits);
        Assert.Equal(source, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task BookmarkRestoresAndRecapturesReadingPositionOnARotatedCroppedPage() => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string text) => System.Text.Encoding.ASCII.GetBytes(text);
        File.WriteAllBytes(f.Source, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /Outlines 4 0 R /Dests << /Leitura [3 0 R /XYZ 80 145 1.5] >> >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 350] /CropBox [20 35 320 235] /Rotate 90 /Resources << >> >>")),
            (4, B("<< /Type /Outlines /First 5 0 R /Last 6 0 R /Count 2 >>")),
            (5, B("<< /Title (Leitura) /Parent 4 0 R /Next 6 0 R /A << /S /GoTo /D /Leitura >> >>")),
            (6, B("<< /Title (Detalhe) /Parent 4 0 R /Prev 5 0 R /Dest [3 0 R /FitR 30 60 90 100] >>"))]));
        await f.Open();
        var vm = f.Vm;
        var viewer = vm.Viewer!;
        viewer.DisplayMode = PDFStudio.UI.Viewing.PdfPageDisplay.Single;
        viewer.UpdateViewport(0, 90, 120);
        vm.NavigateToBookmarkCommand.Execute(vm.Bookmarks[0]);
        Assert.Equal(150, viewer.ZoomPercent);
        void ExpectOrigin(string view, double x, double y)
        {
            var parsed = PDFStudio.DocumentModel.PdfDestinationView.Parse(view)!;
            Assert.Equal(x, parsed.Coordinates[0]!.Value, 3);
            Assert.Equal(y, parsed.Coordinates[1]!.Value, 3);
        }
        ExpectOrigin(viewer.CaptureBookmarkView(), 80, 145);
        vm.NavigateToBookmarkCommand.Execute(vm.Bookmarks[1]);
        // After the page rotation the rectangle is 40 points wide by 60 high.
        Assert.Equal(1.5, viewer.Zoom, 4);
        Assert.False(vm.HasUnsavedEdits);
        viewer.ViewRotation = 90;
        viewer.SetZoom(2);
        viewer.UpdateViewport(100, 90, 120, 180);
        var updated = viewer.CaptureBookmarkView();
        vm.NewBookmarkTitle = "Vista ampliada";
        vm.AddBookmarkCommand.Execute(null);
        Assert.Equal(updated, vm.Bookmarks[^1].DestinationView);
        var dialog = new PDFStudio.App.BookmarkWindow(vm, vm.Bookmarks[0]) { ShowInTaskbar = false, Left = -16000 };
        dialog.Loaded += (_, _) =>
        {
            dialog.CaptureView.IsChecked = true;
            dialog.ApplyButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        };
        Assert.True(dialog.ShowDialog());
        Assert.Equal(updated, vm.Bookmarks[0].DestinationView);
        await vm.UndoCommand.ExecuteAsync(null);
        Assert.Equal("/XYZ 80 145 1.5", vm.Bookmarks[0].DestinationView);
        await vm.RedoCommand.ExecuteAsync(null);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.HasUnsavedEdits, vm.StatusText);
        Assert.Equal(updated, vm.Bookmarks[0].DestinationView);
        using var pdf = PdfDocument.Open(f.Source);
        Assert.Equal("Vista ampliada", vm.Bookmarks[^1].Title);
        Assert.Equal(updated, vm.Bookmarks[^1].DestinationView);
        var mark = Assert.IsType<DictionaryToken>(pdf.Structure.GetObject(new(vm.Bookmarks[0].SourceObjectNumber, 0))!.Data);
        Assert.False(mark.Data.ContainsKey("A"));
        var destination = Assert.IsType<ArrayToken>(mark.Data["Dest"]).Data;
        Assert.Equal("XYZ", Assert.IsType<NameToken>(destination[1]).Data);
        var expected = PDFStudio.DocumentModel.PdfDestinationView.Parse(updated)!.Coordinates;
        Assert.Equal(expected.Select(v => v!.Value), destination.Skip(2).Cast<NumericToken>().Select(v => v.Double));
        var reopened = vm.Viewer!;
        reopened.UpdateViewport(0, 90, 120);
        vm.NavigateToBookmarkCommand.Execute(vm.Bookmarks[0]);
        ExpectOrigin(reopened.CaptureBookmarkView(), expected[0]!.Value, expected[1]!.Value);
        Assert.Equal(150, reopened.ZoomPercent);
    });

    [Fact]
    public Task BookmarkClipboardAutomationCopiesBetweenLocalDocumentsByPageNumber() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "outline-levels-actions.pdf");
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        string script = Path.Combine(f.Folder, "copiar.json");
        await File.WriteAllTextAsync(script, """
            [{"tool":"doc_open","args":{"path":"source.pdf"}},
             {"tool":"doc_open","args":{"path":"other.pdf"}},
             {"tool":"bookmark_copy","args":{"from":1,"doc":2,"path":[1]}},
             {"tool":"doc_save","args":{"doc":2,"path":"copia.pdf"}}]
            """);
        var command = new System.Diagnostics.ProcessStartInfo(Path.Combine(root!.FullName, "native/pdfcraft-cli/pdfcraft-cli.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            ArgumentList = { "run", "--script", script, "--root", f.Folder, "--report" },
        };
        using var process = System.Diagnostics.Process.Start(command)!;
        string report = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, report);
        var nodes = PDFStudio.Core.Outlines.PdfOutlineEngine.ReadBookmarks(Path.Combine(f.Folder, "copia.pdf"));
        Assert.Equal(new[] { "Parte A", "Detalhe", "Referencia" }, nodes.Select(n => n.Title));
        Assert.Equal(new[] { 1, 2, 2 }, nodes.Select(n => n.Level));
        Assert.Equal(new[] { -1, 0, -1 }, nodes.Select(n => n.PageIndex));
    });

    [Fact]
    public Task BookmarkClipboardPastesWholeBranchesAndRemapsTheirDestinationsAfterSaving() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "outline-levels-actions.pdf");
        byte[] original = File.ReadAllBytes(f.Source);
        await f.Open();
        var vm = f.Vm;
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new PDFStudio.App.MainWindow(vm, services) { Left = -16000, Top = -16000, ShowInTaskbar = false };
        try
        {
            main.Show();
            vm.ActiveLeftRailTabIndex = 1;
            var list = main.BookmarkList;
            var first = vm.Bookmarks[0];
            var sourceTab = vm.ActiveTab!;
            Assert.False(ApplicationCommands.Paste.CanExecute(null, list));
            list.SelectedItem = first;
            list.ContextMenu.PlacementTarget = list;
            list.ContextMenu.IsOpen = true;
            await list.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var copy = list.ContextMenu.Items.OfType<System.Windows.Controls.MenuItem>().Single(m => m.Command == ApplicationCommands.Copy);
            Assert.Same(list, copy.CommandTarget);
            Assert.True(copy.IsEnabled);
            ApplicationCommands.Copy.Execute(copy.CommandParameter, copy.CommandTarget);
            list.ContextMenu.IsOpen = false;
            Assert.True(ApplicationCommands.Paste.CanExecute(null, list));
            Assert.False(vm.HasUnsavedEdits);
            list.SelectedItem = vm.Bookmarks[^1];
            ApplicationCommands.Paste.Execute("child", list);
            Assert.Equal(new[] { 1, 2, 2, 1, 2, 3, 3 }, vm.Bookmarks.Select(b => b.Level));
            Assert.Equal(7, vm.Bookmarks.Select(b => b.Id).Distinct().Count());
            await vm.SaveCommand.ExecuteAsync(null);
            Assert.False(vm.HasUnsavedEdits, vm.StatusText);
            Assert.Equal(7, vm.Bookmarks.Select(b => b.SourceObjectNumber).Distinct().Count());
            Assert.Equal("/XYZ 40 155 1.5", vm.Bookmarks[4].DestinationView);
            list.SelectedItem = vm.Bookmarks[0];
            ApplicationCommands.Cut.Execute(null, list);
            Assert.Equal(4, vm.Bookmarks.Count);
            await vm.UndoCommand.ExecuteAsync(null);
            Assert.Equal(7, vm.Bookmarks.Count);
            Assert.True(await vm.OpenInNewTabAsync(f.Other));
            await f.WaitForAnalysis();
            Assert.Empty(vm.Bookmarks);
            ApplicationCommands.Paste.Execute("root", list);
            Assert.Equal(new[] { -1, 0, -1 }, vm.Bookmarks.Select(b => b.PageIndex));
            Assert.Contains("neste PDF: 1", vm.StatusText);
            await vm.UndoCommand.ExecuteAsync(null);
            Assert.Empty(vm.Bookmarks);
            await vm.RedoCommand.ExecuteAsync(null);
            await vm.SaveCommand.ExecuteAsync(null);
            Assert.False(vm.HasUnsavedEdits, vm.StatusText);
            using (var pdf = PdfDocument.Open(f.Other))
            {
                DictionaryToken Follow(DictionaryToken dict, string key) =>
                    Assert.IsType<DictionaryToken>(pdf.Structure.GetObject(Assert.IsType<IndirectReferenceToken>(dict.Data[key]).Data)!.Data);
                var parent = Follow(Follow(pdf.Structure.Catalog.CatalogDictionary, "Outlines"), "First");
                Assert.Equal(-2, Assert.IsType<NumericToken>(parent.Data["Count"]).Int);
                Assert.False(parent.Data.ContainsKey("Dest"));
                Assert.False(parent.Data.ContainsKey("A"));
                Assert.Equal(3, Assert.IsType<NumericToken>(parent.Data["F"]).Int);
                Assert.Equal(new[] { 1, 0, 0 }, Assert.IsType<ArrayToken>(parent.Data["C"]).Data.Cast<NumericToken>().Select(n => n.Int));
                var child = Follow(parent, "First");
                var dest = Assert.IsType<ArrayToken>(child.Data["Dest"]).Data;
                Assert.Equal("FitH", Assert.IsType<NameToken>(dest[1]).Data);
                Assert.Equal(200, Assert.IsType<NumericToken>(dest[2]).Int);
                var action = Assert.IsType<DictionaryToken>(Follow(child, "Next").Data["A"]);
                Assert.Equal("https://example.invalid/leitura", Assert.IsType<StringToken>(action.Data["URI"]).Data);
            }
            vm.SelectTabCommand.Execute(sourceTab);
            Assert.Equal(7, vm.Bookmarks.Count);
            Assert.False(vm.HasUnsavedEdits);
            Assert.True(File.ReadAllBytes(f.Source).AsSpan(0, original.Length).SequenceEqual(original));
        }
        finally { main.Close(); }
    });

    [Fact]
    public Task TheActiveBookmarkFollowsReadingAcrossPagesAndTabsWithoutChangingThePdf() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var vm = f.Vm;
        var tab = vm.ActiveTab!;
        var viewer = vm.Viewer!;
        vm.NewBookmarkTitle = "Introdução";
        vm.AddBookmarkCommand.Execute(null);
        viewer.GoToPage(3);
        vm.NewBookmarkTitle = "Conclusão";
        vm.AddBookmarkCommand.Execute(null);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.HasUnsavedEdits, vm.StatusText);
        var saved = File.ReadAllBytes(f.Source);
        viewer = vm.Viewer!;
        viewer.GoToPage(2);
        Assert.Equal("Introdução", vm.CurrentBookmark?.Title);
        vm.NavigateToBookmarkCommand.Execute(vm.Bookmarks[^1]);
        Assert.Equal(3, viewer.CurrentPage);
        Assert.Equal("Conclusão", vm.CurrentBookmark?.Title);
        vm.FollowBookmark = false;
        Assert.Null(vm.CurrentBookmark);
        vm.FollowBookmark = true;
        Assert.Equal("Conclusão", vm.CurrentBookmark?.Title);
        Assert.True(await vm.OpenInNewTabAsync(f.Other));
        Assert.Null(vm.CurrentBookmark);
        vm.SelectTabCommand.Execute(tab);
        Assert.Equal("Conclusão", vm.CurrentBookmark?.Title);
        Assert.False(vm.HasUnsavedEdits);
        Assert.Equal(saved, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task FontPropertiesShowEmbeddingEncodingAndTheSubstituteForAnExternalFont() => Sta(async () =>
    {
        using var f = new Fixture();
        var doc = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var external = doc.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        var embedded = doc.AddTrueTypeFont(File.ReadAllBytes(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf")));
        var page = doc.AddPage(220, 180);
        page.AddText("Contrato", 12, new(15, 120), embedded);
        page.AddText("Original", 12, new(15, 75), external);
        File.WriteAllBytes(f.Source, doc.Build());
        var window = new PDFStudio.App.DocumentPropertiesWindow(f.Source, f.Source, null) { Left = -16000, Top = -16000, ShowInTaskbar = false };
        try
        {
            window.Show();
            await window.PropertiesLoaded;
            var fonts = window.FontList.Items.Cast<string>().ToArray();
            Assert.Contains(fonts, s => s.Contains("Helvetica") && s.Contains("Type1") && s.Contains("StandardEncoding") && s.Contains("Substituição"));
            Assert.Contains(fonts, s => s.Contains("Arial") && s.Contains("incorporad") && !s.Contains("Substituição"));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task GeneratingBookmarksFromRealHeadingsOrFontStylesKeepsHierarchyAfterSave(bool byStyle) => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string s) => System.Text.Encoding.ASCII.GetBytes(s);
        const string content = "/H1 <</MCID 0>> BDC BT /F1 24 Tf 18 240 Td (Contrato) Tj ET EMC\n" +
            "/H2 <</MCID 1>> BDC BT /F1 16 Tf 18 180 Td (Clausulas) Tj ET EMC\nBT /F1 10 Tf 18 120 Td (Corpo) Tj ET";
        File.WriteAllBytes(f.Source, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 6 0 R /MarkInfo << /Marked true >> >>")),
            (2, B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 230 280] /Contents 4 0 R /StructParents 0 /Resources << /Font << /F1 5 0 R >> >> >>")),
            (4, B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6, B("<< /Type /StructTreeRoot /K [7 0 R 8 0 R] /ParentTree 9 0 R /ParentTreeNextKey 1 >>")),
            (7, B("<< /Type /StructElem /S /H1 /P 6 0 R /Pg 3 0 R /K 0 >>")),
            (8, B("<< /Type /StructElem /S /H2 /P 6 0 R /Pg 3 0 R /K 1 >>")),
            (9, B("<< /Nums [0 [7 0 R 8 0 R]] >>"))]));
        await f.Open();
        await f.Vm.CreateHeadingBookmarksAsync(byStyle ? styles => styles.Where(s => s.Size > 12).OrderByDescending(s => s.Size).ToArray() : null);
        Assert.True(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var bookmarks = PDFStudio.Core.Outlines.PdfOutlineEngine.ReadBookmarks(f.Source);
        Assert.Equal(new[] { "Títulos", "Contrato", "Clausulas" }, bookmarks.Select(b => b.Title));
        Assert.Equal(new[] { 1, 2, 3 }, bookmarks.Select(b => b.Level));
        Assert.All(bookmarks.Skip(1), mark => Assert.Equal(0, mark.PageIndex));
    });

    [Fact]
    public Task HybridXrefKeepsCompressedBookmarksAndPropertiesWhenEditedAndReopened() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "hybrid-bookmark.pdf");
        var original = File.ReadAllBytes(f.Source);
        Assert.Contains("8/0: compressed", await ReadQpdfAsync("--show-xref", f.Source));
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var mark = Assert.Single(f.Vm.Bookmarks);
        Assert.Equal("Clausula inicial", mark.Title);
        Assert.Equal(0, mark.PageIndex);
        Assert.True(mark.HasPageDestination);
        var properties = new PDFStudio.App.DocumentPropertiesWindow(viewer.SourcePath, viewer.FilePath, null)
            { Left = -16000, Top = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            properties.Show();
            await properties.PropertiesLoaded;
            Assert.Contains("Prova de referencias hibridas", properties.Details.Text);
            Assert.Contains("300 × 240 pt", properties.Advanced.Text);
            Assert.Contains(viewer.FilePath, properties.Advanced.Text);
            Assert.Contains(properties.FontList.Items.Cast<string>(), s => s.Contains("Helvetica"));
        }
        finally { properties.Close(); }
        f.Vm.Thumbnails!.RotateClockwiseCommand.Execute(null);
        f.Dialogs.Destination = Path.Combine(f.Folder, "hibrido-revisto.pdf");
        await f.Vm.SaveAsCommand.ExecuteAsync(null);
        await ReadQpdfAsync("--check", f.Dialogs.Destination);
        using var saved = PdfDocument.Open(f.Dialogs.Destination);
        Assert.Equal(90, saved.GetPage(1).Rotation.Value);
        Assert.Equal("Contrato hibrido", saved.GetPage(1).Text);
        Assert.Equal("Prova de referencias hibridas", saved.Information.Title);
        Assert.Equal("Clausula inicial", Assert.Single(f.Vm.Bookmarks).Title);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task ClosedBookmarksRespectTheFileAndCanExpandIndividuallyOrTogetherWithoutEditing() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "outline-levels-actions.pdf");
        await f.Open();
        var model = f.Vm;
        Assert.Equal(new[] { "Parte A", "Anexo" }, model.VisibleBookmarks.Select(m => m.Title));
        var parent = model.VisibleBookmarks[0];
        Assert.False(model.BookmarkExpanded(parent));
        Assert.Null(model.BookmarkExpanded(model.VisibleBookmarks[1]));
        model.ExpandBookmarks(true, parent);
        Assert.Equal(model.Bookmarks, model.VisibleBookmarks);
        model.ExpandBookmarks(false);
        Assert.Equal(2, model.VisibleBookmarks.Count);
        model.ExpandBookmarks(true);
        Assert.Equal(model.Bookmarks, model.VisibleBookmarks);
        Assert.False(model.HasUnsavedEdits);
    });

    [Fact]
    public Task BookmarkSubtreesCanBeRenamedReorderedAndUndoneAcrossTabsAndSaves() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "outline-levels-actions.pdf");
        await f.Open();
        var vm = f.Vm;
        var originalTab = vm.ActiveTab!;
        var first = vm.Bookmarks[0];
        var attachment = vm.Bookmarks[^1];
        Assert.Equal(new[] { attachment }, vm.BookmarkMoveTargets(first));
        Assert.False(vm.EditBookmark(first, "Inválido", null, PDFStudio.App.ViewModels.MainViewModel.BookmarkPlacement.Child, vm.Bookmarks[1]));
        Assert.True(vm.EditBookmark(first, "Apêndice Ω", 1, PDFStudio.App.ViewModels.MainViewModel.BookmarkPlacement.Child, attachment));
        Assert.Equal("Desfazer Editar marcador", vm.UndoMenuLabel);
        Assert.Equal(new[] { 1, 2, 3, 3 }, vm.Bookmarks.Select(b => b.Level));
        Assert.True(await vm.OpenInNewTabAsync(f.Other));
        Assert.DoesNotContain(vm.Bookmarks, b => b.Title == "Apêndice Ω");
        vm.SelectTabCommand.Execute(originalTab);
        vm.UndoCommand.Execute(null);
        Assert.Equal("Refazer Editar marcador", vm.RedoMenuLabel);
        Assert.False(vm.HasUnsavedEdits);
        Assert.Equal("Parte A", vm.Bookmarks[0].Title);
        vm.RedoCommand.Execute(null);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.HasUnsavedEdits, vm.StatusText);
        Assert.Equal(new[] { "Anexo", "Apêndice Ω", "Detalhe", "Referencia" }, vm.Bookmarks.Select(b => b.Title));
        Assert.Equal(1, vm.Bookmarks[1].PageIndex);
        Assert.False(vm.Bookmarks[3].HasPageDestination);
        vm.UndoCommand.Execute(null);
        Assert.Equal(new[] { 1, 2, 2, 1 }, vm.Bookmarks.Select(b => b.Level));
        Assert.Equal("Parte A", vm.Bookmarks[0].Title);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.HasUnsavedEdits, vm.StatusText);
        Assert.Equal("Anexo", vm.Bookmarks[^1].Title);
        vm.RemoveBookmarkCommand.Execute(vm.Bookmarks[0]);
        Assert.Single(vm.Bookmarks);
        vm.UndoCommand.Execute(null);
        Assert.Equal(4, vm.Bookmarks.Count);
        Assert.False(vm.HasUnsavedEdits);
    });

    [Fact]
    public Task AddingABookmarkKeepsNestedDestinationsStylesAndActionsWhenReopened() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "outline-levels-actions.pdf");
        await f.Open();
        Assert.Equal(new[] { 1, 2, 2, 1 }, f.Vm.Bookmarks.Select(b => b.Level));
        Assert.False(f.Vm.Bookmarks[2].HasPageDestination);
        f.Vm.Viewer!.GoToPage(2);
        f.Vm.NewBookmarkTitle = "Revisão Ω";
        f.Vm.AddBookmarkCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        Assert.Equal(new[] { "Parte A", "Detalhe", "Referencia", "Anexo", "Revisão Ω" }, f.Vm.Bookmarks.Select(b => b.Title));
        Assert.Equal(new[] { 1, 2, 2, 1, 1 }, f.Vm.Bookmarks.Select(b => b.Level));
        Assert.Equal(1, f.Vm.Bookmarks[^1].PageIndex);
        using (var pdf = PdfDocument.Open(f.Source))
        {
            DictionaryToken Obj(long number, int generation = 0) =>
                Assert.IsType<DictionaryToken>(pdf.Structure.GetObject(new(number, generation))!.Data);
            var root = Assert.IsType<IndirectReferenceToken>(pdf.Structure.Catalog.CatalogDictionary.Data["Outlines"]).Data;
            var outlines = Obj(root.ObjectNumber, root.Generation);
            Assert.Equal(3, Assert.IsType<NumericToken>(outlines.Data["Count"]).Int);
            var parent = Assert.IsType<IndirectReferenceToken>(outlines.Data["First"]).Data;
            Assert.Equal(6, parent.ObjectNumber);
            Assert.Equal(2, parent.Generation);
            var first = Obj(6, 2);
            Assert.Equal(-2, Assert.IsType<NumericToken>(first.Data["Count"]).Int);
            Assert.Equal(3, Assert.IsType<NumericToken>(first.Data["F"]).Int);
            Assert.Equal(new[] { 1, 0, 0 }, Assert.IsType<ArrayToken>(first.Data["C"]).Data.Cast<NumericToken>().Select(t => t.Int));
            var dest = Assert.IsType<ArrayToken>(first.Data["Dest"]).Data;
            Assert.Equal("XYZ", Assert.IsType<NameToken>(dest[1]).Data);
            Assert.Equal(new[] { 40.0, 155.0, 1.5 }, dest.Skip(2).Cast<NumericToken>().Select(t => t.Double));
            Assert.Equal(parent, Assert.IsType<IndirectReferenceToken>(Obj(7).Data["Parent"]).Data);
            Assert.Equal(8, Assert.IsType<IndirectReferenceToken>(Obj(7).Data["Next"]).Data.ObjectNumber);
            Assert.Equal(10, Assert.IsType<IndirectReferenceToken>(Obj(8).Data["A"]).Data.ObjectNumber);
            Assert.Equal("https://example.invalid/leitura", Assert.IsType<StringToken>(Obj(10).Data["URI"]).Data);
        }
        f.Vm.RemoveBookmarkCommand.Execute(f.Vm.Bookmarks[0]);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "Anexo", "Revisão Ω" }, f.Vm.Bookmarks.Select(b => b.Title));
    });
}
