using System.Buffers.Binary;
using System.Text;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.ScannedEdit;
using SkiaSharp;

namespace PDFStudio.Tests.Unit;

public sealed class Fase3TypographyAndScanTests
{
    [Fact]
    public void ParagraphClusterer_GroupsAdjacentLinesIntoParagraphs_AndFindsNextLine()
    {
        var l1 = Line("t1", "Primeira linha do parágrafo", left: 50, bottom: 700, right: 320, top: 714, fontSize: 12);
        var l2 = Line("t2", "segunda linha logo abaixo.", left: 50, bottom: 682, right: 300, top: 696, fontSize: 12);
        var l3 = Line("t3", "Outro parágrafo separado", left: 50, bottom: 620, right: 280, top: 634, fontSize: 12);

        var page = new PageModel
        {
            PageIndex = 0,
            WidthPt = 595,
            HeightPt = 842,
            MediaBox = new ModelBounds(0, 0, 595, 842),
            CropBox = new ModelBounds(0, 0, 595, 842),
            TextObjects = [l3, l1, l2], // ordem intencionalmente fora da leitura
        };

        var blocks = ParagraphClusterer.GroupPageParagraphs(page);
        Assert.Equal(2, blocks.Count);
        Assert.Equal(["t1", "t2"], blocks[0].Lines.Select(l => l.Id));
        Assert.Equal("Primeira linha do parágrafo segunda linha logo abaixo.", blocks[0].CombinedText);
        Assert.Same(l2, ParagraphClusterer.FindNextMergeableLine(page, l1));
        Assert.Null(ParagraphClusterer.FindNextMergeableLine(page, l2));
        Assert.Null(ParagraphClusterer.FindNextMergeableLine(page, l3));
    }

    [Fact]
    public void ParagraphCommands_MergeAndSplitSupportFullUndoRedo()
    {
        var l1 = Line("t1", "Olá", left: 50, bottom: 700, right: 200, top: 714, fontSize: 12);
        var l2 = Line("t2", "mundo", left: 50, bottom: 682, right: 220, top: 696, fontSize: 12);
        var page = new PageModel
        {
            PageIndex = 0,
            WidthPt = 595,
            HeightPt = 842,
            MediaBox = new ModelBounds(0, 0, 595, 842),
            CropBox = new ModelBounds(0, 0, 595, 842),
            TextObjects = [l1, l2],
        };

        var stack = new CommandStack();
        var mergeCmd = new MergeWithNextLineCommand(page, l1, l2);
        stack.Push(mergeCmd);

        Assert.Equal("Olá mundo", l1.CurrentText);
        Assert.True(l2.IsDeleted);
        Assert.Equal(string.Empty, l2.CurrentText);
        Assert.Equal(682, l1.BoundingBox.Bottom);
        Assert.Equal(220, l1.BoundingBox.Right);

        stack.Undo();
        Assert.Equal("Olá", l1.CurrentText);
        Assert.False(l2.IsDeleted);
        Assert.Equal("mundo", l2.CurrentText);
        Assert.Equal(700, l1.BoundingBox.Bottom);

        stack.Redo();
        Assert.Equal("Olá mundo", l1.CurrentText);
        Assert.True(l2.IsDeleted);

        // Testa SplitInsertedBlockCommand em bloco inserido multi-linha.
        var multiline = InsertTextCommand.NewBlock(
            pageIndex: 0,
            box: ModelBounds.FromEdges(50, 500, 260, 590),
            text: "Linha Um\nLinha Dois\nLinha Três",
            family: "Arial",
            fontSizePt: 12,
            fillColor: ModelColor.Black,
            sequence: 1);
        page.InsertedTextObjects.Add(multiline);

        var splitCmd = new SplitInsertedBlockCommand(page, multiline);
        stack.Push(splitCmd);
        Assert.Equal(3, page.InsertedTextObjects.Count);
        Assert.Equal(["Linha Um", "Linha Dois", "Linha Três"], page.InsertedTextObjects.Select(b => b.CurrentText));

        stack.Undo();
        Assert.Single(page.InsertedTextObjects);
        Assert.Same(multiline, page.InsertedTextObjects[0]);
    }

    [Fact]
    public void TrueTypeSubsetter_ReducesFontSizeSubstantially_AndRespectsNoSubsettingFlag()
    {
        var arialPath = new WindowsFontFileLocator().Locate("Arial");
        Assert.False(string.IsNullOrEmpty(arialPath), "Arial deve estar disponível no Windows para testar subsetting.");

        var originalBytes = File.ReadAllBytes(arialPath!);
        const string sampleText = "Contrato PDF 2026 çãé!";
        var subsetBytes = TrueTypeSubsetter.Subset(originalBytes, sampleText);

        Assert.True(subsetBytes.Length < originalBytes.Length / 2,
            $"Subset ({subsetBytes.Length} B) deveria ser menos da metade do original ({originalBytes.Length} B).");

        var loaded = TrueTypeFontProgram.Load(subsetBytes);
        Assert.NotNull(loaded);
        foreach (var ch in "ContratoPDF2026çaé!")
        {
            Assert.NotEqual(0, loaded!.GetGlyphId(ch));
        }

        var embedded = SimpleFontEmbedder.BuildSubset("Arial", originalBytes, sampleText);
        Assert.NotNull(embedded);
        Assert.Equal(subsetBytes.Length, embedded!.FontFile.Length);

        // Respeito ao bit 8 (NoSubsetting = 0x0100) em OS/2 fsType: devolve bytes intactos.
        var protectedBytes = PatchFsType(originalBytes, FontEmbeddingPolicy.NoSubsetting);
        var unsubsetted = TrueTypeSubsetter.Subset(protectedBytes, sampleText);
        Assert.Equal(protectedBytes, unsubsetted);
    }

