using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Signatures;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private static byte[] BuildTwoSignatureFieldsPdfForSession()
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string content = "BT /F1 12 Tf 40 700 Td (Documento com dois campos) Tj ET";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R 7 0 R] >> >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R /Annots [6 0 R 7 0 R] >>")),
            (4, B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6, B("<< /Type /Annot /Subtype /Widget /FT /Sig /T (Sig1) /Rect [40 600 220 650] /P 3 0 R /F 4 >>")),
            (7, B("<< /Type /Annot /Subtype /Widget /FT /Sig /T (Sig2) /Rect [260 600 440 650] /P 3 0 R /F 4 >>")),
        ]);
    }

    [Fact]
    public Task TimestampServerProfilesAndPadesBtSigningRoundTripThroughPreferencesAndViewer() => Sta(async () =>
    {
        await using var scope = new Fixture();
        var history = new DocumentHistory(Path.Combine(scope.Folder, "history.json"));
        await using var f = new Fixture(history);
        await f.Open();

        using var tsa = new LocalRfc3161TsaServer
        {
            TimestampTime = new DateTimeOffset(2026, 7, 1, 9, 45, 0, TimeSpan.Zero)
        };

        var preferences = new DocumentPreferencesWindow(history) { Left = -16000, ShowInTaskbar = false };
        preferences.Loaded += (_, _) =>
        {
            preferences.Categories.SelectedItem = preferences.SignaturesTab;
            preferences.SignatureTimestampUrlBox.Text = "https://tsa-reserva.exemplo.local/ts";
            preferences.TimestampServerNameBox.Text = "TSA Reserva";
            preferences.AddTimestampServerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            preferences.SignatureTimestampUrlBox.Text = tsa.Url;
            preferences.TimestampServerNameBox.Text = "TSA Loopback";
            preferences.AddTimestampServerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            preferences.TimestampServerList.SelectedIndex = 1;
            preferences.SetDefaultTimestampServerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            preferences.IncludeTimestampOnSignCheck.IsChecked = true;
            preferences.VerificationTimeChoice.SelectedValue = SignatureVerificationTimeMode.Timestamp.ToString();
            preferences.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        Assert.True(preferences.ShowDialog());

        var reloaded = new DocumentHistory(Path.Combine(scope.Folder, "history.json")).Read().Signatures;
        Assert.Equal(2, reloaded.NormalizedServers.Count);
        Assert.Equal(tsa.Url, reloaded.EffectiveTimestampUrl);
        Assert.True(reloaded.IncludeTimestampOnSign);
        Assert.Equal(SignatureVerificationTimeMode.Timestamp, reloaded.VerificationTimeMode);

        Assert.True(f.Vm.IncludeSignatureTimestamp);
        Assert.Equal(tsa.Url, f.Vm.SignatureTimestampServerUrl);
        Assert.Equal(SignatureVerificationTimeMode.Timestamp, f.Vm.SignatureVerificationTimeMode);

        using var key = RSA.Create(2048);
        var req = new CertificateRequest("CN=PAdES B-T App", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(5));

        await f.Vm.SignWithCertificateAsync(cert);
        await WaitFor(() => !f.Vm.IsBusy && f.Vm.TemAssinatura);

        var proof = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(f.Source));
        Assert.True(proof.IsValid, proof.StatusSummary);
        Assert.True(proof.HasSignatureTimestamp);
        Assert.Equal(new DateTimeOffset(2026, 7, 1, 9, 45, 0, TimeSpan.Zero), proof.Timestamp);
        Assert.Equal(1, tsa.RequestCount);
    });

    [Fact]
    public Task SignedRevisionsWindowSwitchesVerificationTimeBetweenNowTimestampSigningTimeAndCustomDate() => Sta(async () =>
    {
        using var f = new Fixture();
        var certStart = DateTimeOffset.UtcNow.AddHours(-3);
        var certEnd = DateTimeOffset.UtcNow.AddHours(3);
        using var key = RSA.Create(2048);
        var req = new CertificateRequest("CN=Janela Temporal App", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = req.CreateSelfSigned(certStart, certEnd);

        var tsaInstant = DateTimeOffset.UtcNow.AddMinutes(-20);
        using var tsa = new LocalRfc3161TsaServer(certStart.AddDays(-1), certEnd.AddDays(10))
        {
            TimestampTime = tsaInstant
        };

        var signedPath = Path.Combine(f.Folder, "revisao-temporal.pdf");
        PdfDigitalSigner.SignPdf(
            f.Source,
            signedPath,
            cert,
            usePades: false,
            timestampProvider: (sig, hash) => Rfc3161TimestampClient.RequestToken(tsa.Url, sig, hash));

        var window = new SignedRevisionsWindow(signedPath, signedPath, "temporal.pdf")
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -20000
        };
        window.Show();
        try
        {
            var list = (ListBox)window.FindName("Signatures");
            await WaitFor(() => list.Items.Count == 1 &&
                list.SelectedItem is PdfSignatureVerificationResult { VerificationTimeSource: "hora atual" });

            var combo = (ComboBox)window.FindName("VerificationTimeChoice");
            combo.SelectedValue = SignatureVerificationTimeMode.Timestamp.ToString();
            await WaitFor(() => list.SelectedItem is PdfSignatureVerificationResult
            {
                VerificationTimeSource: "carimbo do tempo",
                CertificateValidAtVerificationTime: true
            });

            combo.SelectedValue = SignatureVerificationTimeMode.SigningTime.ToString();
            await WaitFor(() => list.SelectedItem is PdfSignatureVerificationResult
            {
                VerificationTimeSource: "hora da assinatura",
                CertificateValidAtVerificationTime: true
            });

            combo.SelectedValue = SignatureVerificationTimeMode.Custom.ToString();
            var customBox = (TextBox)window.FindName("CustomVerificationTimeBox");
            Assert.Equal(Visibility.Visible, customBox.Visibility);
            customBox.Text = certEnd.ToLocalTime().AddMonths(6).ToString("yyyy-MM-dd HH:mm");
            ((Button)window.FindName("ReverifySignaturesButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            await WaitFor(() => list.SelectedItem is PdfSignatureVerificationResult
            {
                VerificationTimeSource: "data personalizada",
                CertificateValidAtVerificationTime: false
            });
            var customItem = Assert.IsType<PdfSignatureVerificationResult>(list.SelectedItem);
            Assert.Contains("fora da validade", customItem.StatusSummary);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task ClearSignatureRemovesSelectedOrAllSignaturesWithoutMutatingSourceFile() => Sta(async () =>
    {
        await using var f = new Fixture();
        var templatePdf = Path.Combine(f.Folder, "campos.pdf");
        await File.WriteAllBytesAsync(templatePdf, BuildTwoSignatureFieldsPdfForSession());

        using var key = RSA.Create(2048);
        var req = new CertificateRequest("CN=Limpar Campo", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(5));

        PdfDigitalSigner.SignField(templatePdf, f.Source, cert, "Sig1", 0);
        PdfDigitalSigner.SignField(f.Source, f.Source, cert, "Sig2", 0);
        var originalBytes = await File.ReadAllBytesAsync(f.Source);

        f.Dialogs.Answer = MessageBoxResult.Yes;
        await f.Open();

        // 1. Limpar apenas o campo selecionado (Sig1)
        f.Vm.SelectedFormField = Assert.Single(f.Vm.FormFields, field => field.Name == "Sig1");
        Assert.True(f.Vm.CanClearSelectedSignature);
        Assert.True(f.Vm.ClearSelectedSignatureCommand.CanExecute(null));

        var clearedOne = Path.Combine(f.Folder, "limpo-sig1.pdf");
        f.Dialogs.Destination = clearedOne;
        await f.Vm.ClearSelectedSignatureCommand.ExecuteAsync(null);
        await WaitFor(() => !f.Vm.IsBusy && File.Exists(clearedOne));

        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(f.Source));
        var remaining = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(clearedOne));
        Assert.Equal("Sig2", remaining.FieldName);
        Assert.True(remaining.IsValid);
        Assert.False(Assert.Single(f.Vm.FormFields, field => field.Name == "Sig1").IsSigned);

        // 2. Limpar todas as assinaturas digitais restantes
        Assert.True(f.Vm.ClearAllSignaturesCommand.CanExecute(null));
        var clearedAll = Path.Combine(f.Folder, "limpo-todos.pdf");
        f.Dialogs.Destination = clearedAll;
        await f.Vm.ClearAllSignaturesCommand.ExecuteAsync(null);
        await WaitFor(() => !f.Vm.IsBusy && File.Exists(clearedAll));

        Assert.False(f.Vm.TemAssinatura);
        Assert.Empty(PdfDigitalSigner.VerifyPdfSignatures(clearedAll));
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(f.Source));

        // 3. Limpar assinatura visual não salva (Fill & Sign)
        f.Vm.FillSignSignatureCommand.Execute(null);
        Assert.True(f.Vm.HasUnsavedEdits);
        Assert.True(f.Vm.CanClearAnySignature);
        await f.Vm.ClearAllSignaturesCommand.ExecuteAsync(null);
        Assert.Empty(f.Vm.PageAnnotations);
    });

    [Fact]
    public Task ProtectedViewBlocksEditsLinksAndAttachmentsForUntrustedFilesUntilEnabledOrTrusted() => Sta(async () =>
    {
        await using var scope = new Fixture();
        var history = new DocumentHistory(Path.Combine(scope.Folder, "history.json"));
        history.UpdateWebsiteAccess(s => s.Mode = WebsiteDecision.Allow);
        await using var f = new Fixture(history);

        var untrustedDir = Directory.CreateTempSubdirectory("pdfstudio-untrusted-");
        try
        {
            var untrustedPdf = Path.Combine(untrustedDir.FullName, "externo.pdf");
            File.Copy(f.Source, untrustedPdf, overwrite: true);
            File.WriteAllText(untrustedPdf + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");

            var cleanDirPdf = Path.Combine(untrustedDir.FullName, "outro.pdf");
            File.Copy(f.Other, cleanDirPdf, overwrite: true);

            using var services = new ServiceCollection().BuildServiceProvider();
            var main = new MainWindow(f.Vm, services)
            {
                Left = -16000,
                Top = -16000,
                ShowActivated = false,
                ShowInTaskbar = false,
                Opacity = 0
            };
            bool externalLaunched = false;
            main.LaunchExternalAddress = _ => externalLaunched = true;

            try
            {
                main.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

                await f.Vm.OpenFileAsync(untrustedPdf);
                await WaitFor(() => f.Vm.HasDocument && !f.Vm.IsBusy);

                Assert.True(f.Vm.IsProtectedView);
                Assert.True(f.Vm.IsReadOnlyDocument);
                Assert.False(f.Vm.ShowChrome);
                Assert.Equal(Visibility.Visible, main.ProtectedViewNavigation.Visibility);
                Assert.False(f.Vm.SaveAsCommand.CanExecute(null));

                // Edição bloqueada no viewer
                f.Vm.Viewer!.IsEditMode = true;
                Assert.False(f.Vm.Viewer.IsEditMode);

                // Links externos bloqueados
                main.OpenExternalLink(main.PrimaryViewerControl, new Uri("https://exemplo.local/seguro"));
                Assert.False(externalLaunched);
                Assert.Contains("exibição protegida", f.Vm.StatusText, StringComparison.OrdinalIgnoreCase);

                // Anexos incorporados bloqueados
                var openEmbedded = typeof(MainWindow).GetMethod("OpenEmbeddedLink", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.NotNull(openEmbedded);
                openEmbedded!.Invoke(main, [
                    main.PrimaryViewerControl,
                    new EmbeddedPdfLink([new EmbeddedTargetStep(true, "payload.exe")], 0, null, null, "payload.exe")
                ]);
                Assert.Contains("Anexos incorporados estão bloqueados", f.Vm.StatusText);
                Assert.Empty(main.OwnedWindows.OfType<EmbeddedReaderWindow>());

                // "Habilitar recursos" libera edição e links nesta abertura
                main.EnableProtectedViewFeatures.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitFor(() => !f.Vm.IsProtectedView && !f.Vm.IsBusy);

                Assert.True(f.Vm.SaveAsCommand.CanExecute(null));
                Assert.True(f.Vm.ShowChrome);
                main.OpenExternalLink(main.PrimaryViewerControl, new Uri("https://exemplo.local/seguro"));
                Assert.True(externalLaunched);

                // Modo AllFiles ativa exibição protegida para pasta não confiável; "Confiar nesta pasta" persiste confiança
                Assert.True(history.UpdateProtectedView(_ => new ProtectedViewSettings(ProtectedViewMode.AllFiles)));
                f.Vm.ApplyDocumentPreferences(history.Read());

                await f.Vm.OpenFileAsync(cleanDirPdf);
                await WaitFor(() => f.Vm.HasDocument && !f.Vm.IsBusy);
                Assert.True(f.Vm.IsProtectedView);

                main.TrustProtectedViewFolder.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitFor(() => !f.Vm.IsProtectedView && !f.Vm.IsBusy);

                var persistedPv = new DocumentHistory(Path.Combine(scope.Folder, "history.json")).Read().ProtectedView;
                Assert.Contains(
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(untrustedDir.FullName)),
                    persistedPv.TrustedFolders ?? [],
                    StringComparer.OrdinalIgnoreCase);

                await f.Vm.OpenFileAsync(untrustedPdf);
                await WaitFor(() => f.Vm.HasDocument && !f.Vm.IsBusy);
                Assert.False(f.Vm.IsProtectedView);
            }
            finally
            {
                main.Close();
            }
        }
        finally
        {
            untrustedDir.Delete(true);
        }
    });
}
