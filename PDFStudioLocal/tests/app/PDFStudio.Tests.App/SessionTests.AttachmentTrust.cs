using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.Core.Pdf;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task RiskyAttachmentsAreBlockedFromOpeningWithoutExtractingPayload() => Sta(async () =>
    {
        await using var scope = new Fixture();
        var history = new DocumentHistory(Path.Combine(scope.Folder, "history.json"));
        await using var f = new Fixture(history);
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        var safePdf = SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] /MediaBox [0 0 200 200] /Resources << >> >>")),
            (3, B("<< /Type /Page /Parent 2 0 R >>"))
        ]);
        var payload = B("MZ-fake-executable-payload");
        var hostPdf = SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [(a) 4 0 R (b) 6 0 R] >> >> >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] /MediaBox [0 0 200 200] /Resources << >> >>")),
            (3, B("<< /Type /Page /Parent 2 0 R >>")),
            (4, B("<< /Type /Filespec /F (instalador.exe) /UF (instalador.exe) /EF << /F 5 0 R >> >>")),
            (5, [..B($"<< /Type /EmbeddedFile /Length {payload.Length} >>\nstream\n"), ..payload, ..B("\nendstream")]),
            (6, B("<< /Type /Filespec /F (guia.pdf) /UF (guia.pdf) /EF << /F 7 0 R >> >>")),
            (7, [..B($"<< /Type /EmbeddedFile /Length {safePdf.Length} >>\nstream\n"), ..safePdf, ..B("\nendstream")])
        ]);
        File.WriteAllBytes(f.Source, hostPdf);

        var properties = new DocumentPropertiesWindow(f.Source, f.Source, null, showMembers: true, blockRiskyAttachments: true)
            { Left = -16000, ShowInTaskbar = false };
        try
        {
            properties.Show();
            await WaitFor(() => properties.AttachmentList.Items.Count == 2);

            var risky = Assert.IsType<PdfPortfolio.Member>(
                properties.AttachmentList.Items.Cast<PdfPortfolio.Member>().Single(m => m.Name == "instalador.exe"));
            var safe = Assert.IsType<PdfPortfolio.Member>(
                properties.AttachmentList.Items.Cast<PdfPortfolio.Member>().Single(m => m.Name == "guia.pdf"));

            properties.AttachmentList.SelectedItem = risky;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.False(properties.PreviewButton.IsEnabled);
            Assert.Contains(".exe", properties.AttachmentStatus.Text);

            properties.PreviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Empty(properties.OwnedWindows);

            properties.AttachmentList.SelectedItem = safe;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(properties.PreviewButton.IsEnabled);

            var preview = new AttachmentPreviewWindow(f.Source, risky, blockRiskyAttachments: true)
                { Left = -16000, ShowInTaskbar = false };
            try
            {
                preview.Show();
                await WaitFor(() => preview.Status.Text.Contains("bloqueada", StringComparison.OrdinalIgnoreCase));
                Assert.Null(preview.PageImage.Source);
            }
            finally
            {
                preview.Close();
                await preview.Cleanup;
            }
        }
        finally
        {
            properties.Close();
            await properties.Completion;
        }

        var preferences = new DocumentPreferencesWindow(history) { Left = -16000, ShowInTaskbar = false };
        preferences.Loaded += (_, _) =>
        {
            preferences.Categories.SelectedItem = preferences.PrivacyTab;
            Assert.True(preferences.BlockRiskyAttachmentsCheck.IsChecked);
            preferences.BlockRiskyAttachmentsCheck.IsChecked = false;
            preferences.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        Assert.True(preferences.ShowDialog());
        Assert.False(new DocumentHistory(Path.Combine(scope.Folder, "history.json")).Read().TrustBlockRiskyAttachments);
    });
}
