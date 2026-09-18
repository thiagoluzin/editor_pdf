using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;

namespace PDFStudio.Tests.Unit.Editing;

public sealed class EditableDocumentTests
{
    private static TextObject MakeText(string id, string text) => new()
    {
        Id = id,
        PageIndex = 0,
        OriginalText = text,
        CurrentText = text,
    };

    [Fact]
    public void SnapshotPages_RetornaCopiaIndependente()
    {
        var doc = new EditableDocument([
            [MakeText("t1", "abc"), MakeText("t2", "def")],
            [MakeText("t3", "ghi")],
        ]);
        var snap = doc.SnapshotPages();

        doc.GetText(0, 0).CurrentText = "mutado";

        Assert.Equal("abc", snap[0][0].CurrentText);
    }

    [Fact]
    public void RestorePages_SubstituiConteudo()
    {
        var doc = new EditableDocument([
            [MakeText("t1", "abc")],
        ]);
        var snap = doc.SnapshotPages();
        doc.GetText(0, 0).CurrentText = "mutado";

        doc.RestorePages(snap);
        Assert.Equal("abc", doc.GetText(0, 0).CurrentText);
    }

    [Fact]
    public void Remove_Reinsere_NoMesmoIndice()
    {
        var doc = new EditableDocument([
            [MakeText("t1", "a"), MakeText("t2", "b"), MakeText("t3", "c")],
        ]);
        doc.RemoveText(0, 1);
        Assert.Equal(2, doc.TextCount(0));
        doc.InsertText(0, 1, MakeText("t2", "b"));
        Assert.Equal(3, doc.TextCount(0));
        Assert.Equal("b", doc.GetText(0, 1).CurrentText);
    }
}