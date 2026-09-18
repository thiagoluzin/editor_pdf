using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// EditTextCommand: cobre a armadilha 3 (coalesce) e o DoD do S10:
/// "digitar 'Thiago' + Ctrl+Z devolve exatamente o texto anterior".
/// </summary>
public sealed class EditTextCommandTests
{
    private static TextObject MakeText(string text) => new()
    {
        Id = "p0/t0",
        PageIndex = 0,
        OriginalText = text,
        CurrentText = text,
    };

    [Fact]
    public void Execute_AplicaNovoTexto()
    {
        var obj = MakeText("relatorio");
        var cmd = new EditTextCommand(obj, "Relatorio Final");

        cmd.Execute();
        Assert.Equal("Relatorio Final", obj.CurrentText);
    }

    [Fact]
    public void Undo_RestauraTextoOriginal()
    {
        var obj = MakeText("relatorio");
        var cmd = new EditTextCommand(obj, "Relatorio Final");

        cmd.Execute();
        cmd.Undo();
        Assert.Equal("relatorio", obj.CurrentText);
    }

    [Fact]
    public void DoD_TDigitarThiagoDepoisCtrlZ_DevolveExatamente()
    {
        // O DoD literal: digitar 'Thiago' depois Ctrl+Z devolve exatamente
        // o texto anterior, mesmo mid-word, com undo de coalesce funcionando.
        var obj = MakeText("");
        var stack = new CommandStack();

        // Simula 7 chamadas de Execute por caractere com coalesce.
        var texto = "Thiago";
        foreach (var c in texto)
        {
            var novo = obj.CurrentText + c;
            stack.Push(new EditTextCommand(obj, novo));
        }

        Assert.Equal(1, stack.UndoCount); // coalesceu em uma entrada
        Assert.Equal("Thiago", obj.CurrentText);

        stack.Undo();
        Assert.Equal("", obj.CurrentText);
    }

    [Fact]
    public void Coalesce_NaoJunta_QuandoOutroObjeto()
    {
        var a = makeText("id-a", "a");
        var b = makeText("id-b", "b");
        var cmdA = new EditTextCommand(a, "A");
        var cmdB = new EditTextCommand(b, "B");

        Assert.False(cmdB.TryCoalesce(cmdA));
    }

    [Fact]
    public void Coalesce_NaoJunta_QuandoCommittal()
    {
        var obj = makeText("p0/t0", "");
        var digit = new EditTextCommand(obj, "a");
        var enter = new EditTextCommand(obj, "a\n", committal: true);

        Assert.False(enter.TryCoalesce(digit));
    }

    [Fact]
    public void Coalesce_Junta_PreservaMementoOriginal()
    {
        // O memento do primeiro comando (texto antes da run) tem que
        // sobreviver ao coalesce. Caso contrario, undo nao volta para o
        // texto correto.
        var obj = makeText("p0/t0", "antigo");
        var primeiro = new EditTextCommand(obj, "antigoA");
        var segundo = new EditTextCommand(obj, "antigoAB");

        Assert.True(segundo.TryCoalesce(primeiro));
        segundo.Undo(); // ?? mas o coalesce ja descartou o segundo

        // O que importa: apos coalesce, o comando "primeiro" (que sobreviveu)
        // tem o memento "antigo" (o texto anterior a run inteira).
        // Undo via stack nao funciona aqui porque nao usamos stack, entao
        // validamos via Serialize() do "primeiro".
        var rec = primeiro.Serialize();
        Assert.Contains("\"originalText\":\"antigo\"", rec.Payload);
        Assert.Contains("\"newText\":\"antigoAB\"", rec.Payload);
    }

    private static TextObject makeText(string id, string text) => new()
    {
        Id = id,
        PageIndex = 0,
        OriginalText = text,
        CurrentText = text,
    };
}