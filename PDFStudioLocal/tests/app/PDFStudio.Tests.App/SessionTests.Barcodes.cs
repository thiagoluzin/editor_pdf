using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.App;
using PDFStudio.Core.Forms;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Support;
using ZXing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task ImportedBarcodeFollowsItsSourceFieldWithoutPrivateMetadata() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        const string script = "event.value = this.getField('Lote').valueAsString;";
        File.WriteAllBytes(f.Source, SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R 5 0 R] /CO [5 0 R] >> >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 260] /Resources << >> /Annots [4 0 R 6 0 R] >>")),
            (4,B("<< /Subtype /Widget /FT /Tx /T (Lote) /V (0185) /Rect [10 210 140 240] >>")),
            (5,B("<< /FT /Tx /T (Codigo) /Ff 1 /V (0185) /Kids [6 0 R] /AA << /C << /S /JavaScript /JS 7 0 R >> >> >>")),
            (6,B("<< /Subtype /Widget /F 4 /Parent 5 0 R /Rect [25 30 190 180] /PMD << /Type /PaperMetaData /Version 1 /Symbology /QRCode /Width 2.29 /Height 2.08 /XSymWidth 5 /YSymHeight 5 /ECC 3 >> >>")),
            (7,B($"<< /Length {script.Length} >>\nstream\n{script}\nendstream"))]));
        await f.Open();
        var barcode = f.Vm.FormFields.Single(field => field.Name == "Codigo");
        Assert.Equal("Lote", Assert.Single(barcode.BarcodeSources));
        Assert.True(f.Vm.Viewer!.UpdateFormField(f.Vm.FormFields.Single(field => field.Name == "Lote"), "00045", false));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        Assert.Equal("00045", AcroFormEngine.ReadFields(f.Source).Single(field => field.Name == "Codigo").OriginalValue);
        using var doc = f.Service.Open(f.Source);
        using var image = doc.RenderForPrint(0, 4);
        var scan = new BarcodeReaderGeneric().Decode(image.Bytes, image.Width, image.Height, RGBLuminanceSource.BitmapFormat.BGRA32);
        Assert.NotNull(scan);
        Assert.Equal("00045", scan.Text);
        Assert.Equal("H", scan.ResultMetadata[ResultMetadataType.ERROR_CORRECTION_LEVEL].ToString());
        Assert.InRange(ResultPoint.distance(scan.ResultPoints[0], scan.ResultPoints[1]), 66f, 69f);
    });

    [Theory]
    [InlineData(BarcodeSymbology.QRCode, BarcodeFormat.QR_CODE, 0)]
    [InlineData(BarcodeSymbology.DataMatrix, BarcodeFormat.DATA_MATRIX, 90)]
    [InlineData(BarcodeSymbology.PDF417, BarcodeFormat.PDF_417, 0)]
    public Task PrintedBarcodeTracksAnswersAfterReopeningAndFlattening(BarcodeSymbology type, BarcodeFormat format, int rotation) => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        File.WriteAllBytes(f.Source, SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /Extensions << /ADBE << /BaseVersion /1.7 /ExtensionLevel 8 >> >> /AcroForm << /CO [5 0 R] /Fields [5 0 R 6 0 R 7 0 R] >> >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 320 230] /Resources << >> /Annots [5 0 R 6 0 R 7 0 R] >>")),
            (4,B($"<< /Type /Page /Parent 2 0 R /MediaBox [10 20 330 250] /Rotate {rotation} /Resources << >> >>")),
            (5,B("<< /Type /Annot /Subtype /Widget /FT /Tx /T (Nome) /V (Maria) /Rect [10 60 100 80] >>")),
            (6,B("<< /Type /Annot /Subtype /Widget /FT /Tx /T (Lote) /V (184) /Rect [10 100 100 120] >>")),
            (7,B("<< /Type /Annot /Subtype /Widget /FT /Tx /T (Senha) /Ff 8192 /Rect [10 140 100 160] >>"))]));
        await f.Open();
        var vm = f.Vm;
        vm.Viewer!.GoToPage(2);
        vm.AddBarcodeField((page, anchor, fields, _) =>
        {
            var dialog = new BarcodeFieldWindow(page, anchor, fields, "Etiqueta") { Left = -16000, ShowInTaskbar = false };
            dialog.Loaded += (_, _) =>
            {
                dialog.Symbology.SelectedValue = type.ToString();
                dialog.Linked.IsChecked = true;
                dialog.Sources.SelectAll();
                dialog.Create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (dialog.IsVisible) dialog.Close();
            };
            Assert.True(dialog.ShowDialog(), dialog.Feedback.Text);
            return dialog.Result;
        });
        Assert.Equal(new[]{"Lote","Nome"}, vm.SelectedFormField!.BarcodeSources);
        Assert.Equal("184\tMaria", vm.SelectedFormField.Value);
        await vm.UndoCommand.ExecuteAsync(null);
        Assert.DoesNotContain(vm.FormFields, x => x.Barcode.HasValue);
        await vm.RedoCommand.ExecuteAsync(null);
        async Task SaveAndScan(string expected, bool flattened = false)
        {
            await vm.SaveCommand.ExecuteAsync(null);
            await f.WaitForAnalysis();
            Assert.False(vm.HasUnsavedEdits, f.Dialogs.LastMessage ?? vm.StatusText);
            var widgets = AcroFormEngine.ReadFields(f.Source);
            if (flattened) Assert.Empty(widgets);
            else
            {
                var barcode = widgets.Single(field => field.Name == "Etiqueta");
                Assert.Equal(type, barcode.Barcode);
                Assert.Equal(expected, barcode.OriginalValue);
                Assert.True(barcode.IsReadOnly);
                Assert.Equal(1, barcode.PageIndex);
                var objects = JsonNode.Parse(await ReadQpdfAsync("--json", "--json-key=qpdf", f.Source))!["qpdf"]![1]!;
                var catalog = objects["obj:1 0 R"]!["value"]!;
                var order = catalog["/AcroForm"]!["/CO"]!.AsArray();
                Assert.Equal(new[] { "5 0 R", $"{barcode.WidgetObjectNumber} 0 R" }, order.Select(n => (string)n!));
                Assert.Equal(8, (int)catalog["/Extensions"]!["/ADBE"]!["/ExtensionLevel"]!);
                var widget = objects["obj:" + (string)order[1]!]!["value"]!;
                Assert.Equal("/" + type, (string?)widget["/PMD"]!["/Symbology"]);
                Assert.Contains("valueAsString", (string?)widget["/AA"]!["/C"]!["/JS"]);
            }
            using var pdf = f.Service.Open(f.Source);
            using var image = pdf.RenderForPrint(1, 3);
            var decoder = new BarcodeReaderGeneric { AutoRotate = true, Options = { TryHarder = true, PossibleFormats = [format] } };
            var scan = decoder.Decode(image.Bytes, image.Width, image.Height, RGBLuminanceSource.BitmapFormat.BGRA32);
            Assert.NotNull(scan);
            Assert.Equal(format, scan.BarcodeFormat);
            Assert.Equal(expected, scan.Text);
        }
        await SaveAndScan("184\tMaria");
        var name = vm.FormFields.Single(field => field.Name == "Nome");
        Assert.True(vm.Viewer!.UpdateFormField(name, "João", false));
        await vm.UndoCommand.ExecuteAsync(null);
        Assert.Equal("184\tMaria", vm.FormFields.Single(x => x.Barcode.HasValue).Value);
        await vm.RedoCommand.ExecuteAsync(null);
        await SaveAndScan("184\tJoão");
        vm.FlattenFormsCommand.Execute(null);
        await SaveAndScan("184\tJoão", true);
    });

    [Fact]
    public Task BarcodeOverflowPreservesTheAnswerAndClearsTheStalePrintedCode() => Sta(async () =>
    {
        await using var f = new Fixture();
        await f.Open();
        var vm = f.Vm;
        vm.AddBarcodeField((page, anchor, fields, _) =>
        {
            var dialog = new BarcodeFieldWindow(page, anchor, fields, "Etiqueta") { Left = -16000, ShowInTaskbar = false };
            dialog.Loaded += (_, _) =>
            {
                dialog.Payload.Text = new string('a', 8001);
                dialog.Create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (dialog.Result == null && dialog.Feedback.Text.Contains("capacidade"))
                {
                    dialog.Payload.Text = "Pagamento 1001";
                    dialog.Create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                if (dialog.IsVisible) dialog.Close();
            };
            Assert.True(dialog.ShowDialog(), dialog.Feedback.Text);
            return dialog.Result;
        });
        await vm.SaveCommand.ExecuteAsync(null);
        await f.WaitForAnalysis();
        string longAnswer = new('b', 8100);
        Assert.True(vm.Viewer!.UpdateFormField(vm.FormFields.Single(x => x.Barcode.HasValue), longAnswer, false));
        await vm.SaveCommand.ExecuteAsync(null);
        await f.WaitForAnalysis();
        Assert.False(vm.HasUnsavedEdits, vm.StatusText);
        Assert.Equal(longAnswer, AcroFormEngine.ReadFields(f.Source).Single(x => x.Barcode.HasValue).OriginalValue);
        string? ReadPrinted()
        {
            using var doc = f.Service.Open(f.Source);
            using var image = doc.RenderForPrint(0, 2);
            return new BarcodeReaderGeneric().Decode(image.Bytes, image.Width, image.Height, RGBLuminanceSource.BitmapFormat.BGRA32)?.Text;
        }
        Assert.Null(ReadPrinted());
        var expanded = Path.Combine(f.Folder, "campo-excedido.qdf");
        await ReadQpdfAsync("--qdf", "--stream-data=uncompress", "--object-streams=disable", f.Source, expanded);
        Assert.Contains("(Dados excedem o campo) Tj", Encoding.Latin1.GetString(File.ReadAllBytes(expanded)));
        Assert.True(vm.Viewer!.UpdateFormField(vm.FormFields.Single(x => x.Barcode.HasValue), "Corrigido", false));
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Corrigido", ReadPrinted());
    });
}
