using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.Core.Forms;
using PDFStudio.Core.Signatures;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public void SigningPreviewInventoryFollowsSharedResourcesAndCountsFormsLayersAndMedia()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-estrutura-");
        try
        {
            static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
            var path = Path.Combine(folder.FullName, "camadas.pdf");
            File.WriteAllBytes(path, SyntheticPdf.Write([
                (1,B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] >> /OCProperties << /OCGs [5 0 R] /D << /Order [5 0 R] >> >> >>")),
                (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] /MediaBox [0 0 200 200] >>")),
                (3,B("<< /Type /Page /Parent 2 0 R /Resources << /Properties << /Layer 5 0 R >> >> /Annots [4 0 R 6 0 R 7 0 R] >>")),
                (4,B("<< /Subtype /Widget /FT /Tx /T (Campo) /Rect [10 10 60 30] /P 3 0 R /AA << /E << /S /URI /URI (about:blank) >> >> >>")),
                (5,B("<< /Type /OCG /Name (Camada) >>")),
                (6,B("<< /Subtype /FileAttachment /Rect [0 0 1 1] /FS << /Type /Filespec /F (nota.txt) /EF << /F 8 0 R >> >> >>")),
                (7,B("<< /Subtype /RichMedia /Rect [0 0 2 2] >>")),
                (8,B("<< /Type /EmbeddedFile /Length 0 >>\nstream\n\nendstream"))]));
            var report = SignaturePreviewReport.Inspect(path, default);
            Assert.Equal(5, report.Count);
            Assert.All(report.Values, count => Assert.Equal(1, count));
            Assert.Contains("Camadas com visibilidade configurável", report.Keys);
            Assert.Contains("Declarações de campos de formulário", report.Keys);
            Assert.Contains("Referências a arquivos incorporados", report.Keys);
            Assert.Contains("Anotações de mídia ou 3D", report.Keys);
            Assert.Contains("Ações que acessam endereços, arquivos ou formulários externos", report.Keys);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public Task PreviewBeforeSigningRendersPendingRedactionAndPublishesOnlyToTheChosenCopy() => Sta(async () =>
    {
        await using var f = new Fixture();
        const string secret = "CONTA-6921";
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Courier);
        builder.AddPage(225, 140).AddText(secret, 15, new(30, 72), font);
        var original = builder.Build();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        f.Vm.SelectedRedactionPreset = PDFStudio.Core.Redaction.RedactionPreset.Custom;
        f.Vm.RedactionSearchText = secret;
        f.Vm.RedactSensitiveDataCommand.Execute(null);
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            main.Show();
            f.Vm.OpenInspectorTabCommand.Execute("Seguranca");
            var open = main.Dispatcher.InvokeAsync(() => main.SignaturePreviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            await WaitFor(() => main.OwnedWindows.OfType<AttachmentPreviewWindow>().Any());
            var preview = main.OwnedWindows.OfType<AttachmentPreviewWindow>().Single();
            try
            {
                await WaitFor(() => preview.PageImage.Source != null);
                var frame = Assert.IsAssignableFrom<BitmapSource>(preview.PageImage.Source);
                var sample = new int[9];
                frame.CopyPixels(new Int32Rect(45 * frame.PixelWidth / 225, 62 * frame.PixelHeight / 140, 3, 3), sample, 12, 0);
                Assert.All(sample, pixel => Assert.Equal(0, pixel & 0xffffff));
            }
            finally { preview.Close(); }
            await open;
            await WaitFor(() => !f.Vm.IsBusy);
            Assert.True(f.Vm.HasUnsavedEdits);
            string dest = Path.Combine(f.Folder, "cópia assinada.pdf");
            f.Dialogs.Destination = dest;
            using var key = ECDsa.Create();
            var request = new CertificateRequest("CN=Teste de tarja", key, HashAlgorithmName.SHA256);
            using var cert = request.CreateSelfSigned(DateTimeOffset.Now.AddHours(-1), DateTimeOffset.Now.AddHours(1));
            await f.Vm.SignWithCertificateAsync(cert);
            Assert.True(File.Exists(dest), f.Dialogs.LastMessage ?? f.Vm.StatusText);
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(dest);
            Assert.DoesNotContain(secret, pdf.GetPage(1).Text);
            var proof = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(dest));
            Assert.True(proof.IsValid && proof.CoversCurrentRevision);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
        }
        finally { main.Close(); }
    });

    [Fact]
    public Task PreviewBeforeSigningShowsThePendingPageOrderAndSignsThePageReviewed() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        var red = "1 0 0 rg 0 0 240 180 re f";
        var original = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /OpenAction 7 0 R >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 240 180] /Resources << >> >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Contents 5 0 R >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /Annots [6 0 R] >>")),
            (5,B($"<< /Length {red.Length} >>\nstream\n{red}\nendstream")),
            (6,B("<< /Type /Annot /Subtype /Text /Rect [4 4 15 15] /F 2 /Contents (Comentário oculto) /AA << /E 7 0 R >> >>")),
            (7,B("<< /S /JavaScript /JS () >>")),
            (8,B("<< /S /Launch /F (unused.txt) >>"))]);
        File.WriteAllBytes(f.Source, original);
        var standalone = SignaturePreviewReport.Inspect(f.Source, default);
        Assert.Equal(1, standalone["Ações JavaScript"]);
        Assert.Equal(1, standalone["Anotações com visibilidade restrita"]);
        Assert.Equal(2, standalone.Count);
        await f.Open();
        var thumbs = f.Vm.Thumbnails!;
        thumbs.SelectedIndex = 0;
        thumbs.MoveDownCommand.Execute(null);
        thumbs.SelectedIndex = 1;
        Assert.Equal(new[] { 1, 0 }, thumbs.Items.Select(p => p.PageIndex));
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, ShowActivated = false, ShowInTaskbar = false };
        static int Center(Image image)
        {
            var bitmap = Assert.IsAssignableFrom<BitmapSource>(image.Source);
            int[] pixel = new int[1];
            bitmap.CopyPixels(new Int32Rect(bitmap.PixelWidth/2, bitmap.PixelHeight/2, 1, 1), pixel, 4, 0);
            return pixel[0] & 0xffffff;
        }
        try
        {
            main.Show();
            f.Vm.OpenInspectorTabCommand.Execute("Seguranca");
            main.UpdateLayout();
            Assert.True(main.SignaturePreviewButton.IsVisible);
            var open = main.Dispatcher.InvokeAsync(() => main.SignaturePreviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            await WaitFor(() => main.OwnedWindows.OfType<AttachmentPreviewWindow>().Any());
            var preview = main.OwnedWindows.OfType<AttachmentPreviewWindow>().Single();
            try
            {
                await WaitFor(() => preview.PageImage.Source != null && preview.ReportText.Text.Contains("JavaScript"));
                Assert.Contains("visibilidade restrita", preview.ReportText.Text);
                Assert.Equal("Página 2 de 2", preview.Status.Text);
                Assert.Equal(0xff0000, Center(preview.PageImage));
                preview.PreviewZoom.SelectedIndex = 3;
                await WaitFor(() => preview.PageImage.Width > 1200 && preview.PreviewZoom.IsEnabled);
                Assert.Equal(0xff0000, Center(preview.PageImage));
                preview.Previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitFor(() => preview.Status.Text == "Página 1 de 2");
                Assert.Equal(0xffffff, Center(preview.PageImage));
                Assert.Equal(original, File.ReadAllBytes(f.Source));
            }
            finally { preview.Close(); }
            await open;
            await WaitFor(() => !f.Vm.IsBusy);
            Assert.True(f.Vm.HasUnsavedEdits);
            using var key = ECDsa.Create();
            var request = new CertificateRequest("CN=Teste de revisão", key, HashAlgorithmName.SHA256);
            using var cert = request.CreateSelfSigned(DateTimeOffset.Now.AddHours(-1), DateTimeOffset.Now.AddHours(1));
            await f.Vm.SignWithCertificateAsync(cert);
            Assert.False(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage ?? f.Vm.StatusText);
            Assert.Equal(1, Assert.Single(AcroFormEngine.ReadFields(f.Source)).PageIndex);
            var sig = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(f.Source));
            Assert.True(sig.IsValid && sig.CoversCurrentRevision);
        }
        finally { main.Close(); }
    });
}
