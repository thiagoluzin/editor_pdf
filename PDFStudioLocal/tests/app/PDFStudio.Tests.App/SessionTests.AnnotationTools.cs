using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Support;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task CommentToolAppearanceCanBeReusedAcrossDocumentsAndRestoredIndependently() => Sta(async () =>
    {
        await using var home = new Fixture();
        string settings = Path.Combine(home.Folder,"preferencias.json");
        File.WriteAllText(settings,"""{"CommentAuthor":"Ana","CommentStyles":{"Highlight":{"Opacity":"inválida"}}}""");
        var paper = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        paper.AddPage(280,220);
        var blank = paper.Build();
        string marked = Path.Combine(home.Folder,"anotado.pdf");
        using var services = new ServiceCollection().BuildServiceProvider();
        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await using (var f = new Fixture(new DocumentHistory(settings)))
        {
            File.WriteAllBytes(f.Source,blank);
            await f.Open();
            var main = new MainWindow(f.Vm,services) { Width=850,Height=650,Left=-16000,ShowInTaskbar=false };
            try
            {
                main.Show();
                var reader=main.PrimaryViewerControl;
                var viewer=f.Vm.Viewer!;
                main.AnnotationToolsMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                async Task Style(string tool)
                {
                    reader.AnnotationTool.SelectedValue=tool;
                    Click(reader.StyleButton);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Assert.True(reader.CommentStylePopup.IsOpen);
                }
                void Place(double x,double y,double right,double bottom)
                {
                    var image=Descendants<Image>(reader).Single(i=>i.Name=="PageImage");
                    Assert.True(reader.BeginPageComment(image,new Point(x*viewer.Zoom,y*viewer.Zoom)));
                    reader.PreviewPageComment(new Point(right*viewer.Zoom,bottom*viewer.Zoom));
                    Assert.True(reader.FinishPageComment(true));
                }
                await Style("FreehandInk");
                reader.StyleHex.Text="#1060F0"; reader.StyleOpacity.Text="50"; reader.StyleSize.Text="8";
                Click(reader.RememberStyleButton);
                Assert.False(reader.CommentStylePopup.IsOpen,reader.StyleError.Text);
                Place(30,45,130,45);
                await Style("FreeText");
                reader.StyleColors.SelectColorCommand.Execute(reader.StyleColors.Colors.Single(c=>c.Color==new ModelColor(255,128,0,128)));
                Assert.Equal("#800080",reader.StyleHex.Text);
                reader.StyleSize.Text="17"; reader.StyleOpacity.Text="150";
                Click(reader.ApplyStyleButton);
                Assert.True(reader.CommentStylePopup.IsOpen);
                reader.StyleOpacity.Text="65"; Click(reader.ApplyStyleButton);
                Assert.False(reader.CommentStylePopup.IsOpen,reader.StyleError.Text);
                reader.AnnotationText.Text="Texto de Ana";
                Place(25,92,190,150);
                await Style("Stamp");
                reader.StyleSize.Text="12"; reader.StyleOpacity.Text="70"; Click(reader.ApplyStyleButton);
                reader.AnnotationText.Text="Revisado";
                Place(120,163,260,202);
                Assert.Equal("Ana",viewer.GetPageModel(0)!.Annotations[0].Author);
                f.Dialogs.Destination=marked;
                await f.Vm.SaveAsCommand.ExecuteAsync(null);
                Assert.False(f.Vm.HasUnsavedEdits,f.Vm.StatusText);
                Assert.Equal(blank,File.ReadAllBytes(f.Source));
            }
            finally { main.Close(); }
        }
        using (var rendered=new PdfiumDocumentService().Open(marked))
        using (var pixels=rendered.RenderPage(0,2))
        {
            var blue=pixels.GetPixel(140,90);
            Assert.InRange((int)blue.Red,133,137);
            Assert.InRange((int)blue.Green,174,178);
            Assert.InRange((int)blue.Blue,246,250);
            Assert.Equal(SkiaSharp.SKColors.White,pixels.GetPixel(140,101));
            Assert.Contains(pixels.Pixels,p => p.Green is >= 87 and <= 91 && p.Red is >= 169 and <= 175 && p.Blue == p.Red);
        }
        await using var again=new Fixture(new DocumentHistory(settings));
        File.Copy(marked,again.Source,true); await again.Open();
        var comments=again.Vm.PageAnnotations;
        var ink=comments.Single(a=>a.Kind==PdfAnnotationKind.FreehandInk);
        var box=comments.Single(a=>a.Kind==PdfAnnotationKind.FreeText);
        var stamp=comments.Single(a=>a.Kind==PdfAnnotationKind.Stamp);
        Assert.Equal(12,stamp.FontSizePt);
        Assert.True(again.Vm.RememberCommentStyleCommand.CanExecute(stamp));
        Assert.Equal(8,ink.InkWidth); Assert.Equal(new ModelColor(255,16,96,240),ink.Color);
        Assert.Equal(17,box.FontSizePt); Assert.Equal(.65,box.Opacity,3);
        Assert.Equal(8,again.Vm.CommentStyles.Get(ink.Kind).SizePt);
        Assert.Equal(11,again.Vm.CommentStyles.Get(box.Kind).SizePt);
        var sidebar=new MainWindow(again.Vm,services) { Left=-16000,ShowInTaskbar=false };
        try
        {
            sidebar.Show();
            again.Vm.SelectLeftRailTabCommand.Execute(2);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var selected=sidebar.PageComments.Items.OfType<PdfAnnotationItem>().Single(a=>a.Kind==PdfAnnotationKind.FreeText);
            sidebar.PageComments.SelectedItem=selected;
            await Dispatcher.Yield(DispatcherPriority.DataBind);
            var remember=sidebar.RememberSelectedCommentStyle;
            Assert.Same(selected,remember.CommandParameter);
            Assert.True(remember.Command.CanExecute(remember.CommandParameter));
            remember.Command.Execute(remember.CommandParameter);
        }
        finally { sidebar.Close(); }
        Assert.False(again.Vm.HasUnsavedEdits);
        await using var next=new Fixture(new DocumentHistory(settings));
        await next.Open();
        next.Vm.StickyNoteText="Outra mensagem";
        next.Vm.AddFreeTextCommand.Execute(null);
        var added=next.Vm.Viewer!.GetPageModel(0)!.Annotations.Single(a=>a.Text=="Outra mensagem");
        Assert.Equal(box.Color,added.Color); Assert.Equal(box.FontSizePt,added.FontSizePt); Assert.Equal(box.Opacity,added.Opacity);
        var window=new MainWindow(next.Vm,services) { Left=-16000,ShowInTaskbar=false };
        try
        {
            window.Show();
            var reader=window.PrimaryViewerControl;
            reader.OpenAnnotationTools(PdfAnnotationKind.FreehandInk);
            Click(reader.StyleButton); Click(reader.ResetStyleButton);
            Assert.Equal(8,ink.InkWidth);
            using var reopened=new Fixture(new DocumentHistory(settings));
            Assert.Equal(2.2,reopened.Vm.CommentStyles.Get(ink.Kind).SizePt);
            Assert.Equal(17,reopened.Vm.CommentStyles.Get(box.Kind).SizePt);
            Assert.Equal("Ana",reopened.Vm.CommentAuthor);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task MultilinePageCommentResizesWithWindowAndShowsEveryLineAfterSaving()=>Sta(async ()=>
    {
        using var f=new Fixture();
        var source=new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        source.AddPage(320,240);
        var original=source.Build();
        File.WriteAllBytes(f.Source,original);
        await f.Open();
        using var services=new ServiceCollection().BuildServiceProvider();
        var main=new MainWindow(f.Vm,services) { Width=560, Height=660, WindowStartupLocation=WindowStartupLocation.Manual, Left=-16000, ShowInTaskbar=false };
        try
        {
            main.Show();
            main.AnnotationToolsMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var reader=main.PrimaryViewerControl;
            reader.AnnotationTool.SelectedValue="FreeText";
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            main.UpdateLayout();
            var editor=reader.AnnotationText;
            Assert.True(editor.AcceptsReturn);
            Assert.True(editor.ActualHeight>=48);
            double narrow=editor.ActualWidth;
            main.Width=780;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            main.UpdateLayout();
            Assert.True(editor.ActualWidth>narrow+100,$"Campo com {narrow} e {editor.ActualWidth} pixels.");
            Assert.InRange(reader.AnnotationBar.ActualWidth-editor.ActualWidth,0,12);

            string[] lines=["Primeiro","Revisão Ω","","Penúltimo","Último"];
            editor.Text=lines[0];
            editor.CaretIndex=editor.Text.Length;
            var enter=new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(editor)!,0,System.Windows.Input.Key.Enter)
                { RoutedEvent=System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            editor.RaiseEvent(enter);
            Assert.False(enter.Handled);
            System.Windows.Documents.EditingCommands.EnterParagraphBreak.Execute(null,editor);
            Assert.EndsWith(Environment.NewLine,editor.Text);
            editor.AppendText(string.Join(Environment.NewLine,lines.Skip(1)));
            reader.AnnotationTool.SelectedValue="Stamp";
            Assert.False(editor.AcceptsReturn);
            Assert.DoesNotContain("Primeiro",editor.Text);
            reader.AnnotationTool.SelectedValue="FreeText";
            Assert.Equal(lines,editor.Text.ReplaceLineEndings("\n").Split('\n'));
            var viewer=f.Vm.Viewer!;
            var image=Descendants<Image>(reader).Single(i=>i.Name=="PageImage");
            Assert.True(reader.BeginPageComment(image,new Point(35*viewer.Zoom,30*viewer.Zoom)));
            Assert.True(reader.FinishPageComment(true));
            var item=Assert.Single(viewer.GetPageModel(0)!.Annotations);
            Assert.True(item.Bounds.Height>60);
            f.Dialogs.Destination=Path.Combine(f.Folder,"mensagem.pdf");
            await f.Vm.SaveAsCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits,f.Dialogs.LastMessage);
            Assert.Equal(original,File.ReadAllBytes(f.Source));
            using var pdf=UglyToad.PdfPig.PdfDocument.Open(f.Dialogs.Destination);
            var saved=Assert.Single(pdf.GetPage(1).GetAnnotations());
            Assert.Equal(lines,saved.Content!.ReplaceLineEndings("\n").Split('\n'));

            using var renderer=new PdfiumDocumentService().Open(f.Dialogs.Destination);
            using var pixels=renderer.RenderPage(0,2);
            for(int i=0;i<lines.Length;i++)
            {
                int top=(int)Math.Round(2*(30+2+i*11*1.18));
                bool printed=Enumerable.Range(top,22).Any(y=>Enumerable.Range(72,230)
                    .Any(x=>pixels.GetPixel(x,y).Red<100));
                Assert.Equal(lines[i].Length>0,printed);
            }
        }
        finally { main.Close(); }
    });

    [Theory]
    [InlineData(0)] [InlineData(90)]
    public Task PinnedAnnotationToolsRepeatAcrossPagesAndSaveOnlyTheMarkedWords(int angle)=>Sta(async ()=>
    {
        using var home=new Fixture();
        string settings=Path.Combine(home.Folder,"settings.json");
        File.WriteAllText(settings,"{\"KeepCommentTool\":\"inválido\",\"CommentAuthor\":\"Revisora\"}");
        using var f=new Fixture(new DocumentHistory(settings));
        static byte[] B(string s)=>Encoding.ASCII.GetBytes(s);
        string ops="BT /F 12 Tf 32 160 Td (Primeiro grupo) Tj 0 -58 Td (Segundo grupo) Tj ET";
        var original=SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Kids [3 0 R 6 0 R] /Count 2 /MediaBox [0 0 260 240] /Resources << /Font << /F 4 0 R >> >> >>")),
            (3,B($"<< /Type /Page /Parent 2 0 R /CropBox [10 20 240 218] /Rotate {angle} /Contents 5 0 R >>")),
            (4,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (5,B($"<< /Length {ops.Length} >>\nstream\n{ops}\nendstream")),
            (6,B("<< /Type /Page /Parent 2 0 R /Contents 5 0 R >>"))]);
        File.WriteAllBytes(f.Source,original);
        await f.Open();
        using var services=new ServiceCollection().BuildServiceProvider();
        var main=new MainWindow(f.Vm,services) { Width=780,Height=560,Left=-16000,ShowInTaskbar=false };
        try
        {
            main.Show();
            var viewer=f.Vm.Viewer!; viewer.SetZoom(1.5); viewer.ViewRotation=270;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var reader=main.PrimaryViewerControl;
            main.AnnotationToolsMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.True(reader.AnnotationBar.IsVisible);
            var pin=Descendants<CheckBox>(reader.AnnotationBar).Single(c=>c.Content as string=="Manter ferramenta");
            Assert.False(pin.IsChecked); Assert.Equal("Revisora",reader.AnnotationAuthor);
            Image PageImage(int index)=>Descendants<Image>(reader).Single(i=>i.Name=="PageImage" && i.DataContext is PdfPageViewModel p && p.PageIndex==index);
            Point At(int index,double x,double y)
            {
                var m=viewer.GetPageModel(index)!;
                Assert.True(m.DisplayToPage.TryInvert(out var d));
                var p=d.Transform(x,y);
                return new(p.X*viewer.Zoom,(m.HeightPt-p.Y)*viewer.Zoom);
            }
            void Gesture(int index,Point start,Point end,bool commit=true)
            {
                Assert.True(reader.BeginPageComment(PageImage(index),start));
                reader.PreviewPageComment(end);
                Assert.NotNull(viewer.Pages[index].CommentGestureArt);
                Assert.Equal(commit,reader.FinishPageComment(commit));
                Assert.Null(viewer.Pages[index].CommentGestureArt);
            }
            reader.AnnotationTool.SelectedValue="Rectangle";
            Gesture(0,At(0,130,95),At(0,158,76));
            Assert.Equal(0,reader.AnnotationTool.SelectedIndex);
            using var previewTimeout=new CancellationTokenSource(TimeSpan.FromSeconds(18));
            while(viewer.SourceSha256==viewer.BaselineSha256) await Task.Delay(20,previewTimeout.Token);
            pin.IsChecked=true;
            Assert.True(f.Vm.KeepCommentTool);
            using(var again=new Fixture(new DocumentHistory(settings))) Assert.True(again.Vm.KeepCommentTool);
            reader.AnnotationTool.SelectedValue="Highlight";
            Gesture(0,At(0,39,164),At(0,104,106),false);
            Assert.Single(viewer.GetPageModel(0)!.Annotations);
            Gesture(0,At(0,39,164),At(0,104,106));
            var mark=viewer.GetPageModel(0)!.Annotations.Single(n=>n.Kind==PdfAnnotationKind.Highlight);
            Assert.Equal(4,mark.MarkupQuads.Count);
            Assert.Equal("Highlight",reader.AnnotationTool.SelectedValue);
            viewer.GoToPage(2);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Gesture(1,At(1,42,164),At(1,42,164));
            Assert.Single(viewer.GetPageModel(1)!.Annotations.Single().MarkupQuads);
            reader.AnnotationTool.SelectedValue="StickyNote";
            reader.AnnotationText.Text="Conferir o valor";
            Gesture(1,At(1,160,160),At(1,160,160));
            reader.AnnotationTool.SelectedValue="FreehandInk";
            Gesture(1,At(1,100,80),At(1,140,62));
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.DoesNotContain(viewer.GetPageModel(1)!.Annotations,n=>n.Kind==PdfAnnotationKind.FreehandInk);
            await f.Vm.RedoCommand.ExecuteAsync(null);
            Assert.Equal("FreehandInk",reader.AnnotationTool.SelectedValue);
            pin.IsChecked=false;
            using(var restarted=new Fixture(new DocumentHistory(settings))) Assert.False(restarted.Vm.KeepCommentTool);
            f.Dialogs.Destination=Path.Combine(f.Folder,"revisado.pdf");
            await f.Vm.SaveAsCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits,f.Dialogs.LastMessage);
            Assert.Equal(original,File.ReadAllBytes(f.Source));
            var inventory=JsonNode.Parse(await ReadQpdfAsync("--json","--json-key=qpdf",f.Dialogs.Destination))!["qpdf"]![1]!.AsObject();
            var annots=inventory.Select(pair=>pair.Value?["value"]).OfType<JsonObject>().Where(o=>o["/Subtype"]!=null).ToArray();
            var multiple=annots.Single(o=>(string?)o["/Subtype"]=="/Highlight" && o["/QuadPoints"]!.AsArray().Count>8);
            Assert.Equal(32,multiple["/QuadPoints"]!.AsArray().Count);
            Assert.Contains(annots,n=>(string?)n["/Contents"]=="u:Conferir o valor" && (string?)n["/T"]=="u:Revisora");
            Assert.Contains(annots,n=>(string?)n["/Subtype"]=="/Ink" && n["/InkList"]![0]!.AsArray().Count>=4);
            using var doc=new PdfiumDocumentService().Open(f.Dialogs.Destination);
            using var rendered=doc.RenderPage(0,2);
            var page=f.Vm.Viewer!.GetPageModel(0)!;
            Assert.True(page.DisplayToPage.TryInvert(out var display));
            var gap=display.Transform(45,135);
            Assert.Equal(SkiaSharp.SKColors.White,rendered.GetPixel((int)(2*gap.X),(int)(2*(page.HeightPt-gap.Y))));
        }
        finally { main.Close(); }
    });

    [Fact]
    public Task PinnedAnnotationSelectionOnTwoPagesFollowsSlantedTextAndUndoesInOneStep()=>Sta(async ()=>
    {
        using var f=new Fixture();
        static byte[] B(string s)=>Encoding.ASCII.GetBytes(s);
        static byte[] Text(string matrix,string word)
        {
            string operators=$"BT /F 15 Tf {matrix} Tm ({word}) Tj ET";
            return B($"<< /Length {operators.Length} >>\nstream\n{operators}\nendstream");
        }
        var original=SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 220 210] /Resources << /Font << /F 5 0 R >> >> >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Rotate 90 /Contents 6 0 R >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /Contents 7 0 R >>")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6,Text(".8 .6 -.6 .8 60 70","Inclinado")), (7,Text("1 0 0 1 40 90","Normal"))]);
        File.WriteAllBytes(f.Source,original); await f.Open();
        var viewer=f.Vm.Viewer!; viewer.SetZoom(1.4);
        var a=viewer.GetGeometry(0).ToPixels(70,85); var b=viewer.GetGeometry(1).ToPixels(50,94);
        viewer.BeginSelection(0,a.X,a.Y); viewer.ExtendSelection(1,b.X,b.Y); viewer.EndSelection();
        Assert.Contains("Inclinado",viewer.SelectedText); Assert.Contains("Normal",viewer.SelectedText);
        f.Vm.AddUnderlineCommand.Execute(null);
        Assert.False(viewer.HasSelection);
        for(int i=0;i<2;i++) Assert.Single(viewer.GetPageModel(i)!.Annotations);
        await f.Vm.UndoCommand.ExecuteAsync(null);
        for(int i=0;i<2;i++) Assert.Empty(viewer.GetPageModel(i)!.Annotations);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        f.Dialogs.Destination=Path.Combine(f.Folder,"sublinhado.pdf");
        await f.Vm.SaveAsCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits,f.Dialogs.LastMessage);
        Assert.Equal(original,File.ReadAllBytes(f.Source));
        var inventory=JsonNode.Parse(await ReadQpdfAsync("--json","--json-key=qpdf",f.Dialogs.Destination))!["qpdf"]![1]!.AsObject();
        var marks=inventory.Select(p=>p.Value?["value"]).OfType<JsonObject>().Where(o=>(string?)o["/Subtype"]=="/Underline")
            .Select(o=>o["/QuadPoints"]!.AsArray().Select(n=>(double)n!).ToArray()).ToArray();
        Assert.Equal(2,marks.Length);
        var diagonal=marks.Single(q=>Math.Abs(q[3]-q[1])>3);
        Assert.Equal(.75,(diagonal[3]-diagonal[1])/(diagonal[2]-diagonal[0]),3);
        Assert.Equal(.75,(diagonal[7]-diagonal[5])/(diagonal[6]-diagonal[4]),3);
    });
}
