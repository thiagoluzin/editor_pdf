using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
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
    [Fact]
    public Task ExpandedScanEditorCanCancelADraftAndSaveTheChosenTextAndFont() => SessionTests.Sta(async () =>
    {
        using var f = new Fixture();
        var vm = f.Vm;
        vm.SelecionarCommand.Execute(vm.Rows[0]);
        vm.NovoTexto = "RASCUNHO";
        await vm.PreverCommand.ExecuteAsync(null);
        Assert.True(vm.AplicarCommand.CanExecute(null));
        var panel = new ScannedRegionPanel { DataContext = vm };
        var owner = new Window { Content = panel, Left = -10000, Top = -10000, ShowInTaskbar = false, Width = 340, Height = 580 };
        try
        {
            owner.Show();
            var expand = Assert.IsType<Button>(panel.FindName("ExpandRegion"));
            Assert.True(expand.IsEnabled);
            foreach (var apply in new[] { false, true })
            {
                var open = owner.Dispatcher.InvokeAsync(() => expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                await Until(() => owner.OwnedWindows.OfType<ScannedLineWindow>().Any() || open.Task.IsCompleted);
                var dialog = Assert.Single(owner.OwnedWindows.OfType<ScannedLineWindow>());
                try
                {
                    dialog.Width = 600;
                    dialog.Height = 460;
                    dialog.UpdateLayout();
                    var input = Assert.IsType<TextBox>(dialog.FindName("ContentEditor"));
                    Assert.True(input.ActualWidth > 480 && input.ActualHeight > 90);
                    Assert.Equal("RASCUNHO", input.Text);
                    input.Text = apply ? "REVISADO" : "DESCARTADO";
                    Assert.IsType<ComboBox>(dialog.FindName("Typeface")).Text = "Courier New";
                    if (apply)
                    {
                        Assert.IsType<Button>(dialog.FindName("AcceptEdit")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await Until(() => !dialog.IsVisible);
                    }
                    else
                    {
                        using var calculated = new ManualResetEventSlim();
                        using var release = new ManualResetEventSlim();
                        var session = Session(vm);
                        session.AntesAdocaoParaTeste = () =>
                        {
                            calculated.Set();
                            Assert.True(release.Wait(TimeSpan.FromSeconds(15)));
                        };
                        try
                        {
                            Assert.IsType<Button>(dialog.FindName("AcceptEdit")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            await Until(() => calculated.IsSet);
                            dialog.Close();
                        }
                        finally
                        {
                            session.AntesAdocaoParaTeste = null;
                            release.Set();
                        }
                        await vm.PreverCommand.ExecutionTask!;
                        Assert.Equal("RASCUNHO", vm.NovoTexto);
                        Assert.Empty(vm.FontFamily);
                        Assert.Empty(f.Store.Estado(0)!.Decisoes);
                    }
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
                await open;
            }
            Assert.Single(f.Store.Estado(0)!.Decisoes);
            Assert.StartsWith("Courier New", Session(vm).CurrentPlan().Regions[0].Text.FontEstimate);
            f.AssertSaved("REVISADO", "900,00", "500,00");
        }
        finally { owner.Close(); }

        static async Task Until(Func<bool> ready)
        {
            var limit = DateTime.UtcNow.AddSeconds(15);
            while (!ready() && DateTime.UtcNow < limit) await Task.Delay(20);
            Assert.True(ready());
        }
    });

    [Fact]
    public Task ResizingAndMovingRecognizedTextKeepsTheChosenFontAndCanBeErased() => SessionTests.Sta(async () =>
    {
        using var f = new Fixture();
        var vm = f.Vm;
        var row = vm.Rows[0];
        vm.SelecionarCommand.Execute(row);
        vm.FontFamily = "Fonte inexistente 9144";
        await vm.PreverCommand.ExecuteAsync(null);
        Assert.Contains(vm.FontFamily, vm.ErrosParse);
        Assert.False(vm.AplicarCommand.CanExecute(null));

        vm.FontFamily = "Courier New";
        vm.TamanhoFonte = "48";
        vm.CorHex = "#102030";
        vm.NovoTexto = "AJUSTE";
        await vm.PreverCommand.ExecuteAsync(null);
        Assert.True(vm.AplicarCommand.CanExecute(null));
        vm.AplicarCommand.Execute(null);
        var revised = Session(vm).CurrentPlan().Regions[0];
        Assert.Equal(48, revised.Text.FontSizeEstimate);
        Assert.StartsWith("Courier New", revised.Text.FontEstimate);
        await vm.MovePickedRegionAsync(revised, 45, 75);
        f.AssertSaved("AJUSTE", "900,00", "500,00");
        using var beforeDelete = S20Support.LerImagem(Path.Combine(f.Folder, "output.pdf"));
        var moved = Session(vm).CurrentPlan().Regions[0];
        Assert.Equal(revised.Text.X + 45, moved.Text.X);
        Assert.Equal(revised.Text.Y + 75, moved.Text.Y);
        vm.NovoTexto = "";
        Assert.True(vm.PreverCommand.CanExecute(null));
        await vm.PreverCommand.ExecuteAsync(null);
        vm.AplicarCommand.Execute(null);
        f.AssertSaved("TOTAL", "900,00", "AJUSTE");
        using var erased = S20Support.LerImagem(Path.Combine(f.Folder, "output.pdf"));
        int ink = 0;
        for (int y = 200; y < 490; y++)
            for (int x = 0; x < erased.Width; x++)
            {
                if (beforeDelete.GetPixel(x, y).Red < 180) ink++;
                Assert.True(erased.GetPixel(x, y).Red > 220, $"Tinta residual em {x},{y}.");
            }
        Assert.True(ink > 100);
        vm.DesfazerCommand.Execute(null);
        f.AssertSaved("AJUSTE", "900,00", "500,00");
    });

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
