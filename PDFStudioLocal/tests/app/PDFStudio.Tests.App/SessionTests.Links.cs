using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Support;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task ManagingWebsiteRulesMatchesExactOriginsAndKeepsChangesFromAnotherWindow() => Sta(async () =>
    {
        await using var f = new Fixture();
        var file = Path.Combine(f.Folder, "preferencias.json");
        var history = new DocumentHistory(file);
        history.SetCommentAuthor("Alice");
        var manager = new WebsiteAccessWindow(history) { Left = -16000, ShowInTaskbar = false };
        PdfWebsiteAccess Read() => PdfWebsiteAccess.Read(new DocumentHistory(file).Read().WebsiteAccess);
        WebsiteDecision Decide(string url) => Read().Decide(new Uri(url));
        try
        {
            manager.Show();
            manager.Address.Text = "pasta";
            manager.Allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.NotEmpty(manager.Feedback.Text);
            Assert.Empty(manager.Sites.Items);
            manager.Address.Text = "https://café.example:443/consulta?q=exclusivo";
            manager.Allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(WebsiteDecision.Allow, Decide("https://xn--caf-dma.example/novo"));
            Assert.Equal(WebsiteDecision.Ask, Decide("http://café.example/novo"));
            Assert.Equal(WebsiteDecision.Ask, Decide("https://sub.café.example/novo"));
            Assert.Equal(WebsiteDecision.Ask, Decide("https://café.example:8443/novo"));
            Assert.DoesNotContain("exclusivo", File.ReadAllText(file));
            new DocumentHistory(file).UpdateWebsiteAccess(s => s.Sites["https://outra.example"] = WebsiteDecision.Block);
            manager.Sites.SelectedIndex = 0;
            manager.Remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(WebsiteDecision.Ask, Decide("https://café.example"));
            Assert.Equal(WebsiteDecision.Block, Decide("https://outra.example"));
            manager.Mode.SelectedIndex = (int)WebsiteDecision.Allow;
            Assert.False(manager.SiteEntry.IsEnabled);
            Assert.Equal(WebsiteDecision.Allow, Decide("https://outra.example"));
            Assert.Equal(WebsiteDecision.Ask, Decide("mailto:caixa@example.org"));
            Assert.Equal(WebsiteDecision.Block, Decide("file:///C:/documento.pdf"));
            manager.Mode.SelectedIndex = (int)WebsiteDecision.Ask;
            Assert.Equal(WebsiteDecision.Block, Decide("https://outra.example"));
            Assert.Equal("Alice", history.Read().CommentAuthor);
        }
        finally { manager.Close(); }
    });

    [Fact]
    public Task WebsiteRulesApplyToPdfLinksAndBookmarksAcrossRestartsWithoutSavingTheAddressOrChangingThePdf() => Sta(async () =>
    {
        await using var storage = new Fixture();
        var path = Path.Combine(storage.Folder, "history.json");
        DocumentHistory History() => new(path);
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        var pdf = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /Outlines 5 0 R >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << >> /Annots [4 0 R] >>")),
            (4,B("<< /Type /Annot /Subtype /Link /Rect [5 5 190 190] /A << /S /URI /URI (https://portal.example/consulta?doc=privado) >> >>")),
            (5,B("<< /Type /Outlines /First 6 0 R /Last 6 0 R /Count 1 >>")),
            (6,B("<< /Title (Portal) /Parent 5 0 R /A << /S /URI /URI (https://portal.example/outro) >> >>"))]);
        using var services = new ServiceCollection().BuildServiceProvider();
        List<Uri> opened = [];
        MainWindow Shell(Fixture f) => new(f.Vm, services)
        {
            Left = -16000, ShowInTaskbar = false, LaunchExternalAddress = opened.Add
        };
        async Task Visit(MainWindow window, Action open, Action<PdfLinkPrompt>? respond = null)
        {
            var work = window.Dispatcher.InvokeAsync(open);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var prompt = window.OwnedWindows.OfType<PdfLinkPrompt>().SingleOrDefault();
            try
            {
                if (respond == null) Assert.Null(prompt);
                else respond(Assert.IsType<PdfLinkPrompt>(prompt));
            }
            finally { if (prompt?.IsVisible == true) prompt.Close(); }
            await work;
        }
        await using var first = new Fixture(history: History());
        File.WriteAllBytes(first.Source, pdf);
        await first.Open();
        var main = Shell(first);
        try
        {
            main.Show();
            var link = (await first.Vm.Viewer!.ReadLinkAsync(0, .5, .5))!.Address!;
            await Visit(main, () => main.OpenExternalLink(null, link), prompt =>
            {
                Assert.Equal(link.AbsoluteUri, prompt.Address.Text);
                Assert.Contains("https://portal.example", prompt.RememberLabel.Text);
                prompt.Remember.IsChecked = true;
                prompt.OpenAddress.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            Assert.Equal(link, Assert.Single(opened));
            Assert.DoesNotContain("doc=privado", File.ReadAllText(path));
        }
        finally { main.Close(); }
        await using var second = new Fixture(history: History());
        File.WriteAllBytes(second.Source, pdf);
        await second.Open();
        var reader = Shell(second);
        try
        {
            reader.Show();
            void Bookmark() => second.Vm.NavigateToBookmarkCommand.Execute(Assert.Single(second.Vm.Bookmarks));
            await Visit(reader, Bookmark);
            Assert.Equal("https://portal.example/outro", opened[1].AbsoluteUri);
            var otherPort = new Uri("https://portal.example:444/arquivo");
            await Visit(reader, () => reader.OpenExternalLink(null, otherPort), prompt =>
            {
                prompt.Remember.IsChecked = true;
                prompt.BlockAddress.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            await Visit(reader, () => reader.OpenExternalLink(null, otherPort));
            Assert.Equal(2, opened.Count);
            Assert.Contains("bloqueada", second.Vm.StatusText);
            var manage = reader.Dispatcher.InvokeAsync(() => reader.WebsiteAccessButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var manager = Assert.Single(reader.OwnedWindows.OfType<WebsiteAccessWindow>());
            try
            {
                Assert.Equal(2, manager.Sites.Items.Count);
                manager.Mode.SelectedIndex = (int)WebsiteDecision.Block;
            }
            finally { manager.Close(); }
            await manage;
            await Visit(reader, Bookmark);
            Assert.Equal(2, opened.Count);
            Assert.Equal(WebsiteDecision.Block, PdfWebsiteAccess.Read(History().Read().WebsiteAccess).Mode);
            await Visit(reader, () => reader.OpenExternalLink(null, new Uri("mailto:pessoa@example.org")), prompt =>
            {
                Assert.False(prompt.Remember.IsVisible);
                prompt.Close();
            });
            Assert.Equal(2, opened.Count);
            Assert.Equal(pdf, File.ReadAllBytes(second.Source));
            Assert.False(second.Vm.HasUnsavedEdits);
        }
        finally { reader.Close(); }
    });

    [Fact]
    public Task NamedNavigationLinkUsesTheClickedPageAndSurvivesUndoSavingAndReopening() => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string text) => Encoding.ASCII.GetBytes(text);
        string Page(string extras = "") => $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << >> {extras} >>";
        var original = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Count 3 /Kids [3 0 R 4 0 R 5 0 R] >>")),
            (3,B(Page("/Annots 6 0 R"))), (4,B(Page())), (5,B(Page())),
            (6,B("[7 0 R 8 0 R]")),
            (7,B("<< /Type /Annot /Subtype /Link /Rect [0 0 35 35] /A << /S /Named /N /UnknownMenuItem >> >>")),
            (8,B("<< /Type /Annot /Subtype /Link /Rect [100 0 190 35] /A << /S /Named /N /NextPage >> >>"))
        ]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        await f.Vm.AddNavigationLinkAsync(frame =>
        {
            var window = new PDFStudio.App.ScreenRegionWindow(frame);
            window.ConfigureNavigationLink();
            Assert.False(window.AcceptButton.IsEnabled);
            window.LinkAction.SelectedValue = PDFStudio.Core.Pdf.NamedPageAction.LastPage;
            window.SelectArea(new(.1*frame.PixelWidth,.1*frame.PixelHeight), new(.4*frame.PixelWidth,.4*frame.PixelHeight));
            Assert.True(window.AcceptButton.IsEnabled);
            var choice = (window.SelectedFraction, (PDFStudio.Core.Pdf.NamedPageAction)window.LinkAction.SelectedValue);
            window.Close();
            return choice;
        });
        Assert.True(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.Null(await f.Vm.Viewer!.ReadLinkAsync(0,.25,.25));
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var viewer = f.Vm.Viewer!;
        viewer.UpdateViewport(0,200,200);
        Assert.Null(await viewer.ReadLinkAsync(0,.08,.92));
        var last = Assert.IsType<PdfLinkTarget>(await viewer.ReadLinkAsync(0,.25,.25));
        Assert.Equal(PDFStudio.Core.Pdf.NamedPageAction.LastPage, last.Action);
        viewer.FollowDestination(last);
        Assert.Equal(3,viewer.CurrentPage);
        var next = Assert.IsType<PdfLinkTarget>(await viewer.ReadLinkAsync(0,.75,.92));
        viewer.FollowDestination(next);
        Assert.Equal(2,viewer.CurrentPage);
        using var reopened = new PdfiumDocumentService().Open(f.Source);
        Assert.Equal(last, reopened.LinkAt(0,.25,.25));
        var protectedFile = Path.Combine(f.Folder, "protegido.pdf");
        await ReadQpdfAsync("--encrypt", "visitante", "proprietario", "256", "--", f.Source, protectedFile);
        using var protectedReader = new PdfiumDocumentService().Open(protectedFile, "visitante");
        Assert.Equal(last, protectedReader.LinkAt(0,.25,.25));
    });

    [Fact]
    public Task ChangingTheBaseAddressResolvesRelativeLinksAndKeepsAbsoluteLinksAndOtherUriSettings() => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        var original = SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /URI 6 0 R >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << >> /Annots [4 0 R 5 0 R] >>")),
            (4, B("<< /Type /Annot /Subtype /Link /Rect [0 102 160 180] /A << /S /URI /URI (manual.pdf) >> >>")),
            (5, B("<< /Type /Annot /Subtype /Link /Rect [0 2 160 80] /A << /S /URI /URI (https://fixo.example/teste) >> >>")),
            (6, B("<< /Base (https://antigo.example/guias/) /Produtor (Cadastro) >>"))
        ]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        await f.Vm.EditBaseAddressAsync(current =>
        {
            Assert.Equal("https://antigo.example/guias/", current);
            var window = new PDFStudio.App.BaseAddressWindow(current) { Left = -16000, Top = -16000, ShowInTaskbar = false };
            window.Loaded += (_, _) =>
            {
                window.Address.Text = "incompleto";
                Assert.False(window.Apply.IsEnabled);
                window.Address.Text = "https://novo.example/manuais/";
                Assert.Contains("https://novo.example/manuais/manual.pdf", window.Hint.Text);
                window.Apply.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            };
            Assert.True(window.ShowDialog());
            return window.Address.Text;
        });
        Assert.Null(f.Dialogs.LastMessage);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        using (var saved = new PdfiumDocumentService().Open(f.Source))
        {
            Assert.Equal("https://novo.example/manuais/manual.pdf", saved.LinkAt(0, .3, .3)?.Address?.AbsoluteUri);
            Assert.Equal("https://fixo.example/teste", saved.LinkAt(0, .3, .8)?.Address?.AbsoluteUri);
        }
        await f.Vm.EditBaseAddressAsync(_ => "");
        await f.Vm.UndoCommand.ExecuteAsync(null);
        await f.Vm.EditBaseAddressAsync(current => { Assert.Equal("https://novo.example/manuais/", current); return null; });
        Assert.Null(f.Dialogs.LastMessage);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var index = System.Text.Json.Nodes.JsonNode.Parse(await ReadQpdfAsync("--json-output", "--json-stream-data=none", f.Source))!["qpdf"]![1]!;
        var uri = index["obj:" + index["trailer"]!["value"]!["/Root"]]!["value"]!["/URI"]!;
        Assert.Null(uri["/Base"]);
        Assert.Equal("u:Cadastro", (string?)uri["/Produtor"]);
    });

    [Fact]
    public Task PlainWebAndEmailAddressesCanBeFollowedWithoutWritingLinksOrLosingTheReadingPreference() => Sta(async () =>
    {
        using var f = new Fixture();
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        var page = builder.AddPage(320, 200);
        page.AddText("https://example.org/consulta", 14, new(30, 120), font);
        page.AddText("contato@example.org", 14, new(30, 70), font);
        var original = builder.Build();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        Assert.Equal("https://example.org/consulta", (await viewer.ReadLinkAsync(0, .2, .38))?.Address?.AbsoluteUri);
        Assert.Equal("mailto:contato@example.org", (await viewer.ReadLinkAsync(0, .2, .63))?.Address?.AbsoluteUri);
        Assert.Null(await viewer.ReadLinkAsync(0, .2, .5));
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        viewer.DetectTextAddresses = false;
        Assert.Null(await viewer.ReadLinkAsync(0, .2, .38));
        f.Vm.AddBookmarkCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.Viewer!.DetectTextAddresses);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        Assert.Empty(pdf.GetPage(1).GetAnnotations());
    });

    [Fact]
    public Task FittingVisibleContentIgnoresInvisibleLinksAndUsesTheFullBlankPage() => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        const string shape = "0 g 310 240 105 82 re f";
        var original = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 580 720] /Resources << >> >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /CropBox [40 30 500 690] /Rotate 90 /Contents 5 0 R /Annots [6 0 R] >>")),
            (4,B("<< /Type /Page /Parent 2 0 R >>")),
            (5,B($"<< /Length {shape.Length} >>\nstream\n{shape}\nendstream")),
            (6,B("<< /Type /Annot /Subtype /Link /Rect [45 40 80 54] /Border [0 0 0] /Dest [4 0 R /Fit] >>"))
        ]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.UpdateViewport(0, 480, 640);
        viewer.FitPage();
        double initial = viewer.Zoom;
        await viewer.FitVisibleContentAsync();
        Assert.InRange(viewer.Zoom, 4.3, 4.6);
        viewer.PreviousViewCommand.Execute(null);
        Assert.Equal(initial, viewer.Zoom, 3);
        viewer.GoToPage(2);
        await viewer.FitVisibleContentAsync();
        Assert.Equal(PdfZoomMode.FitPage, viewer.ZoomMode);
        Assert.Equal(2, viewer.CurrentPage);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        Assert.False(f.Vm.HasUnsavedEdits);
    });

    [Fact]
    public Task CreatingAndRemovingAddressLinksPreservesTextAndUndoesEachChangeSeparately() => Sta(async () =>
    {
        using var f = new Fixture();
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        foreach (string address in new[] { "https://example.org/um", "https://example.org/dois" })
            builder.AddPage(320, 200).AddText(address, 14, new(30, 120), font);
        var original = builder.Build();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        await f.Vm.EditLinksAsync(PDFStudio.Core.Editing.LinkBatchAction.DetectAddresses);
        Assert.True(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        await f.Vm.EditLinksAsync(PDFStudio.Core.Editing.LinkBatchAction.DetectAddresses);
        Assert.Contains("Nenhum endereço novo", f.Vm.StatusText);
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        void Check(bool first, bool second)
        {
            using var pdf = new PdfiumDocumentService().Open(f.Source);
            using var content = UglyToad.PdfPig.PdfDocument.Open(f.Source);
            for (int page = 0; page < 2; page++)
            {
                string url = page == 0 ? "https://example.org/um" : "https://example.org/dois";
                var target = pdf.LinkAt(page, .2, .38);
                Assert.Equal((page == 0 ? first : second) ? url : null, target?.Address?.AbsoluteUri);
                Assert.Contains(url, content.GetPage(page + 1).Text);
            }
        }
        Check(true, true);
        f.Vm.Viewer!.GoToPage(2);
        await f.Vm.EditLinksAsync(PDFStudio.Core.Editing.LinkBatchAction.RemoveOnPage);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Check(true, false);
        await f.Vm.EditLinksAsync(PDFStudio.Core.Editing.LinkBatchAction.RemoveInDocument);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Check(false, false);
        await f.Vm.EditLinksAsync(PDFStudio.Core.Editing.LinkBatchAction.RemoveInDocument);
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.Contains("Nenhum link", f.Vm.StatusText);
    });

    [Fact]
    public Task FollowingLinksOnRotatedPagesResolvesNamedZoomAndHistory() => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string data) => Encoding.ASCII.GetBytes(data);
        File.WriteAllBytes(f.Source, SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /Names << /Dests << /Names [(Secao) [4 0 R /XYZ 100 280 2]] >> >> >>")),
            (2, B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 500 400] /Resources << >> >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /CropBox [10 20 310 220] /Rotate 90 /Annots [5 0 R 6 0 R] >>")),
            (4, B("<< /Type /Page /Parent 2 0 R /CropBox [20 30 420 330] /Annots [7 0 R] >>")),
            (5, B("<< /Type /Annot /Subtype /Link /Rect [40 60 80 90] /A << /S /GoTo /D (Secao) >> >>")),
            (6, B("<< /Type /Annot /Subtype /Link /Rect [140 160 180 190] /A << /S /URI /URI (https://example.org/leitura) >> >>")),
            (7, B("<< /Type /Annot /Subtype /Link /Rect [40 60 80 90] /Dest [3 0 R /Fit] >>"))
        ]));
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.UpdateViewport(0, 500, 900);
        viewer.SetZoom(.85);
        using var pdf = new PdfiumDocumentService().Open(f.Source);
        async Task<PdfLinkTarget?> At(int page, double x, double y)
        {
            Assert.True(pdf.DisplayToPage(page).TryInvert(out var display));
            var point = display.Transform(x, y);
            var size = pdf.GetPageSize(page);
            return await viewer.ReadLinkAsync(page, point.X / size.Width, 1 - point.Y / size.Height);
        }
        Assert.Null(await At(0, 100, 120));
        var uri = await At(0, 160, 175);
        Assert.Equal("https://example.org/leitura", uri?.Address?.AbsoluteUri);
        var internalLink = Assert.IsType<PdfLinkTarget>(await At(0, 60, 75));
        Assert.Equal(1, internalLink.PageIndex);
        Assert.Equal(.2, internalLink.Left!.Value, 4);
        Assert.Equal(1d / 6, internalLink.Top!.Value, 4);
        viewer.FollowDestination(internalLink);
        Assert.Equal(2, viewer.CurrentPage);
        Assert.Equal(200, viewer.ZoomPercent);
        viewer.PreviousViewCommand.Execute(null);
        Assert.Equal(1, viewer.CurrentPage);
        Assert.Equal(.85, viewer.Zoom, 4);
        viewer.NextViewCommand.Execute(null);
        var back = Assert.IsType<PdfLinkTarget>(await At(1, 60, 75));
        viewer.FollowDestination(back);
        Assert.Equal(1, viewer.CurrentPage);
        Assert.Equal(PdfZoomMode.FitPage, viewer.ZoomMode);
        var named = Assert.Single(await viewer.ListDestinationsAsync(default));
        Assert.Equal("Secao", named.Name);
        Assert.Equal(2, named.Page);
        var dialog = new PDFStudio.App.NamedDestinationsWindow(viewer) { Left = -16000, Top = -16000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            var list = (System.Windows.Controls.ListBox)dialog.FindName("Destinations");
            var populated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            list.SelectionChanged += (_, _) => { if (list.SelectedItem is PdfNamedDestination) populated.TrySetResult(); };
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            dialog.Closed += (_, _) => closed.TrySetResult();
            dialog.Show();
            await populated.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var query = (System.Windows.Controls.TextBox)dialog.FindName("Filter");
            query.Text = "ausente";
            Assert.Empty(list.Items);
            query.Text = "sec";
            Assert.Single(list.Items);
            ((System.Windows.Controls.Button)dialog.FindName("Go")).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(2, viewer.CurrentPage);
            Assert.Equal(200, viewer.ZoomPercent);
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
    });
}
