using System.Text;
using PDFStudio.App;
using PDFStudio.App.ViewModels;
using PDFStudio.Security;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Exceptions;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task LocalSecurityPolicyAppliesOnlyItsPermissionsAcrossDocuments() => Sta(async () =>
    {
        using var f = new Fixture();
        var model = new ProtectPdfViewModel(new PdfProtector(), new PdfUnprotector(), f.Dialogs);
        var window = new ProtectPdfWindow(model);
        var path = Path.Combine(f.Folder, "Leitura.pdfpolitica");
        window.Inicializar(f.Source);
        window.OpenPasswordBox.Password = "segredo-qa";
        model.AllowPrint = model.AllowCopy = model.AllowEdit = model.Use256Bits = model.EncryptMetadata = false;
        model.SavePolicy(path);
        var saved = File.ReadAllText(path);
        Assert.DoesNotContain("segredo-qa", saved);
        Assert.DoesNotContain("source.pdf", saved);
        var other = new ProtectPdfViewModel(new PdfProtector(), new PdfUnprotector(), f.Dialogs);
        var target = new ProtectPdfWindow(other);
        try
        {
            target.Inicializar(f.Other);
            target.Inicializar(f.Other);
            var output = Assert.IsType<string>(other.DestinationPath);
            target.OwnerPasswordBox.Password = "dono-qa";
            other.LoadPolicy(path);
            Assert.Equal("dono-qa", target.OwnerPasswordBox.Password);
            Assert.Empty(target.OpenPasswordBox.Password);
            Assert.Equal(output, other.DestinationPath);
            Assert.Equal(f.Other, other.SourcePath);
            Assert.False(other.EncryptMetadata);
            var result = await other.ProtectAsync("leitura-qa", target.OwnerPasswordBox.Password);
            Assert.True(result.Sucesso, result.Mensagem);
            var json = System.Text.Json.Nodes.JsonNode.Parse(await ReadQpdfAsync("--password=leitura-qa", "--json", "--json-key=encrypt", output))!["encrypt"]!;
            Assert.Equal(128, (int)json["parameters"]!["bits"]!);
            var capabilities = json["capabilities"]!;
            Assert.False((bool)capabilities["printlow"]!);
            Assert.False((bool)capabilities["extract"]!);
            Assert.False((bool)capabilities["modifyother"]!);
            Assert.True((bool)capabilities["modifyforms"]!);

            other.AllowPrint = true;
            File.WriteAllText(path, "{\"Version\":1,\"AllowPrint\":false}");
            Assert.Throws<System.Text.Json.JsonException>(() => other.LoadPolicy(path));
            Assert.True(other.AllowPrint);
            File.WriteAllText(path, saved.Replace("\"Version\": 1", "\"Version\": 2"));
            Assert.Throws<InvalidDataException>(() => other.LoadPolicy(path));
            Assert.True(other.AllowPrint);
        }
        finally { window.Close(); target.Close(); }
    });

    [Fact]
    public Task TheProtectionDialogRatesTheTwoPasswordsSeparatelyAndClearsTheRatingsWithTheFields() => Sta(() =>
    {
        using var f = new Fixture();
        var model = new ProtectPdfViewModel(new PdfProtector(), new PdfUnprotector(), f.Dialogs);
        var window = new ProtectPdfWindow(model) { Width = 350, Height = 375, Left = -16000, Top = -16000, ShowInTaskbar = false };
        try
        {
            window.Inicializar(f.Source);
            window.Show();
            window.UpdateLayout();
            Assert.True(window.OpenPasswordBox.ActualWidth > 100);
            window.OpenPasswordBox.Password = "ab12ab12ab12ab12";
            Assert.Contains("fraca", window.OpenStrength.Text);
            Assert.Empty(window.OwnerStrength.Text);
            window.OwnerPasswordBox.Password = "Chuva#Laranja74Janela";
            Assert.Contains("forte", window.OwnerStrength.Text);
            window.OpenPasswordBox.Password = "ventoNoBar";
            Assert.Contains("moderada", window.OpenStrength.Text);
            Assert.DoesNotContain("vento", window.OpenStrength.Text);
            Assert.DoesNotContain("Chuva", window.OwnerStrength.Text);
            window.Inicializar(f.Other);
            Assert.Empty(window.OpenStrength.Text);
            Assert.Empty(window.OwnerStrength.Text);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task XmpCanBeIndexedWithoutAPasswordOnlyWhenRequestedAndPageTextRemainsEncrypted(bool encryptMetadata) => Sta(async () =>
    {
        using var f = new Fixture();
        const string publicMarker = "Catalogo-XMP-2718";
        const string privateMarker = "Conteudo-reservado-9401";
        static byte[] B(string text) => Encoding.ASCII.GetBytes(text);
        static byte[] Stream(string text, string props = "") => B($"<< {props} /Length {text.Length} >>\nstream\n{text}\nendstream");
        string xmp = $"<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><rdf:Description xmlns:dc='http://purl.org/dc/elements/1.1/' dc:title='{publicMarker}'/></rdf:RDF></x:xmpmeta>";
        var original = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /Metadata 6 0 R >>")), (2, B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 150] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")),
            (4, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")), (5, Stream($"BT /F1 15 Tf 16 105 Td ({privateMarker}) Tj ET")),
            (6, Stream(xmp, "/Type /Metadata /Subtype /XML")) ]);
        File.WriteAllBytes(f.Source, original);
        var protection = new ProtectPdfViewModel(new PdfProtector(), new PdfUnprotector(), f.Dialogs) { SourcePath = f.Source, DestinationPath = f.Other };
        Assert.True(protection.EncryptMetadata);
        protection.EncryptMetadata = encryptMetadata;
        var result = await protection.ProtectAsync("leitor-qa", "autor-qa");
        Assert.True(result.Sucesso, result.Mensagem);
        var raw = Encoding.Latin1.GetString(File.ReadAllBytes(f.Other));
        Assert.Equal(!encryptMetadata, raw.Contains(publicMarker, StringComparison.Ordinal));
        Assert.DoesNotContain(privateMarker, raw);
        Assert.Throws<PdfDocumentEncryptedException>(() => PdfDocument.Open(f.Other));
        using var reader = PdfDocument.Open(f.Other, new ParsingOptions { Password = "leitor-qa" });
        Assert.Equal(privateMarker, reader.GetPage(1).Text);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });
}