    [Fact]
    public void ScannedRegionHitTester_AndClearScanOptimizer_WorkCleanly()
    {
        var ocrObj = new OCRObject
        {
            Id = "p0/o0",
            PageIndex = 0,
            Text = "Valor: R$ 100,00",
            Confidence = 0.96,
            X = 200,
            Y = 300,
            Width = 300,
            Height = 40,
            Baseline = 332,
            Quad = new OcrQuad(
                new OcrPoint(200, 300),
                new OcrPoint(500, 300),
                new OcrPoint(500, 340),
                new OcrPoint(200, 340)),
        };

        var ocrPage = new OcrPage
        {
            PageIndex = 0,
            BitmapWidth = 1000,
            BitmapHeight = 1000,
            Objects = [ocrObj],
        };

        var imageObj = new ImageObject
        {
            Id = "p0/i0",
            PageIndex = 0,
            IsInline = false,
            ResourceName = "Im0",
            XObjectObjectNumber = 10,
            WidthInSamples = 1000,
            HeightInSamples = 1000,
            BitsPerComponent = 8,
        };

        var classification = new PageClassification { PageIndex = 0, Kind = PageKind.Scanned, Confidence = 0.99 };
        var plan = ScannedEditPlanner.Plan(classification, ocrPage, [imageObj], pageRotation: 0);
        Assert.True(plan.SupportsRegionEditing, plan.Reason);

        var hit = ScannedRegionHitTester.HitTestNormalized(plan, 1000, 1000, 0.35, 0.32);
        Assert.NotNull(hit);
        Assert.Equal("p0/o0", hit!.Text.Id);

        var miss = ScannedRegionHitTester.HitTestNormalized(plan, 1000, 1000, 0.05, 0.05);
        Assert.Null(miss);

        using var scanBmp = new SKBitmap(new SKImageInfo(32, 32, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        scanBmp.Erase(new SKColor(220, 222, 224)); // ruído cinza claro de scanner
        using (var canvas = new SKCanvas(scanBmp))
        using (var paint = new SKPaint { Color = new SKColor(25, 25, 25) })
        {
            canvas.DrawRect(4, 10, 20, 4, paint);
        }

        var flate = ScannedStreamOptimizer.Encode(scanBmp, ScannedStreamFormat.FlateLossless);
        var jpeg = ScannedStreamOptimizer.Encode(scanBmp, ScannedStreamFormat.JpegCompact);
        var clearScan = ScannedStreamOptimizer.Encode(scanBmp, ScannedStreamFormat.ClearScanBinarized);

        Assert.True(flate.CanApply);
        Assert.Equal("DCTDecode", jpeg.FilterName);
        Assert.True(clearScan.CanApply);

        using var cleaned = ScannedStreamOptimizer.ApplyClearScanCleanup(scanBmp);
        var bgPixel = cleaned.GetPixel(0, 0);
        Assert.Equal(255, bgPixel.Red);
        Assert.Equal(255, bgPixel.Green);
        Assert.Equal(255, bgPixel.Blue);
    }

    private static TextObject Line(string id, string text, double left, double bottom, double right, double top, double fontSize) =>
        new()
        {
            Id = id,
            PageIndex = 0,
            OriginalText = text,
            CurrentText = text,
            BoundingBox = ModelBounds.FromEdges(left, bottom, right, top),
            Quad = ModelQuad.FromBounds(ModelBounds.FromEdges(left, bottom, right, top)),
            FontSize = fontSize,
            EditCapability = EditCapability.Native,
            Confidence = 1.0,
        };

    private static byte[] PatchFsType(byte[] fontBytes, ushort flag)
    {
        var clone = fontBytes.ToArray();
        var numTables = BinaryPrimitives.ReadUInt16BigEndian(clone.AsSpan(4, 2));
        for (var i = 0; i < numTables; i++)
        {
            var rec = 12 + (i * 16);
            var tag = Encoding.ASCII.GetString(clone, rec, 4);
            if (tag == "OS/2")
            {
                var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(clone.AsSpan(rec + 8, 4));
                var cur = BinaryPrimitives.ReadUInt16BigEndian(clone.AsSpan(offset + 8, 2));
                BinaryPrimitives.WriteUInt16BigEndian(clone.AsSpan(offset + 8, 2), (ushort)(cur | flag));
                break;
            }
        }

        return clone;
    }
}
