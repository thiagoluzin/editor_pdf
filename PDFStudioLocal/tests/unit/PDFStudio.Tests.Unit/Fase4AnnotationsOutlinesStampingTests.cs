using System.IO;
using System.Text;
using PDFStudio.Core.Annotations;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.Core.Outlines;
using PDFStudio.Core.PageStamping;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Analysis;

namespace PDFStudio.Tests.Unit;

public sealed class Fase4AnnotationsOutlinesStampingTests
{
    [Fact]
    public void PdfAnnotationEngine_AndCommands_SupportFullCreateAndUndoRedoCycle()
    {
        var page = MakePage(0);
        var stack = new CommandStack();

        var highlight = PdfAnnotationEngine.CreateHighlight(0, new ModelBounds(50, 700, 180, 16), note: "Importante");
        var underline = PdfAnnotationEngine.CreateUnderline(0, new ModelBounds(50, 680, 150, 14));
        var strikeOut = PdfAnnotationEngine.CreateStrikeOut(0, new ModelBounds(50, 660, 140, 14));
        var sticky = PdfAnnotationEngine.CreateStickyNote(0, 420, 720, "Conferir cláusula 3");
        var stamp = PdfAnnotationEngine.CreateStamp(0, new ModelBounds(380, 750, 140, 36), "aprovado");
        var rect = PdfAnnotationEngine.CreateRectangle(0, new ModelBounds(45, 500, 200, 80));
        var ink = PdfAnnotationEngine.CreateInk(0, [new ModelPoint(60, 400), new ModelPoint(120, 420), new ModelPoint(180, 405)]);

        stack.Push(new AddAnnotationCommand(page, highlight));
        stack.Push(new AddAnnotationCommand(page, stamp));
        Assert.Equal(2, page.Annotations.Count);
        Assert.Equal("APROVADO", stamp.Text);

        stack.Undo();
        Assert.Single(page.Annotations);
        stack.Redo();
        Assert.Equal(2, page.Annotations.Count);

        stack.Push(new RemoveAnnotationCommand(page, highlight));
        Assert.Single(page.Annotations);
        stack.Undo();
        Assert.Equal(2, page.Annotations.Count);

        var hlDict = PdfAnnotationEngine.BuildAnnotationDictionary(highlight);
        var stDict = PdfAnnotationEngine.BuildAnnotationDictionary(stamp);
        var inkDict = PdfAnnotationEngine.BuildAnnotationDictionary(ink);
        Assert.NotNull(hlDict);
        Assert.Contains("/Subtype /Highlight", hlDict);
        Assert.Contains("/QuadPoints", hlDict);
        Assert.Contains("/Subtype /Stamp", stDict);
        Assert.Contains("/Subtype /Ink", inkDict);
        Assert.Contains("/InkList", inkDict);

        var streamBytes = PdfAnnotationEngine.BuildOverlayContentStream(
            [highlight, underline, strikeOut, sticky, stamp, rect, ink],
            "PSF1",
            "PSGS1",
            "PSGS2");
        var streamText = Encoding.Latin1.GetString(streamBytes);
        Assert.Contains("/PSGS1 gs", streamText);
        Assert.Contains("(APROVADO) Tj", streamText);
        Assert.Contains(" re B", streamText);
    }

