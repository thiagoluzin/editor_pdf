using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.App;
using PDFStudio.App.Services;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task ClosingABackgroundTabWithAPublishedSaveRetriesOpeningBeforeDisposal() => Sta(async () =>
    {
        await using var f = new Fixture();
        await f.Open();
        var first = f.Vm.ActiveTab!;
        Assert.True(await f.Vm.OpenInNewTabAsync(f.Other));
        var other = f.Vm.ActiveTab!;
        f.Vm.SelectTabCommand.Execute(first);
        f.Vm.Thumbnails!.DuplicateCommand.Execute(null);
        f.Service.FailSnapshots = true;
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.CanInteract);
        var published = File.ReadAllBytes(f.Source);
        f.Vm.SelectTabCommand.Execute(other);
        Assert.Same(other, f.Vm.ActiveTab);
        await f.Vm.CloseTabCommand.ExecuteAsync(first);
        Assert.Contains(first, f.Vm.Tabs);
        Assert.Same(other, f.Vm.ActiveTab);
        f.Service.FailSnapshots = false;
        await f.Vm.CloseTabCommand.ExecuteAsync(first);
        Assert.Same(other, Assert.Single(f.Vm.Tabs));
        Assert.Equal(published, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task LocalMailDraftRoundTripsLargeAttachmentsAndPreservesExistingDraftOnFailure() => Sta(async () =>
    {
        await using var f = new Fixture();
        var content = new byte[95783];
        new Random(109).NextBytes(content);
        File.WriteAllBytes(f.Source, content);
        const string filename = "Revisão de documentos – aprovação.pdf";
        var draft = Path.Combine(f.Folder, "mensagem.eml");
        await PdfEmailDraft.SaveAsync(draft, f.Source, filename);
        string[] lines = File.ReadAllLines(draft, Encoding.ASCII);
        var parameterLines = lines.Where(line => line.StartsWith(" filename*")).ToArray();
        Assert.True(parameterLines.Length > 1);
        string encoded = string.Concat(parameterLines.Select(line => line[(line.IndexOf('=') + 1)..].TrimEnd(';')));
        Assert.StartsWith("UTF-8''", encoded);
        Assert.Equal(filename, Uri.UnescapeDataString(encoded[7..]));
        int start = Array.IndexOf(lines, parameterLines[^1]) + 2;
        var body = lines[start..^1];
        Assert.All(body[..^1], line => Assert.Equal(76, line.Length));
        Assert.Equal(content, Convert.FromBase64String(string.Concat(body)));
        byte[] saved = File.ReadAllBytes(draft);
        await Assert.ThrowsAsync<FileNotFoundException>(() => PdfEmailDraft.SaveAsync(draft, draft + ".missing", filename));
        Assert.Equal(saved, File.ReadAllBytes(draft));
        Assert.Empty(Directory.GetFiles(f.Folder, ".pdfstudio-*.tmp"));
    });

    [Fact]
    public Task ClosingAnEditedBackgroundTabCanSaveACleanCopyOrCancelWithoutLosingEdits() => Sta(async () =>
    {
        await using var scope = new Fixture();
        var history = new DocumentHistory(Path.Combine(scope.Folder, "history.json"));
        await using var f = new Fixture(history);
        var original = PdfWithHiddenInformation();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var first = f.Vm.ActiveTab!;
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        viewer.SelectAdjacentObject(1);
        viewer.EditSelectedTextCommand.Execute(null);
        viewer.TextDraft!.Text = "Revisado";
        var preferences = new DocumentPreferencesWindow(history) { Left = -16000, ShowInTaskbar = false };
        preferences.Loaded += (_, _) =>
        {
            preferences.Categories.SelectedItem = preferences.PrivacyTab;
            preferences.CleanOnClose.IsChecked = true;
            preferences.CleanOnEmail.IsChecked = true;
            preferences.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        Assert.True(preferences.ShowDialog());
        Assert.True(new DocumentHistory(Path.Combine(scope.Folder, "history.json")).Read().SanitizeEmailAttachment);
        f.Dialogs.Answer = MessageBoxResult.Yes;
        await f.Vm.CloseTabCommand.ExecuteAsync(first);
        Assert.Same(first, f.Vm.ActiveTab);
        Assert.Equal("Revisado", viewer.TextDraft?.Text);
        Assert.True(await f.Vm.OpenInNewTabAsync(f.Other));
        var second = f.Vm.ActiveTab;
        f.Dialogs.Destination = f.Other;
        await f.Vm.CloseTabCommand.ExecuteAsync(first);
        Assert.Same(second, f.Vm.ActiveTab);
        Assert.Contains(first, f.Vm.Tabs);
        f.Dialogs.Answers.Enqueue(MessageBoxResult.No); // Close the clean active tab normally.
        f.Dialogs.Answers.Enqueue(MessageBoxResult.Cancel); // Keep the background tab.
        await f.Vm.CloseAllTabsCommand.ExecuteAsync(null);
        Assert.Equal(2, f.Vm.Tabs.Count);
        f.Vm.SelectTabCommand.Execute(second);
        var copy = Path.Combine(f.Folder, "revisao-limpa.pdf");
        f.Dialogs.Destination = copy;
        f.Dialogs.Answers.Enqueue(MessageBoxResult.Yes);
        f.Dialogs.Answers.Enqueue(MessageBoxResult.No); // Keep the original as saved on disk.
        await f.Vm.CloseTabCommand.ExecuteAsync(first);
        Assert.Same(second, Assert.Single(f.Vm.Tabs));
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        await VerifySanitizedRevision(copy);
    });

    [Fact]
    public Task EmailDraftAndMailComposerReceiveTheCurrentSanitizedAttachment() => Sta(async () =>
    {
        await using var scope = new Fixture();
        var history = new DocumentHistory(Path.Combine(scope.Folder, "history.json"));
        await using var f = new Fixture(history);
        var original = PdfWithHiddenInformation();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        bool untouched = false;
        File.Copy(f.Other, f.Source, true);
        await f.Vm.ComposePdfEmailAsync((path, _) =>
        {
            untouched = File.ReadAllBytes(path).SequenceEqual(original);
            return Task.FromResult(false);
        });
        Assert.True(untouched);
        File.WriteAllBytes(f.Source, original);
        Assert.True(history.SetDocumentPreferences(null, null, sanitizeEmailAttachment: true));
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        viewer.SelectAdjacentObject(1);
        viewer.EditSelectedTextCommand.Execute(null);
        viewer.TextDraft!.Text = "Revisado";
        var draft = Path.Combine(f.Folder, "local.eml");
        string? temporary = null;
        bool composed = false;
        await f.Vm.ComposePdfEmailAsync(async (path, name) =>
        {
            temporary = path;
            await PdfEmailDraft.SaveAsync(draft, path, name);
            uint Inspect(nuint session, nint parent, ref SystemMail.Message message, uint flags, uint reserved)
            {
                Assert.Equal((nint)17, parent);
                Assert.Equal(8u, flags);
                Assert.Equal(0u, message.RecipientCount);
                Assert.Equal(nint.Zero, message.Recipients);
                Assert.Equal(1u, message.FileCount);
                var attachment = Marshal.PtrToStructure<SystemMail.Attachment>(message.Files);
                Assert.Equal(path, attachment.Path);
                Assert.Equal(Path.GetFileNameWithoutExtension(f.Source) + "-higienizado.pdf", attachment.Name);
                Assert.Equal(uint.MaxValue, attachment.Position);
                composed = true;
                return 1; // User closed the mail composition window.
            }
            return SystemMail.Compose(17, path, name, Inspect);
        });
        Assert.True(composed, f.Dialogs.LastMessage);
        Assert.Contains("cancelada", f.Vm.StatusText);
        Assert.NotNull(temporary);
        Assert.False(File.Exists(temporary));
        Assert.True(f.Vm.HasUnsavedEdits);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        var message = File.ReadAllText(draft, Encoding.ASCII);
        Assert.StartsWith("X-Unsent: 1\r\n", message);
        int header = message.IndexOf("Content-Transfer-Encoding: base64", StringComparison.Ordinal);
        int body = message.IndexOf("\r\n\r\n", header, StringComparison.Ordinal) + 4;
        int end = message.IndexOf("\r\n--", body, StringComparison.Ordinal);
        string decoded = Path.Combine(f.Folder, "extraido.pdf");
        File.WriteAllBytes(decoded, Convert.FromBase64String(message[body..end]));
        await VerifySanitizedRevision(decoded);
    });
}
