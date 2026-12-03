using System.IO;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.Analysis;
using PDFStudio.App;
using PDFStudio.Core.Compliance;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task LockedPrintProfileSurvivesExchangeAndRunsCorrections() => Sta(async () =>
    {
        await using var f = new Fixture();
        File.WriteAllBytes(f.Source, ProductionBoxPdf());
        var library = Path.Combine(f.Folder, "profiles");
        var path = Path.Combine(f.Folder, "exchange.json");
        var output = Path.Combine(f.Folder, "corrected.pdf");
        PrintInspectionWindow Open() => new(f.Source, null, output, library) { Left = -16000, ShowInTaskbar = false };
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        const string secret = "senha de exemplo";
        var sender = Open();
        try
        {
            sender.Presets.SelectedItem = sender.Presets.Items.Cast<PrintInspectionProfile>().Single(p => p.BoxRules == PrintBoxRule.All);
            sender.ProfilePassword.Password = secret;
            Click(sender.LockAction);
            Assert.True(sender.RuleFields.IsEnabled);
            sender.ProfilePassword.Password = sender.ConfirmPassword.Password = secret;
            Click(sender.LockAction);
            Assert.False(sender.RuleFields.IsEnabled);
            sender.ExportProfileFile(path);
            var bytes = File.ReadAllBytes(path);
            Assert.DoesNotContain(secret, File.ReadAllText(path));
            sender.Presets.SelectedIndex = 0;
            Assert.Throws<InvalidOperationException>(() => sender.ExportProfileFile(path));
            Assert.Equal(bytes, File.ReadAllBytes(path));
            sender.ImportProfileFile(path);
            sender.ImportProfileFile(path);
            Assert.Single(sender.ImportedProfiles.Items.Cast<object>());
            var corrupt = Path.Combine(f.Folder, "alterado.json");
            File.WriteAllText(corrupt, File.ReadAllText(path).Replace("\"BoxRules\": 15", "\"BoxRules\": 0"));
            Assert.Throws<InvalidDataException>(() => sender.ImportProfileFile(corrupt));
        }
        finally { sender.Close(); }
        var recipient = Open();
        try
        {
            recipient.Show();
            recipient.ImportedProfiles.SelectedIndex = 0;
            Assert.True(recipient.ProfileName.IsReadOnly);
            recipient.ProfilePassword.Password = "outra";
            Click(recipient.LockAction);
            Assert.False(recipient.RuleFields.IsEnabled);
            Assert.True(recipient.RunFixes.IsEnabled);
            Click(recipient.RunFixes);
            await recipient.CurrentWork;
            Assert.Contains("Correções na cópia verificada (5)", recipient.Report.Text);
            recipient.ProfilePassword.Password = secret;
            Click(recipient.LockAction);
            Assert.True(recipient.RuleFields.IsEnabled);
            recipient.ProfileName.Text = "Novas regras";
            recipient.ExportProfileFile(path);
            Assert.Equal("Novas regras", PrintInspectionProfile.Load(path).Name);
            Assert.False(PrintProfileFile.Open(path).IsLocked);
            Click(recipient.AcceptFixes);
            Assert.Empty(PrintBoxCorrections.Check(output, PrintBoxRule.All, default));
        }
        finally { if (recipient.IsVisible) recipient.Close(); }
    });
}
