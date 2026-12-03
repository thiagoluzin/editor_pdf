using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task CreatingAStampOnASmallLabelKeepsItsEntireAppearanceOnThePage() => Sta(async () =>
    {
        using var f=new Fixture();
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        File.WriteAllBytes(f.Source,SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [10 20 85 50] /Resources << >> >>"))]));
        await f.Open();
        f.Vm.AddStampCommand.Execute("APROVADO");
        var comment=Assert.Single(f.Vm.PageAnnotations);
        Assert.Equal(75,comment.Bounds.Width,4);
        Assert.InRange(comment.Bounds.Top,20,30);
        Assert.Equal(7,comment.FontSizePt,4);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var json=JsonNode.Parse(await ReadQpdfAsync("--json","--json-key=qpdf",f.Source))!["qpdf"]![1]!.AsObject();
        var stamp=json.Select(p => p.Value?["value"]).OfType<JsonObject>().Single(a => (string?)a["/Subtype"]=="/Stamp");
        Assert.Equal(new double[]{10,30,85,50},stamp["/Rect"]!.AsArray().Select(x => (double)x!));
        using var file=new PdfiumDocumentService().Open(f.Source);
        using var page=file.RenderPage(0,4);
        Assert.Contains(page.Pixels,p => p.Red>p.Blue+60);
    });

    [Theory]
    [InlineData(0,90,false)]
    [InlineData(90,37,false)]
    [InlineData(270,-41,true)]
    public Task RotatingAStampWithItsPageHandleKeepsItsCenterArtworkAndOtherStamps(int pageAngle,int degrees,bool named) => Sta(async () =>
    {
        using var f=new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        string paint="0 1 0 rg 2 6 10 12 re f";
        string face=named ? "/Name /Approved" : "/AP << /N 6 0 R /R << /On 6 0 R >> >>";
        var source=SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3,B($"<< /Type /Page /Parent 2 0 R /MediaBox [10 20 310 260] /Rotate {pageAngle} /Resources << >> /Annots [4 0 R 5 0 R] >>")),
            (4,B($"<< /Type /Annot /Subtype /Stamp /NM (alvo) /Rect [90 100 150 124] {face} /F 4 >>")),
            (5,B("<< /Type /Annot /Subtype /Stamp /NM (outro) /Rect [200 100 260 124] /AP << /N 6 0 R >> /F 132 >>")),
            (6,B($"<< /Type /XObject /Subtype /Form /BBox [2 6 32 18] /Matrix [2 0 0 3 7 11] /Resources << >> /Length {paint.Length} >>\nstream\n{paint}\nendstream"))]);
        File.WriteAllBytes(f.Source,source);
        await f.Open();
        var page=f.Vm.Viewer!.GetPageModel(0)!;
        Assert.True(page.DisplayToPage.TryInvert(out var display));
        f.Vm.Viewer.ViewRotation=90;
        Point OnPaper(double x,double y) { var p=display.Transform(x,y); return new(p.X,page.HeightPt-p.Y); }
        var center=OnPaper(120,112);
        using var services=new ServiceCollection().BuildServiceProvider();
        var main=new MainWindow(f.Vm,services) { Left=-16000,ShowInTaskbar=false };
        try
        {
            main.Show(); f.Vm.SelectLeftRailTabCommand.Execute(2);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var button=Descendants<Button>(main).Single(b => b.Content as string=="Mover comentários na página");
            async Task Rotate(double amount)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                using var wait=new CancellationTokenSource(TimeSpan.FromSeconds(20));
                while (main.CommentPlacementHost.Content is not CommentPlacementPanel)
                {
                    Assert.True(f.Vm.IsBusy,f.Dialogs.LastMessage ?? f.Vm.StatusText);
                    await Task.Delay(12,wait.Token);
                }
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var panel=(CommentPlacementPanel)main.CommentPlacementHost.Content;
                var handle=panel.Paper.Children.OfType<Ellipse>().Single();
                Assert.False(panel.Begin(OnPaper(230,112),ModifierKeys.None));
                Assert.False(handle.IsVisible);
                Assert.True(panel.Begin(center,ModifierKeys.None)); panel.End(false);
                Assert.True(handle.IsVisible);
                double fittedDiameter=handle.Width*panel.PageZoom.Width;
                panel.Zoom.SelectedIndex=3;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal(fittedDiameter,handle.Width*panel.PageZoom.Width,3);
                panel.Paper.Focus();
                Assert.True(panel.HandleKey(Key.R,ModifierKeys.None));
                Assert.True(panel.HandleKey(Key.R,ModifierKeys.Shift));
                var start=new Point(Canvas.GetLeft(handle)+handle.Width/2,Canvas.GetTop(handle)+handle.Height/2);
                var end=new RotateTransform(amount,center.X,center.Y).Transform(start);
                var art=panel.Paper.Children.OfType<Image>().ElementAt(1);
                Assert.True(panel.Begin(start,ModifierKeys.None)); panel.Preview(end);
                Assert.Equal(amount,((RotateTransform)art.RenderTransform).Angle,4);
                panel.End(true);
                Assert.True(panel.HandleKey(Key.Z,ModifierKeys.Control));
                Assert.Equal(0,((RotateTransform)art.RenderTransform).Angle,4);
                Assert.True(panel.HandleKey(Key.Y,ModifierKeys.Control));
                panel.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (f.Vm.IsBusy) await Task.Delay(12,wait.Token);
                Assert.True(f.Vm.HasUnsavedEdits,f.Dialogs.LastMessage ?? f.Vm.StatusText);
            }
            await Rotate(degrees);
            f.Dialogs.Destination=System.IO.Path.Combine(f.Folder,"giro.pdf");
            await f.Vm.SaveAsCommand.ExecuteAsync(null);
            string saved=f.Dialogs.Destination;
            Assert.Equal(source,File.ReadAllBytes(f.Source));
            async Task<JsonObject> Stamp(string path)
            {
                var objects=JsonNode.Parse(await ReadQpdfAsync("--json","--json-key=qpdf",path))!["qpdf"]![1]!.AsObject();
                return objects.Select(p => p.Value?["value"]).OfType<JsonObject>().Single(o => (string?)o["/NM"]=="u:alvo");
            }
            var stamp=await Stamp(saved);
            var coords=stamp["/Rect"]!.AsArray().Select(n => (double)n!).ToArray();
            double rad=degrees*Math.PI/180, w=60*Math.Abs(Math.Cos(rad))+24*Math.Abs(Math.Sin(rad));
            Assert.Equal(120-w/2,coords[0],3); Assert.Equal(120+w/2,coords[2],3);
            Assert.Equal(224,coords[1]+coords[3],3);
            using (var document=new PdfiumDocumentService().Open(saved))
            using (var image=document.RenderPage(0,3))
            {
                SKColor Pixel(Point p) => image.GetPixel((int)(3*p.X),(int)(3*p.Y));
                Assert.Equal(SKColors.Lime,Pixel(OnPaper(210,112)));
                if (!named)
                {
                    var spin=new RotateTransform(degrees,center.X,center.Y);
                    Assert.Equal(SKColors.Lime,Pixel(spin.Transform(OnPaper(100,112))));
                    Assert.Equal(SKColors.White,Pixel(spin.Transform(OnPaper(140,112))));
                    Assert.NotNull(stamp["/AP"]!["/R"]!["/On"]);
                }
                else Assert.Contains(image.Pixels,c => c.Red>100 && c.Red>c.Green+60);
            }
            await Rotate(-degrees);
            f.Dialogs.Destination=System.IO.Path.Combine(f.Folder,"restaurado.pdf");
            await f.Vm.SaveAsCommand.ExecuteAsync(null);
            var restored=await Stamp(f.Dialogs.Destination);
            Assert.Equal(new double[]{90,100,150,124},restored["/Rect"]!.AsArray().Select(n => Math.Round((double)n!,4)));
            Assert.Null(restored["/PDFStudioStampFrame"]);
        }
        finally { main.Close(); }
    });
}
