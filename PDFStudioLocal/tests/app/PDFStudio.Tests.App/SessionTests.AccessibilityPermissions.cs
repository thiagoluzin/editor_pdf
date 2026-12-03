using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.App;
using PDFStudio.Core.Pdf;
using PDFStudio.Rendering;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData("40", "", "--extract=n", false, false)]
    [InlineData("128", "--accessibility=n", "--extract=y", false, true)]
    [InlineData("128", "--accessibility=y", "--extract=n", true, false)]
    [InlineData("256", "", "--extract=n", true, false)]
    public Task AccessibilityPermissionsStayTheSameWithReaderAndOwnerPasswords(string bits, string accessibility,
        string extract, bool allowsReading, bool allowsCopy) => Sta(async () =>
    {
        await using var f = new Fixture();
        File.WriteAllBytes(f.Source, PartiallyTaggedForm());
        string path = Path.Combine(f.Folder, "revisão protegida.pdf");
        var args = new List<string> { "--allow-weak-crypto", "--encrypt", "visitante", "dono", bits, extract };
        if (accessibility.Length > 0) args.Add(accessibility);
        args.AddRange(["--", f.Source, path]);
        await ReadQpdfAsync(args.ToArray());
        byte[] original = File.ReadAllBytes(path);
        await Assert.ThrowsAsync<PdfPasswordException>(() => PdfAccessibilityAudit.CheckFileAsync(path, "incorreta", "", default));
        string? first = null;
        foreach (var password in new[] { "visitante", "dono" })
        {
            var report = (await PdfAccessibilityAudit.CheckFileAsync(path, password, "2", default)).Report;
            var rules = report["results"]!.AsArray().OfType<JsonObject>().ToList();
            var rule = rules.Single(r => (string?)r["rule"] == "permission-flag");
            Assert.Equal(allowsReading ? "passed" : "failed", (string?)rule["status"]);
            string message = (string)rule["findings"]![0]!["message"]!;
            Assert.Contains(allowsCopy ? "cópia de texto permitida" : "cópia de texto restrita", message);
            Assert.Equal(rules.Count(r => (string?)r["status"] == "failed"), (int)report["failed"]!);
            Assert.Equal(rules.Count(r => (string?)r["status"] == "passed"), (int)report["passed"]!);
            Assert.Contains(rules, r => (string?)r["rule"] == "tagged-annotations" && (string?)r["status"] == "failed");
            if (first == null) first = rule.ToJsonString();
            else Assert.Equal(first, rule.ToJsonString());
        }
        Assert.Equal(original, File.ReadAllBytes(path));
    });

    [Fact]
    public Task AccessibilityPermissionsDialogRetriesPasswordAndClearsOldResults() => Sta(async () =>
    {
        await using var f = new Fixture();
        await ReadQpdfAsync("--allow-weak-crypto", "--encrypt", "acesso", "dono", "128", "--accessibility=n", "--extract=y", "--", f.Source, f.Other);
        var window = new FileAccessibilityWindow(f.Other) { Width = 380, Height = 350, Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        async Task Check()
        {
            window.VerifyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await window.CurrentWork;
        }
        try
        {
            window.Show();
            await window.CurrentWork;
            Assert.True(window.PasswordRow.IsVisible);
            Assert.Equal(f.Other, window.FileLabel.Text);
            window.UpdateLayout();
            Assert.True(window.Report.ActualHeight > 30);
            var buttonBottom = window.VerifyButton.TranslatePoint(new Point(0, window.VerifyButton.ActualHeight), window);
            Assert.InRange(buttonBottom.Y, 0, window.ActualHeight);
            window.Password.Password = "errada";
            await Check();
            Assert.Contains("senha não foi aceita", window.Status.Text);
            Assert.Empty(window.Report.Text);
            window.Password.Password = "acesso";
            await Check();
            Assert.Contains("Falhou · Permissão para leitura assistiva", window.Report.Text);
            Assert.Contains("cópia de texto permitida", window.Report.Text);
            window.Pages.Text = "99";
            await Check();
            Assert.Empty(window.Report.Text);
            Assert.Contains("99", window.Status.Text);
            window.Pages.Text = "1";
            await Check();
            Assert.Contains("leitura assistiva restrita", window.Report.Text);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task AccessibilityPermissionsAuditAcceptsAnEmptyReaderPasswordAndPlainPdf() => Sta(async () =>
    {
        await using var f = new Fixture();
        await ReadQpdfAsync("--encrypt", "", "dono", "256", "--extract=n", "--", f.Source, f.Other);
        var encrypted = await PdfAccessibilityAudit.CheckFileAsync(f.Other, null, "", default);
        Assert.Contains("leitura assistiva permitida e cópia de texto restrita", TaggedPdfWindow.FormatReport(encrypted.Report));
        var plain = await PdfAccessibilityAudit.CheckFileAsync(f.Source, null, "1,3", default);
        Assert.Contains("Aprovado · Permissão para leitura assistiva", TaggedPdfWindow.FormatReport(plain.Report));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            PdfAccessibilityAudit.CheckFileAsync(f.Source, null, "", new CancellationToken(true)));
    });
}
