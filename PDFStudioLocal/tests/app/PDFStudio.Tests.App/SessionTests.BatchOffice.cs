using System.IO;
using System.IO.Compression;
using PDFStudio.App.Services;
using PDFStudio.Batch;
using PDFStudio.Office;
using PDFStudio.Security;
using PDFStudio.Core.Redaction;
using PDFStudio.Rendering;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private sealed class TestBatchDialogs(string? folder = null) : PDFStudio.UI.Batch.IBatchFileDialog
    {
        public PDFStudio.Core.Pdf.PdfOptimizationOptions? ChooseOptimization(PDFStudio.Core.Pdf.PdfOptimizationOptions current) =>
            new FileDialogService().ChooseOptimization(current);
        public IReadOnlyList<string>? SelectPdfs() => throw new InvalidOperationException();
        public string? SelectFolder() => folder ?? throw new InvalidOperationException();
    }

    [Fact]
    public Task BatchMergeUsesDisplayedOrderAndPageRangesAndPreservesBookmarksAndFields() => Sta(async () =>
    {
        using var f = new Fixture();
        string Prepare(string source, string fileName, int index)
        {
            var document = new PDFStudio.Analysis.PdfAnalyzer().Analyze(source);
            document.Pages[index].FormFields.Add(new() { Name = "Nome", Kind = PDFStudio.DocumentModel.PdfFormFieldKind.TextField,
                PageIndex = index, Bounds = new(20, 100, 60, 18), Value = fileName });
            string path = Path.Combine(f.Folder, fileName + ".pdf");
            new PDFStudio.Core.Editing.IncrementalPatchWriter().ApplyPageOverlaysAndOutlines(source, path, document.Pages,
                [new() { Title = "Destino " + fileName, PageIndex = index }], writeOutlines: true);
            return path;
        }
        var a = Prepare(f.Source, "Primeiro", 1);
        var b = Prepare(f.Other, "Segundo", 0);
        var originalA = File.ReadAllBytes(a);
        var originalB = File.ReadAllBytes(b);
        using var vm = new PDFStudio.UI.Batch.BatchViewModel(new BatchOperationFactory(new PdfProtector()), new TestBatchDialogs());
        vm.OperacaoEscolhida = BatchCatalog.Obter(BatchOperation.Mesclar)!;
        vm.AddFiles([a, b]);
        vm.Arquivos[0].PageRange = "2";
        vm.MoveUpCommand.Execute(vm.Arquivos[1]);
        var plan = BatchPlanner.Plan([b, a], BatchOperation.Mesclar);
        await vm.RunCommand.ExecuteAsync(null);
        var merged = Assert.Single(plan.Items).OutputPath;
        Assert.True(File.Exists(merged), vm.Report);
        using var output = PdfDocument.Open(merged);
        using var first = PdfDocument.Open(b);
        using var second = PdfDocument.Open(a);
        Assert.Equal(2, output.NumberOfPages);
        Assert.Equal(first.GetPage(1).Text, output.GetPage(1).Text);
        Assert.Equal(second.GetPage(2).Text, output.GetPage(2).Text);
        var bookmarks = PDFStudio.Core.Outlines.PdfOutlineEngine.ReadBookmarks(merged);
        Assert.Contains(bookmarks, n => n.Title == "Destino Segundo" && n.Level == 2 && n.PageIndex == 0);
        Assert.Contains(bookmarks, n => n.Title == "Destino Primeiro" && n.Level == 2 && n.PageIndex == 1);
        var fields = PDFStudio.Core.Forms.AcroFormEngine.ReadFields(merged);
        Assert.Contains(fields, field => field.Name == "Nome" && field.PageIndex == 0);
        Assert.Contains(fields, field => field.Name == "Nome-1" && field.PageIndex == 1);
        Assert.Equal(originalA, File.ReadAllBytes(a));
        Assert.Equal(originalB, File.ReadAllBytes(b));

        var note = Path.Combine(f.Folder, "Resumo.txt");
        File.WriteAllText(note, "Resumo da reunião");
        var items = new[] { b, note, a }.Select(path => new PDFStudio.Core.Merge.MergeItem {
            Path = path, Kind = PDFStudio.Core.Merge.MergeItem.Classify(path) }).ToArray();
        var creator = new PDFStudio.Core.Merge.MergePipeline(new PDFStudio.Core.Editing.QpdfTool(), null, preserveStructure: true);
        var created = Path.Combine(f.Folder, "reuniao.pdf");
        var result = await creator.RunAsync(items, created, PDFStudio.Core.Merge.MergeOptions.A4);
        Assert.True(result.OutputPath == created, result.ToDisplayText());
        Assert.Equal(5, result.PageCount);
        var outline = PDFStudio.Core.Outlines.PdfOutlineEngine.ReadBookmarks(created);
        Assert.Contains(outline, n => n.Title == "Resumo" && n.PageIndex == 1 && n.Level == 1);
        Assert.Contains(outline, n => n.Title == "Destino Primeiro" && n.PageIndex == 3 && n.Level == 2);
        Assert.Null((await creator.RunAsync(items, a, PDFStudio.Core.Merge.MergeOptions.A4)).OutputPath);
        Assert.Equal(originalA, File.ReadAllBytes(a));
    });

    [Fact]
    public Task BatchOcrReadsAScanBelowANativeHeadingWithoutDuplicatingTheHeading() => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var sample = Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/redaction-searchable.pdf");
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        var page = builder.AddPage(320, 230);
        page.AddText("CABECALHO", 20, new(12, 195), font);
        using (var source = new PdfiumDocumentService().Open(sample))
        using (var raster = source.RenderPage(0, 2))
        using (var png = raster.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100))
            page.AddPng(png.ToArray(), new UglyToad.PdfPig.Core.PdfRectangle(10, 10, 310, 170));
        File.WriteAllBytes(f.Source, builder.Build());
        var request = new BatchRequest(BatchOperation.Ocr, [f.Source], Path.Combine(f.Folder, "tratado"));
        var plan = BatchPlanner.Plan(request.Arquivos, request.Operacao, request.PastaSaida);
        var run = new BatchOperationFactory(new PdfProtector()).Criar(request);
        var report = await BatchRunner.RunAsync(plan.Items, run);
        Assert.True(report.Ok, report.ToDisplayText());
        using var result = PdfDocument.Open(Assert.Single(plan.Items).OutputPath);
        var letters = result.GetPage(1).Letters;
        Assert.Equal("CABECALHO", string.Concat(letters.Where(l => l.RenderingMode == UglyToad.PdfPig.Core.TextRenderingMode.Fill).Select(l => l.Value)));
        string layer = string.Concat(letters.Where(l => l.RenderingMode == UglyToad.PdfPig.Core.TextRenderingMode.Neither).Select(l => l.Value));
        Assert.Contains("PUBLIC", layer, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CABECALHO", layer, StringComparison.OrdinalIgnoreCase);
    });

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public Task SearchableLayerFollowsTheDisplayedPageWhenRotatedAndOffset(int turns) => Sta(() =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var sample = Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/redaction-searchable.pdf");
        var encoding = System.Text.Encoding.Latin1;
        var content = File.ReadAllText(sample, encoding);
        Assert.Contains("[0 0 300 160]", content);
        var offset = Path.Combine(f.Folder, "recortado.pdf");
        File.WriteAllText(offset, content.Replace("[0 0 300 160]", "[9 7 309 167]"), encoding);
        var writer = new PDFStudio.Core.Editing.IncrementalPatchWriter();
        var pages = new PDFStudio.Core.Editing.PageSequence(1);
        if (turns == 0) File.Copy(offset, f.Source, true);
        else
        {
            for (var i = 0; i < turns; i++) pages.ApplyRotate([pages.Visible[0].Id], 1);
            writer.Apply(offset, f.Source, [], pages);
        }
        using var display = new PdfiumDocumentService().Open(f.Source);
        var size = display.GetPageSize(0);
        var layer = new PDFStudio.Core.Editing.SearchablePageText(0, [new(20, size.Height - 40, 36, 12, "TESTE")])
            { DisplayToPage = display.DisplayToPage(0) };
        writer.ApplySearchableLayer(f.Source, f.Other, [layer]);
        var rect = Assert.Single(Assert.Single(PdfTextRegionSearch.Find(f.Other, "TESTE", 0, true, default)).Rectangles);
        Assert.InRange(rect.X * size.Width, 18, 23);
        Assert.InRange(rect.Y * size.Height, 25, 38);
        Assert.InRange(rect.Width * size.Width, 28, 52);
        return Task.CompletedTask;
    });

    [Fact]
    public Task BatchOcrAndMergeKeepOriginalPageImagesAndAvoidDuplicateSearchText() => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var sample = Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/redaction-searchable.pdf");
        var scan = Path.Combine(f.Folder, "scan.pdf");
        RedactedPdfPublication.PublishAreas(sample, scan, [new(0, 0, 0, .01, .01)], default);
        var scanBytes = File.ReadAllBytes(scan);
        var factory = new BatchOperationFactory(new PdfProtector());
        async Task<string> Run(BatchOperation operation, params string[] sources)
        {
            var request = new BatchRequest(operation, sources, Path.Combine(f.Folder, operation.ToString()));
            Assert.Empty(BatchValidator.Bloqueios(request));
            var plan = BatchPlanner.Plan(sources, operation, request.PastaSaida);
            var item = Assert.Single(plan.Items);
            var report = await BatchRunner.RunAsync(plan.Items, factory.Criar(request));
            Assert.True(report.Ok, string.Join(" | ", report.Falhas.Select(x => x.Motivo)));
            return item.OutputPath;
        }
        string merged = await Run(BatchOperation.Mesclar, scan, sample);
        using (var joined = PdfDocument.Open(merged))
        {
            Assert.Equal(2, joined.NumberOfPages);
            Assert.Empty(joined.GetPage(1).Letters);
            Assert.Contains("PUBLIC DATA", joined.GetPage(2).Text);
        }
        var searchable = await Run(BatchOperation.Ocr, merged);
        using (var after = PdfDocument.Open(searchable))
        {
            Assert.Contains("PUBLIC", after.GetPage(1).Text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("PUBLIC DATA", after.GetPage(2).Text);
        }
        using (var original = new PdfiumDocumentService().Open(merged))
        using (var result = new PdfiumDocumentService().Open(searchable))
        using (var a = original.RenderPage(0, 1))
        using (var b = result.RenderPage(0, 1))
            Assert.True(a.Bytes.AsSpan().SequenceEqual(b.Bytes));
        var secondFolder = Directory.CreateDirectory(Path.Combine(f.Folder, "segunda")).FullName;
        var requestAgain = new BatchRequest(BatchOperation.Ocr, [searchable], secondFolder);
        var again = BatchPlanner.Plan([searchable], BatchOperation.Ocr, secondFolder);
        Assert.True((await BatchRunner.RunAsync(again.Items, factory.Criar(requestAgain))).Ok);
        Assert.Equal(File.ReadAllBytes(searchable), File.ReadAllBytes(Assert.Single(again.Items).OutputPath));
        Assert.Equal(scanBytes, File.ReadAllBytes(scan));
    });

    [Theory]
    [InlineData(OfficeExportFormat.Word, ".docx", "word/document.xml")]
    [InlineData(OfficeExportFormat.Excel, ".xlsx", "xl/workbook.xml")]
    [InlineData(OfficeExportFormat.PowerPoint, ".pptx", "ppt/presentation.xml")]
    public Task BatchConvertsTheChosenDocumentsIntoTheRequestedOfficeFormat(OfficeExportFormat format, string extension, string part) => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var sample = Path.Combine(root!.FullName, "tests/corpus/pdf/hard-14-tabela-grade.pdf");
        File.Copy(sample, f.Source, true);
        File.Copy(sample, f.Other, true);
        var request = new BatchRequest(BatchOperation.Converter, [f.Source, f.Other],
            Path.Combine(f.Folder, "office"), FormatoOffice: format);
        Assert.Empty(BatchValidator.Bloqueios(request));
        var plan = BatchPlanner.Plan(request.Arquivos, request.Operacao, request.PastaSaida, format);
        var report = await BatchRunner.RunAsync(plan.Items, new BatchOperationFactory(new PdfProtector()).Criar(request));
        Assert.True(report.Ok, string.Join(" | ", report.Falhas.Select(err => err.Motivo)));
        Assert.Equal(2, report.Concluidos);
        foreach (var item in plan.Items)
        {
            Assert.Equal(extension, Path.GetExtension(item.OutputPath));
            using var package = ZipFile.OpenRead(item.OutputPath);
            Assert.True(package.GetEntry(part)?.Length > 0);
            Assert.Equal(File.ReadAllBytes(sample), File.ReadAllBytes(item.SourcePath));
        }
    });
}
