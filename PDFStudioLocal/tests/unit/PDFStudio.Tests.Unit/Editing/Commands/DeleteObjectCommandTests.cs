using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;

namespace PDFStudio.Tests.Unit.Editing.Commands;

public sealed class DeleteObjectCommandTests
{
    private static TextObject MakeText(string id, string text) => new()
    {
        Id = id,
        PageIndex = 0,
        OriginalText = text,
        CurrentText = text,
    };

    [Fact]
    public void Execute_RemoveORegistro()
    {
        var doc = new EditableDocument([
            [MakeText("p0/t0", "a"), MakeText("p0/t1", "b")],
        ]);

        new DeleteObjectCommand(doc, 0, 0).Execute();
        Assert.Single(doc.SnapshotPages()[0]);
        Assert.Equal("p0/t1", doc.GetText(0, 0).Id);
    }

    [Fact]
    public void Undo_ReinsereNoMesmoIndice()
    {
        var doc = new EditableDocument([
            [MakeText("p0/t0", "a"), MakeText("p0/t1", "b")],
        ]);
        var cmd = new DeleteObjectCommand(doc, 0, 0);

        cmd.Execute();
        cmd.Undo();
        Assert.Equal(2, doc.TextCount(0));
        Assert.Equal("p0/t0", doc.GetText(0, 0).Id);
    }

    [Fact]
    public void ParExecuteUndo_RestauraConteudoEIndice()
    {
        var doc = new EditableDocument([
            [MakeText("p0/t0", "a"), MakeText("p0/t1", "b")],
        ]);
        var original = doc.SnapshotPages();

        var cmd = new DeleteObjectCommand(doc, 0, 0);
        cmd.Execute();
        cmd.Undo();

        Assert.Equal(original[0][0].Id, doc.GetText(0, 0).Id);
        Assert.Equal(original[0][1].Id, doc.GetText(0, 1).Id);
    }
}