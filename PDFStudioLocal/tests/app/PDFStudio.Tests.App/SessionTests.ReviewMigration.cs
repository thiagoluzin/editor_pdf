using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.Analysis;
using PDFStudio.App;
using PDFStudio.Core.Outlines;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private static byte[] RevisionForComments(bool previous)
    {
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        static byte[] Stream(string dict,string text) => B($"<< {dict} /Length {text.Length} >>\nstream\n{text}\nendstream");
        const string firstPage = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 220] /Resources << /Font << /F 5 0 R >> >>";
        var objects = new List<(int,byte[])>
        {
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B(previous ? "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>" : "<< /Type /Pages /Kids [4 0 R 3 0 R] /Count 2 >>")),
            (3,B(firstPage + (previous ? " /Annots [7 0 R 8 0 R 9 0 R 10 0 R 11 0 R 14 0 R 15 0 R]" : " /Annots [14 0 R]") + " /Contents 6 0 R >>")),
            (4,B(firstPage + (previous ? " /Annots [16 0 R]" : "") + " >>")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6,Stream("",previous ? "BT /F 12 Tf 30 90 Td (Contrato termo local) Tj ET" : "BT /F 12 Tf 55 135 Td (Contrato termo local revisado) Tj ET")),
            (14,B($"<< /Type /Annot /Subtype /Text /NM (original-mantido) /T (Ana) /Contents ({(previous ? "Texto antigo" : "Nota corrigida")}) /Rect [90 90 110 110] >>"))
        };
        if (previous) objects.AddRange([
            (7,B("<< /Type /Annot /Subtype /Stamp /T (Lia) /NM (selo) /Contents (Selo verde) /Rect [30 99 60 119] /AP << /N 12 0 R >> /Popup 10 0 R /P 3 0 R /F 4 >>")),
            (8,B("<< /Type /Annot /Subtype /Text /Contents (Resposta ao selo) /IRT 7 0 R /RT /R /Rect [30 99 50 119] /T (Bia) >>")),
            (9,B("<< /Type /Annot /Subtype /Highlight /Contents (Revisar termo) /Rect [68 88 112 101] /QuadPoints [68 101 112 101 68 88 112 88] /C [1 1 0] /F 4 >>")),
            (10,B("<< /Type /Annot /Subtype /Popup /Parent 7 0 R /Rect [100 115 180 155] /Open false >>")),
            (11,B("<< /Type /Annot /Subtype /Ink /NM (traco) /Contents (Trajeto) /InkList [[45 66 55 70] [56 75 59 76]] /Rect [42 65 62 78] >>")),
            (12,Stream("/Type /XObject /Subtype /Form /BBox [0 0 30 20] /Resources << /XObject << /Tinta 13 0 R >> >>","/Tinta Do")),
            (13,Stream("/Type /XObject /Subtype /Form /BBox [0 0 30 20] /Resources << >>","0 1 0 rg 0 0 30 20 re f")),
            (15,B("<< /Type /Annot /Subtype /Text /NM (resposta-nova) /Contents (Complemento) /IRT 14 0 R /Rect [90 90 110 110] >>")),
            (16,B("<< /Type /Annot /Subtype /Text /NM (manual) /Contents (Sem texto) /Rect [12 20 38 45] >>"))]);
        return SyntheticPdf.Write(objects.OrderBy(o => o.Item1).ToList());
    }

    [Fact]
    public Task MigrationRequiresAChoiceForBlankPagesAndUsesTheTwoPointsChosenInTheReader() => Sta(async () =>
    {
        await using var f = new Fixture();
        File.WriteAllBytes(f.Other,RevisionForComments(true));
        File.WriteAllBytes(f.Source,RevisionForComments(false));
        var plan = new ReviewMigration(f.Other,f.Source,default);
        var chooser = new MigrateCommentsWindow(plan) { Left = -16000, ShowInTaskbar = false };
        var rows = chooser.Rows.Items.Cast<MigrateCommentsWindow.Row>().ToArray();
        Exception? error = null;
        chooser.ContentRendered += async (_,_) =>
        {
            ScreenRegionWindow? active = null;
            try
            {
                Button Find(DependencyObject root,string label) => Descendants<Button>(root).Single(b => Equals(b.Content,label));
                void Press(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Press(Find(chooser,"Transferir"));
                Assert.True(chooser.IsVisible);
                Assert.Contains("página antiga 2",chooser.Feedback.Text);
                var card = (ListBoxItem)chooser.Rows.ItemContainerGenerator.ContainerFromItem(rows[1]);
                var choices = Descendants<ComboBox>(card).Single();
                choices.SelectedValue = 1;
                rows[0].Target = 0;
                Press(Find(card,"Alinhar por dois pontos…"));
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                async Task<ScreenRegionWindow> WaitWindow(string title)
                {
                    while (true)
                    {
                        var picker = chooser.OwnedWindows.OfType<ScreenRegionWindow>().FirstOrDefault(w => w.IsVisible && w.Title.StartsWith(title));
                        if (picker != null) return picker;
                        await Task.Delay(20,timeout.Token);
                    }
                }
                active = await WaitWindow("Ponto na página antiga");
                Assert.False(active.AcceptButton.IsEnabled);
                active.SelectAlignmentPoint(new Point(active.Surface.Width*.2,active.Surface.Height*.6));
                Press(active.AcceptButton);
                active = await WaitWindow("Mesmo ponto na página revisada");
                active.SelectAlignmentPoint(new Point(active.Surface.Width*.3,active.Surface.Height*.5));
                Press(active.AcceptButton);
                while (!chooser.IsEnabled) await Task.Delay(10,timeout.Token);
                Assert.True(rows[1].HasOffset);
                Press(Find(chooser,"Transferir"));
            }
            catch(Exception ex) { error=ex; if (active?.IsVisible == true) active.Close(); if (chooser.IsVisible) chooser.Close(); }
        };
        var accepted = chooser.ShowDialog();
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        Assert.True(accepted);
        var output = Path.Combine(f.Folder,"alinhado.pdf");
        var result = plan.Write(chooser.Mapping!,output,default);
        Assert.Equal(new MigratedComments(1,0,0),result);
        var inventory = JsonNode.Parse(await ReadQpdfAsync("--json","--json-key=pages","--json-key=qpdf",output))!;
        var objects = inventory["qpdf"]![1]!;
        var page = objects["obj:" + inventory["pages"]![0]!["object"]]!["value"]!;
        var note = objects["obj:" + page["/Annots"]![0]]!["value"]!;
        Assert.Equal("u:Sem texto",(string?)note["/Contents"]);
        Assert.Equal(new double[]{36,42,62,67}, note["/Rect"]!.AsArray().Select(v => Math.Round((double)v!,6)));
    });

    [Fact]
    public Task MigratingReviewTracksMovedWordsPreservesArtworkAndThreadsAndRepeatsWithoutDuplicates() => Sta(async () =>
    {
        await using var f = new Fixture();
        var before = RevisionForComments(true);
        var after = RevisionForComments(false);
        File.WriteAllBytes(f.Other,before);
        File.WriteAllBytes(f.Source,after);
        await f.Open();
        var vm = f.Vm;
        vm.NewBookmarkTitle = "Alteração pendente";
        vm.AddBookmarkCommand.Execute(null);
        await vm.MigrateReviewCommentsAsync(f.Other, plan =>
        {
            Assert.Equal(2,plan.Pages.Count);
            Assert.Equal(2,plan.Pages[0].SuggestedPage);
            Assert.Null(plan.Pages[1].SuggestedPage);
            return new Dictionary<int,CommentDestination> { [1]=new(2), [2]=new(1) };
        });
        Assert.Contains("6 comentário(s) transferido(s)",vm.StatusText);
        Assert.Contains("1 já presente",vm.StatusText);
        Assert.Contains("1 comentário(s) sem texto",vm.StatusText);
        Assert.Contains(vm.PageAnnotations, a => a.Text == "Nota corrigida");
        await vm.UndoCommand.ExecuteAsync(null);
        Assert.Single(vm.PageAnnotations);
        Assert.Contains(vm.Bookmarks,b => b.Title == "Alteração pendente");
        await vm.RedoCommand.ExecuteAsync(null);
        await vm.MigrateReviewCommentsAsync(f.Other,_ => new Dictionary<int,CommentDestination> { [1]=new(2), [2]=new(1) });
        Assert.Contains("0 comentário(s) transferido(s)",vm.StatusText);
        var path = Path.Combine(f.Folder,"parecer.pdf");
        f.Dialogs.Destination = path;
        await vm.SaveAsCommand.ExecuteAsync(null);
        Assert.True(File.Exists(path),f.Dialogs.LastMessage ?? vm.StatusText);
        var json = JsonNode.Parse(await ReadQpdfAsync("--json","--json-key=pages","--json-key=qpdf",path))!;
        var entries = json["qpdf"]![1]!;
        JsonNode Object(JsonNode id) => entries["obj:"+id]!["value"]!;
        var page = json["pages"]![1]!["object"]!;
        var annots = Object(page)["/Annots"]!.AsArray().Select(id => (Id:id!, Dict:Object(id!))).ToList();
        var stamp = annots.Single(a => (string?)a.Dict["/Subtype"] == "/Stamp");
        var popup = Object(stamp.Dict["/Popup"]!);
        Assert.Equal(stamp.Id.ToString(),(string?)popup["/Parent"]);
        Assert.Equal(stamp.Id.ToString(),(string?)annots.Single(a => (string?)a.Dict["/Contents"] == "u:Resposta ao selo").Dict["/IRT"]);
        var retained = annots.Single(a => (string?)a.Dict["/Contents"] == "u:Nota corrigida");
        Assert.Equal(retained.Id.ToString(),(string?)annots.Single(a => (string?)a.Dict["/Contents"] == "u:Complemento").Dict["/IRT"]);
        Assert.Equal(page.ToString(),(string?)stamp.Dict["/P"]);
        static double[] Values(JsonNode node) => node.AsArray().Select(v => Math.Round((double)v!,6)).ToArray();
        Assert.Equal(new double[]{55,144,85,164},Values(stamp.Dict["/Rect"]!));
        Assert.Equal(new double[]{93,146,137,146,93,133,137,133},Values(annots.Single(a => (string?)a.Dict["/Subtype"] == "/Highlight").Dict["/QuadPoints"]!));
        Assert.Equal(new double[]{70,111,80,115},Values(annots.Single(a => (string?)a.Dict["/Subtype"] == "/Ink").Dict["/InkList"]![0]!));
        using var rendered = f.Service.Open(path);
        using var bitmap = rendered.RenderPage(1,1);
        Assert.Equal(SkiaSharp.SKColors.Lime,bitmap.GetPixel(79,65));
        Assert.Contains(PdfOutlineEngine.ReadBookmarks(path),b => b.Title == "Alteração pendente");
        Assert.Equal(before, File.ReadAllBytes(f.Other));
        Assert.Equal(after, File.ReadAllBytes(f.Source));
    });
}
