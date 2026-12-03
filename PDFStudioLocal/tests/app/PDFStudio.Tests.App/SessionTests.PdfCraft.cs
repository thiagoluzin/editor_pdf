using System.IO;
using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using PDFStudio.App;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task AssociatedFilesAndUtf8BookmarksSurviveEditingAPdf20Document() => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] Bytes(string data) => System.Text.Encoding.ASCII.GetBytes(data);
        string Text(string text) => "<EFBBBF" + Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(text)) + ">";
        const string filename = "Descrição 日本.xml", title = "Revisão Ω – 日本";
        var xml = Bytes("<invoice>412</invoice>");
        byte[] Payload(byte[] data) => [.. Bytes($"<< /Type /EmbeddedFile /Length {data.Length} >>\nstream\n"), .. data, .. Bytes("\nendstream")];
        var bytes = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1, Bytes("<< /Type /Catalog /Pages 2 0 R /Outlines 8 0 R /AF 10 0 R /Names << /EmbeddedFiles << /Names [(comum.txt) 4 0 R] >> >> >>")),
            (2, Bytes("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, Bytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 200] /Resources << >> /AF [6 0 R 4 0 R] >>")),
            (4, Bytes("<< /Type /Filespec /F (comum.txt) /AFRelationship /Supplement /EF << /F 5 0 R >> >>")),
            (5, Payload(Bytes("comum"))),
            (6, Bytes($"<< /Type /Filespec /F (dados.xml) /UF {Text(filename)} /AFRelationship /Data /EF << /F 7 0 R >> >>")),
            (7, Payload(xml)),
            (8, Bytes("<< /Type /Outlines /Count 1 /First 9 0 R /Last 9 0 R >>")),
            (9, Bytes($"<< /Title {Text(title)} /Parent 8 0 R /Dest [3 0 R /Fit] >>")),
            (10, Bytes("[4 0 R]")),
            (11, Bytes("<< /AF [12 0 R] >>")),
            (12, Bytes("<< /Type /Filespec /F (removido.txt) /EF << /F 5 0 R >> >>"))
        ], "2.0");
        await File.WriteAllBytesAsync(f.Source, bytes);
        await f.Open();
        Assert.Equal(title, Assert.Single(f.Vm.Bookmarks).Title);
        f.Vm.NewBookmarkTitle = "Segundo marcador";
        f.Vm.AddBookmarkCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(title, f.Vm.Bookmarks[0].Title);
        var members = PdfPortfolio.ReadContents(f.Source, default).Members;
        Assert.Equal(2, members.Count);
        Assert.Equal("Supplement", Assert.Single(members, m => m.Name == "comum.txt").Relationship);
        var associated = Assert.Single(members, m => m.Name == filename);
        Assert.Equal("Data", associated.Relationship);
        string output = Path.Combine(f.Folder, filename);
        await PdfPortfolio.ExtractAsync(f.Source, associated, output, default);
        Assert.Equal(xml, await File.ReadAllBytesAsync(output));
        var described = Path.Combine(f.Folder, "descricao.pdf");
        PdfPortfolio.EditAttachment(f.Source, described, new("describe", associated.Key, Description: "Dados fiscais"), default);
        var changed = Assert.Single(PdfPortfolio.ListMembers(described, default), m => m.Name == filename);
        Assert.Equal("Dados fiscais", changed.Description);
        var removed = Path.Combine(f.Folder, "removido.pdf");
        PdfPortfolio.EditAttachment(described, removed, new("remove", changed.Key), default);
        Assert.Equal("comum.txt", Assert.Single(PdfPortfolio.ListMembers(removed, default)).Name);
        Assert.Equal(xml, File.ReadAllBytes(output));
        await f.Vm.ManageAttachmentsAsync(items =>
        {
            var window = new AttachmentEditWindow(items) { Left = -16000, Top = -16000, ShowInTaskbar = false };
            window.Loaded += (_, _) =>
            {
                window.Members.SelectedItem = items.Single(item => item.Name == filename);
                Assert.Equal("Data", window.Relationship.SelectedValue);
                window.Relationship.SelectedValue = "Source";
                window.Associate.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            };
            Assert.True(window.ShowDialog());
            return window.Choice;
        });
        Assert.True(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var inventory = await ReadQpdfAsync("--json", "--json-key=qpdf", "--json-key=pages", f.Source);
        var parsed = System.Text.Json.Nodes.JsonNode.Parse(inventory)!;
        var objects = parsed["qpdf"]![1]!;
        var root = objects["trailer"]!["value"]!["/Root"];
        var catalogFiles = objects["obj:" + root]!["value"]!["/AF"]!.AsArray();
        Assert.Equal(2, catalogFiles.Count);
        var pageFiles = objects["obj:" + parsed["pages"]![0]!["object"]]!["value"]!["/AF"]!.AsArray();
        Assert.Equal(2, pageFiles.Count);
        Assert.Equal(new[] { "/Source", "/Supplement" }, catalogFiles.Select(id =>
            (string?)objects["obj:" + id]!["value"]!["/AFRelationship"]).Order());
        var external = Assert.Single(PdfPortfolio.ListMembers(f.Source, default), item => item.Name == filename);
        Assert.Equal("Source", external.Relationship);
        var extracted = Path.Combine(f.Folder, "origem.xml");
        await PdfPortfolio.ExtractAsync(f.Source, external, extracted, default);
        Assert.Equal(xml, File.ReadAllBytes(extracted));
    });

    [Fact]
    public Task PropertiesOpenEarlierRevisionsWithoutChangingTheLaterDocument() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "outline-levels-actions.pdf");
        await f.Open();
        var original = await File.ReadAllBytesAsync(f.Source);
        f.Vm.NewBookmarkTitle = "Revisão de contrato";
        f.Vm.AddBookmarkCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var final = await File.ReadAllBytesAsync(f.Source);
        Assert.True(final.Length > original.Length);
        var properties = new DocumentPropertiesWindow(f.Source, f.Source, null);
        try
        {
            properties.Show();
            properties.Sections.SelectedItem = properties.HistoryTab;
            var time = Stopwatch.StartNew();
            while (properties.HistoryList.Items.Count == 0 && time.Elapsed < TimeSpan.FromSeconds(15))
                await Task.Delay(30);
            Assert.Equal(2, properties.HistoryList.Items.Count);
            properties.HistoryList.SelectedIndex = 0;
            Assert.True(properties.ViewHistoryButton.IsEnabled);
            var first = Assert.IsType<PdfFileRevision>(properties.HistoryList.SelectedItem);
            Assert.Equal(original.Length, first.End);
            string preview = Path.Combine(f.Folder, "copia-anterior.pdf");
            await PdfFileHistory.CopyForPreviewAsync(f.Source, first, preview, default);
            Assert.Equal(original, await File.ReadAllBytesAsync(preview));
            Assert.DoesNotContain(PDFStudio.Core.Outlines.PdfOutlineEngine.ReadBookmarks(preview), b => b.Title == "Revisão de contrato");
            Assert.Contains(PDFStudio.Core.Outlines.PdfOutlineEngine.ReadBookmarks(f.Source), b => b.Title == "Revisão de contrato");
            await Assert.ThrowsAsync<IOException>(() => PdfFileHistory.CopyForPreviewAsync(f.Source, first, f.Source, default));
            Assert.Equal(final, await File.ReadAllBytesAsync(f.Source));
        }
        finally { properties.Close(); }
    });

    [Fact]
    public Task PdfCraftReceivesPendingTextWithoutWritingOrDiscardingTheOpenDocument() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var original = await File.ReadAllBytesAsync(f.Source);
        var viewer = f.Vm.Viewer!;
        viewer.IsInsertMode = true;
        Assert.True(viewer.BeginInsertDrag(0, 30 * viewer.Zoom, 70 * viewer.Zoom));
        Assert.True(viewer.EndInsertDrag(0, 270 * viewer.Zoom, 104 * viewer.Zoom));
        viewer.Pages[0].InlineEdit!.Text = "REVISAO EM ABERTO";
        string? revision = null;
        string? document = null;
        string? textInEditor = null;
        await f.Vm.EditInPdfCraftAsync((path, name) =>
        {
            revision = path;
            document = name;
            using var pdf = PdfDocument.Open(path!);
            textInEditor = pdf.GetPage(1).Text;
            return null;
        });
        Assert.NotNull(revision);
        Assert.NotEqual(f.Source, revision);
        Assert.Equal(f.Source, document);
        Assert.Contains("REVISAO EM ABERTO", textInEditor);
        Assert.False(File.Exists(revision));
        Assert.True(f.Vm.HasUnsavedEdits);
        Assert.Equal(original, await File.ReadAllBytesAsync(f.Source));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        using var saved = PdfDocument.Open(f.Source);
        Assert.Contains("REVISAO EM ABERTO", saved.GetPage(1).Text);
    });

    [Fact]
    public Task PropertiesListAndExtractTheActualAttachment() => Sta(async () =>
    {
        using var f = new Fixture();
        Assert.Contains("3 página(s)", DocumentPropertiesWindow.ReadDescription(f.Source, f.Source));
        Assert.Empty(PdfPortfolio.ListMembers(f.Source, default));
        var attachment = Path.Combine(f.Folder, "descrição.txt");
        var output = Path.Combine(f.Folder, "anexado.pdf");
        await File.WriteAllTextAsync(attachment, "Conteúdo do anexo.");
        var start = new ProcessStartInfo(new QpdfTool().ExecutablePath!)
        {
            UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { f.Source, "--add-attachment", attachment, "--", output }
        };
        using var qpdf = Process.Start(start)!;
        await qpdf.WaitForExitAsync();
        Assert.Equal(0, qpdf.ExitCode);
        var item = Assert.Single(PdfPortfolio.ListMembers(output, default));
        Assert.Equal(Path.GetFileName(attachment), item.Name);
        var restored = Path.Combine(f.Folder, "extraído.txt");
        await PdfPortfolio.ExtractAsync(output, item, restored, default);
        Assert.Equal(await File.ReadAllBytesAsync(attachment), await File.ReadAllBytesAsync(restored));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PdfCraftRotatesCurrentDocumentAndRetriesCancelledSave(bool xfa) => Sta(async () =>
    {
        using var f = new Fixture();
        if (xfa)
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
            File.Copy(Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/dynamic-form.pdf"), f.Source, true);
        }
        var output = Path.Combine(f.Folder, "craft.pdf");
        var attempts = 0;
        var window = new PdfCraftWindow(f.Source, [f.Source], _ => ++attempts == 1 ? null : output, testControls: true)
        {
            WindowState = WindowState.Normal, Width = 850, Height = 640, ShowActivated = false, ShowInTaskbar = false
        };
        var oldProfile = Environment.GetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER");
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", Path.Combine(f.Folder, "browser"));
        try
        {
            window.Show();
            await Until(() => Task.FromResult(window.Browser.CoreWebView2 is not null && window.Status.Text == ""), 90);
            for (var i = 0; i < 50; i++)
            {
                if (await Script("typeof pdfcraft.docInspect === 'function'") == "true")
                {
                    await Script("pdfcraft.docInspect().then(s => window.testState = JSON.stringify(s)); true");
                    await Task.Delay(100);
                    if ((await Script("window.testState")).Contains("source.pdf")) break;
                }
                await Task.Delay(100);
            }
            Assert.Contains("source.pdf", await Script("window.testState"));
            await Command("page.rotate");
            await Command("file.save");
            await Until(() => Task.FromResult(attempts == 1 && window.Retry.IsVisible));
            Assert.False(File.Exists(output));
            window.Retry.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Until(() => Task.FromResult(window.SavedPdf == output && !window.Retry.IsVisible));
            using var saved = PdfDocument.Open(output);
            using var original = PdfDocument.Open(f.Source);
            Assert.Equal(xfa ? 2 : original.NumberOfPages, saved.NumberOfPages);
            Assert.Equal(90, saved.GetPage(1).Rotation.Value);
            Assert.Equal(0, original.GetPage(1).Rotation.Value);
            await Task.Delay(250);
            var browserExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var environment = window.Browser.CoreWebView2.Environment;
            environment.BrowserProcessExited += (_, _) => browserExited.TrySetResult();
            window.Close();
            await browserExited.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally
        {
            Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", oldProfile);
            if (window.IsVisible) { window.Hide(); window.Browser.Dispose(); }
        }

        Task<string> Script(string script) => window.Browser.ExecuteScriptAsync(script);
        async Task Command(string command)
        {
            await Script($"window.cmdResult=null; pdfcraft.execute({JsonSerializer.Serialize(command)}).then(v=>window.cmdResult='ok',e=>window.cmdResult=String(e)); true");
            await Until(async () => await Script("window.cmdResult") != "null");
            Assert.Equal("\"ok\"", await Script("window.cmdResult"));
        }
        async Task Until(Func<Task<bool>> check, int timeoutSeconds = 20)
        {
            var limit = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (DateTime.UtcNow < limit) { if (await check()) return; await Task.Delay(100); }
            var state = window.Browser.CoreWebView2 is null ? "sem WebView" :
                await Script("JSON.stringify({url:location.href,state:document.readyState,title:document.title,host:document.querySelector('canvas')?.dataset.host,content:document.body?.innerText.slice(0,200),bound:typeof window.wasmBindings,resources:performance.getEntriesByType('resource').map(r=>[r.name.split('/').pop(),r.responseStatus])})");
            Assert.Fail($"PdfCraft: {window.Status.Text}, saídas {attempts}, {state}");
        }
    });
}
