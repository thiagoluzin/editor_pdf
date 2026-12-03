using System.IO;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using PDFStudio.App;
using PDFStudio.Core.Pdf;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task EditingAttachmentDescriptionsAndRemovingOneDuplicateKeepsTheOtherFileAndSupportsUndo() => Sta(async () =>
    {
        using var f = new Fixture();
        var first = Path.Combine(f.Folder, "detalhes.txt");
        var second = Path.Combine(Directory.CreateDirectory(Path.Combine(f.Folder, "outra")).FullName, "detalhes.txt");
        await File.WriteAllTextAsync(first, "Primeiro anexo");
        await File.WriteAllTextAsync(second, "Segundo anexo");
        byte[] source = File.ReadAllBytes(f.Source);
        await f.Open();
        await f.Vm.ManageAttachmentsAsync(_ => new("add", File: first, Description: "Primeira edição"));
        await f.Vm.ManageAttachmentsAsync(_ => new("add", File: second, Description: "Segunda edição"));
        await f.Vm.ManageAttachmentsAsync(items =>
        {
            Assert.Equal(2, items.Count(m => m.Name == "detalhes.txt"));
            var selected = items.Single(m => m.Description == "Segunda edição");
            return new("describe", selected.Key, Description: "Revisão aprovada");
        });
        await f.Vm.ManageAttachmentsAsync(items => new("remove", items.Single(m => m.Description == "Primeira edição").Key));
        Assert.Equal(source, File.ReadAllBytes(f.Source));
        Assert.Null(f.Dialogs.LastMessage);
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.Equal(2, PdfPortfolio.ListMembers(f.Vm.Viewer!.SourcePath, default).Count);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var survivor = Assert.Single(PdfPortfolio.ListMembers(f.Source, default));
        Assert.Equal("Revisão aprovada", survivor.Description);
        var extracted = Path.Combine(f.Folder, "extraido.txt");
        await PdfPortfolio.ExtractAsync(f.Source, survivor, extracted, default);
        Assert.Equal("Segundo anexo", File.ReadAllText(extracted));
        Assert.Equal("Primeiro anexo", File.ReadAllText(first));
    });

    [Fact]
    public Task NewPortfolioWritesEditableNumericDateAndTextColumns() => Sta(async () =>
    {
        using var f = new Fixture();
        var output = Path.Combine(f.Folder, "Arquivo administrativo.pdf");
        var schema = new PdfPortfolio.Schema([new("P", "Prioridade", "N"), new("D", "Data", "D"), new("T", "Tarefa")], "P", true);
        var first = new PdfPortfolio.SourceFile(f.Source, "Entrada") { Values = new Dictionary<string, string> {
            ["P"] = "2", ["D"] = "2026-11-20", ["T"] = "Revisão" } };
        var second = first with { Folder = "Saída", Values = new Dictionary<string, string> { ["P"] = "11" } };
        await Task.Run(() => PdfPortfolio.CreateOrganized(output, [first, second], null, false, default, schema));
        var saved = PdfPortfolio.ReadContents(output, default);
        Assert.Equal("Saída", saved.Members[0].Folder);
        Assert.Contains("Prioridade: 11", saved.Members[0].Details);
        Assert.Contains("Tarefa: Revisão", saved.Members[1].Details);
        Assert.Contains("20261120", saved.Members[1].Details);
        var previous = File.ReadAllBytes(output);
        var bad = first with { Values = new Dictionary<string,string> { ["P"] = "sem número" } };
        Assert.Throws<FormatException>(() => PdfPortfolio.CreateOrganized(output, [bad], null, false, default, schema));
        Assert.Equal(previous, File.ReadAllBytes(output));
    });

    [Fact]
    public Task PortfolioPreservesFoldersAndNumericSortWhenAddingFilesToAnExistingCover() => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var cover = Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/portfolio-schema.pdf");
        var contents = PdfPortfolio.ReadContents(cover, default);
        Assert.Equal(new[] { "Dados" }, contents.Folders);
        Assert.Equal(new[] { "b.txt", "a.txt" }, contents.Members.Select(m => m.Name));
        Assert.All(contents.Members, m => Assert.Equal("Dados", m.Folder));
        Assert.Contains("Prioridade: Nota 12", contents.Members[0].Details);
        Assert.Contains("Bytes: 1", contents.Members[0].Details);
        var output = Path.Combine(f.Folder, "Com pastas.pdf");
        await Task.Run(() => PdfPortfolio.CreateOrganized(output, [
            new(f.Source, "Dados/Anexos"), new(f.Source, "Referências"), new(f.Source, "Dados/Anexos")
        ], cover, true, default));
        var saved = PdfPortfolio.ReadContents(output, default);
        Assert.Equal(5, saved.Members.Count);
        Assert.Contains("Dados/Anexos", saved.Folders);
        Assert.Contains("Referências", saved.Folders);
        Assert.Equal(2, saved.Members.Count(m => m.Folder == "Dados/Anexos"));
        Assert.Contains(saved.Members, m => m.Key == saved.InitialKey && m.Folder == "Dados/Anexos");
        Assert.Contains(saved.Members, m => m.Details.Contains("Nota 12"));
        foreach (var member in saved.Members.Where(m => m.Name.EndsWith(".pdf")))
        {
            var extracted = Path.Combine(f.Folder, "Extraído.pdf");
            await PdfPortfolio.ExtractAsync(output, member, extracted, default);
            Assert.Equal(await File.ReadAllBytesAsync(f.Source), await File.ReadAllBytesAsync(extracted));
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task PortfolioOpensEmbeddedPagesAndPreservesBothAttachmentsWithTheSameName(bool useCover) => Sta(async () =>
    {
        using var f = new Fixture();
        var other = Directory.CreateDirectory(Path.Combine(f.Folder, "segundo"));
        var second = Path.Combine(other.FullName, Path.GetFileName(f.Source));
        await File.WriteAllBytesAsync(second, "Outro conteúdo"u8.ToArray());
        var output = Path.Combine(f.Folder, "Coleção.pdf");
        await Task.Run(() => PdfPortfolio.Create(output, [f.Source, second], useCover ? f.Source : null, useCover, default));
        using (var pdf = PdfDocument.Open(output))
        {
            var catalog = pdf.Structure.Catalog.CatalogDictionary;
            var collection = Assert.IsType<DictionaryToken>(catalog.Data["Collection"]);
            Assert.Equal(useCover ? "T" : "D", Assert.IsType<NameToken>(collection.Data["View"]).Data);
        }
        var contents = PdfPortfolio.ReadContents(output, default);
        Assert.Equal(useCover, contents.Tiles);
        Assert.Equal(Path.GetFileName(f.Source), contents.InitialKey);
        var members = contents.Members;
        Assert.Equal(2, members.Count);
        var first = Assert.Single(members, m => m.Name == Path.GetFileName(f.Source));
        var copy = Path.Combine(f.Folder, "copiado.pdf");
        foreach (var entry in members)
        {
            await PdfPortfolio.ExtractAsync(output, entry, copy, default);
            Assert.Equal(await File.ReadAllBytesAsync(entry == first ? f.Source : second), await File.ReadAllBytesAsync(copy));
        }
        var preview = new AttachmentPreviewWindow(output, first) { ShowInTaskbar = false, ShowActivated = false };
        preview.Show();
        try
        {
            var image = Assert.IsType<Image>(preview.FindName("PageImage"));
            var next = Assert.IsType<Button>(preview.FindName("Next"));
            var status = Assert.IsType<TextBlock>(preview.FindName("Status"));
            var limit = DateTime.UtcNow.AddSeconds(20);
            while (!next.IsEnabled && DateTime.UtcNow < limit) await Task.Delay(40);
            Assert.IsAssignableFrom<BitmapSource>(image.Source);
            next.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            while (!status.Text.StartsWith("Página 2") && DateTime.UtcNow < limit) await Task.Delay(40);
            Assert.Equal("Página 2 de 3", status.Text);
        }
        finally { preview.Close(); }
    });
}
