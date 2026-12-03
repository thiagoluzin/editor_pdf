using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Forms;
using PDFStudio.Core.Signatures;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task RightToLeftSignatureCaptionIsVisibleWithoutAnyOtherElements() => Sta(() =>
    {
        var style = new SignatureAppearance(ShowName: false, ShowReason: false, ShowDate: false,
            Caption: "توقيع المستند", Frame: false);
        var bytes = style.CreatePreview(220, 48, "", "", "", null, DateTimeOffset.UtcNow, PDFStudio.UI.Viewing.WindowsSignatureText.Draw);
        using var pixels = SKBitmap.Decode(bytes);
        var ink = from y in Enumerable.Range(0, pixels.Height) from x in Enumerable.Range(0, pixels.Width)
                  where pixels.GetPixel(x, y).Red < 100 select x;
        var columns = ink.ToHashSet();
        Assert.True(columns.Count > 40, $"Texto visível em {columns.Count} colunas.");
        return Task.CompletedTask;
    });

    [Fact]
    public Task CustomSignatureShowsTheChosenTextAndGraphicInEveryWidgetAndPreservesTheSignedBytes() => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        var original = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R] >> >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 360 230] /Resources << >> >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Annots [6 0 R] >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /Annots [7 0 R] >>")),
            (5,B("<< /FT /Sig /T (Visto) /Kids [6 0 R 7 0 R] >>")),
            (6,B("<< /Subtype /Widget /Parent 5 0 R /Rect [15 20 335 80] /F 4 >>")),
            (7,B("<< /Subtype /Widget /Parent 5 0 R /Rect [40 35 125 210] /MK << /R 90 >> /F 4 >>"))]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var vm = f.Vm;
        vm.SignatureReason = "Motivo reservado";
        vm.SignatureLocation = "São Luís";
        vm.SignatureContact = "Contato reservado";
        vm.SelectedFormField = vm.FormFields.First();
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(vm, services) { Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            main.Show();
            vm.OpenInspectorTabCommand.Execute("Seguranca");
            main.UpdateLayout();
            Assert.True(main.SignatureStyleButton.IsVisible);
            var open = main.Dispatcher.InvokeAsync(() => main.SignatureStyleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            await WaitFor(() => main.OwnedWindows.OfType<SignatureAppearanceWindow>().Any(w => w.IsVisible));
            var editor = Assert.Single(main.OwnedWindows.OfType<SignatureAppearanceWindow>());
            try
            {
                string imagePath = Path.Combine(f.Folder, "marca.png");
                using (var bitmap = new SKBitmap(2000, 1000))
                {
                    bitmap.Erase(SKColors.Lime);
                    using var image = SKImage.FromBitmap(bitmap);
                    using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                    File.WriteAllBytes(imagePath, data.ToArray());
                }
                editor.Reason.IsChecked = editor.Date.IsChecked = editor.Contact.IsChecked = editor.Frame.IsChecked = false;
                editor.LocationOption.IsChecked = true;
                editor.Caption.Text = "Revisão concluída";
                editor.LoadGraphic(imagePath);
                Assert.NotNull(editor.Preview.Source);
                var originalGraphic = editor.Appearance.Graphic;
                using (var thumb = SKBitmap.Decode(SignatureAppearance.CreateGraphicThumbnail(originalGraphic!)))
                    Assert.Equal((840, 420), (thumb.Width, thumb.Height));
                var invalidImage = Path.Combine(f.Folder, "inválida.png");
                File.WriteAllText(invalidImage, "imagem inválida");
                editor.LoadGraphic(invalidImage);
                Assert.Same(originalGraphic, editor.Appearance.Graphic);
                Assert.NotEmpty(editor.Feedback.Text);
                editor.SaveModel(f.Source);
                Assert.Equal(original, File.ReadAllBytes(f.Source));
                string model = Path.Combine(f.Folder, "revisão.pdfassinatura");
                editor.SaveModel(model);
                File.Delete(imagePath);
                editor.RemoveGraphic.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                editor.Caption.Clear();
                editor.LoadModel(model);
                Assert.Equal("Revisão concluída", editor.Caption.Text);
                Assert.True(editor.RemoveGraphic.IsEnabled);
                Assert.True(editor.Apply.IsEnabled, editor.Feedback.Text);
                editor.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally { if (editor.IsVisible) editor.Close(); }
            await open;
            Assert.True(vm.SignatureStyle.ShowLocation);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
            Assert.False(vm.HasUnsavedEdits);
            using var key = ECDsa.Create();
            var request = new CertificateRequest("CN=João André", key, HashAlgorithmName.SHA256);
            using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
            await vm.SignWithCertificateAsync(cert);
            var proof = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(f.Source));
            Assert.True(proof.IsValid && proof.CoversCurrentRevision, proof.StatusSummary);
            Assert.Equal("João André", proof.SignerName);
            Assert.Equal("Motivo reservado", proof.Reason);
            Assert.Equal("Contato reservado", proof.ContactInfo);
            Assert.True(File.ReadAllBytes(f.Source).AsSpan().StartsWith(original));

            string flat = Path.Combine(f.Folder, "aparência.pdf");
            var command = new ProcessStartInfo(new QpdfTool().ExecutablePath!) { UseShellExecute = false,
                CreateNoWindow = true, RedirectStandardError = true, ArgumentList = { "--flatten-annotations=all", f.Source, flat } };
            using var flatten = Process.Start(command)!;
            string errors = await flatten.StandardError.ReadToEndAsync();
            await flatten.WaitForExitAsync();
            Assert.True(flatten.ExitCode == 0, errors);
            using var pdf = PdfDocument.Open(flat);
            using var render = new PdfiumDocumentService().Open(f.Source);
            foreach (var page in pdf.GetPages())
            {
                string text = string.Concat(page.Letters.Select(l => l.Value)).Replace(" ", "");
                Assert.Contains("JoãoAndré", text);
                Assert.Contains("Revisãoconcluída", text);
                Assert.Contains("SãoLuís", text);
                Assert.DoesNotContain("reservado", text);
                Assert.DoesNotContain("UTC", text);
                using var bitmap = render.RenderPage(page.Number - 1, 1);
                var green = from y in Enumerable.Range(0, bitmap.Height) from x in Enumerable.Range(0, bitmap.Width)
                            let color = bitmap.GetPixel(x, y) where color.Green > 200 && color.Red < 45 && color.Blue < 45 select (x, y);
                var pixels = green.ToArray();
                Assert.True(pixels.Length > 100);
                var ratio = (pixels.Max(p => p.x) - pixels.Min(p => p.x) + 1d) / (pixels.Max(p => p.y) - pixels.Min(p => p.y) + 1);
                Assert.InRange(ratio, page.Number == 1 ? 1.9 : .45, page.Number == 1 ? 2.1 : .55);
            }
        }
        finally { main.Close(); }
    });

    [Fact]
    public Task SigningACroppedQuarterTurnPagePlacesTheNewStampInsideTheVisibleArea() => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        File.WriteAllBytes(f.Source, SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] /MediaBox [100 200 460 620] /CropBox [180 270 290 420] /Rotate 90 >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Resources << >> >>"))]));
        await f.Open();
        using var key = ECDsa.Create();
        var request = new CertificateRequest("CN=Ana", key, HashAlgorithmName.SHA256);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        await f.Vm.SignWithCertificateAsync(cert);
        var field = Assert.Single(AcroFormEngine.ReadFields(f.Source));
        Assert.InRange(field.Bounds.Left, 180, 290);
        Assert.InRange(field.Bounds.Right, 180, 290);
        Assert.InRange(field.Bounds.Bottom, 270, 420);
        Assert.InRange(field.Bounds.Top, 270, 420);
        Assert.True(field.Bounds.Height > field.Bounds.Width);
        Assert.True(Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(f.Source)).CoversCurrentRevision);
    });
}
