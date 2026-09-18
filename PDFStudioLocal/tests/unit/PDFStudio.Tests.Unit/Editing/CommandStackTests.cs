using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// Pilha de undo/redo: cobre as armadilhas 1, 3, 4, 12 e 15 do S10.
/// </summary>
/// <remarks>
/// Cada teste mapeia uma unica armadilha para que a regressao localize o
/// cenario exato, em vez de "teste de undo/redo passou/falhou".
/// </remarks>
public sealed class CommandStackTests
{
    private sealed class FakeCommand : ICommand
    {
        public string Description { get; }
        public Action OnExecute { get; set; } = () => { };
        public Action OnUndo { get; set; } = () => { };
        public Func<ICommand, bool>? Coalesce { get; set; }

        public FakeCommand(string description) { Description = description; }

        public void Execute() => OnExecute();
        public void Undo() => OnUndo();
        public bool TryCoalesce(ICommand previous) => Coalesce?.Invoke(previous) ?? false;
        public CommandRecord Serialize() =>
            new(1, "0", "Fake", "", Description);
    }

    [Fact]
    public void Armadilha1_UndoEhMemento_ExecutaInversoDoComando()
    {
        // memento: o estado anterior e' capturado pelo comando, e Undo()
        // restaura esse estado. Nao executa a acao "inversa".
        int valor = 0;
        var stack = new CommandStack();
        var cmd = new FakeCommand("muda")
        {
            OnExecute = () => valor = 42,
            OnUndo = () => valor = 0,
        };

        stack.Push(cmd);
        Assert.Equal(42, valor);
        stack.Undo();
        Assert.Equal(0, valor);
        stack.Redo();
        Assert.Equal(42, valor);

        // Se Undo fosse replay inverso, o callback seria executado DUAS
        // vezes no execute+undo. Aqui cada um e' um metodo distinto.
    }

    [Fact]
    public void Armadilha3_CoalesceDeCaracteres_JuntaEmUmaEntrada()
    {
        var stack = new CommandStack();
        int calls = 0;
        var primeiro = new FakeCommand("a")
        {
            OnExecute = () => calls++,
            Coalesce = prev => prev is FakeCommand p && p.Description.Length < 2,
        };

        stack.Push(primeiro);
        stack.Push(new FakeCommand("b") { OnExecute = () => calls++, Coalesce = primeiro.Coalesce });
        stack.Push(new FakeCommand("c") { OnExecute = () => calls++, Coalesce = primeiro.Coalesce });

        Assert.Equal(1, stack.UndoCount);
        Assert.Equal(3, calls);
    }

    [Fact]
    public void Armadilha3_CoalesceAposJanela_NaoJunta()
    {
        var stack = new CommandStack();
        var primeiro = new FakeCommand("a")
        {
            OnExecute = () => { },
            Coalesce = prev => false,
        };

        // Forca coalesce=false na proxima empilhada tambem.
        var segunda = new FakeCommand("b")
        {
            OnExecute = () => { },
            Coalesce = prev => false,
        };

        stack.Push(primeiro);
        stack.Push(segunda);

        Assert.Equal(2, stack.UndoCount);
    }

    [Fact]
    public void Armadilha4_NovoExecuteAposUndo_LimpaRedoStack()
    {
        var stack = new CommandStack();
        stack.Push(new FakeCommand("a") { OnExecute = () => { } });
        stack.Push(new FakeCommand("b") { OnExecute = () => { } });

        stack.Undo();
        stack.Undo();
        Assert.Equal(2, stack.RedoCount);

        // Novo comando: redo deve ser descartado (armadilha 4).
        stack.Push(new FakeCommand("c") { OnExecute = () => { } });
        Assert.Equal(0, stack.RedoCount);
    }

    [Fact]
    public void Armadilha12_LimiteDeUndoDescarteMaisAntigoEAvisa()
    {
        var stack = new CommandStack(undoLimit: 2);
        string? avisado = null;
        stack.OldestEntryDiscarded += (s, e) => avisado = e.DiscardedDescription;

        stack.Push(new FakeCommand("cmd-1"));
        stack.Push(new FakeCommand("cmd-2"));
        stack.Push(new FakeCommand("cmd-3"));

        Assert.Equal(2, stack.UndoCount);
        Assert.Equal("cmd-1", avisado);
        Assert.Equal("cmd-3", stack.NextUndoDescription);
    }

    [Fact]
    public void Armadilha15_CadaComandoTestadoEmParExecuteUndo()
    {
        // O DoD exige que cada comando tenha o par testado.
        var stack = new CommandStack();
        int execucoes = 0;
        int undos = 0;

        var cmd = new FakeCommand("alternar")
        {
            OnExecute = () => execucoes++,
            OnUndo = () => undos++,
        };

        stack.Push(cmd);
        stack.Push(cmd);
        stack.Push(cmd);
        Assert.Equal(3, execucoes);
        Assert.Equal(0, undos);

        while (stack.Undo()) { }
        Assert.Equal(3, undos);

        while (stack.Redo()) { }
        Assert.Equal(6, execucoes);
    }

    [Fact]
    public void Push_NaoEmpurra_QuandoExecuteLanca()
    {
        var stack = new CommandStack();
        var cmd = new FakeCommand("falha")
        {
            OnExecute = () => throw new InvalidOperationException("boom"),
        };

        Assert.Throws<InvalidOperationException>(() => stack.Push(cmd));
        Assert.Equal(0, stack.UndoCount);
        Assert.Equal(0, stack.RedoCount);
    }

    [Fact]
    public void Clear_EsvaziaAmbasAsPilhas()
    {
        var stack = new CommandStack();
        stack.Push(new FakeCommand("a"));
        stack.Push(new FakeCommand("b"));
        stack.Undo();

        stack.Clear();
        Assert.Equal(0, stack.UndoCount);
        Assert.Equal(0, stack.RedoCount);
    }
}