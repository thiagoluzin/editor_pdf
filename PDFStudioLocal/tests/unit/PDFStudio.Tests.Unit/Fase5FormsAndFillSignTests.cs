using System.IO;
using System.Text;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Forms;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Analysis;

namespace PDFStudio.Tests.Unit;

public sealed class Fase5FormsAndFillSignTests
{
    [Fact]
    public void FillingAndFlatteningSupplementarySymbolsRetainsTheVisibleGlyphsAndSearchableValue()
    {
        const string label = "𝑥 + 𝑦";
        string source = AnalysisTestSupport.CorpusPath("sample-01-texto-1pagina.pdf");
        string filled = Path.GetTempFileName(), flat = Path.GetTempFileName();
        try
        {
            var page = new PDFStudio.Analysis.PdfAnalyzer().Analyze(source).Pages[0];
            page.FormFields.Add(new PdfFormField { PageIndex = 0, Name = "Equação", TextFont = "CambriaMath",
                Kind = PdfFormFieldKind.TextField, Bounds = new ModelBounds(60, 470, 160, 36), Value = label, TextSize = 20 });
            var writer = new IncrementalPatchWriter();
            writer.ApplyPageOverlaysAndOutlines(source, filled, [page]);
            var field = Assert.Single(AcroFormEngine.ReadFields(filled));
            Assert.Equal(label, field.Value);
            new CommandStack().Push(new FlattenFormFieldsCommand([field]));
            page.FormFields.Clear();
            page.FormFields.Add(field);
            writer.ApplyPageOverlaysAndOutlines(filled, flat, [page]);
            Assert.Empty(AcroFormEngine.ReadFields(flat));
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(flat);
            Assert.Contains(label, pdf.GetPage(1).Text);
            using var original = new PDFStudio.Rendering.PdfiumDocumentService().Open(source);
            using var result = new PDFStudio.Rendering.PdfiumDocumentService().Open(flat);
            using var before = original.RenderPage(0, 1);
            using var after = result.RenderPage(0, 1);
            Assert.False(before.GetPixelSpan().SequenceEqual(after.GetPixelSpan()));
        }
        finally { File.Delete(filled); File.Delete(flat); }
    }

    [Fact]
    public void PrepareFormFields_DetectsCheckboxesBlankBoxesAndColonLabels_WithSingleStepUndo()
    {
        var page = new PageModel
        {
            PageIndex = 0,
            WidthPt = 595,
            HeightPt = 842,
            MediaBox = new ModelBounds(0, 0, 595, 842),
            CropBox = new ModelBounds(0, 0, 595, 842),
            TextObjects =
            [
                new TextObject
                {
                    Id = "p0/t1",
                    PageIndex = 0,
                    BoundingBox = new ModelBounds(50, 740, 60, 14),
                    OriginalText = "Nome Completo:",
                    CurrentText = "Nome Completo:",
                },
                new TextObject
                {
                    Id = "p0/t2",
                    PageIndex = 0,
                    BoundingBox = new ModelBounds(50, 660, 210, 14),
                    OriginalText = "CPF: ____________",
                    CurrentText = "CPF: ____________",
                },
            ],
            VectorPaths =
            [
                new VectorPath
                {
                    Id = "vp/cb1",
                    PageIndex = 0,
                    BoundingBox = new ModelBounds(50, 610, 14, 14),
                    IsStroked = true,
                },
                new VectorPath
                {
                    Id = "vp/box1",
                    PageIndex = 0,
                    BoundingBox = new ModelBounds(130, 540, 220, 22),
                    IsStroked = true,
                },
            ],
        };

        var detected = AcroFormEngine.PrepareFormFields([page]);
        Assert.Contains(detected, f => f.Kind == PdfFormFieldKind.CheckBox);
        Assert.Contains(detected, f => f.Kind == PdfFormFieldKind.TextField && f.Name.Contains("Nome_Completo"));
        Assert.Contains(detected, f => f.Kind == PdfFormFieldKind.TextField && f.Name.Contains("CPF"));

        var stack = new CommandStack();
        stack.Push(new AddFormFieldsBatchCommand(detected.Select(f => (page, f)).ToList()));
        Assert.Equal(detected.Count, page.FormFields.Count);

        stack.Undo();
        Assert.Empty(page.FormFields);
        stack.Redo();
        Assert.Equal(detected.Count, page.FormFields.Count);
    }

