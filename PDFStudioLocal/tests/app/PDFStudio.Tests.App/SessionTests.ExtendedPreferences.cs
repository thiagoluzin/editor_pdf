using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.Core.Signatures;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task GeneralPreferencesPersistHistoryStartupHandToolAndAddressDetection() => Sta(async () =>
    {
        await using var scope = new Fixture();
        var history = new DocumentHistory(Path.Combine(scope.Folder, "history.json"));
        await using var f = new Fixture(history);
        await f.Open();

        var preferences = new DocumentPreferencesWindow(history) { Left = -16000, ShowInTaskbar = false };
        preferences.Loaded += (_, _) =>
        {
            preferences.Categories.SelectedItem = preferences.GeneralTab;
            Assert.True(preferences.KeepHistoryCheck.IsChecked);
            Assert.False(preferences.RestoreSessionCheck.IsChecked);
            Assert.False(preferences.DefaultHandToolCheck.IsChecked);
            Assert.True(preferences.DetectAddressesCheck.IsChecked);

            preferences.RestoreSessionCheck.IsChecked = true;
            preferences.KeepHistoryCheck.IsChecked = false;
            Assert.False(preferences.RestoreSessionCheck.IsEnabled);
            Assert.False(preferences.RestoreSessionCheck.IsChecked);

            preferences.KeepHistoryCheck.IsChecked = true;
            Assert.True(preferences.RestoreSessionCheck.IsEnabled);
            preferences.RestoreSessionCheck.IsChecked = true;
            preferences.DefaultHandToolCheck.IsChecked = true;
            preferences.DetectAddressesCheck.IsChecked = false;
            preferences.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        Assert.True(preferences.ShowDialog());

        Assert.False(f.Vm.Viewer!.DetectTextAddresses);
        Assert.True(f.Vm.GeneralDefaults.DefaultHandTool);
        Assert.True(f.Vm.GeneralDefaults.RestoreAtStartup);

        var reopened = new DocumentHistory(Path.Combine(scope.Folder, "history.json"));
        var saved = reopened.Read().General;
        Assert.True(saved.HistoryEnabled);
        Assert.True(saved.RestoreAtStartup);
        Assert.True(saved.DefaultHandTool);
        Assert.False(saved.DetectTextAddresses);

        await using var next = new Fixture(reopened);
        Assert.True(await next.Vm.OpenInNewTabAsync(next.Other));
        Assert.True(next.Vm.Viewer!.UseHandTool);
        Assert.False(next.Vm.Viewer.DetectTextAddresses);
    });

    [Fact]
    public Task IdentityAndSignaturePreferencesPersistAndControlSignatureDefaultsAndVerification() => Sta(async () =>
    {
        await using var scope = new Fixture();
        var history = new DocumentHistory(Path.Combine(scope.Folder, "history.json"));
        await using var f = new Fixture(history);

        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Assinatura de Preferências", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1));
        PdfDigitalSigner.SignPdf(f.Other, f.Source, cert, "Conferido");

        bool rejectedInvalidTimestamp = false;
        var preferences = new DocumentPreferencesWindow(history) { Left = -16000, ShowInTaskbar = false };
        preferences.Loaded += (_, _) =>
        {
            preferences.Categories.SelectedItem = preferences.IdentityTab;
            preferences.IdentityNameBox.Text = "Marina Costa";
            preferences.IdentityTitleBox.Text = "Gerente Jurídica";
            preferences.IdentityOrgBox.Text = "Escritório Central";
            preferences.IdentityUnitBox.Text = "Contratos";
            preferences.IdentityEmailBox.Text = "marina@exemplo.local";

            preferences.Categories.SelectedItem = preferences.SignaturesTab;
            preferences.SignatureVerifyOnOpenCheck.IsChecked = false;
            preferences.SignatureDigestChoice.SelectedItem = "SHA-512";
            preferences.SignatureFormatChoice.SelectedValue = "PKCS7";
            preferences.SignatureDefaultReasonBox.Text = "Aprovação contratual";
            preferences.SignatureDefaultLocationBox.Text = "São Paulo, BR";
            preferences.SignatureTimestampUrlBox.Text = "ftp://invalido";
            preferences.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            rejectedInvalidTimestamp = preferences.IsVisible &&
                preferences.ValidationMessage.Text.Contains("HTTP", StringComparison.OrdinalIgnoreCase);

            preferences.SignatureTimestampUrlBox.Text = "https://tsa.exemplo.local/ts";
            preferences.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        Assert.True(preferences.ShowDialog());
        Assert.True(rejectedInvalidTimestamp);

        Assert.Equal("Marina Costa", f.Vm.UserIdentity.Name);
        Assert.Equal("marina@exemplo.local", f.Vm.SignatureContact);
        Assert.Equal("SHA-512", f.Vm.SignatureDigest);
        Assert.True(f.Vm.UseCompatibilitySignature);
        Assert.Equal("Aprovação contratual", f.Vm.SignatureReason);
        Assert.Equal("São Paulo, BR", f.Vm.SignatureLocation);
        Assert.Equal("https://tsa.exemplo.local/ts", f.Vm.SignatureTimestampServerUrl);
        Assert.False(f.Vm.VerifySignaturesOnOpen);

        await f.Open();
        await f.Vm.SignatureCheck;
        Assert.True(f.Vm.TemAssinatura);
        Assert.Contains("desativada", f.Vm.SignatureStatusText, StringComparison.OrdinalIgnoreCase);

        await f.Vm.VerifyDigitalSignaturesCommand.ExecuteAsync(null);
        await f.Vm.SignatureCheck;
        Assert.Contains("Assinatura", f.Vm.SignatureStatusText);

        var reloaded = new DocumentHistory(Path.Combine(scope.Folder, "history.json")).Read();
        Assert.Equal("Marina Costa", reloaded.Identity.Name);
        Assert.Equal("Contratos", reloaded.Identity.OrganizationUnit);
        Assert.Equal("marina@exemplo.local", reloaded.Identity.Email);
        Assert.False(reloaded.Signatures.VerifyOnOpen);
        Assert.Equal("SHA-512", reloaded.Signatures.Digest);
        Assert.True(reloaded.Signatures.UseCompatibilityFormat);
        Assert.Equal("Aprovação contratual", reloaded.Signatures.DefaultReason);
        Assert.Equal("São Paulo, BR", reloaded.Signatures.DefaultLocation);
        Assert.Equal("https://tsa.exemplo.local/ts", reloaded.Signatures.TimestampServerUrl);
    });

    [Fact]
    public Task FullScreenPreferencesPersistAndControlLoopClickAndEscapeBehavior() => Sta(async () =>
    {
        await using var scope = new Fixture();
        var history = new DocumentHistory(Path.Combine(scope.Folder, "history.json"));
        await using var f = new Fixture(history);
        await f.Open();

        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services)
            { Left = -16000, Top = -16000, ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
        try
        {
            main.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

            var preferences = new DocumentPreferencesWindow(history) { Left = -16000, ShowInTaskbar = false };
            preferences.Loaded += (_, _) =>
            {
                preferences.Categories.SelectedItem = preferences.FullScreenTab;
                preferences.FullScreenAdvanceBox.Text = "12";
                preferences.FullScreenLoopCheck.IsChecked = true;
                preferences.FullScreenClickCheck.IsChecked = false;
                preferences.FullScreenEscapeCheck.IsChecked = false;
                preferences.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            Assert.True(preferences.ShowDialog());

            Assert.Equal(12, f.Vm.FullScreenDefaults.AdvanceSeconds);
            Assert.True(f.Vm.FullScreenDefaults.Loop);
            Assert.False(f.Vm.FullScreenDefaults.ClickToAdvance);
            Assert.False(f.Vm.FullScreenDefaults.EscapeExits);

            Assert.True(((MenuItem)main.FindName("PresentationLoop")).IsChecked);
            Assert.False(((MenuItem)main.FindName("PresentationClick")).IsChecked);

            ((MenuItem)main.FindName("FullScreenItem")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.True(f.Vm.ReadingMode);

            var source = PresentationSource.FromVisual(main)!;
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape)
                { RoutedEvent = UIElement.PreviewKeyDownEvent };
            main.RaiseEvent(escape);
            Assert.True(f.Vm.ReadingMode);

            var f11 = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.F11)
                { RoutedEvent = UIElement.PreviewKeyDownEvent };
            main.RaiseEvent(f11);
            Assert.False(f.Vm.ReadingMode);

            var reloaded = new DocumentHistory(Path.Combine(scope.Folder, "history.json")).Read().FullScreen;
            Assert.Equal(12, reloaded.AdvanceSeconds);
            Assert.True(reloaded.Loop);
            Assert.False(reloaded.ClickToAdvance);
            Assert.False(reloaded.EscapeExits);
        }
        finally { main.Close(); }
    });
}
