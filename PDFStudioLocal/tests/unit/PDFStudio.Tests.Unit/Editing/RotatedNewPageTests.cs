using PDFStudio.Core.Editing;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Analysis;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.Unit.Editing;

public sealed class RotatedNewPageTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void SavedRevisionCanRotateDuplicateDeleteAndReorder(bool blank)
    {
        var folder = Directory.CreateTempSubdirectory("rotated-new-page-").FullName;
        var target = Path.Combine(folder, "revision.pdf");
        var source = AnalysisTestSupport.CorpusPath("sample-02-texto-3paginas.pdf");
        var transaction = new DocumentSaveTransaction(Path.Combine(folder, "journal"));
        transaction.Save(source, target, [], null,
            [new ScannedEditPatch(0, [], [new SearchableTextLine(30, 30, 150, 12, "SAVED_MARKER")])]);
        var pages = new PageSequence(3);
        pages.ApplyRotate([1], 1);
        var newPage = blank ? pages.ApplyInsertBlank(1) : pages.ApplyDuplicate(1);
        if (blank) pages.ApplyRotate([newPage], 1);
        pages.ApplyDelete([1]);
        pages.ApplyMove(newPage, 2);
        transaction.Save(target, target, [], pages, []);
        using var pdf = PdfDocument.Open(target);
        Assert.Equal(3, pdf.NumberOfPages);
        Assert.Contains("Pagina 2", pdf.GetPage(1).Text);
        Assert.Contains("Pagina 3", pdf.GetPage(2).Text);
        if (blank) Assert.Empty(pdf.GetPage(3).Text);
        else Assert.Contains("SAVED_MARKER", pdf.GetPage(3).Text);
        var tree = IncrementalPatchWriter.ReadPageTree(target);
        Assert.Equal(90, tree.PageAt(2).Rotate);
        Assert.Null(tree.PageAt(0).Rotate);
        using var rendered = new PdfiumDocumentService().Open(target);
        using var bitmap = rendered.RenderPage(2, .5);
        Assert.True(bitmap.Width > bitmap.Height);
        var qpdf = new QpdfTool();
        Assert.True(qpdf.IsAvailable);
        Assert.Equal(3, qpdf.PageCount(target));
    }
}
