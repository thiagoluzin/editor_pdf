using System.IO;
using System.Linq;
using DocumentFormat.OpenXml.Packaging;
using D = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;
using PDFStudio.Layout;
using PDFStudio.Office;
using PDFStudio.Tests.Unit.Layout;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;
using Xunit;

namespace PDFStudio.Tests.Unit.Office;

/// <summary>
/// Colere a S23: PDF (layout lido em S21) vira PPTX, em modo editavel e
/// fidelidade. Os testes leem o pacote de volta com o Open XML SDK para conferir
/// o numero de slides, o texto editavel, o fundo de fidelidade, a proporcao e a
/// tabela — em vez de acreditar no proprio exportador.
/// </summary>
public sealed class S23PowerPointExporterTests
{
    [Fact]
    public void DezPaginas_DezSlides()
    {
        var pages = Enumerable.Range(0, 10)
            .Select(i => (IReadOnlyList<SyntheticPdf.TextLine>)
                [new SyntheticPdf.TextLine(60, 700, $"Pagina {i + 1} de dez")])
            .ToList();
        var doc = S21.Build(SyntheticPdf.BuildText(pages));
        Assert.Equal(10, doc.Pages.Count);

        var outPath = TempPptx();
        var result = new PowerPointExporter().Export(doc, outPath);

        Assert.True(result.Success);
        Assert.Equal(10, result.SlideCount);

        using var p = PresentationDocument.Open(outPath, false);
        var slideIds = p.PresentationPart!.Presentation.SlideIdList!.Elements<P.SlideId>().Count();
        Assert.Equal(10, slideIds);
    }

    [Fact]
    public void ModoEditavel_TextoSelecionavel()
    {
        var doc = S21.Build(S21.HeadingAndBody());
        var outPath = TempPptx();
        var result = new PowerPointExporter().Export(
            doc, outPath, new PowerPointExportOptions { Mode = ExportMode.Editable });

        Assert.True(result.Success);

        using var p = PresentationDocument.Open(outPath, false);
        var slide = FirstSlide(p);
        var texts = slide.Descendants<D.Text>().Select(t => t.Text ?? string.Empty).ToList();

        Assert.Contains(texts, t => t.Contains("Titulo do documento"));
        Assert.Contains(texts, t => t.Contains(S21.CorpoCheio));
    }

    [Fact]
    public void ModoFidelidade_ComFonte_UsaFundo()
    {
        var doc = S21.Build(S21.HeadingAndBody());
        var png = SyntheticPdf.MakeSolidPng(64, 64, new SKColor(255, 0, 0));
        var outPath = TempPptx();

        var result = new PowerPointExporter(new FakePageImageSource(png)).Export(
            doc, outPath, new PowerPointExportOptions { Mode = ExportMode.Fidelity });

        Assert.True(result.Success);
        Assert.DoesNotContain(result.Warnings, w => w.Contains("Fidelidade"));

        using var p = PresentationDocument.Open(outPath, false);
        var slide = FirstSlide(p);
        var background = slide.CommonSlideData?.Background;
        Assert.NotNull(background);
        Assert.NotNull(background!.Descendants<D.Blip>().FirstOrDefault());
    }

    [Fact]
    public void ModoFidelidade_SemFonte_AvisaERetornaTexto()
    {
        var doc = S21.Build(S21.HeadingAndBody());
        var outPath = TempPptx();

        var result = new PowerPointExporter().Export(
            doc, outPath, new PowerPointExportOptions { Mode = ExportMode.Fidelity });

        Assert.True(result.Success);
        Assert.Contains(result.Warnings, w => w.Contains("Fidelidade"));

        using var p = PresentationDocument.Open(outPath, false);
        var slide = FirstSlide(p);
        Assert.NotEmpty(slide.Descendants<D.Text>());
        Assert.Null(slide.CommonSlideData?.Background);
    }

    [Fact]
    public void PaginaDeitada_Slide16x9()
    {
        var doc = S21.Build(SyntheticPdf.BuildText(
            [new SyntheticPdf.TextLine(60, 400, "paisagem")], width: 842, height: 595));
        var outPath = TempPptx();
        new PowerPointExporter().Export(doc, outPath);

        using var p = PresentationDocument.Open(outPath, false);
        var size = p.PresentationPart!.Presentation.SlideSize!;
        Assert.Equal(12192000L, size.Cx!.Value);
    }

    [Fact]
    public void PaginaEmPe_Slide4x3()
    {
        var doc = S21.Build(SyntheticPdf.BuildText(
            [new SyntheticPdf.TextLine(60, 700, "retrato")]));
        var outPath = TempPptx();
        new PowerPointExporter().Export(doc, outPath);

        using var p = PresentationDocument.Open(outPath, false);
        var size = p.PresentationPart!.Presentation.SlideSize!;
        Assert.Equal(9144000L, size.Cx!.Value);
    }

    [Fact]
    public void Tabela_ViraGraphicFrameComTabela()
    {
        var doc = S21.Build(S21.SimpleTable());
        var outPath = TempPptx();
        var result = new PowerPointExporter().Export(doc, outPath);

        Assert.True(result.Success);

        using var p = PresentationDocument.Open(outPath, false);
        var slide = FirstSlide(p);
        var frame = slide.Descendants<P.GraphicFrame>().FirstOrDefault();
        Assert.NotNull(frame);
        Assert.NotNull(frame!.Graphic?.GraphicData);
        Assert.EndsWith("/table", frame.Graphic.GraphicData!.Uri!.ToString());
    }

    // --- apoio ---------------------------------------------------------------

    private static P.Slide FirstSlide(PresentationDocument doc)
    {
        var presPart = doc.PresentationPart!;
        var firstId = presPart.Presentation.SlideIdList!.Elements<P.SlideId>().First();
        var slidePart = (SlidePart)presPart.GetPartById(firstId.RelationshipId!);
        return slidePart.Slide!;
    }

    private static string TempPptx() => Path.Combine(Path.GetTempPath(), $"s23-{Guid.NewGuid():N}.pptx");

    private sealed class FakePageImageSource : IPageImageSource
    {
        private readonly byte[] _png;

        public FakePageImageSource(byte[] png) => _png = png;

        public bool TryGetPageImage(int pageIndex, out LayoutPageImage image)
        {
            image = new LayoutPageImage(_png, 595, 842);
            return true;
        }
    }
}
