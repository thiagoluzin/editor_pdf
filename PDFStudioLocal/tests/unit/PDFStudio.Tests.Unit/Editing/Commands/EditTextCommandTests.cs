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

    [Fact]
    public void Coalesce_Junta_QuandoDentroDaJanela_DoisComandosReaisNaPilha()
    {
        // O DoD complementar pede "combinados em uma entrada so NA PILHA" com
        // dois EditTextCommand REAIS. O teste de "Thiago" prova o lado de
        // dentro com 7 comandos; este prova com 2 e confere o memento da run.
        var obj = makeText("p0/t0", "anti");
        var stack = new CommandStack();

        stack.Push(new EditTextCommand(obj, "antig"));
        stack.Push(new EditTextCommand(obj, "antigo"));

        Assert.Equal(1, stack.UndoCount);
        Assert.Equal("antigo", obj.CurrentText);

        // O memento tem de ser o de ANTES da run, nao o do comando que
        // sobreviveu ao coalesce.
        stack.Undo();
        Assert.Equal("anti", obj.CurrentText);
    }

    [Fact]
    public void Coalesce_NaoJunta_QuandoForaDaJanela()
    {
        // O caso de FORA da janela, que nao existia: `CoalesceWindow` aparecia
        // zero vezes em tests/. O teste "apos janela" antigo forçava
        // `Coalesce = prev => false` e media o encanamento da pilha, nao a
        // janela — dormir e o que exercita o limiar de verdade.
        var obj = makeText("p0/t0", "");
        var stack = new CommandStack();

        stack.Push(new EditTextCommand(obj, "a"));
        Thread.Sleep(EditTextCommand.CoalesceWindow + TimeSpan.FromMilliseconds(60));
        stack.Push(new EditTextCommand(obj, "ab"));

        Assert.Equal(2, stack.UndoCount);
    }

    [Fact]
    public void Coalesce_NaoJunta_QuandoTimestampForaDeOrdem()
    {
        var obj = makeText("p0/t0", "");
        var stack = new CommandStack();
        var primeiro = new EditTextCommand(obj, "a");
        var segundo = new EditTextCommand(obj, "ab");

        // O relogio andou para tras (ajuste de NTP, timezone): o segundo
        // comando e mais novo na ordem de empilhamento, mas tem timestamp
        // anterior ao do primeiro.
        ForcarTimestamp(segundo, DateTimeOffset.UtcNow - TimeSpan.FromSeconds(5));

        stack.Push(primeiro);
        stack.Push(segundo);

        // Sem o guarda `delta < TimeSpan.Zero`, um delta NEGATIVO cairia em
        // "dentro da janela" (negativo < 200 ms) e juntaria dois comandos que
        // nao sao consecutivos — o undo perderia o meio da digitacao.
        Assert.Equal(2, stack.UndoCount);
    }

    private static TextObject makeText(string id, string text) => new()
    {
        Id = id,
        PageIndex = 0,
        OriginalText = text,
        CurrentText = text,
    };

    /// <summary>
    /// Escreve o <c>_timestampUtc</c> de um comando ja construido.
    /// </summary>
    /// <remarks>
    /// O comando sela o timestamp no construtor (<c>UtcNow</c>) e o campo e
    /// <c>readonly</c>: nao ha como produzir "relogio andou para tras" sem isto
    /// ou sem uma costura de producao. Um construtor que recebesse o timestamp
    /// poria na API publica um parametro que <b>nenhum</b> chamador de
    /// producao usaria — e o guarda de monotonicidade continuaria sem teste,
    /// que e o estado em que ele estava.
    /// </remarks>
    private static void ForcarTimestamp(EditTextCommand cmd, DateTimeOffset valor)
    {
        typeof(EditTextCommand)
            .GetField(
                "_timestampUtc",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(cmd, valor);
    }
}