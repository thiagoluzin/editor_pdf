using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;

namespace PDFStudio.Tests.Unit.Editing.Commands;

public sealed class MoveObjectCommandTests
{
    private static TextObject MakeText(string id) => new()
    {
        Id = id,
        PageIndex = 0,
        OriginalText = "texto",
        CurrentText = "texto",
        BoundingBox = new ModelBounds(10, 10, 100, 30),
    };

    [Fact]
    public void Execute_MoveParaNovaPosicao()
    {
        var doc = new EditableDocument([[MakeText("p0/t0")]]);
        var novosLimites = new ModelBounds(50, 50, 200, 80);
        var cmd = new MoveObjectCommand(doc, 0, 0, novosLimites);

        cmd.Execute();
        Assert.Equal(50, doc.GetText(0, 0).BoundingBox.Left);
    }

    [Fact]
    public void Undo_RestauraPosicaoOriginal()
    {
        var doc = new EditableDocument([[MakeText("p0/t0")]]);
        var cmd = new MoveObjectCommand(doc, 0, 0, new ModelBounds(50, 50, 200, 80));

        cmd.Execute();
        cmd.Undo();
        Assert.Equal(10, doc.GetText(0, 0).BoundingBox.Left);
    }

    [Fact]
    public void ParExecuteUndo_ResultadoLiquidoZero()
    {
        var doc = new EditableDocument([[MakeText("p0/t0")]]);
        var original = doc.SnapshotPages();

        var cmd = new MoveObjectCommand(doc, 0, 0, new ModelBounds(99, 99, 222, 222));
        cmd.Execute();
        cmd.Undo();

        Assert.Equal(original[0][0].BoundingBox.Left, doc.GetText(0, 0).BoundingBox.Left);
    }

    [Fact]
    public void PreservaOutrosCampos_DoObjetoMovido()
    {
        // Guarda de vacuidade: a copia nao pode perder FontSize, Quad, etc.
        var doc = new EditableDocument([[MakeText("p0/t0")]]);
        var obj = new TextObject
        {
            Id = "p0/t0",
            PageIndex = 0,
            OriginalText = "texto",
            CurrentText = "texto",
            BoundingBox = new ModelBounds(0, 0, 10, 10),
            FontSize = 12.5,
            Quad = new ModelQuad(
                new ModelPoint(0, 0),
                new ModelPoint(10, 0),
                new ModelPoint(10, 5),
                new ModelPoint(0, 5)),
            FontWeight = 700,
            Confidence = 0.95,
        };
        doc.ReplaceText(0, 0, obj);

        var cmd = new MoveObjectCommand(doc, 0, 0, new ModelBounds(50, 50, 100, 80));
        cmd.Execute();

        var moved = doc.GetText(0, 0);
        Assert.Equal(12.5, moved.FontSize);
        Assert.Equal(700, moved.FontWeight);
        Assert.Equal(0.95, moved.Confidence);
        Assert.Equal("texto", moved.CurrentText);
        Assert.Equal("p0/t0", moved.Id);
    }
}