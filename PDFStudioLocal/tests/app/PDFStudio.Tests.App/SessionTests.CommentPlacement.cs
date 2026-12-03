using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task PlacingReviewCommentsSavesANewNoteFromTheWorkspaceShortcut() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        f.Vm.StickyNoteText="Checar orçamento";
        f.Vm.AddStickyNoteCommand.Execute(null);
        var note=f.Vm.PageAnnotations.Single(a => a.Text=="Checar orçamento");
        var before=note.Bounds;
        using var services=new ServiceCollection().BuildServiceProvider();
        var main=new MainWindow(f.Vm,services) { Left=-16000, ShowInTaskbar=false };
        try
        {
            main.Show();
            f.Vm.SelectLeftRailTabCommand.Execute(2);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Descendants<Button>(main).Single(b => b.Content as string=="Mover comentários na página")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (main.CommentPlacementHost.Content is not CommentPlacementPanel)
            {
                Assert.True(f.Vm.IsBusy,f.Dialogs.LastMessage ?? f.Vm.StatusText);
                await Task.Delay(15,timeout.Token);
            }
            var panel=(CommentPlacementPanel)main.CommentPlacementHost.Content;
            panel.Choose.SelectedIndex=0;
            panel.Paper.Focus();
            Assert.True(panel.HandleKey(Key.Right,ModifierKeys.Shift));
            Assert.True(panel.HandleKey(Key.S,ModifierKeys.Control));
            while (f.Vm.IsBusy || f.Vm.HasUnsavedEdits) await Task.Delay(15,timeout.Token);
            var saved=new PDFStudio.Analysis.PdfAnalyzer().Analyze(f.Source).Pages[0].ExistingComments.Single(a => a.Text==note.Text);
            Assert.Equal(before.Left+10,saved.Bounds.Left,3);
            Assert.Equal(before.Bottom,saved.Bounds.Bottom,3);
        }
        finally { main.Close(); }
    });

    [Theory]
    [InlineData(0,0)] [InlineData(90,270)]
    public Task PlacingReviewCommentsShowsTheirOwnInkAndMovesSelectedGeometryWithMouseAndKeys(int rotation,int viewAngle) => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        static byte[] Stream(string dict,string op) => B($"<< {dict} /Length {op.Length} >>\nstream\n{op}\nendstream");
        var initial = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 320 260] /Resources << >> >>")),
            (3,B($"<< /Type /Page /Parent 2 0 R /CropBox [10 15 300 245] /Rotate {rotation} /Annots [4 0 R 5 0 R 6 0 R 7 0 R 8 0 R 9 0 R 12 0 R] /Contents 11 0 R >>")),
            (4,B("<< /Type /Annot /Subtype /Stamp /NM (selo) /Contents (Selo) /Rect [35 60 65 80] /Popup 7 0 R /AP << /N 10 0 R >> /F 4 >>")),
            (5,B("<< /Type /Annot /Subtype /Ink /NM (tinta) /Contents (Trajeto) /Rect [80 100 125 120] /InkList [[82 103 119 115] [83 104 120 116]] /C [1 0 0] /F 4 >>")),
            (6,B("<< /Type /Annot /Subtype /Highlight /NM (marcado) /Rect [140 130 180 145] /QuadPoints [140 145 180 145 140 130 180 130] /C [1 1 0] /F 4 >>")),
            (7,B("<< /Type /Annot /Subtype /Popup /Parent 4 0 R /Rect [180 160 220 190] /Open false >>")),
            (8,B("<< /Type /Annot /Subtype /Text /IRT 4 0 R /NM (resposta) /Contents (Lido) /Rect [45 61 62 78] >>")),
            (9,B("<< /Type /Annot /Subtype /Square /NM (travado) /Rect [195 80 215 100] /F 132 >>")),
            (10,Stream("/Type /XObject /Subtype /Form /BBox [0 0 30 20] /Resources << >>","0 1 0 rg 0 0 12 20 re f")),
            (11,Stream("","0.25 0.25 0.25 rg 0 0 320 260 re f")),
            (12,B("<< /Type /Annot /Subtype /Stamp /NM (grupo) /IRT 4 0 R /RT /Group /Rect [82 54 112 74] /AP << /N 10 0 R >> /F 4 >>"))]);
        File.WriteAllBytes(f.Source,initial);
        await f.Open();
        f.Vm.StickyNoteText="Pendente"; f.Vm.AddStickyNoteCommand.Execute(null);
        var page = f.Vm.Viewer!.GetPageModel(0)!;
        Assert.True(page.DisplayToPage.TryInvert(out var display));
        f.Vm.Viewer.ViewRotation=viewAngle;
        Point OnPaper(double x,double y) { var p=display.Transform(x,y); return new(p.X,page.HeightPt-p.Y); }
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm,services) { Left=-16000, ShowInTaskbar=false };
        try
        {
            main.Show();
            f.Vm.SelectLeftRailTabCommand.Execute(2);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var button=Descendants<Button>(main).Single(b => b.Content as string == "Mover comentários na página");
            async Task<CommentPlacementPanel> Open()
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12));
                while (main.CommentPlacementHost.Content is not CommentPlacementPanel)
                {
                    Assert.True(f.Vm.IsBusy, f.Dialogs.LastMessage ?? f.Vm.StatusText);
                    await Task.Delay(12,timeout.Token);
                }
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                return (CommentPlacementPanel)main.CommentPlacementHost.Content;
            }
            async Task Closed()
            {
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
                while (f.Vm.IsBusy) await Task.Delay(15,timeout.Token);
            }
            var panel=await Open();
            var start=OnPaper(41,70);
            Assert.False(panel.Begin(OnPaper(205,90),ModifierKeys.None));
            Assert.True(panel.Begin(start,ModifierKeys.None));
            panel.Preview(start+new Vector(11,18));
            panel.End(true);
            panel.HandleKey(Key.Escape,ModifierKeys.None);
            await Closed();
            Assert.NotEqual("Mover comentários",f.Vm.NextUndoDescription);
            panel=await Open();
            panel.Zoom.SelectedIndex=3;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(panel.Scroll.ScrollableWidth > 0 || panel.Scroll.ScrollableHeight > 0 || panel.PageZoom.Width >= 3*page.HeightPt);
            Assert.True(panel.Begin(start,ModifierKeys.None)); panel.End(false);
            Assert.True(panel.Begin(OnPaper(155,136),ModifierKeys.Shift)); panel.End(false);
            Assert.False(panel.Begin(OnPaper(110,110),ModifierKeys.Control));
            Assert.True(panel.Begin(OnPaper(110,110),ModifierKeys.Control)); panel.End(false);
            var stampImage = panel.Paper.Children.OfType<Image>().ElementAt(1);
            var art=(BitmapSource)stampImage.Source;
            byte[] samples=new byte[art.PixelWidth*art.PixelHeight*4];
            art.CopyPixels(samples,art.PixelWidth*4,0);
            Assert.Contains(Enumerable.Range(0,samples.Length/4),i => samples[i*4+1]>245 && samples[i*4+2]<5 && samples[i*4+3]==255);
            Assert.Contains(Enumerable.Range(0,samples.Length/4),i => samples[i*4+3]==0);
            double x0=Canvas.GetLeft(stampImage), y0=Canvas.GetTop(stampImage);
            var groupBounds = display.TransformBounds(ModelBounds.FromEdges(82,54,112,74));
            var group = panel.Paper.Children.OfType<Image>().Single(image =>
                Math.Abs(Canvas.GetLeft(image)-groupBounds.Left)<0.001 &&
                Math.Abs(Canvas.GetTop(image)-(page.HeightPt-groupBounds.Top))<0.001);
            double groupX=Canvas.GetLeft(group), groupY=Canvas.GetTop(group);
            var groupStart=OnPaper(87,64);
            Assert.True(panel.Begin(groupStart,ModifierKeys.None));
            panel.Preview(groupStart+new Vector(19,-15));
            Assert.Equal(groupX+19,Canvas.GetLeft(group),4);
            Assert.Equal(groupY-15,Canvas.GetTop(group),4);
            Assert.Equal(x0+19,Canvas.GetLeft(stampImage),4);
            Assert.Equal(y0-15,Canvas.GetTop(stampImage),4);
            panel.End(true);
            panel.Paper.Focus();
            Assert.True(panel.HandleKey(Key.Right,ModifierKeys.Shift));
            Assert.True(panel.HandleKey(Key.Up,ModifierKeys.None));
            Assert.True(panel.HandleKey(Key.Z,ModifierKeys.Control));
            Assert.True(panel.HandleKey(Key.Y,ModifierKeys.Control));
            double dx=Canvas.GetLeft(stampImage)-x0, dy=y0-Canvas.GetTop(stampImage);
            Assert.Equal(viewAngle==0 ? 29 : 20,dx,4);
            Assert.Equal(viewAngle==0 ? 16 : 5,dy,4);
            panel.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Closed();
            Assert.Equal("Mover comentários",f.Vm.NextUndoDescription);
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.True(f.Vm.HasUnsavedEdits);
            await f.Vm.RedoCommand.ExecuteAsync(null);
            f.Dialogs.Destination=Path.Combine(f.Folder,"posicionados.pdf");
            await f.Vm.SaveAsCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits,f.Dialogs.LastMessage);
            Assert.Equal(initial,File.ReadAllBytes(f.Source));
            var data=JsonNode.Parse(await ReadQpdfAsync("--json","--json-key=qpdf",f.Dialogs.Destination))!["qpdf"]![1]!;
            JsonNode Find(string name) => data.AsObject().Select(p => p.Value?["value"]).OfType<JsonObject>().Single(n => (string?)n["/NM"]=="u:"+name);
            var zero=page.DisplayToPage.Transform(0,0);
            var end=page.DisplayToPage.Transform(dx,dy);
            double rx=end.X-zero.X, ry=end.Y-zero.Y;
            void Check(JsonNode node,params double[] coords) =>
                Assert.Equal(coords.Select((v,i) => v+(i%2==0 ? rx : ry)),node.AsArray().Select(v => (double)v!));
            var stamp=Find("selo");
            Check(stamp["/Rect"]!,35,60,65,80);
            Check(data["obj:"+stamp["/Popup"]]!["value"]!["/Rect"]!,180,160,220,190);
            var reply=Find("resposta"); Check(reply["/Rect"]!,45,61,62,78);
            Check(Find("grupo")["/Rect"]!,82,54,112,74);
            Assert.Equal(stamp,data["obj:"+reply["/IRT"]]!["value"]);
            Check(Find("tinta")["/InkList"]![1]!,83,104,120,116);
            Check(Find("marcado")["/QuadPoints"]!,140,145,180,145,140,130,180,130);
            Assert.Equal(195,(double)Find("travado")["/Rect"]![0]!);
            using var doc=new PdfiumDocumentService().Open(f.Dialogs.Destination);
            using var bitmap=doc.RenderPage(0,2);
            var newAt=OnPaper(41+rx,70+ry);
            Assert.Equal(SkiaSharp.SKColors.Lime,bitmap.GetPixel((int)(newAt.X*2),(int)(newAt.Y*2)));
            Assert.Contains(f.Vm.PageAnnotations,a => a.Text=="Pendente");
        }
        finally { main.Close(); }
    });
}
