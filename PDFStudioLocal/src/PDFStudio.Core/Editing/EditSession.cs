namespace PDFStudio.Core.Editing;

/// <summary>
/// Uma sessao de edicao: a pilha de undo/redo e o journal em disco, na ordem
/// que a armadilha 5 exige.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que isto existe (S10a, achado R5).</b> A ordem "journal DEPOIS do
/// <c>Execute</c>" — a armadilha 5 da S10 — estava escrita apenas num
/// <b>fixture de teste</b> (<c>EditingIntegrationTests.Session</c>). Em
/// producao, <see cref="CommandJournal"/> nao tinha <b>nenhum</b> chamador: nem
/// a ordem, nem o proprio journal, existiam fora dos testes. Uma garantia que
/// so existe em teste nao e uma garantia — e uma intencao.
/// </para>
/// <para>
/// <b>O que este tipo garante.</b> <see cref="Apply"/> empilha e so entao
/// anexa. Se <see cref="ICommand.Execute"/> lancar, <see cref="CommandStack.Push"/>
/// propaga a excecao <b>antes</b> de qualquer byte ir para o disco: nao ha
/// registro orfao de um comando que nao foi aplicado.
/// </para>
/// <para>
/// <b>O que este tipo NAO e.</b> Nao e o autosave (armadilha 10, pendente) e
/// nao grava PDF (S12). O journal e append-only e sincrono; quem quiser
/// escrever fora da thread de UI precisa de <c>.tmp</c> + rename (ver
/// <see cref="CommandJournal"/>).
/// </para>
/// </remarks>
public sealed class EditSession : IDisposable
{
    /// <summary>
    /// Abre a sessao sobre um workspace ja criado.
    /// </summary>
    /// <param name="workspace">Workspace do documento (dono do journal).</param>
    public EditSession(Workspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        Workspace = workspace;
        Journal = new CommandJournal(workspace);
    }

    /// <summary>Workspace da sessao (dono do <c>source.pdf</c> e do journal).</summary>
    public Workspace Workspace { get; }

    /// <summary>Pilha de undo/redo da sessao.</summary>
    public CommandStack Stack { get; } = new();

    /// <summary>Journal em disco da sessao.</summary>
    public CommandJournal Journal { get; }

    /// <summary>Entradas que podem ser desfeitas.</summary>
    public int UndoCount => Stack.UndoCount;

    /// <summary>
    /// Aplica o comando na pilha e, <b>depois</b>, anexa ao journal.
    /// </summary>
    /// <remarks>
    /// A ordem e o conteudo da armadilha 5. Invertida, um comando que falha no
    /// <c>Execute</c> deixaria no disco um registro de algo que nao aconteceu —
    /// e o recovery ofereceria um estado que nunca existiu.
    /// </remarks>
    /// <param name="command">Comando a aplicar.</param>
    public void Apply(ICommand command)
    {
        ArgumentNullException.ThrowIfNull(command);

        // Se o Execute lancar, isto propaga e nada abaixo roda.
        Stack.Push(command);
        Journal.Append(command.Serialize());
    }

    /// <summary>Desfaz a ultima entrada.</summary>
    public bool Undo() => Stack.Undo();

    /// <summary>Refaz a ultima entrada desfeita.</summary>
    public bool Redo() => Stack.Redo();

    /// <summary>Fecha o journal. Nao apaga o workspace.</summary>
    public void Dispose() => Journal.Close();
}
