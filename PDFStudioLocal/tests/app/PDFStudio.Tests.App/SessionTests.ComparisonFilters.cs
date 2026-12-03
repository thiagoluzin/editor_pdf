using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using PDFStudio.App;
using PDFStudio.Core.Compare;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task ComparisonFiltersFindChangedCommentsAndFieldsEvenWithIdenticalPrintedAppearances() => Sta(async () =>
    {
        using var f=new Fixture();
        static byte[] B(string s)=>Encoding.ASCII.GetBytes(s);
        byte[] Make(bool edit)
        {
            string art="0 0 1 rg 2 2 12 8 re f";
            return SyntheticPdf.Write([
                (1,B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R 7 0 R] >> >>")),
                (2,B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
                (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 150] /Annots [4 0 R 6 0 R 7 0 R] /Resources << >> >>")),
                (4,B($"<< /Type /Annot /Subtype /Stamp /Rect [20 80 50 110] /T (Ana) /Contents ({(edit?"resolvido":"pendente")}) /AP << /N 5 0 R >> >>")),
                (5,B($"<< /Type /XObject /Subtype /Form /BBox [0 0 30 30] /Resources << >> /Length {art.Length} >>\nstream\n{art}\nendstream")),
                (6,B($"<< /Type /Annot /Subtype /Widget /FT /Tx /T (Cliente) /V ({(edit?"Silva":"Costa")}) /Rect [70 80 100 110] /AP << /N 5 0 R >> /P 3 0 R >>")),
                (7,B($"<< /Type /Annot /Subtype /Widget /FT /Tx /T (Senha) /Ff 8192 /V ({(edit?"privadoNovo":"privadoAntigo")}) /Rect [120 80 150 110] /AP << /N 5 0 R >> /P 3 0 R >>"))]);
        }
        File.WriteAllBytes(f.Source,Make(false)); File.WriteAllBytes(f.Other,Make(true));
        var service=new PDFStudio.Rendering.PdfiumDocumentService();
        using (var before=service.Open(f.Source)) using (var after=service.Open(f.Other))
        using (var a=before.RenderPage(0,2)) using (var b=after.RenderPage(0,2))
            Assert.True(a.GetPixelSpan().SequenceEqual(b.GetPixelSpan()));
        await f.Open();
        DocumentCompareReport? report=null;
        f.Vm.ComparisonReady+=(_,_,_,r)=>report=r;
        await f.Vm.CompareAgainstPathAsync(f.Other,null);
        Assert.NotNull(report);
        Assert.Equal(1,report.ChangedPageCount);
        Assert.Equal(3,report.Pages[0].AddedNotes.Count);
        Assert.Contains("resolvido",report.Summary);
        Assert.DoesNotContain("privado",report.Summary);
        var window=new ComparisonWindow(f.Source,f.Source,f.Other,report){ Left=-16000,ShowInTaskbar=false };
        try
        {
            window.Show();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12));
            while(window.CurrentImage.Source==null) await Task.Delay(15,timeout.Token);
            Assert.Contains("Costa",window.Details.Text); Assert.Contains("Silva",window.Details.Text);
            Assert.Contains("pendente",window.Details.Text); Assert.Contains("resolvido",window.Details.Text);
            int[] Left()
            {
                var image=(BitmapSource)window.CurrentImage.Source;
                var pixels=new int[image.PixelWidth*image.PixelHeight]; image.CopyPixels(pixels,image.PixelWidth*4,0); return pixels;
            }
            var visible=Left();
            window.AnnotationChanges.IsChecked=false;
            window.AnnotationChanges.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Assert.DoesNotContain("pendente",window.Details.Text); Assert.DoesNotContain("Costa",window.Details.Text);
            Assert.False(visible.SequenceEqual(Left()));
            var output=Path.Combine(f.Folder,"campos.txt");
            await window.SaveReportAsync(output);
            var reportText=File.ReadAllText(output);
            Assert.Contains("Valor de senha protegido",reportText);
            Assert.Contains("Silva",reportText); Assert.Contains("resolvido",reportText);
            Assert.DoesNotContain("privado",reportText);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public Task ComparisonFiltersShowOnlyTheSelectedChangesOnBothPagesAndKeepTheFullReport(int angle) => Sta(async () =>
    {
        using var f=new Fixture();
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        static byte[] Stream(string dictionary,string operators) =>
            B($"<< {dictionary} /Length {operators.Length} >>\nstream\n{operators}\nendstream");
        byte[] Make(bool edit)
        {
            string color=edit ? "0 0 1" : "1 0 0";
            string text=$"BT /F 12 Tf 35 180 Td ({(edit?"novo":"antigo")}) Tj ET";
            string mixed=$"{color} rg BT /F {(edit?15:11)} Tf 140 180 Td ({(edit?"Final":"Previa")}) Tj ET";
            string format=$"{color} rg BT /F {(edit?14:12)} Tf 35 144 Td (mesma) Tj ET";
            string moved=$"0 0 0 rg BT /F 10 Tf {(edit?174:130)} 133 Td (Mover) Tj ET";
            const string duplicate="0 0 0 rg BT /F 12 Tf 140 45 Td (antigo) Tj ET";
            string footer=$"/Artifact BMC 0 0 0 rg BT /F 12 Tf 35 38 Td ({(edit?"Dois":"Um")}) Tj ET EMC";
            return SyntheticPdf.Write([
                (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
                (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
                (3,B($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 260 240] /CropBox [10 20 250 220] /Rotate {angle} /Resources << /Font << /F 5 0 R >> /XObject << /Nested 7 0 R >> >> /Contents 4 0 R /Annots [9 0 R] >>")),
                (4,Stream("",$"{text}\n{mixed}\n{format}\n{moved}\n{duplicate}\nq 1 0 0 1 32 103 cm /Nested Do Q\n{color} rg 32 68 42 15 re f\n{footer}")),
                (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
                (6,Stream("/Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /ASCIIHexDecode",edit?"0000ff>":"ff0000>")),
                (7,Stream("/Type /XObject /Subtype /Form /BBox [0 0 42 15] /Resources << /XObject << /Im 6 0 R >> >>","42 0 0 15 0 0 cm /Im Do")),
                (8,Stream("/Type /XObject /Subtype /Form /BBox [0 0 30 20] /Resources << >>",$"{color} rg 0 0 30 20 re f")),
                (9,B("<< /Type /Annot /Subtype /Stamp /Rect [150 65 180 85] /F 4 /AP << /N 8 0 R >> >>"))]);
        }
        var source=Make(false); var other=Make(true);
        File.WriteAllBytes(f.Source,source); File.WriteAllBytes(f.Other,other);
        await f.Open();
        var page=f.Vm.Viewer!.GetPageModel(0)!;
        Assert.True(page.DisplayToPage.TryInvert(out var display));
        DocumentCompareReport? report=null;
        f.Vm.ComparisonReady += (_,_,_,r) => report=r;
        await f.Vm.CompareAgainstPathAsync(f.Other,null);
        Assert.NotNull(report);
        var window=new ComparisonWindow(f.Source,f.Source,f.Other,report) { Left=-16000,ShowInTaskbar=false };
        try
        {
            window.Show();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (!window.Page.IsEnabled || window.CurrentImage.Source==null)
            {
                if (window.Page.IsEnabled && !string.IsNullOrWhiteSpace(window.Details.Text)) Assert.Fail(window.Details.Text);
                await Task.Delay(15,timeout.Token);
            }
            var filters=new[]{window.TextChanges,window.StyleChanges,window.ImageChanges,window.AnnotationChanges,window.GraphicChanges};
            void Toggle(CheckBox control,bool enabled)
            {
                control.IsChecked=enabled;
                control.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            }
            int[] Pixels(Image control)
            {
                var bmp=Assert.IsAssignableFrom<BitmapSource>(control.Source);
                var result=new int[bmp.PixelWidth*bmp.PixelHeight];
                bmp.CopyPixels(result,bmp.PixelWidth*4,0);
                return result;
            }
            foreach (var filter in filters) filter.IsChecked=false;
            Toggle(filters[0],false);
            var plainLeft=Pixels(window.CurrentImage); var plainRight=Pixels(window.OtherImage);
            Assert.DoesNotContain("antigo",window.Details.Text);
            var areas=new[]{(32,177,88,194),(31,141,90,160),(32,103,74,118),(150,65,180,85),(32,68,74,83),(32,36,83,50),
                (139,178,192,197),(128,131,166,146),(173,131,210,146),(138,44,182,59)};
            for (int k=0;k<filters.Length;k++)
            {
                Toggle(filters[k],true);
                var bitmap=(BitmapSource)window.CurrentImage.Source;
                void CheckRegions(int[] original,int[] marked)
                {
                    for (int j=0;j<areas.Length;j++)
                    {
                        var (x,y,r,t)=areas[j];
                        var a=display.Transform(x,y); var b=display.Transform(r,t);
                        int changed=0;
                        for(int py=(int)((page.HeightPt-Math.Max(a.Y,b.Y))*2);py<(int)((page.HeightPt-Math.Min(a.Y,b.Y))*2);py++)
                            for(int px=(int)(Math.Min(a.X,b.X)*2);px<(int)(Math.Max(a.X,b.X)*2);px++)
                                if(original[py*bitmap.PixelWidth+px]!=marked[py*bitmap.PixelWidth+px]) changed++;
                        bool expected=j switch { 5=>k==4,6=>k is 0 or 1,7 or 8=>k==1,9=>false,_=>j==k };
                        Assert.True((changed>0)==expected,$"Filtro {k}, região {j}, {changed} pixels. {window.Details.Text}");
                    }
                }
                CheckRegions(plainLeft,Pixels(window.CurrentImage));
                CheckRegions(plainRight,Pixels(window.OtherImage));
                Assert.Equal(k==0,window.Details.Text.Contains("antigo"));
                Assert.Equal(k==4,window.Details.Text.Contains("Dois"));
                Assert.Equal(k is 0 or 1,window.Details.Text.Contains("Previa"));
                Toggle(filters[k],false);
            }
            var path=Path.Combine(f.Folder,"comparacao.txt");
            await window.SaveReportAsync(path);
            Assert.Contains("antigo",File.ReadAllText(path));
            Assert.Contains("Dois",File.ReadAllText(path));
            foreach (var filter in filters) Assert.Contains((string)filter.Content,File.ReadAllText(path));
            Assert.Equal(source,File.ReadAllBytes(f.Source)); Assert.Equal(other,File.ReadAllBytes(f.Other));
        }
        finally { window.Close(); }
    });
}
