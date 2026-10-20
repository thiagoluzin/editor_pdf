using System.IO;
using System.Reflection;
using System.Windows.Media;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.ScannedEdit;
using PDFStudio.Tests.Unit.ScannedEdit;
using PDFStudio.UI.Viewing;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed class ScannedPanelRegressionTests
{
    [Theory]
    [InlineData("text")] [InlineData("size")] [InlineData("color")]
    [InlineData("x")] [InlineData("y")] [InlineData("selection")]
    [InlineData("page")] [InlineData("close")]
    public Task ChangingAnyInputInvalidatesApprovedPreview(string input) => SessionTests.Sta(async () =>
    {
        using var f = new Fixture();
        f.Vm.SelecionarCommand.Execute(f.Vm.Rows[0]);
        f.Vm.NovoTexto = "PRIMEIRO";
        await f.Vm.PreverCommand.ExecuteAsync(null);
        Assert.True(f.Vm.AplicarCommand.CanExecute(null));
        Change(f.Vm, input);
        Assert.False(f.Vm.AplicarCommand.CanExecute(null));
        Assert.Null(f.Vm.PreviewImagem);
        f.Vm.AplicarCommand.Execute(null);
        Assert.Empty(f.Store.Estado(0)!.Decisoes);
    });

    [Theory]
    [InlineData("text")] [InlineData("size")] [InlineData("color")]
    [InlineData("x")] [InlineData("y")] [InlineData("selection")]
    [InlineData("page")] [InlineData("close")] [InlineData("reopen")] [InlineData("undo")]
    public Task MutationDuringCalculationCannotPublishAnOldSession(string change) => SessionTests.Sta(async () =>
    {
        using var f = new Fixture();
        await f.Apply(0, "PRIMEIRO");
        f.Vm.NovoTexto = "SEGUNDO";
        var session = Session(f.Vm);
        using var calculated = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        session.AntesAdocaoParaTeste = () =>
        {
            calculated.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(15)));
        };
        var pending = f.Vm.PreverCommand.ExecuteAsync(null);
        Assert.True(calculated.Wait(TimeSpan.FromSeconds(15)));
        if (change == "reopen")
        {
            f.Vm.Fechar(); f.Vm.Abrir(0);
            Assert.NotSame(session, Session(f.Vm));
        }
        else if (change == "undo") f.Vm.DesfazerCommand.Execute(null);
        else Change(f.Vm, change);
        release.Set();
        await pending;
        Assert.False(f.Vm.AplicarCommand.CanExecute(null));
        Assert.Equal(change == "undo" ? 0 : 1, f.Store.Estado(0)!.Decisoes.Count);
        if (change == "reopen")
        {
            Assert.True(f.Vm.DesfazerCommand.CanExecute(null));
            await f.Apply(1, "NOVA SESSAO");
            Assert.Equal(2, f.Store.Estado(0)!.Decisoes.Count);
        }
    });

    [Fact]
    public Task ReopenRehydratesBitmapRowsUndoAndDoesNotDuplicateDecisions() => SessionTests.Sta(async () =>
    {
        using var f = new Fixture();
        await f.Apply(0, "PRIMEIRO");
        await f.Apply(1, "SEGUNDO");
        await f.Apply(0, "TERCEIRO");
        var before = Session(f.Vm).MontarPatch()!;
        f.Vm.Fechar(); f.Vm.Abrir(0);
        Assert.Equal("TERCEIRO", f.Vm.Rows[0].AppliedText);
        Assert.Equal("SEGUNDO", f.Vm.Rows[1].AppliedText);
        Assert.Contains("3", f.Vm.AplicadoResumo);
        Assert.True(f.Vm.DesfazerCommand.CanExecute(null));
        Assert.Equal(3, f.Store.Estado(0)!.Decisoes.Count);
        var after = Session(f.Vm).MontarPatch()!;
        Assert.Equal(before.Images[0].Stream.Data, after.Images[0].Stream.Data);
        f.Vm.SelecionarCommand.Execute(f.Vm.Rows[1]);
        f.Vm.DesfazerCommand.Execute(null);
        Assert.Equal("PRIMEIRO", f.Vm.Rows[0].AppliedText);
        Assert.Equal("SEGUNDO", f.Vm.Rows[1].AppliedText);
        f.AssertSaved("PRIMEIRO", "SEGUNDO", absent: "TERCEIRO");
        f.Vm.DesfazerCommand.Execute(null);
        Assert.Equal("PRIMEIRO", f.Vm.Rows[0].AppliedText);
        Assert.Null(f.Vm.Rows[1].AppliedText);
        f.Vm.DesfazerCommand.Execute(null);
        Assert.All(f.Vm.Rows, row => Assert.Null(row.AppliedText));
        Assert.False(f.Vm.DesfazerCommand.CanExecute(null));
        Assert.False(f.Store.TemDecisoes);
    });

    [Fact]
    public Task UndoUsesDecisionRegionInsteadOfSelectedRegion() => SessionTests.Sta(async () =>
    {
        using var f = new Fixture(); await f.Apply(0, "PRIMEIRO");
        f.Vm.SelecionarCommand.Execute(f.Vm.Rows[1]);
        f.Vm.DesfazerCommand.Execute(null);
        Assert.Null(f.Vm.Rows[0].AppliedText);
        Assert.Null(f.Vm.Rows[1].AppliedText);
        Assert.Empty(f.Store.Estado(0)!.Decisoes);
    });

    private static void Change(ScannedRegionPanelViewModel vm, string input)
    {
        switch (input)
        {
            case "text": vm.NovoTexto = "ALTERADO"; break;
            case "size": vm.TamanhoFonte = "28"; break;
            case "color": vm.CorHex = "#112233"; break;
            case "x": vm.DeslocamentoX = "1"; break;
            case "y": vm.DeslocamentoY = "1"; break;
            case "selection": vm.SelecionarCommand.Execute(vm.Rows[1]); break;
            case "page": vm.Abrir(1); break;
            case "close": vm.Fechar(); break;
        }
    }

    private static ScannedEditSession Session(ScannedRegionPanelViewModel vm) =>
        (ScannedEditSession)typeof(ScannedRegionPanelViewModel).GetField("_sessao", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;

    private sealed class Fixture : IDisposable
    {
        public string Folder { get; } = Directory.CreateTempSubdirectory("scan-regression-").FullName;
        public string Source => Path.Combine(Folder, "scan.pdf");
        public ScannedEditStore Store { get; } = new();
        public ScannedRegionPanelViewModel Vm { get; }
        private readonly IPdfDocument _document;
        public Fixture()
        {
            using var scan = S20Support.Desenhar([new("R$ 500,00", 60, 330, 34), new("TOTAL 900,00", 60, 560, 34)]);
            S20Support.EscreverPdf(scan, Source);
            var first = S20Support.Linha("p0/o0", "R$ 500,00", S20Support.TintaNaFaixa(scan, 285, 345), 330);
            var second = S20Support.Linha("p0/o1", "TOTAL 900,00", S20Support.TintaNaFaixa(scan, 515, 575), 560);
            var ocr = S20Support.Pagina(first, second);
            var layer = SearchableTextLayerBuilder.FromOcr(ocr, 300, 400);
            var plan = ScannedEditPlanner.Plan(S20Support.Classificacao(PageKind.Scanned), ocr, [S20Support.Imagem()], 0);
            Store.Registrar(ocr, plan, layer, 300, 400, 1);
            _document = new PdfiumDocumentService().OpenSnapshot(Source);
            Vm = new ScannedRegionPanelViewModel(Store, (page, scale) => _document.RenderPage(page, scale), Convert);
            Vm.Abrir(0);
        }
        public async Task Apply(int row, string text)
        {
            Vm.SelecionarCommand.Execute(Vm.Rows[row]); Vm.NovoTexto = text;
            await Vm.PreverCommand.ExecuteAsync(null);
            Assert.True(Vm.AplicarCommand.CanExecute(null), Vm.AvisoRegiao ?? Vm.ErrosParse);
            Vm.AplicarCommand.Execute(null);
        }
        public void AssertSaved(string first, string second, string absent)
        {
            var output = Path.Combine(Folder, "output.pdf");
            var patches = Store.MontarPatches((page, scale) => _document.RenderPage(page, scale));
            new DocumentSaveTransaction().Save(_document.SourcePath, output, [], null, patches);
            using var result = PdfDocument.Open(output);
            Assert.Contains(first, result.GetPage(1).Text);
            Assert.Contains(second, result.GetPage(1).Text);
            Assert.DoesNotContain(absent, result.GetPage(1).Text);
            using var actual = S20Support.LerImagem(output);
            // Image stream equality is checked above; rendering must remain valid too.
            using var render = new PdfiumDocumentService().Open(output);
            using var bitmap = render.RenderPage(0, 2);
            Assert.Equal(600, bitmap.Width);
            var evidence = Environment.GetEnvironmentVariable("PDFSTUDIO_EVIDENCE_DIR");
            if (!string.IsNullOrEmpty(evidence))
            {
                File.Copy(output, Path.Combine(evidence, "scan-reopen-undo.pdf"), true);
                using var image = SKImage.FromBitmap(bitmap);
                using var png = image.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(Path.Combine(evidence, "scan-reopen-undo.png"), png.ToArray());
            }
        }
        private static ImageSource Convert(SKBitmap bitmap)
        {
            var image = System.Windows.Media.Imaging.BitmapSource.Create(bitmap.Width, bitmap.Height, 96, 96,
                System.Windows.Media.PixelFormats.Bgra32, null, bitmap.GetPixels(), bitmap.ByteCount, bitmap.RowBytes);
            image.Freeze(); return image;
        }
        public void Dispose() { Vm.Dispose(); _document.Dispose(); Directory.Delete(Folder, true); }
    }
}