    [Fact]
    public void PageStampingEngine_ExpandsMacrosBuildsBatesWatermarkAndComputesCropBox()
    {
        var pages = new[] { MakePage(0), MakePage(1) };

        var hfItems = PageStampingEngine.BuildHeaderFooterItems(
            pages,
            new HeaderFooterOptions(
                HeaderLeft: "Contrato",
                HeaderCenter: null,
                HeaderRight: "{date}",
                FooterLeft: null,
                FooterCenter: "Pág. {page} de {total}",
                FooterRight: null),
            new DateTime(2026, 11, 18));

        Assert.Equal(6, hfItems.Count);
        Assert.Contains(hfItems, i => i.Item.Text == "Contrato" && i.Page.PageIndex == 0);
        Assert.Contains(hfItems, i => i.Item.Text == "18/11/2026");
        Assert.Contains(hfItems, i => i.Item.Text == "Pág. 2 de 2" && i.Page.PageIndex == 1);

        var wmItems = PageStampingEngine.BuildWatermarkItems(pages, new WatermarkOptions("CONFIDENCIAL", RotationDegrees: 45));
        Assert.Equal(2, wmItems.Count);
        Assert.All(wmItems, x => Assert.Equal(PdfAnnotationKind.Watermark, x.Item.Kind));
        Assert.Contains("45", wmItems[0].Item.RotationDegrees.ToString());

        var batesItems = PageStampingEngine.BuildBatesItems(pages, new BatesOptions(Prefix: "JUR-", StartNumber: 41, Digits: 6));
        Assert.Equal(2, batesItems.Count);
        Assert.Equal("JUR-000041", batesItems[0].Item.Text);
        Assert.Equal("JUR-000042", batesItems[1].Item.Text);

        var stack = new CommandStack();
        stack.Push(new AddAnnotationBatchCommand(batesItems, "Bates Lote"));
        Assert.Single(pages[0].Annotations);
        Assert.Single(pages[1].Annotations);
        stack.Undo();
        Assert.Empty(pages[0].Annotations);
        Assert.Empty(pages[1].Annotations);

        var cropped = PageStampingEngine.ComputeCropBox(pages[0], new CropMarginsOptions(30, 40, 30, 40));
        Assert.Equal(30, cropped.Left);
        Assert.Equal(40, cropped.Bottom);
        Assert.Equal(535, cropped.Width);
        Assert.Equal(762, cropped.Height);

        Assert.Throws<ArgumentException>(() =>
            PageStampingEngine.ComputeCropBox(pages[0], new CropMarginsOptions(300, 40, 300, 40)));
    }

    [Fact]
    public void IncrementalPatchWriter_PersistsAnnotationsWatermarkOutlinesAndCropBox()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"pdfstudio-f4u-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var src = AnalysisTestSupport.CorpusPath("sample-01-texto-1pagina.pdf");
            var dst = Path.Combine(tempDir, "annotated-outlines-cropped.pdf");
            File.Copy(src, dst, overwrite: true);

            var page = MakePage(0);
            page.Annotations.Add(PdfAnnotationEngine.CreateHighlight(0, new ModelBounds(60, 680, 200, 18), note: "Revisado"));
            page.Annotations.Add(PdfAnnotationEngine.CreateStamp(0, new ModelBounds(360, 740, 140, 36), "APROVADO"));
            page.Annotations.AddRange(PageStampingEngine.BuildWatermarkItems([page], new WatermarkOptions("RASCUNHO")).Select(x => x.Item));

            var bookmarks = new List<PdfBookmarkNode>
            {
                new() { Title = "Capítulo Inicial", PageIndex = 0, Level = 1 },
                new() { Title = "Seção Revisada", PageIndex = 0, Level = 1 },
            };

            var writer = new IncrementalPatchWriter();
            writer.ApplyPageOverlaysAndOutlines(
                dst, dst, [page], bookmarks, writeOutlines: true, permitirPerdaDeAssinatura: true);

            var seq = new PageSequence(1);
            var cropCmd = new CropPageCommand(seq, [seq.Visible[0].Id], new ModelBounds(24, 24, 540, 790));
            cropCmd.Execute();
            writer.Apply(dst, dst, [], seq, permitirPerdaDeAssinatura: true);

            var roundtripBookmarks = PdfOutlineEngine.ReadBookmarks(dst);
            Assert.Equal(2, roundtripBookmarks.Count);
            Assert.Equal("Capítulo Inicial", roundtripBookmarks[0].Title);
            Assert.Equal("Seção Revisada", roundtripBookmarks[1].Title);
            Assert.Equal(0, roundtripBookmarks[0].PageIndex);

            var pdfText = Encoding.Latin1.GetString(File.ReadAllBytes(dst));
            Assert.Contains("/Subtype /Highlight", pdfText);
            Assert.Contains("/Subtype /Stamp", pdfText);
            Assert.Contains("/CropBox [24 24 564 814]", pdfText);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static PageModel MakePage(int pageIndex) => new()
    {
        PageIndex = pageIndex,
        WidthPt = 595,
        HeightPt = 842,
        MediaBox = new ModelBounds(0, 0, 595, 842),
        CropBox = new ModelBounds(0, 0, 595, 842),
    };
}