    [Fact]
    public void AcroFormEngine_CreatesFillsReadsAndFlattensWidgetsIncrementally()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"pdfstudio-f5u-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var src = AnalysisTestSupport.CorpusPath("sample-01-texto-1pagina.pdf");
            var pdfPath = Path.Combine(tempDir, "form-doc.pdf");
            File.Copy(src, pdfPath, overwrite: true);

            var page = new PageModel
            {
                PageIndex = 0,
                WidthPt = 595,
                HeightPt = 842,
                MediaBox = new ModelBounds(0, 0, 595, 842),
                CropBox = new ModelBounds(0, 0, 595, 842),
            };

            var textField = new PdfFormField
            {
                PageIndex = 0,
                Name = "Cliente",
                Kind = PdfFormFieldKind.TextField,
                Bounds = new ModelBounds(72, 680, 220, 22),
                Value = "Maria Oliveira",
            };
            var checkField = new PdfFormField
            {
                PageIndex = 0,
                Name = "Aceite",
                Kind = PdfFormFieldKind.CheckBox,
                Bounds = new ModelBounds(72, 640, 16, 16),
                Value = "Yes",
                IsChecked = true,
            };

            page.FormFields.Add(textField);
            page.FormFields.Add(checkField);

            var writer = new IncrementalPatchWriter();
            writer.ApplyPageOverlaysAndOutlines(pdfPath, pdfPath, [page], permitirPerdaDeAssinatura: true);

            // Lê de volta via AcroFormEngine diretamente do PDF salvo
            var loaded = AcroFormEngine.ReadFields(pdfPath);
            Assert.Equal(2, loaded.Count);
            Assert.Contains(loaded, f => f.Name == "Cliente" && f.Kind == PdfFormFieldKind.TextField && f.Value == "Maria Oliveira");
            Assert.Contains(loaded, f => f.Name == "Aceite" && f.Kind == PdfFormFieldKind.CheckBox && f.IsChecked);

            // Atualiza valor e achata (Flatten) num segundo update incremental
            var stack = new CommandStack();
            stack.Push(new UpdateFormFieldCommand(loaded[0], "João Santos", false));
            stack.Push(new FlattenFormFieldsCommand(loaded));

            var page2 = new PageModel
            {
                PageIndex = 0,
                WidthPt = 595,
                HeightPt = 842,
                MediaBox = new ModelBounds(0, 0, 595, 842),
                CropBox = new ModelBounds(0, 0, 595, 842),
            };
            page2.FormFields.AddRange(loaded);

            writer.ApplyPageOverlaysAndOutlines(pdfPath, pdfPath, [page2], permitirPerdaDeAssinatura: true);

            // Após Flatten, os widgets saíram do /AcroForm e foram gravados como conteúdo estático
            var afterFlatten = AcroFormEngine.ReadFields(pdfPath);
            Assert.Empty(afterFlatten);

            var raw = Encoding.Latin1.GetString(File.ReadAllBytes(pdfPath));
            Assert.Contains("Jo", raw);
            using var flattened = UglyToad.PdfPig.PdfDocument.Open(pdfPath);
            Assert.Contains("João Santos", flattened.GetPage(1).Text);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void FillAndSignEngine_ProducesLatin1SafeVisualMarks()
    {
        var sig = FillAndSignEngine.CreateSignatureMark(0, 100, 200, "Ana Souza");
        var chk = FillAndSignEngine.CreateCheckMark(0, 50, 300);
        var crs = FillAndSignEngine.CreateCrossMark(0, 80, 300);

        Assert.Equal(PdfAnnotationKind.Stamp, sig.Kind);
        Assert.Equal("ANA SOUZA", sig.Text);
        Assert.Equal(PdfAnnotationKind.FreehandInk, chk.Kind);
        Assert.Equal(3, chk.Points.Count);
        Assert.Equal(PdfAnnotationKind.FreehandInk, crs.Kind);
        Assert.Equal(5, crs.Points.Count);
    }
}
