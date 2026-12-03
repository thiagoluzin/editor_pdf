using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.Core.Annotations;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Writer;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task SearchingCommentsFindsRepliesAndUnsavedTextByAuthorTypeAndWords() => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string text) => Encoding.ASCII.GetBytes(text);
        static string PdfString(string text) => "<FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(text)) + ">";
        var original = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 240 180] /Resources << >> >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Annots [5 0 R] >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /Annots [6 0 R 7 0 R] >>")),
            (5,B("<< /Type /Annot /Subtype /Text /Rect [10 20 40 50] /T (Lia) /Contents (Abertura) >>")),
            (6,B("<< /Type /Annot /Subtype /Text /Rect [15 20 45 40] /NM (nota) /T (Lia) /Contents (Total) >>")),
            (7,B($"<< /Type /Annot /Subtype /Text /Rect [15 20 45 40] /NM (resposta) /IRT 6 0 R /RT /R /T {PdfString("José")} /Contents {PdfString("Conferência do mês")} >>"))]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var note = Assert.Single(f.Vm.PageAnnotations, item => item.Text == "Abertura");
        Assert.True(f.Vm.Viewer!.EditCommentText(note, "Mês de março", "Lia", note.Subject));
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            main.Show();
            f.Vm.SelectLeftRailTabCommand.Execute(2);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            main.SidebarCommentSearch.Text = "conferencia jose resposta";
            Assert.Equal("Conferência do mês", Assert.Single(main.PageComments.Items.Cast<PdfAnnotationItem>()).Text);
            main.SidebarCommentSearch.Text = "MARCO nota";
            Assert.Same(note, Assert.Single(main.PageComments.Items.Cast<PdfAnnotationItem>()));
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.Empty(main.PageComments.Items.Cast<PdfAnnotationItem>());
            await f.Vm.RedoCommand.ExecuteAsync(null);
            Assert.Single(main.PageComments.Items.Cast<PdfAnnotationItem>());
            main.SidebarCommentSearch.Clear();
            Assert.Equal(3, main.PageComments.Items.Count);
            await f.Vm.ReviewCommentsAsync(Search);
            Assert.Equal(2, f.Vm.Viewer.CurrentPage);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
            Assert.True(f.Vm.HasUnsavedEdits);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            await Search(f.Source);
        }
        finally { main.Close(); }
        async Task<int?> Search(string path)
        {
            var window = new ReviewCommentsWindow(path) { Left = -16000, ShowInTaskbar = false };
            Exception? error = null;
            window.Loaded += async (_, _) =>
            {
                try
                {
                    await window.Completion;
                    window.SearchText.Text = "  NOTA   marco LiA ";
                    Assert.Equal("Mês de março", Assert.Single(window.Results.Items.Cast<PdfReviewComment>()).Text);
                    window.SearchText.Text = "MES";
                    Assert.Equal(2, window.Results.Items.Count);
                    window.Author.SelectedItem = "Lia";
                    Assert.Single(window.Results.Items.Cast<PdfReviewComment>());
                    window.SearchText.Text = "JOSÉ";
                    Assert.Empty(window.Results.Items.Cast<PdfReviewComment>());
                    Assert.False(window.OpenPage.IsEnabled);
                    window.ClearFilters.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(3, window.Results.Items.Count);
                    Assert.Empty(window.SearchText.Text);
                    window.SearchText.Text = "jose RESPOSTA conferencia";
                    var reply = Assert.Single(window.Results.Items.Cast<PdfReviewComment>());
                    Assert.Equal("Conferência do mês", reply.Text);
                    Assert.Equal(2, reply.Page);
                    window.OpenPage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception ex) { error = ex; }
                finally { if (window.IsVisible) window.Close(); }
            };
            await Task.Yield();
            var accepted = window.ShowDialog();
            if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            Assert.True(accepted);
            return window.SelectedPage;
        }
    });

    [Fact]
    public Task CopyingCommentTextFromThePageCardAndReplyKeepsOnlyItsContents() => Sta(async () =>
    {
        using var f = new Fixture();
        const string original = "  Conferir Ω\nPágina dois  ", reply = "Resolvido • revisão";
        static byte[] B(string text) => Encoding.ASCII.GetBytes(text);
        static string PdfString(string text) => "<FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(text)) + ">";
        File.WriteAllBytes(f.Source, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] /MediaBox [0 0 240 200] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Resources << >> /Annots [4 0 R 5 0 R] >>")),
            (4,B($"<< /Type /Annot /Subtype /Text /NM (nota) /Rect [15 20 45 40] /T (Ana) /Contents {PdfString(original)} >>")),
            (5,B($"<< /Type /Annot /Subtype /Text /NM (resposta) /IRT 4 0 R /RT /R /Rect [15 20 45 40] /T (Jorge) /Contents {PdfString(reply)} >>"))]));
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, ShowActivated = false, ShowInTaskbar = false };
        string? copied = null;
        var review = new ReviewCommentsWindow(f.Source, text => copied = text) { Left = -16000, ShowActivated = false, ShowInTaskbar = false };
        void UseMenu(ContextMenu menu, string expected)
        {
            var item = Assert.Single(menu.Items.OfType<MenuItem>(), entry => entry.Command == CommentTextClipboard.Copy);
            var command = Assert.IsType<RoutedUICommand>(item.Command);
            Assert.True(command.CanExecute(item.CommandParameter, item.CommandTarget));
            copied = null;
            command.Execute(item.CommandParameter, item.CommandTarget);
            Assert.Equal(expected, copied);
        }
        try
        {
            main.Show();
            f.Vm.SelectLeftRailTabCommand.Execute(2);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var comments = main.PageComments;
            var viewer = main.PrimaryViewerControl;
            foreach (var target in new UIElement[] { comments, viewer })
                target.CommandBindings.Add(new CommandBinding(CommentTextClipboard.Copy, (_, e) => { copied = (string)e.Parameter; e.Handled = true; }));
            var note = f.Vm.PageAnnotations.Single(a => a.Text == original);
            comments.ScrollIntoView(note);
            main.UpdateLayout();
            var card = Assert.IsType<ListBoxItem>(comments.ItemContainerGenerator.ContainerFromItem(note));
            UseMenu(card.ContextMenu, original);
            comments.SelectedItem = note;
            await Dispatcher.Yield(DispatcherPriority.DataBind);
            var copyCard = Assert.Single(comments.InputBindings.OfType<KeyBinding>(), binding => binding.Key == Key.C);
            copied = null;
            ((RoutedUICommand)copyCard.Command).Execute(copyCard.CommandParameter, comments);
            Assert.Equal(original, copied);
            var page = f.Vm.Viewer!.GetPageModel(0)!;
            var shown = f.Vm.Viewer.Pages[0];
            var point = new Point(note.Bounds.CenterX * shown.Width / page.WidthPt, (page.HeightPt - note.Bounds.CenterY) * shown.Height / page.HeightPt);
            UseMenu(Assert.IsType<ContextMenu>(viewer.CommentMenuAt(0, point)), original);
            Assert.Null(viewer.CommentMenuAt(0, new Point(-1, -1)));
            review.Show();
            await review.Completion;
            review.UpdateLayout();
            var answer = Assert.Single(review.Results.Items.Cast<PdfReviewComment>(), c => c.Type == "Resposta");
            Assert.Equal(1, answer.Page);
            var row = Assert.IsType<DataGridRow>(review.Results.ItemContainerGenerator.ContainerFromItem(answer));
            UseMenu(row.ContextMenu, reply);
            review.Results.SelectedItem = answer;
            await Dispatcher.Yield(DispatcherPriority.DataBind);
            var shortcut = Assert.IsType<KeyBinding>(Assert.Single(review.Results.InputBindings.Cast<InputBinding>()));
            Assert.Equal(Key.C, shortcut.Key);
            Assert.Equal(ModifierKeys.Control, shortcut.Modifiers);
            copied = null;
            ((RoutedUICommand)shortcut.Command).Execute(shortcut.CommandParameter, review.Results);
            Assert.Equal(reply, copied);
            Assert.False(f.Vm.HasUnsavedEdits);
        }
        finally { review.Close(); main.Close(); }
    });

    [Fact]
    public Task SelectingCommentsAcrossPagesCopiesInReadingOrderAndDeletesWithOneUndo() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        var original = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 200 200] /Resources << >> >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Annots [5 0 R] >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /Annots [6 0 R 7 0 R 8 0 R] >>")),
            (5,B("<< /Type /Annot /Subtype /Text /Rect [5 5 25 25] /Contents (Primeira) >>")),
            (6,B("<< /Type /Annot /Subtype /Text /Rect [5 5 25 25] /Contents (Segunda) >>")),
            (7,B("<< /Type /Annot /Subtype /Text /Rect [5 5 25 25] /Contents (Resposta) /IRT 6 0 R /RT /R >>")),
            (8,B("<< /Type /Annot /Subtype /Text /Rect [60 5 85 25] /Contents (Protegida) /F 128 >>"))]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        f.Vm.StickyNoteText = "Rascunho";
        f.Vm.AddStickyNoteCommand.Execute(null);
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            main.Show();
            f.Vm.SelectLeftRailTabCommand.Execute(2);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var list = main.PageComments;
            Assert.Equal(SelectionMode.Extended, list.SelectionMode);
            PdfAnnotationItem Find(string text) => list.Items.Cast<PdfAnnotationItem>().Single(item => item.Text == text);
            var delete = Assert.IsType<RoutedUICommand>(Assert.Single(list.InputBindings.OfType<KeyBinding>(), b => b.Key == Key.Delete).Command);
            var expectedOrder = list.Items.Cast<PdfAnnotationItem>().Select(item => item.Text).ToArray();
            list.SelectedItems.Add(Find("Rascunho"));
            list.SelectedItems.Add(Find("Protegida"));
            delete.Execute(null, list);
            Assert.Equal(5, list.Items.Count);
            Assert.Contains("protegida", f.Vm.StatusText);
            list.SelectedItems.Remove(Find("Protegida"));
            list.SelectedItems.Add(Find("Segunda"));
            list.SelectedItems.Add(Find("Primeira"));
            var expected = string.Join(Environment.NewLine, expectedOrder.Where(text => text is "Rascunho" or "Primeira" or "Segunda"));
            string? copied = null;
            main.CommandBindings.Remove(main.CommandBindings.Cast<CommandBinding>().Single(binding => binding.Command == CommentTextClipboard.Copy));
            CommentTextClipboard.Register(main, text => copied = text, main.SelectedCommentText);
            CommentTextClipboard.Copy.Execute(null, list);
            Assert.Equal(expected, copied);
            var selectedCard = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromItem(Find("Segunda")));
            CommentTextClipboard.Copy.Execute("Segunda", selectedCard);
            Assert.Equal(expected, copied);
            var other = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromItem(Find("Resposta")));
            CommentTextClipboard.Copy.Execute("Resposta", other);
            Assert.Equal("Resposta", copied);
            delete.Execute(null, list);
            Assert.Equal("Protegida", Assert.Single(f.Vm.PageAnnotations).Text);
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.Equal(expectedOrder, list.Items.Cast<PdfAnnotationItem>().Select(item => item.Text));
            await f.Vm.RedoCommand.ExecuteAsync(null);
            Assert.Equal("Protegida", Assert.Single(f.Vm.PageAnnotations).Text);
            f.Dialogs.Destination = Path.Combine(f.Folder, "revisado.pdf");
            await f.Vm.SaveAsCommand.ExecuteAsync(null);
            using var pdf = PdfDocument.Open(f.Dialogs.Destination);
            Assert.Empty(pdf.GetPage(1).GetAnnotations());
            Assert.Equal("Protegida", Assert.Single(pdf.GetPage(2).GetAnnotations()).Content);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
        }
        finally { main.Close(); }
    });

    [Fact]
    public Task NewCommentsUseTheChosenAuthorAcrossRestartsAndKeepEarlierAttribution() => Sta(async () =>
    {
        await using var storage = new Fixture();
        var settings = Path.Combine(storage.Folder, "preferencias.json");
        await using var f = new Fixture(new DocumentHistory(settings));
        await f.Open();
        Assert.Equal(Environment.UserName, f.Vm.CommentAuthor);
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            main.Show();
            f.Vm.OpenInspectorTabCommand.Execute("Comentar");
            var author = Assert.IsType<TextBox>(main.FindName("NewCommentAuthor"));
            author.Text = "  Lívia Ω  ";
            author.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
            f.Vm.StickyNoteText = "Primeira revisão";
            f.Vm.AddStickyNoteCommand.Execute(null);
            f.Vm.CommentAuthor = "Renato";
            f.Vm.StickyNoteText = "Segunda revisão";
            f.Vm.AddFreeTextCommand.Execute(null);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        }
        finally { main.Close(); }
        await using var reopened = new Fixture(new DocumentHistory(settings));
        File.Copy(f.Source, reopened.Source, true);
        await reopened.Open();
        Assert.Equal("Renato", reopened.Vm.CommentAuthor);
        reopened.Vm.CommentAuthor = " ";
        Assert.Equal(Environment.UserName, reopened.Vm.CommentAuthor);
        Assert.Contains(reopened.Vm.PageAnnotations, a => a.Text == "Primeira revisão" && a.Author == "Lívia Ω");
        Assert.Contains(reopened.Vm.PageAnnotations, a => a.Text == "Segunda revisão" && a.Author == "Renato");
        Assert.False(reopened.Vm.HasUnsavedEdits);
        string snapshot = reopened.Vm.Viewer!.SourcePath;
        Assert.NotEqual(reopened.Source, snapshot);
        await reopened.Vm.DisposeAsync();
        Assert.False(File.Exists(snapshot), "O PDF de visualização continuou no disco após fechar.");
    });

    [Fact]
    public Task ReviewingCommentsCombinesFiltersAndGoesToTheMatchingReorderedPage() => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string text) => Encoding.ASCII.GetBytes(text);
        var original = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 120 100] /Resources << >> >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Annots [5 0 R] >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /Annots [6 0 R 7 0 R 8 0 R] >>")),
            (5,B("<< /Type /Annot /Subtype /Text /Rect [5 5 20 20] /C [0 0 1] /T (Bruno) /Contents (Origem) >>")),
            (6,B("<< /Type /Annot /Subtype /Text /Rect [5 5 20 20] /C [1 0 0] /T (Ana) /Contents (Destino) >>")),
            (7,B("<< /Type /Annot /Subtype /Text /IRT 6 0 R /Rect [5 5 20 20] /T (Ana) /StateModel (Marked) /State (Marked) /F 30 >>")),
            (8,B("<< /Type /Annot /Subtype /Text /IRT 6 0 R /Rect [5 5 20 20] /T (Ana) /StateModel (Review) /State (Completed) /F 30 >>"))]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var thumbs = f.Vm.Thumbnails!;
        thumbs.SelectedIndex = 1;
        thumbs.MoveSelectionTo(0);
        Assert.Equal(0, thumbs.SelectedIndex);
        thumbs.SelectedIndex = 1;
        Assert.Equal(1, f.Vm.Viewer!.CurrentPage);
        await f.Vm.ReviewCommentsAsync(async path =>
        {
            var window = new PDFStudio.App.ReviewCommentsWindow(path);
            try
            {
                await window.LoadAsync(path);
                Assert.Equal(2, window.Results.Items.Count);
                window.Kind.SelectedItem = "Nota";
                window.Author.SelectedItem = "Ana";
                window.State.SelectedItem = "Concluído";
                window.Color.SelectedItem = "#FF0000";
                window.Checkmark.SelectedIndex = 1;
                Assert.True(window.Kind.SelectedIndex > 0 && window.Author.SelectedIndex > 0 &&
                    window.State.SelectedIndex > 0 && window.Color.SelectedIndex > 0);
                var row = Assert.Single(window.Results.Items.Cast<PdfReviewComment>());
                Assert.Equal("Destino", row.Text);
                Assert.Equal(1, row.Page);
                window.Author.SelectedItem = "Bruno";
                Assert.Empty(window.Results.Items.Cast<object>());
                return row.Page;
            }
            finally { window.Close(); }
        });
        Assert.True(f.Vm.Viewer.CurrentPage == 2, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.Equal(0, thumbs.SelectedIndex);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task EditingCommentAuthorAndSubjectKeepsItsRichTextAndOriginalAppearance() => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string text) => Encoding.ASCII.GetBytes(text);
        const string paint = "1 0 0 rg 0 0 30 15 re f";
        File.WriteAllBytes(f.Source, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] /MediaBox [0 0 120 100] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Resources << >> /Annots [4 0 R] >>")),
            (4,B("<< /Type /Annot /Subtype /FreeText /Rect [10 10 40 25] /T (Ana) /Subj (Prova) /Contents (Texto) /RC (<b>Texto</b>) /AP << /N 5 0 R >> >>")),
            (5,B($"<< /Type /XObject /Subtype /Form /BBox [0 0 30 15] /Length {paint.Length} >>\nstream\n{paint}\nendstream"))]));
        var before = File.ReadAllBytes(f.Source);
        await f.Open();
        var item = Assert.Single(f.Vm.PageAnnotations);
        var editor = new PDFStudio.App.CommentTextWindow(item);
        try
        {
            Assert.Equal("Ana", editor.AuthorBox.Text);
            Assert.Equal("Prova", editor.SubjectBox.Text);
            editor.AuthorBox.Text = "João";
            editor.SubjectBox.Text = "Revisão Ω";
            Assert.True(f.Vm.Viewer!.EditCommentText(item, editor.Comment, editor.AuthorBox.Text, editor.SubjectBox.Text));
        }
        finally { editor.Close(); }
        f.Vm.UndoCommand.Execute(null);
        Assert.Equal("Ana", item.Author);
        Assert.Equal("Prova", item.Subject);
        f.Vm.RedoCommand.Execute(null);
        Assert.Equal(before, File.ReadAllBytes(f.Source));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var dump = System.Text.Json.Nodes.JsonNode.Parse(await ReadQpdfAsync("--json", f.Source))!;
        var comment = dump["qpdf"]![1]!["obj:4 0 R"]!["value"]!;
        Assert.Equal("u:João", (string?)comment["/T"]);
        Assert.Equal("u:Revisão Ω", (string?)comment["/Subj"]);
        Assert.Equal("u:<b>Texto</b>", (string?)comment["/RC"]);
        Assert.Equal("5 0 R", (string?)comment["/AP"]!["/N"]);
        Assert.Equal("u:Texto", (string?)comment["/Contents"]);
    });

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public Task PictureCommentKeepsTransparentAndTranslucentPixelsAfterSavingAndDeletingItsSource(int rotation) => Sta(async () =>
    {
        using var f = new Fixture();
        var source = new PdfDocumentBuilder();
        source.AddPage(260, 200);
        File.WriteAllBytes(f.Source, source.Build());
        if (rotation > 0)
        {
            var pages = new PageSequence(1);
            pages.ApplyRotate([pages.Visible[0].Id], rotation);
            new IncrementalPatchWriter().Apply(f.Source, f.Source, [], pages);
        }
        await f.Open();
        var input = Path.Combine(f.Folder, "Revisão visual.png");
        using (var bitmap = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(60, 30, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Unpremul)))
        {
            bitmap.Erase(SkiaSharp.SKColors.Transparent);
            for (int y = 0; y < 30; y++)
                for (int x = 20; x < 60; x++) bitmap.SetPixel(x, y,
                    x < 40 ? new SkiaSharp.SKColor(0, 0, 255, 128) : SkiaSharp.SKColors.Red);
            using var encoded = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(input, encoded.ToArray());
        }
        f.Dialogs.ImageToOpen = input;
        await f.Vm.AddImageCommentCommand.ExecuteAsync(null);
        var bounds = Assert.Single(f.Vm.PageAnnotations).Bounds;
        File.Delete(input);
        f.Vm.UndoCommand.Execute(null);
        Assert.Empty(f.Vm.PageAnnotations);
        f.Vm.RedoCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        using var pdf = PdfDocument.Open(f.Source);
        Assert.Equal("Revisão visual", Assert.Single(pdf.GetPage(1).GetAnnotations()).Content);
        using var rendering = new PdfiumDocumentService().Open(f.Source);
        using var marked = rendering.RenderPage(0, 1);
        SkiaSharp.SKColor At(double fraction) => marked.GetPixel((int)(bounds.Left + bounds.Width * fraction),
            marked.Height - (int)(bounds.Bottom + bounds.Height / 2));
        Assert.Equal(SkiaSharp.SKColors.White, At(.15));
        var blend = At(.5);
        Assert.InRange(blend.Red, (byte)125, (byte)130);
        Assert.Equal(byte.MaxValue, blend.Blue);
        Assert.Equal(SkiaSharp.SKColors.Red, At(.85));
    });

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public Task RemovingInteractiveCommentsRemovesAllTheirPaintAtEveryPageRotation(int rotation) => Sta(async () =>
    {
        using var f = new Fixture();
        var source = new PdfDocumentBuilder();
        source.AddPage(260, 200);
        File.WriteAllBytes(f.Source, source.Build());
        if (rotation > 0)
        {
            var pages = new PageSequence(1);
            pages.ApplyRotate([pages.Visible[0].Id], rotation);
            new IncrementalPatchWriter().Apply(f.Source, f.Source, [], pages);
        }
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var note = PdfAnnotationEngine.CreateStickyNote(0, 95, 60, "Revisão — Ω / 工程");
        note.Author = "João Ω";
        Assert.True(viewer.AddAnnotationItem(note, "Nota"));
        var highlight = PdfAnnotationEngine.CreateHighlight(0, new ModelBounds(15, 75, 50, 14));
        Assert.True(viewer.AddAnnotationItem(highlight, "Destaque"));
        f.Vm.StickyNoteText = "Caixa Ω\nRevisão Б";
        f.Vm.AddFreeTextCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        using (var pdf = PdfDocument.Open(f.Source))
        {
            var comments = pdf.GetPage(1).GetAnnotations().ToArray();
            Assert.Equal(3, comments.Length);
            Assert.Contains(comments, item => item.Content == note.Text);
            Assert.Contains(comments, item => item.Content == "Caixa Ω\nRevisão Б");
        }
        using var rendering = new PdfiumDocumentService().Open(f.Source);
        using var marked = rendering.RenderPage(0, 1);
        var highlightColor = marked.GetPixel(35, marked.Height - 80);
        Assert.True(highlightColor.Blue < 240 && highlightColor.Red > 230, highlightColor.ToString());
        Assert.True(marked.Pixels.Count(pixel => pixel.Red < 35 && pixel.Green < 35 && pixel.Blue < 35) > 8);
        using var reopened = new Fixture();
        File.Copy(f.Source, reopened.Source, true);
        await reopened.Open();
        Assert.False(reopened.Vm.HasUnsavedEdits);
        var annotations = reopened.Vm.PageAnnotations.ToArray();
        Assert.Equal(3, annotations.Length);
        Assert.Contains(annotations, a => a.Author == "João Ω" && a.Text == note.Text);
        var box = annotations.Single(a => a.Kind == PdfAnnotationKind.FreeText);
        var editor = new PDFStudio.App.CommentTextWindow(box);
        Assert.Equal("Caixa Ω\nRevisão Б", editor.Comment.ReplaceLineEndings("\n"));
        Assert.True(reopened.Vm.Viewer!.EditCommentText(box, "Conferido Ж\nRevisão final"));
        var changedPath = Path.Combine(reopened.Folder, "anotação editada.pdf");
        reopened.Dialogs.Destination = changedPath;
        await reopened.Vm.SaveAsCommand.ExecuteAsync(null);
        using (var modified = PdfDocument.Open(changedPath))
            Assert.Contains(modified.GetPage(1).GetAnnotations(), a => a.Content == "Conferido Ж\nRevisão final");
        // Work on the explicitly reopened copy so deletion uses object identities from that file.
        await reopened.Vm.OpenFileAsync(changedPath);
        var stop = DateTime.UtcNow.AddSeconds(15);
        while ((reopened.Vm.IsClassifying || reopened.Vm.PageAnnotations.Count != 3) && DateTime.UtcNow < stop)
            await Task.Delay(20);
        annotations = reopened.Vm.PageAnnotations.ToArray();
        Assert.Contains(annotations, a => a.Text == "Conferido Ж\nRevisão final");
        reopened.Vm.RemoveAnnotationCommand.Execute(annotations[0]);
        Assert.Equal(2, reopened.Vm.PageAnnotations.Count);
        reopened.Vm.UndoCommand.Execute(null);
        Assert.Equal(3, reopened.Vm.PageAnnotations.Count);
        foreach (var item in annotations) reopened.Vm.RemoveAnnotationCommand.Execute(item);
        await reopened.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(reopened.Vm.HasUnsavedEdits, reopened.Vm.StatusText);
        using (var withoutComments = PdfDocument.Open(changedPath)) Assert.Empty(withoutComments.GetPage(1).GetAnnotations());
        using var removed = new PdfiumDocumentService().Open(changedPath);
        using var blank = removed.RenderPage(0, 1);
        Assert.All(blank.Pixels, pixel => Assert.Equal(SkiaSharp.SKColors.White, pixel));
    });
}
