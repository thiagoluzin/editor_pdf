using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using PDFStudio.Core.Signatures;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Compare;
using PDFStudio.App;
using System.Windows.Controls;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task OpeningSignedTabsVerifiesEachRevisionAndDistinguishesPendingAndPublishedChanges() => Sta(async () =>
    {
        using var f = new Fixture();
        var unsigned = Path.Combine(f.Folder, "sem assinatura.pdf");
        File.Copy(f.Source, unsigned);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Verificação local", key, HashAlgorithmName.SHA256);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1));
        PdfDigitalSigner.SignPdf(unsigned, f.Source, cert, "VISTORIA");
        var bytes = File.ReadAllBytes(f.Source);
        var changed = bytes.ToArray();
        int at = changed.AsSpan().IndexOf("/Reason (VISTORIA)"u8);
        Assert.True(at >= 0);
        changed[at + 9] = (byte)'H';
        File.WriteAllBytes(f.Other, changed);
        string appended = Path.Combine(f.Folder, "revisão posterior.pdf");
        File.WriteAllBytes(appended, bytes);
        File.AppendAllText(appended, "\n% observacao posterior\n", System.Text.Encoding.ASCII);
        await f.Open();
        var first = f.Vm.ActiveTab!;
        await f.Vm.SignatureCheck;
        Assert.Contains("Integridade confirmada", f.Vm.FaixaAssinatura);
        Assert.Contains("confiança não confirmada", f.Vm.FaixaAssinatura);
        f.Vm.NewBookmarkTitle = "Revisão em andamento";
        f.Vm.AddBookmarkCommand.Execute(null);
        Assert.Contains("alterações pendentes", f.Vm.FaixaAssinatura);
        Assert.True(await f.Vm.OpenInNewTabAsync(f.Other));
        await f.Vm.SignatureCheck;
        Assert.Contains("Assinatura inválida", f.Vm.FaixaAssinatura);
        Assert.DoesNotContain("Integridade confirmada", f.Vm.FaixaAssinatura);
        Assert.True(await f.Vm.OpenInNewTabAsync(appended));
        await f.Vm.SignatureCheck;
        Assert.Contains("alterações posteriores", f.Vm.FaixaAssinatura);
        Assert.True(await f.Vm.OpenInNewTabAsync(unsigned));
        Assert.Null(f.Vm.FaixaAssinatura);
        Assert.Empty(f.Vm.SignatureStatusText);
        f.Vm.SelectTabCommand.Execute(first);
        await f.Vm.SignatureCheck;
        Assert.Contains("alterações pendentes", f.Vm.FaixaAssinatura);
        Assert.Contains("Integridade confirmada", f.Vm.FaixaAssinatura);
        Assert.Equal(bytes, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task SigningATemporaryEditKeepsTheDestinationAndTheSignersUnicodeDetails() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-dates.pdf");
        var original = File.ReadAllBytes(f.Source);
        for (int i = 1; i <= 50; i++)
            File.WriteAllText(Path.Combine(f.Folder, i == 1 ? "source-editavel.pdf" : $"source-editavel-{i}.pdf"), "ocupado");
        await f.Open();
        var temporary = f.Vm.Viewer!.FilePath;
        Assert.True(EditableCopyPreparer.EhCopiaTemporaria(temporary));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Assinante de ensaio", key, HashAlgorithmName.SHA256);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var services = new ServiceCollection().BuildServiceProvider();
        var shell = new MainWindow(f.Vm, services) { Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            shell.Show();
            f.Vm.OpenInspectorTabCommand.Execute("Formularios");
            shell.ReasonBox.Text = "Conferência Ω";
            shell.LocationBox.Text = "São Paulo (Sé)";
            shell.ContactBox.Text = "Equipe • ramal 42";
            var field = f.Vm.FormFields.Single(w => w.Name == "DataEntrega");
            Assert.True(f.Vm.Viewer.UpdateFormField(field, "27/04/2030", false));
            var previous = File.ReadAllBytes(temporary);
            foreach (var save in new Func<Task>[] { () => f.Vm.SignWithCertificateAsync(cert),
                () => f.Vm.ConvertToPdfAComplianceCommand.ExecuteAsync(null), () => f.Vm.RunActionWizardCommand.ExecuteAsync(null) })
            {
                await save();
                Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "source-editavel.pdf"), f.Dialogs.SuggestedPdfPath);
                Assert.Equal(temporary, f.Vm.Viewer.FilePath);
                Assert.True(f.Vm.HasUnsavedEdits);
                Assert.Equal(previous, File.ReadAllBytes(temporary));
            }
            var destination = Path.Combine(f.Folder, "entrega assinada.pdf");
            f.Dialogs.Destination = destination;
            await f.Vm.SignWithCertificateAsync(cert);
            Assert.False(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage ?? f.Vm.StatusText);
            Assert.Equal(destination, f.Vm.Viewer.FilePath);
            var signature = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(destination));
            Assert.True(signature.IsValid && signature.CoversCurrentRevision);
            Assert.Equal("Conferência Ω", signature.Reason);
            Assert.Equal("São Paulo (Sé)", signature.Location);
            Assert.Equal("Equipe • ramal 42", signature.ContactInfo);
            Assert.Equal(3, signature.DeclaredDetails.Count());
            Assert.Contains(PDFStudio.Core.Forms.AcroFormEngine.ReadFields(destination), w => w.Name == "DataEntrega" && w.Value == "27/04/2030");
            Assert.Equal(original, File.ReadAllBytes(f.Source));
            Assert.Equal(previous, File.ReadAllBytes(temporary));
        }
        finally { shell.Close(); File.Delete(temporary); }
    });

    private static async Task<string> ReadQpdfAsync(params string[] arguments)
    {
        var start = new ProcessStartInfo(new QpdfTool().ExecutablePath!)
        {
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8,
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, await stderr);
        return await stdout;
    }

    [Fact]
    public Task SignedPdfShowsItsBannerAndConfirmedSavePreservesTheOriginalSignedRevision() => Sta(async () =>
    {
        using var f = new Fixture();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Teste de preservação", key, HashAlgorithmName.SHA256);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        PdfDigitalSigner.SignPdf(f.Other, f.Source, cert);
        var signed = File.ReadAllBytes(f.Source);
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, Top = -16000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            main.Show();
            Assert.True(main.SignedDocumentBar.IsVisible);
            f.Vm.NewBookmarkTitle = "Revisado";
            f.Vm.AddBookmarkCommand.Execute(null);
            f.Dialogs.Answer = MessageBoxResult.No;
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.Equal(signed, File.ReadAllBytes(f.Source));
            Assert.True(f.Vm.HasUnsavedEdits);
            f.Dialogs.Answer = MessageBoxResult.Yes;
            await f.Vm.SaveCommand.ExecuteAsync(null);
            var saved = File.ReadAllBytes(f.Source);
            Assert.True(saved.Length > signed.Length && saved.AsSpan().StartsWith(signed), f.Vm.StatusText);
            var result = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(f.Source));
            Assert.True(result.IsValid);
            Assert.False(result.CoversCurrentRevision);
            Assert.Equal(signed.Length, result.RevisionLength);
            Assert.True(main.SignedDocumentBar.IsVisible);
        }
        finally { main.Close(); }
    });

    [Theory]
    [InlineData("SHA256", "2.16.840.1.101.3.4.2.1", true)]
    [InlineData("SHA384", "2.16.840.1.101.3.4.2.2", true)]
    [InlineData("SHA512", "2.16.840.1.101.3.4.2.3", false)]
    public Task SignatureProfilesStoreTheChosenDigestAndAuthenticateTheSavedBytes(string digest, string expectedOid, bool pades) => Sta(async () =>
    {
        using var f = new Fixture();
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Revisão", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        string path = Path.Combine(f.Folder, "resultado.pdf");
        PdfDigitalSigner.SignPdf(f.Source, path, cert, digest: new HashAlgorithmName(digest), usePades: pades);
        byte[] bytes = await File.ReadAllBytesAsync(path);
        var pdf = System.Text.Encoding.Latin1.GetString(bytes);
        Assert.Contains(pades ? "/SubFilter /ETSI.CAdES.detached" : "/SubFilter /adbe.pkcs7.detached", pdf);
        var range = System.Text.RegularExpressions.Regex.Match(pdf, @"/ByteRange\s*\[\s*0\s+(\d+)\s+(\d+)\s+(\d+)\s*\]");
        Assert.True(range.Success);
        int first = int.Parse(range.Groups[1].Value), next = int.Parse(range.Groups[2].Value), last = int.Parse(range.Groups[3].Value);
        Assert.Equal(bytes.Length, next + last);
        byte[] cmsBytes = Convert.FromHexString(pdf[(first + 1)..(next - 1)]);
        var reader = new System.Formats.Asn1.AsnReader(cmsBytes, System.Formats.Asn1.AsnEncodingRules.DER);
        var cms = new System.Security.Cryptography.Pkcs.SignedCms(new System.Security.Cryptography.Pkcs.ContentInfo([.. bytes[..first], .. bytes[next..]]), true);
        cms.Decode(reader.ReadEncodedValue().ToArray());
        cms.CheckSignature(true);
        Assert.Equal(expectedOid, cms.SignerInfos[0].DigestAlgorithm.Value);
        var binding = cms.SignerInfos[0].SignedAttributes.Cast<CryptographicAttributeObject>()
            .SingleOrDefault(a => a.Oid.Value == "1.2.840.113549.1.9.16.2.47");
        if (pades)
        {
            var certId = new System.Formats.Asn1.AsnReader(binding!.Values[0].RawData, System.Formats.Asn1.AsnEncodingRules.DER);
            Assert.Equal(SHA256.HashData(cert.RawData), certId.ReadSequence().ReadSequence().ReadSequence().ReadOctetString());
        }
        else Assert.Null(binding);
        Assert.True(PdfDigitalSigner.VerifyPdfSignatures(path).Single().IsValid);
        Assert.Throws<ArgumentException>(() => PdfDigitalSigner.SignPdf(f.Source, path, cert, digest: HashAlgorithmName.SHA1));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task SigningIndexedPdfPreservesObjectGenerationsIdentifierAndOriginalRevision(bool compress) => Sta(async () =>
    {
        using var f = new Fixture();
        var encoding = System.Text.Encoding.Latin1;
        byte[] B(string s) => encoding.GetBytes(s);
        var original = encoding.GetString(PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] /MediaBox [0 0 300 250] /Resources << >> >>")),
            (3,B("<< /Type /Page /Parent 2 0 R >>")),
            (4,B("<< /Title (Contrato de teste) >>"))]));
        const string id = "FA272224A123457814BEFECC9832DCCC";
        original = original.Replace("/Size 5 /Root", $"/Size 5 /ID [<{id}> <{id}>] /Info 4 0 R /Root");
        foreach (var (number, generation) in new[] { (1,3), (3,2) })
        {
            int offset = original.IndexOf($"{number} 0 obj", StringComparison.Ordinal);
            original = original.Replace($"{number} 0 obj", $"{number} {generation} obj")
                .Replace($"{number} 0 R", $"{number} {generation} R")
                .Replace($"{offset:D10} 00000 n", $"{offset:D10} {generation:D5} n");
        }
        await File.WriteAllBytesAsync(f.Other, B(original));
        string document = f.Other;
        if (compress)
        {
            await ReadQpdfAsync("--object-streams=generate", f.Other, f.Source);
            document = f.Source;
        }
        var prefix = await File.ReadAllBytesAsync(document);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Ensaio", key, HashAlgorithmName.SHA256);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        var output = Path.Combine(f.Folder, "assinado.pdf");
        PdfDigitalSigner.SignPdf(document, output, cert);
        var signed = await File.ReadAllBytesAsync(output);
        Assert.True(signed.AsSpan().StartsWith(prefix));
        await ReadQpdfAsync("--check", output);
        var trailer = await ReadQpdfAsync("--show-object=trailer", output);
        Assert.Contains("/Info", trailer);
        Assert.Contains(id.ToLowerInvariant(), trailer.ToLowerInvariant());
        if (!compress) Assert.Contains("/Root 1 3 R", trailer);
        using var parsed = UglyToad.PdfPig.PdfDocument.Open(output);
        Assert.Equal("Contrato de teste", parsed.Information.Title);
        var proof = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(output));
        Assert.True(proof.CoversCurrentRevision && proof.IsValid, proof.StatusSummary);
    });

    [Fact]
    public Task DigitalIdentityCreatesProtectedPfxAndExportsOnlyItsPublicCertificate() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var pfx = Path.Combine(f.Folder, "titular.pfx");
        var cer = Path.Combine(f.Folder, "publico.cer");
        var window = new DigitalIdentityWindow(null);
        try
        {
            const string holder = "João Silva, Revisão";
            const string pass = "Senha temporária ø 6";
            window.Holder.Text = holder;
            window.Secret.Password = pass;
            window.ConfirmSecret.Password = "diferente";
            Assert.False(await window.SaveToAsync(pfx));
            Assert.False(File.Exists(pfx));
            window.ConfirmSecret.Password = pass;
            Assert.True(await window.SaveToAsync(pfx), window.Feedback.Text);
            var original = File.ReadAllBytes(pfx);
            window.Mode.SelectedIndex = 1;
            window.Secret.Password = "incorreta";
            Assert.False(await window.SaveToAsync(cer));
            Assert.False(File.Exists(cer));
            window.Secret.Password = pass;
            Assert.False(await window.SaveToAsync(pfx));
            Assert.True(await window.SaveToAsync(cer), window.Feedback.Text);
            Assert.Equal(original, File.ReadAllBytes(pfx));
            using var publicCert = X509CertificateLoader.LoadCertificateFromFile(cer);
            using var identity = PdfDigitalSigner.LoadPfx(pfx, pass);
            Assert.False(publicCert.HasPrivateKey);
            Assert.Equal(identity.Thumbprint, publicCert.Thumbprint);
            Assert.Equal(holder, publicCert.GetNameInfo(X509NameType.SimpleName, false));
            await f.Vm.SignWithCertificateAsync(identity);
            var signature = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(f.Source));
            Assert.True(signature.IsValid && signature.CoversCurrentRevision);
            Assert.Equal(publicCert.SerialNumber, signature.SerialNumber, ignoreCase: true);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task SigningAnExistingFieldUsesItsSharedOwnerAndKeepsBothWidgetsAndTheOtherField() => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string text) => System.Text.Encoding.ASCII.GetBytes(text);
        var original = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R 8 0 R] >> >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 300 220] /Resources << >> >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Annots [6 0 R 8 0 R] >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /Annots [7 0 R] >>")),
            (5,B("<< /FT /Sig /T (Aprovacao) /Kids [6 0 R 7 0 R] >>")),
            (6,B("<< /Type /Annot /Subtype /Widget /Parent 5 0 R /Rect [10 20 150 65] /P 3 0 R /F 4 >>")),
            (7,B("<< /Type /Annot /Subtype /Widget /Parent 5 0 R /Rect [60 95 270 150] /P 4 0 R /F 4 >>")),
            (8,B("<< /Type /Annot /Subtype /Widget /FT /Tx /T (Autor) /V (Original) /Rect [10 160 100 180] /P 3 0 R >>"))]);
        await File.WriteAllBytesAsync(f.Source, original);
        await f.Open();
        f.Vm.SelectedFormField = f.Vm.FormFields.Single(field => field.Name == "Aprovacao" && field.PageIndex == 1);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Assinante de teste", key, HashAlgorithmName.SHA256);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1),DateTimeOffset.UtcNow.AddHours(1));
        await f.Vm.SignWithCertificateAsync(cert);
        var proof = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(f.Source));
        Assert.True(proof.IsValid && proof.CoversCurrentRevision, proof.StatusSummary);
        Assert.Null(proof.Location);
        Assert.Null(proof.ContactInfo);
        var fields = PDFStudio.Core.Forms.AcroFormEngine.ReadFields(f.Source);
        Assert.Equal(3, fields.Count);
        Assert.Equal("Original", Assert.Single(fields, field => field.Name == "Autor").Value);
        Assert.All(fields.Where(field => field.Name == "Aprovacao"), field => Assert.Equal(5, field.ParentFieldObjectNumber));
        var signed = await File.ReadAllBytesAsync(f.Source);
        Assert.True(signed.AsSpan().StartsWith(original));
        Assert.Throws<InvalidOperationException>(() => PdfDigitalSigner.SignField(f.Source, f.Source, cert, "Aprovacao", 0));
        Assert.Equal(signed, await File.ReadAllBytesAsync(f.Source));
        using var doc = new PDFStudio.Rendering.PdfiumDocumentService().Open(f.Source);
        for (int i = 0; i < 2; i++)
        {
            using var bitmap = doc.RenderPage(i, 1);
            int x = i == 0 ? 145 : 265, y = bitmap.Height - (i == 0 ? 25 : 100);
            var color = bitmap.GetPixel(x, y);
            Assert.True(color.Blue > color.Red + 5, $"Página {i + 1}: {color}");
        }
    });

    [Fact]
    public Task ExternalDocumentTimestampChecksThePageBytesAndDistinguishesOfflineTrust() => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var source = Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/rfc3161-document.pdf");
        var report = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(source));
        Assert.True(report.IsValid, report.StatusSummary);
        Assert.True(report.CoversCurrentRevision);
        Assert.NotNull(report.Timestamp);
        Assert.False(report.TimestampTrustedByWindows);
        var bytes = await File.ReadAllBytesAsync(source);
        int width = bytes.AsSpan().IndexOf("300 400"u8);
        Assert.True(width >= 0);
        bytes[width] = (byte)'4';
        await File.WriteAllBytesAsync(f.Other, bytes);
        var changed = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(f.Other));
        Assert.False(changed.IsValid);
        Assert.Null(changed.Timestamp);
    });

    [Fact]
    public Task ViewAndCompareTheExactRevisionCoveredByTheSelectedSignature() => Sta(async () =>
    {
        using var f = new Fixture();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Revisões de teste", key, HashAlgorithmName.SHA256);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1));
        var first = Path.Combine(f.Folder, "primeira.pdf");
        PdfDigitalSigner.SignPdf(f.Other, first, cert);
        var pages = new PageSequence(1);
        pages.ApplyInsertBlank(1);
        new IncrementalPatchWriter().Apply(first, f.Other, [], pages, permitirPerdaDeAssinatura: true);
        var current = Path.Combine(f.Folder, "assinado-duas-vezes.pdf");
        PdfDigitalSigner.SignPdf(f.Other, current, cert);
        var window = new SignedRevisionsWindow(current, current, "contrato.pdf") { ShowActivated = false, ShowInTaskbar = false, Left = -20000 };
        window.Show();
        try
        {
            var list = (ListBox)window.FindName("Signatures");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (list.Items.Count != 2) await Task.Delay(20, timeout.Token);
            var selected = Assert.IsType<PdfSignatureVerificationResult>(list.SelectedItem);
            var details = Assert.IsType<SigningCertificateDetails>(window.CertificateDetails.DataContext);
            Assert.Equal(cert.Subject, details.Subject);
            Assert.Equal(cert.Issuer, details.Issuer);
            Assert.Equal(cert.GetCertHashString(HashAlgorithmName.SHA256), details.Sha256);
            Assert.Equal("?", selected.StatusIcon);
            Assert.Contains("Integridade confirmada", selected.StatusLabel);
            Assert.True(((Button)window.FindName("ViewRevision")).IsEnabled);
            Assert.True(((Button)window.FindName("CompareRevision")).IsEnabled);
            Assert.False(selected.CoversCurrentRevision);
            var extracted = Path.Combine(f.Folder, "revisao.pdf");
            PdfDigitalSigner.CopySignedRevision(current, selected, extracted, default);
            Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(extracted));
            Assert.True(Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(extracted)).CoversCurrentRevision);
            var report = DocumentCompareEngine.CompareRawFiles(current, extracted);
            Assert.True(report.ChangedPageCount >= 1);
            Assert.True(report.Pages[1].HasChanges);
            list.SelectedIndex = 1;
            Assert.True(((PdfSignatureVerificationResult)list.SelectedItem).CoversCurrentRevision);
            var modified = File.ReadAllBytes(current);
            modified[6] = (byte)'9';
            File.WriteAllBytes(f.Other, modified);
            var invalid = PdfDigitalSigner.VerifyPdfSignatures(f.Other);
            Assert.All(invalid, result => { Assert.Equal("✕", result.StatusIcon); Assert.Null(result.Certificate); });
            var refused = Path.Combine(f.Folder, "recusado.pdf");
            Assert.Throws<InvalidDataException>(() => PdfDigitalSigner.CopySignedRevision(f.Other, selected, refused, default));
            Assert.False(File.Exists(refused));
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task StandardSignaturesCoverTheSavedRevisionAndCanBeReadByAnotherEngine() => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var foreign = Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/signed-by-pdfcraft.pdf");
        var existing = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(foreign));
        Assert.True(existing.IsValid, existing.StatusSummary);
        Assert.True(existing.CoversCurrentRevision);
        Assert.False(existing.TrustedByWindows);
        var first = Path.Combine(f.Folder, "primeira.pdf");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Assinatura de teste", key, HashAlgorithmName.SHA256);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(2));
        PdfDigitalSigner.SignPdf(f.Source, first, cert);
        PdfDigitalSigner.SignPdf(first, f.Other, cert);
        var reports = PdfDigitalSigner.VerifyPdfSignatures(f.Other);
        Assert.Equal(2, reports.Count);
        Assert.All(reports, r => Assert.True(r.IsValid, r.StatusSummary));
        Assert.Single(reports, r => r.CoversCurrentRevision);
        var steps = Path.Combine(f.Folder, "verificar.json");
        await File.WriteAllTextAsync(steps, """[{"tool":"doc_open","args":{"path":"primeira.pdf"}},{"tool":"sign_list","args":{"doc":1}}]""");
        var options = new ProcessStartInfo(Path.Combine(root.FullName, "native/pdfcraft-cli/pdfcraft-cli.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = f.Folder, RedirectStandardOutput = true,
            ArgumentList = { "run", "--script", steps, "--root", f.Folder, "--report" }
        };
        using var process = Process.Start(options)!;
        var reply = JsonNode.Parse(await process.StandardOutput.ReadToEndAsync())!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        var signature = reply["steps"]![1]!["result"]![0]!["signatures"]![0]!;
        Assert.Equal("unknown", (string?)signature["status"]);
        Assert.Equal("none", (string?)signature["modification"]);
        Assert.Contains("ECDSA", ((string?)signature["algorithm"])!.ToUpperInvariant());
    });
}
