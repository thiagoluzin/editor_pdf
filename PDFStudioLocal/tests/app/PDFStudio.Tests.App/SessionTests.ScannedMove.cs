using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PDFStudio.Core.Editing;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.ScannedEdit;
using PDFStudio.UI.Viewing;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ReopeningSearchableScanKeepsCorrectedWordingAndEditsTheSameLine(bool legacy) => Sta(async () =>
    {
        using var f = new Fixture();
        using var scan = S20Support.Desenhar([new("NOTA FISCAL", 60, 160, 32), new("TOTAL 1200", 60, 350, 36)]);
        var raster = Path.Combine(f.Folder, "raster.pdf");
        S20Support.EscreverPdf(scan, raster);
        var a = S20Support.Linha("p0/o0", "NOTA FISCAL", S20Support.TintaNaFaixa(scan, 110, 175), 160);
        var b = S20Support.Linha("p0/o1", "TOTAL 1200", S20Support.TintaNaFaixa(scan, 300, 370), 350, 36, familia: "Courier New");
        var layer = SearchableTextLayerBuilder.FromOcr(S20Support.Pagina(a, b), 300, 400,
            new Dictionary<string, string> { [b.Id] = "REVISÃO 731" });
        if (legacy) layer = layer with { Lines = layer.Lines.Select(l => l with { Appearance = null }).ToArray() };
        var searchable = Path.Combine(f.Folder, "pesquisavel.pdf");
        var writer = new IncrementalPatchWriter();
        if (legacy)
        {
            // Reproduce an older writer that appended a complete second layer. The temporary
            // one-byte change keeps every xref offset valid while the current writer runs.
            var firstPass = Path.Combine(f.Folder, "primeiro-ocr.pdf");
            var stale = layer with { Lines = [layer.Lines[1] with { Text = "ANTIGO" }] };
            writer.ApplySearchableLayer(raster, firstPass, [stale]);
            var firstBytes = File.ReadAllBytes(firstPass);
            int at = firstBytes.AsSpan().IndexOf("%PDFStudio-OCR-Layer"u8);
            Assert.True(at >= 0);
            firstBytes[at + 1] = (byte)'p';
            File.WriteAllBytes(firstPass, firstBytes);
            writer.ApplySearchableLayer(firstPass, searchable, [layer]);
            using var restore = File.OpenWrite(searchable);
            restore.Position = at + 1;
            restore.WriteByte((byte)'P');
        }
        else writer.ApplySearchableLayer(raster, searchable, [layer]);
        var compressed = new QpdfTool().DisableObjectStreams(searchable, f.Source);
        Assert.True(compressed.Success, compressed.StandardError);
        Assert.True(File.ReadAllBytes(f.Source).AsSpan().IndexOf("%PDFStudio-OCR-Layer"u8) < 0);
        using (var previous = PdfDocument.Open(f.Source))
            Assert.Equal(legacy, previous.GetPage(1).Text.Contains("ANTIGO", StringComparison.Ordinal));
        await f.Open();
        f.Vm.Viewer!.IsEditMode = true;
        await f.Vm.ScannedPagePreparation;
        var panel = f.Vm.PainelRegioes;
        Assert.True(panel.Rows.Count == 2, f.Vm.StatusText);
        var row = Assert.Single(panel.Rows, r => r.CurrentText == "REVISÃO 731");
        Assert.False(f.Vm.HasUnsavedEdits);
        if (!legacy)
        {
            Assert.Equal(b.Quad, row.Region.Text.Quad);
            Assert.Equal(b.FontEstimate, row.Region.Text.FontEstimate);
        }
        panel.SelecionarCommand.Execute(row);
        panel.NovoTexto = "APROVADO 825";
        panel.FontFamily = "Courier New";
        panel.CorHex = "#152A44";
        panel.DeslocamentoX = "30";
        panel.DeslocamentoY = "42";
        await panel.PreverCommand.ExecuteAsync(null);
        Assert.True(panel.AplicarCommand.CanExecute(null), panel.ErrosParse ?? panel.AvisoRegiao);
        panel.AplicarCommand.Execute(null);
        using var reopened = new Fixture();
        f.Dialogs.Destination = reopened.Source;
        await f.Vm.SaveAsCommand.ExecuteAsync(null);
        using var reader = PdfDocument.Open(reopened.Source);
        var words = reader.GetPage(1).GetWords().Select(w => w.Text).ToList();
        Assert.Equal(new[] { "NOTA", "FISCAL", "APROVADO", "825" }, words);
        await reopened.Open();
        reopened.Vm.Viewer!.IsEditMode = true;
        await reopened.Vm.ScannedPagePreparation;
        var restored = Assert.Single(reopened.Vm.PainelRegioes.Rows, r => r.CurrentText == "APROVADO 825").Region.Text;
        Assert.StartsWith("Courier New", restored.FontEstimate);
        Assert.Equal(0x15, restored.Color.R);
        Assert.InRange(restored.Baseline, row.Region.Text.Baseline + 40, row.Region.Text.Baseline + 44);
        using var pixels = S20Support.LerImagem(reopened.Source);
        int chosenInk = 0;
        for (int y = (int)restored.Y; y < restored.Y + restored.Height; y++)
            for (int x = (int)restored.X; x < restored.X + restored.Width; x++)
            {
                var ink = pixels.GetPixel(x, y);
                if (ink.Red == 0x15 && ink.Green == 0x2a && ink.Blue == 0x44) chosenInk++;
            }
        Assert.True(chosenInk > 25, $"Pixels com a cor escolhida na posição salva: {chosenInk}");
        Assert.False(reopened.Vm.HasUnsavedEdits);
    }, TimeSpan.FromMinutes(2));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DraggingRecognizedTextMovesItsOriginalInkAndSearchGeometry(bool recognizeAgain) => Sta(async () =>
    {
        using var f = new Fixture();
        using var scan = S20Support.Desenhar([new("NOTA FISCAL", 60, 160, 32), new("TOTAL 1200", 60, 350, 36)],
            negrito: true, corTinta: new SKColor(38, 46, 80));
        S20Support.EscreverPdf(scan, f.Source);
        var original = File.ReadAllBytes(f.Source);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        await f.Vm.ScannedPagePreparation;
        Assert.False(viewer.HasPendingScannedLayers);
        Assert.False(f.Vm.HasUnsavedEdits);
        if (recognizeAgain)
        {
            await f.Vm.OcrPageCommand.ExecuteAsync(null);
            Assert.True(viewer.HasPendingScannedLayers);
        }
        var regions = f.Vm.PainelRegioes;
        var row = Assert.Single(regions.Rows, r => r.CurrentText.Contains("1200"));
        var b = row.Region.Bounds;
        var panel = new PdfViewerControl { DataContext = viewer };
        var window = new Window { Content = panel, Width = 750, Height = 620, ShowInTaskbar = false, Left = -16000 };
        try
        {
            window.Show();
            viewer.SetZoom(1.5);
            window.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var image = Descendants<Image>(panel).Single(i => i.Name == "PageImage");
            Point At(double x, double y) => new(x * image.ActualWidth / scan.Width, y * image.ActualHeight / scan.Height);
            double x = b.X + b.Width * .5, y = b.Y + b.Height * .5;
            Assert.True(panel.PressScannedLine(image, At(x, y), 1));
            await panel.FinishScanDragAsync(At(x + 70, y + 100));
            Assert.True(f.Vm.HasUnsavedEdits);
            Assert.False(regions.SelecionarPorPontoNormalizado(0, x / scan.Width, y / scan.Height));
            if (!recognizeAgain)
            {
                var open = window.Dispatcher.InvokeAsync(() => panel.PressScannedLine(image, At(x + 70, y + 100), 2));
                var limit = DateTime.UtcNow.AddSeconds(10);
                while (window.OwnedWindows.Count == 0 && !open.Task.IsCompleted && DateTime.UtcNow < limit)
                    await Task.Delay(20);
                var dialog = Assert.Single(window.OwnedWindows.OfType<ScannedLineWindow>());
                try { Assert.Contains("1200", Assert.IsType<TextBox>(dialog.FindName("ContentEditor")).Text); }
                finally { dialog.Close(); }
                Assert.True(await open);
            }
            Assert.True(panel.PressScannedLine(image, At(x + 70, y + 100), 1));
            await panel.FinishScanDragAsync(At(x + 90, y + 160));
            regions.DesfazerCommand.Execute(null);
            Assert.True(regions.SelecionarPorPontoNormalizado(0, (x + 70) / scan.Width, (y + 100) / scan.Height));
            Assert.False(regions.SelecionarPorPontoNormalizado(0, (x + 90) / scan.Width, (y + 160) / scan.Height));
            if (recognizeAgain)
            {
                await f.Vm.OcrPageCommand.ExecuteAsync(null);
                Assert.Contains("versão editada", f.Vm.StatusText);
                Assert.True(regions.SelecionarPorPontoNormalizado(0, (x + 70) / scan.Width, (y + 100) / scan.Height));
            }
            f.Dialogs.Destination = Path.Combine(f.Folder, "movido.pdf");
            await f.Vm.SaveAsCommand.ExecuteAsync(null);
            Assert.True(File.Exists(f.Dialogs.Destination), f.Vm.StatusText);
            using var reader = PdfDocument.Open(f.Dialogs.Destination);
            var word = Assert.Single(reader.GetPage(1).GetWords(), w => w.Text.Contains("1200"));
            var firstLetter = reader.GetPage(1).Letters.First(l => l.Value == "T" && Math.Abs(l.StartBaseLine.Y - word.Letters[0].StartBaseLine.Y) < 2);
            Assert.InRange(firstLetter.StartBaseLine.X, (b.X + 70) / 2d - 2, (b.X + 70) / 2d + 2);
            Assert.InRange(firstLetter.StartBaseLine.Y, 400 - (row.Region.Text.Baseline + 100) / 2d - 3,
                400 - (row.Region.Text.Baseline + 100) / 2d + 3);
            using var input = new PdfiumDocumentService().Open(f.Source);
            using var before = input.RenderPage(0, 2);
            using var after = S20Support.LerImagem(f.Dialogs.Destination);
            int pixels = 0;
            for (int j = b.Top; j < b.Bottom; j++)
                for (int i = b.Left; i < b.Right; i++)
                {
                    var color = before.GetPixel(i, j);
                    if (color.Red >= 180) continue;
                    Assert.Equal(color, after.GetPixel(i + 70, j + 100));
                    Assert.True(after.GetPixel(i, j).Red > 235);
                    pixels++;
                }
            Assert.True(pixels > 200);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
        }
        finally { window.Close(); }
    }, TimeSpan.FromMinutes(3));
}
