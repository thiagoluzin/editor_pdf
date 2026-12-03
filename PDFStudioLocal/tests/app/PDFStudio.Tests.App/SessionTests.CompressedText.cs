using System.IO;
using System.IO.Compression;
using System.Text;
using PDFStudio.Analysis;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task EditingAndMovingTextInFilteredPageContentPreservesItsTypefaceAfterReopen(bool layered) => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string text) => Encoding.ASCII.GetBytes(text);
        var pageText = B("BT /F1 14 Tf 1 0 0 1 35 120 Tm (Texto) Tj ET");
        using var compressed = new MemoryStream();
        using (var zip = new ZLibStream(compressed, CompressionLevel.Optimal, true)) zip.Write(pageText);
        byte[] encoded = layered ? B(Convert.ToHexString(compressed.ToArray()) + ">") :
            [(byte)(pageText.Length - 1), ..pageText, 128];
        string filter = layered ? "[/ASCIIHexDecode /FlateDecode]" : "/RunLengthDecode";
        File.WriteAllBytes(f.Source, SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 320 240] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>")),
            (4,[..B($"<< /Length {encoded.Length} /Filter {filter} >>\nstream\n"),..encoded,..B("\nendstream")]),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Times-Italic >>"))]));
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.SetZoom(1, true);
        viewer.IsEditMode = true;
        viewer.SelectAdjacentObject(1);
        var source = viewer.SelectedObject!;
        Assert.Equal("Texto", source.OriginalText);
        viewer.EditSelectedTextCommand.Execute(null);
        viewer.TextDraft!.Text = "Texto final";
        Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage);
        viewer.PreviewTextMove(28, 16, pointerDrag: true);
        Assert.True(viewer.FinishTextMove(true));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        using var saved = PdfDocument.Open(f.Source);
        var page = saved.GetPage(1);
        Assert.Equal("Texto final", page.Text);
        var first = page.Letters.First();
        Assert.Contains("Times-Italic", first.FontName);
        Assert.Equal(63, first.StartBaseLine.X, 2);
        Assert.Equal(104, first.StartBaseLine.Y, 2);
        var reopened = Assert.Single(new PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects);
        Assert.Equal("Texto final", reopened.OriginalText);
        Assert.Equal(source.FontSize, reopened.FontSize);
    });
}
