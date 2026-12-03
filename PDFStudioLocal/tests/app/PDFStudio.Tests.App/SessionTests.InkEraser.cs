using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.Core.Annotations;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Support;
using PDFStudio.UI.Viewing;
using SkiaSharp;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData(0,false)] [InlineData(90,false)] [InlineData(270,true)]
    public Task InkEraserRemovesOnlyTouchedStrokesAndSavesTheRemainingInkAndConversation(int rotation, bool crossing) => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        var secondPath = crossing ? "80 50 80 115" : "45 110 140 110";
        var drawSecond = crossing ? "80 50 m 80 115 l" : "45 110 m 140 110 l";
        var paint = "q 1 0 0 1 0 0 cm 1 J 1 j 4 w 1 0 0 RG 45 70 m 140 70 l S 0 0 1 RG " + drawSecond + " S Q";
        var bytes = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3,B($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 230 200] /CropBox [8 12 218 192] /Rotate {rotation} /Resources << >> /Annots [4 0 R 5 0 R 6 0 R 7 0 R] >>")),
            (4,B("<< /Type /Annot /Subtype /Ink /Rect [42 45 144 120] /InkList 9 0 R /BS << /W 4 >> /C [1 0 0] /T (Ana) /Contents (Conferir) /NM (caneta) /Popup 7 0 R /F 4 /AP << /N 8 0 R >> >>")),
            (5,B("<< /Type /Annot /Subtype /Ink /Rect [50 55 136 65] /InkList [[55 60 135 60]] /NM (travada) /F 132 >>")),
            (6,B("<< /Type /Annot /Subtype /Text /Rect [150 130 170 150] /IRT 4 0 R /NM (resposta) /Contents (Revisado) /F 4 >>")),
            (7,B("<< /Type /Annot /Subtype /Popup /Parent 4 0 R /Rect [160 120 199 145] /Open false >>")),
            (8,B($"<< /Type /XObject /Subtype /Form /BBox [42 45 144 120] /Resources << >> /Length {paint.Length} >>\nstream\n{paint}\nendstream")),
            (9,B($"[[45 70 140 70] [{secondPath}]]"))]);
        File.WriteAllBytes(f.Source,bytes);
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            main.Show();
            f.Vm.SelectLeftRailTabCommand.Execute(2);
            var viewer = f.Vm.Viewer!;
            viewer.SetZoom(1.7);
            viewer.ViewRotation = 90;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var reader = main.PrimaryViewerControl;
            var image = Descendants<Image>(reader).Single(i => i.Name == "PageImage");
            var page = viewer.GetPageModel(0)!;
            var ink = page.ExistingComments.Single(i => i.Text == "Conferir");
            Assert.True(page.DisplayToPage.TryInvert(out var display));
            ModelPoint Display(double x,double y) { var p = display.Transform(x,y); return new(p.X,p.Y); }
            Point Pointer(double x,double y) { var p=Display(x,y); return new(p.X*viewer.Zoom,(page.HeightPt-p.Y)*viewer.Zoom); }
            var added = PdfAnnotationEngine.CreateInk(0,[Display(40,80),Display(68,80)]);
            Assert.True(viewer.AddAnnotationItem(added));
            var version = viewer.Stack!.CurrentVersion;
            Descendants<Button>(main).Single(b => b.Content as string == "Borracha de traços de tinta")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Sweep()
            {
                Assert.True(reader.BeginInkErase(image,Pointer(58,45)));
                reader.SweepInk(Pointer(58,91));
                Assert.NotNull(viewer.Pages[0].ErasingStrokes);
            }
            Sweep();
            ((ListBox)reader.FindName("PageList")).RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(main)!,0,Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Assert.Null(viewer.Pages[0].ErasingStrokes);
            Assert.Equal(version,viewer.Stack.CurrentVersion);
            reader.ToggleInkEraser();
            Sweep();
            Assert.True(reader.EndInkErase(true));
            Assert.Null(viewer.Pages[0].ErasingStrokes);
            Assert.Single(ink.InkStrokes);
            Assert.DoesNotContain(added,page.Annotations);
            Assert.False(page.ExistingComments.Single(i => i.IsLocked).Removed);
            Assert.Equal("Apagar traços de tinta",f.Vm.NextUndoDescription);
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.Equal(2,ink.InkStrokes.Count);
            Assert.Contains(added,page.Annotations);
            await f.Vm.RedoCommand.ExecuteAsync(null);
            Assert.Equal(bytes,File.ReadAllBytes(f.Source));
            f.Dialogs.Destination = Path.Combine(f.Folder,"traços.pdf");
            await f.Vm.SaveAsCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits,f.Dialogs.LastMessage ?? f.Vm.StatusText);
            string output = f.Dialogs.Destination;
            var json = JsonNode.Parse(await ReadQpdfAsync("--json","--json-key=qpdf",output))!["qpdf"]![1]!;
            var annotations = json.AsObject().Where(pair => pair.Value?["value"] is JsonObject obj && (string?)obj["/Type"] == "/Annot")
                .Select(pair => pair.Value!["value"]!).ToArray();
            var saved = annotations.Single(a => (string?)a["/NM"] == "u:caneta");
            Assert.Equal("u:Ana",(string?)saved["/T"]);
            Assert.Equal("u:Conferir",(string?)saved["/Contents"]);
            Assert.Equal(secondPath,string.Join(" ",Assert.Single(saved["/InkList"]!.AsArray())!.AsArray().Select(i => (double)i!)));
            var reply = annotations.Single(a => (string?)a["/NM"] == "u:resposta");
            Assert.Equal(saved,json["obj:"+reply["/IRT"]]!["value"]);
            Assert.Contains(annotations,a => (string?)a["/NM"] == "u:travada");
            Assert.Equal("/Popup",(string?)json["obj:"+saved["/Popup"]]!["value"]!["/Subtype"]);
            using var doc = new PdfiumDocumentService().Open(output);
            using var bitmap = doc.RenderPage(0,2);
            SKColor Pixel(double x,double y) { var p=Display(x,y); return bitmap.GetPixel((int)(2*p.X),(int)(2*(page.HeightPt-p.Y))); }
            Assert.Equal(SKColors.White,Pixel(58,70));
            Assert.Equal(SKColors.Blue,crossing ? Pixel(80,100) : Pixel(100,110));
            if (crossing) Assert.Equal(SKColors.Blue,Pixel(80,70));
            var reopened = f.Vm.Viewer!;
            var latestPage = reopened.GetPageModel(0)!;
            var lockedOnly = new InkEraseGesture(latestPage,Display(120,60));
            lockedOnly.Sweep(Display(120,60),1);
            Assert.False(reopened.ApplyInkEraser(lockedOnly));
            Assert.False(f.Vm.HasUnsavedEdits);
            var lastPoint = crossing ? Display(80,100) : Display(100,110);
            var last = new InkEraseGesture(latestPage,lastPoint);
            last.Sweep(lastPoint,1);
            Assert.True(reopened.ApplyInkEraser(last));
            Assert.False(latestPage.ExistingComments.Single(i => i.Text == "Revisado").Removed);
            Assert.Equal(PdfAnnotationKind.StickyNote,latestPage.ExistingComments.Single(i => i.Text == "Conferir").Kind);
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits);
            Assert.All(latestPage.ExistingComments,i => Assert.False(i.Removed));
            await f.Vm.RedoCommand.ExecuteAsync(null);
            f.Dialogs.Destination = Path.Combine(f.Folder,"conversa.pdf");
            await f.Vm.SaveAsCommand.ExecuteAsync(null);
            var thread = f.Vm.Viewer!.GetPageModel(0)!.ExistingComments;
            var note = thread.Single(i => i.Text == "Conferir");
            Assert.Equal("Text",note.SourceSubtype);
            Assert.Equal(note.SourceObject,thread.Single(i => i.Text == "Revisado").ReplyToObject);
            Assert.Equal("Ana",note.Author);
            Assert.Equal(bytes,File.ReadAllBytes(f.Source));
        }
        finally { main.Close(); }
    });
}
