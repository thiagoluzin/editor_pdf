using System.IO;
using PDFStudio.Analysis;
using PDFStudio.Security;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task UnsupportedDocumentProtectionExplainsTheProblemAndPreservesTheOpenTab(bool newTab) => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var previous = f.Vm.Viewer;
        string protectedFile = Path.Combine(f.Folder, "protecao-personalizada.pdf");
        var result = new PdfProtector().Protect(f.Other, protectedFile, new ProtectionOptions("leitura", "edicao"));
        Assert.True(result.Sucesso, result.Mensagem);
        byte[] bytes = File.ReadAllBytes(protectedFile);
        // Keep the encrypted streams and the xref offsets intact. Only the handler's registered name differs.
        int handler = bytes.AsSpan().IndexOf("/Standard"u8);
        Assert.True(handler >= 0);
        "/MyReader"u8.CopyTo(bytes.AsSpan(handler));
        File.WriteAllBytes(protectedFile, bytes);
        if (newTab) Assert.False(await f.Vm.OpenInNewTabAsync(protectedFile));
        else await f.Vm.OpenFileAsync(protectedFile);
        Assert.Contains("método de proteção incompatível", f.Dialogs.LastMessage);
        Assert.Contains(Path.GetFileName(protectedFile), f.Dialogs.LastMessage);
        Assert.Null(f.Dialogs.ProtectedPath);
        Assert.Same(previous, f.Vm.Viewer);
        Assert.Single(f.Vm.Tabs);
        Assert.Equal(bytes, File.ReadAllBytes(protectedFile));
    });

    [Theory]
    [InlineData("senha-de-leitura")]
    [InlineData("")]
    public Task ProtectedFilesUseTheOriginalEncryptedDocumentAndKeepThePreviousTab(string readPassword) => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var viewer = f.Vm.Viewer;
        var area = Directory.CreateDirectory(Path.Combine(f.Folder, "protegidos")).FullName;
        var secured = Path.Combine(area, "contrato.pdf");
        var result = new PdfProtector().Protect(f.Other, secured, new ProtectionOptions(readPassword, "senha-de-edicao"));
        Assert.True(result.Sucesso, result.Mensagem);
        var original = File.ReadAllBytes(secured);
        Assert.True(await f.Vm.OpenInNewTabAsync(secured));
        Assert.Equal(secured, f.Dialogs.ProtectedPath);
        Assert.Same(viewer, f.Vm.Viewer);
        Assert.Single(f.Vm.Tabs);
        Assert.Equal(original, File.ReadAllBytes(secured));
        var index = FolderSearchIndex.Find(area, "contrato", true, false, default, cache: Path.Combine(f.Folder, "cache"));
        Assert.Equal(0, index.FilesRead);
        Assert.Empty(index.Pages);
        Assert.Single(index.UnreadFiles);
    });
}
