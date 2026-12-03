using System.Text;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.Analysis;
using PDFStudio.App;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task OutputInspectorReadsPendingTextOverlappingInkAndRotatedImageResolution() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        static byte[] Stream(string content, string properties = "") =>
            B($"<< /Length {content.Length} {properties} >>\nstream\n{content}\nendstream");
        string firstPage = "0 1 0 0 k 0 0 1 0 K q 1 0 0 0 K Q 2 w 35 90 145 30 re B " +
            "BT /F 16 Tf 1 0 0 rg 40 98 Td (Folheto) Tj ET";
        string secondPage = "q 18 0 0 6 70 80 cm /Im Do Q " +
            "0 1 0 0 k 110 60 60 60 re 125 75 30 30 re f*";
        const string resources = "/Resources << /Font << /F 5 0 R >> /XObject << /Im 6 0 R >> >>";
        var original = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B($"<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /CropBox [10 20 210 160] /MediaBox [0 0 240 180] {resources} >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Contents 7 0 R >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /Rotate 90 /Contents 8 0 R >>")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Times-BoldItalic >>")),
            (6,Stream(string.Concat(Enumerable.Repeat("0080FF",24*12))+">",
                "/Type /XObject /Subtype /Image /Width 24 /Height 12 /BitsPerComponent 8 /ColorSpace /DeviceRGB /Filter /ASCIIHexDecode")),
            (7,Stream(firstPage)), (8,Stream(secondPage))]);
        File.WriteAllBytes(f.Source,original);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.SetZoom(1,rebuildNow:true);
        viewer.IsEditMode = true;
        var first = viewer.GetPageModel(0)!;
        var word = Assert.Single(first.TextObjects);
        Assert.NotNull(viewer.BeginInlineEdit(0,word.BoundingBox.CenterX,first.HeightPt-word.BoundingBox.CenterY));
        viewer.TextDraft!.Text = "Revisado";

        bool inspected = false;
        await f.Vm.WithCurrentRevisionAsync("Prévia de saída",async (path,_) =>
        {
            var w = new OutputPreviewWindow(path,1) { Left = -16000, ShowInTaskbar = false };
            try
            {
                w.Show();
                await w.CurrentWork;
                w.InspectObjects.IsChecked = true;
                await w.CurrentWork;
                void Pick(double nx,double ny)
                {
                    w.UpdateLayout();
                    w.InspectPoint(new Point(nx*w.Proof.ActualWidth,ny*w.Proof.ActualHeight));
                }
                Pick((54d-10)/200,(160d-103)/140);
                Assert.Equal(2,w.ObjectsAtPoint.Items.Count);
                Assert.Contains("Revisado",w.ObjectInfo.Text);
                Assert.Contains("Times-BoldItalic",w.ObjectInfo.Text);
                Assert.Contains("16 pt",w.ObjectInfo.Text);
                Assert.Contains("1 0 0 rg",w.ObjectInfo.Text);
                Assert.Equal(Visibility.Visible,w.ObjectFrame.Visibility);
                Assert.True(w.ObjectFrame.Width > 2);
                w.ObjectsAtPoint.SelectedIndex = 1;
                Assert.Contains("0 1 0 0 k",w.ObjectInfo.Text);
                Assert.Contains("0 0 1 0 K",w.ObjectInfo.Text);
                Assert.Contains("2 pt",w.ObjectInfo.Text);
                Assert.Contains("Total CMYK",w.Reading.Text);

                w.Next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await w.CurrentWork;
                Assert.Empty(w.ObjectsAtPoint.Items);
                Pick((83d-20)/140,(79d-10)/200);
                Assert.Single(w.ObjectsAtPoint.Items.Cast<object>());
                Assert.Contains("24 × 12 px",w.ObjectInfo.Text);
                Assert.Contains("96 × 144 ppi",w.ObjectInfo.Text);
                Assert.Contains("DeviceRGB",w.ObjectInfo.Text);
                Assert.Contains("8 bits",w.ObjectInfo.Text);
                Assert.Contains("ASCIIHexDecode",w.ObjectInfo.Text);
                Pick((90d-20)/140,(140d-10)/200);
                Assert.Empty(w.ObjectsAtPoint.Items);
                Assert.Contains("Nenhum objeto",w.ObjectInfo.Text);
                Assert.Equal(Visibility.Collapsed,w.ObjectFrame.Visibility);
                Pick((90d-20)/140,(113d-10)/200);
                Assert.Single(w.ObjectsAtPoint.Items.Cast<object>());
                Assert.Contains("Preenchimento",w.ObjectInfo.Text);
                w.InspectObjects.IsChecked = false;
                Assert.Equal(Visibility.Collapsed,w.ObjectFrame.Visibility);
                Assert.Equal(Visibility.Collapsed,w.Inspector.Visibility);
                inspected = true;
            }
            finally { w.Close(); }
        });
        Assert.True(inspected,$"{f.Dialogs.LastMessage} | {f.Vm.StatusText} | {viewer.EditMessage}");
        Assert.Equal(original,File.ReadAllBytes(f.Source));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var saved = Assert.Single(new PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects);
        Assert.Equal("Revisado",saved.CurrentText);
        Assert.Equal(word.OriginalBaselineStart,saved.OriginalBaselineStart);
        Assert.Equal(word.Font!.BaseFont,saved.Font!.BaseFont);
        Assert.Equal(word.FontSize,saved.FontSize);
    });

    [Theory]
    [InlineData("fundo",0,true)]
    [InlineData("fundo",90,true)]
    [InlineData("borda",0,false)]
    [InlineData("frente",0,false)]
    [InlineData("vizinho",0,false)]
    [InlineData("vazado",0,false)]
    [InlineData("imagem na linha",0,false)]
    [InlineData("imagem retirada",0,true)]
    public Task LongerTextUsesOnlyTheFreeInteriorOfItsPrintedBackground(string scenario,int rotation,bool fits) => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        string background = scenario switch
        {
            "borda" => "25 35 49 60 re B",
            "vazado" => "25 35 150 60 re 73 42 30 48 re f*",
            _ => "25 35 150 60 re B"
        };
        const string text = "BT /F 16 Tf 40 62 Td (Sol) Tj ET";
        string paint = scenario == "frente" ? text + " " + background : background + " " + text;
        if (scenario == "vizinho") paint += " BT /F 16 Tf 78 62 Td (Lua) Tj ET";
        if (scenario.StartsWith("imagem")) paint += $" q 12 0 0 20 78 {(scenario == "imagem retirada" ? 55 : 100)} cm /Im Do Q";
        File.WriteAllBytes(f.Source,SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 210 140] /Rotate {rotation} /Resources << /Font << /F 4 0 R >> /XObject << /Im 6 0 R >> >> /Contents 5 0 R >>")),
            (4,B("<< /Type /Font /Subtype /Type1 /BaseFont /Times-BoldItalic >>")),
            (5,B($"<< /Length {paint.Length} >>\nstream\n{paint}\nendstream")),
            (6,B("<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /ASCIIHexDecode /Length 3 >>\nstream\n00>\nendstream"))]));
        await f.Open();
        var v = f.Vm.Viewer!;
        v.SetZoom(1,rebuildNow:true);
        v.IsEditMode = true;
        var page = v.GetPageModel(0)!;
        if (scenario.StartsWith("imagem"))
            v.Stack!.Push(new MoveImageCommand(Assert.Single(page.ImageObjects),0,scenario == "imagem retirada" ? 45 : -45));
        var word = page.TextObjects.Single(t => t.CurrentText == "Sol");
        Assert.NotNull(v.BeginInlineEdit(0,word.BoundingBox.CenterX,page.HeightPt-word.BoundingBox.CenterY));
        v.TextDraft!.Text = "Sol de abril";
        Assert.Equal(fits,v.CommitPendingText());
        if (!fits)
        {
            Assert.Equal("Sol de abril",v.TextDraft!.Text);
            Assert.Equal("Sol",word.CurrentText);
            return;
        }
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var reopened = new PdfAnalyzer().Analyze(f.Source).Pages[0];
        if (scenario == "imagem retirada") Assert.Equal(100,Assert.Single(reopened.ImageObjects).BoundingBox.Bottom,2);
        var result = Assert.Single(reopened.TextObjects);
        Assert.Equal("Sol de abril",result.CurrentText);
        Assert.Equal(word.OriginalBaselineStart,result.OriginalBaselineStart);
        Assert.Equal(word.Font!.BaseFont,result.Font!.BaseFont);
        Assert.Equal(word.FontSize,result.FontSize);
    });
}
