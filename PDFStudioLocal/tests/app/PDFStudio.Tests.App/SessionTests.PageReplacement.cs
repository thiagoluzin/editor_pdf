using PDFStudio.Core.Forms;
using PDFStudio.Core.Merge;
using PDFStudio.Core.Outlines;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task ReplacingPageContentKeepsTheOriginalBookmarkLinkCommentAndFieldWithOneUndo() => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string value) => System.Text.Encoding.ASCII.GetBytes(value);
        byte[] Content(string text)
        {
            string draw = $"BT /F1 14 Tf 25 100 Td ({text}) Tj ET";
            return B($"<< /Length {draw.Length} >>\nstream\n{draw}\nendstream");
        }
        var source = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /Outlines 8 0 R /AcroForm << /Fields [12 0 R] >> >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 280 190] /Resources << /Font << /F1 5 0 R >> >> /Contents 6 0 R /Annots [10 0 R 11 0 R 12 0 R] >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 280 190] /Resources << /Font << /F1 5 0 R >> >> /Contents 7 0 R >>")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6,Content("PRIMEIRA ORIGINAL")), (7,Content("PAGINA VIZINHA")),
            (8,B("<< /Type /Outlines /First 9 0 R /Last 9 0 R /Count 1 >>")),
            (9,B("<< /Title (Capitulo) /Parent 8 0 R /Dest [3 0 R /Fit] >>")),
            (10,B("<< /Type /Annot /Subtype /Link /Rect [10 10 80 25] /Dest [4 0 R /Fit] >>")),
            (11,B("<< /Type /Annot /Subtype /Text /Rect [18 30 30 45] /Contents (Revisado por Ana) >>")),
            (12,B("<< /Type /Annot /Subtype /Widget /FT /Tx /T (Cliente) /V (Amelia) /Rect [140 30 210 45] /P 3 0 R >>"))]);
        File.WriteAllBytes(f.Source, source);
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Courier);
        builder.AddPage(280,190).AddText("IGNORAR ESTA", 12, new(25,100), font);
        builder.AddPage(280,190).AddText("FOLHA CORRIGIDA", 12, new(25,100), font);
        var incoming = builder.Build();
        File.WriteAllBytes(f.Other, incoming);
        await f.Open();
        await f.Vm.ReplacePagesAsync(f.Other, (_, _, _) => new PageReplacement("1", "2"));
        Assert.True(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage);
        Assert.Equal(source, File.ReadAllBytes(f.Source));
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        using var pdf = PdfDocument.Open(f.Source);
        Assert.Contains("FOLHA CORRIGIDA", pdf.GetPage(1).Text);
        Assert.DoesNotContain("PRIMEIRA ORIGINAL", pdf.GetPage(1).Text);
        Assert.Contains("PAGINA VIZINHA", pdf.GetPage(2).Text);
        var annotations = pdf.GetPage(1).GetAnnotations().ToArray();
        Assert.Contains(annotations, a => a.Type.ToString() == "Link");
        Assert.Contains(annotations, a => a.Content == "Revisado por Ana");
        var bookmark = Assert.Single(PdfOutlineEngine.ReadBookmarks(f.Source));
        Assert.Equal(0, bookmark.PageIndex);
        Assert.Equal("Capitulo", bookmark.Title);
        Assert.Equal("Amelia", Assert.Single(AcroFormEngine.ReadFields(f.Source)).Value);
        Assert.Equal(incoming, File.ReadAllBytes(f.Other));
    });
}
