using System.Text.Json;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Pilha de undo/redo com coalescing, limite de memoria e invalidacao de redo.
/// </summary>
/// <remarks>
/// <para>
/// <b>Armadilha 1.</b> Undo e por <i>memento</i>: cada comando carrega o
/// estado anterior e <see cref="ICommand.Undo"/> restaura esse estado. Nunca
/// executa o "inverso" — comandos simetricos divergem em arredondamento,
/// coalescing e dependencia externa.
/// </para>
/// <para>
/// <b>Armadilha 4.</b> Empilhar novo comando esvazia a redo stack. Sem isso
/// undo/redo deixa de ser linear.
/// </para>
/// <para>
/// <b>Armadilha 3.</b> <see cref="Push"/> chama <see cref="ICommand.TryCoalesce"/>
/// com o topo da pilha; se aceitar, o anterior e descartado e o novo toma o
/// lugar (mantendo o memento do original).
/// </para>
/// <para>
/// <b>Armadilha 12.</b> Limite de undo configuravel. Quando chega no limite,
/// descarta a entrada mais antiga e sinaliza via evento
/// <see cref="OldestEntryDiscarded"/> para a UI avisar.
/// </para>
/// </remarks>
public sealed class CommandStack
{
    /// <summary>Tamanho padrao (entradas) da pilha de undo.</summary>
    public const int DefaultUndoLimit = 500;

    private readonly LinkedList<CommandStackEntry> _undo = [];
    private readonly Stack<CommandStackEntry> _redo = [];
    private int _undoLimit;
    private long _currentVersion;
    private long _savedVersion;
    private long _nextVersion = 1;
    private bool _sealCoalesce;

    /// <summary>Verdadeiro quando o estado atual difere do último checkpoint marcado como salvo.</summary>
    public bool IsDirtySinceSave => _currentVersion != _savedVersion;
    public long CurrentVersion => _currentVersion;
    public Commands.MovedTextCompositions TextCompositions { get; } = new();

    /// <summary>
    /// Entradas que podem ser desfeitas. So leitura: para iterar ou contar.
    /// </summary>
    public int UndoCount => _undo.Count;

    /// <summary>Entradas que podem ser refeitas.</summary>
    public int RedoCount => _redo.Count;

    /// <summary>
    /// Descricao do proximo undo (<c>null</c> se pilha vazia). A UI usa para
    /// mostrar "Desfazer: Editar texto" no hint do botao.
    /// </summary>
    public string? NextUndoDescription => _undo.Last?.Value.Command.Description;
    internal IEnumerable<string> UndoDescriptions => _undo.Reverse().Select(entry => entry.Command.Description);

    /// <summary>
    /// Descricao do proximo redo (<c>null</c> se pilha vazia).
    /// </summary>
    public string? NextRedoDescription => _redo.Count > 0 ? _redo.Peek().Command.Description : null;

    /// <summary>
    /// Notifica a UI quando a entrada mais antiga do undo e descartada por
    /// limite de memoria. A UI exibe um aviso nao-silencioso (armadilha 12).
    /// </summary>
    public event EventHandler<OldestUndoDiscardedEventArgs>? OldestEntryDiscarded;
    public event EventHandler? Changed;

    public CommandStack(int undoLimit = DefaultUndoLimit)
    {
        if (undoLimit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(undoLimit), "Limite deve ser >= 1.");
        }

        _undoLimit = undoLimit;
    }

    /// <summary>
    /// Executa o comando, empilha-o na undo stack e limpa a redo stack.
    /// </summary>
    /// <remarks>
    /// <b>Armadilha 5.</b> <see cref="ICommand.Execute"/> deve ser tudo-ou-nada.
    /// Se ela levantar excecao, o documento NAO deve estar em estado parcial;
    /// a pilha NAO deve estar em estado inconsistente. Esta implementacao so
    /// empilha depois do Execute retornar com sucesso.
    /// </remarks>
    public void Push(ICommand command)
    {
        ArgumentNullException.ThrowIfNull(command);

        // Executa primeiro (armadilha 5: tudo-ou-nada). Depois tenta coalescer
        // com o topo: se coalescer, o anterior absorve este (o anterior tem o
        // memento da run inteira), e este e descartado. O estado ja foi
        // atualizado pelo Execute deste, e o anterior passa a representar o
        // estado final — Undo restaura o memento do anterior (o original).
        //
        // A ordem importa: coalescer ANTES de executar descartava comandos
        // sem efeito, e o estado ficava preso no _newText do primeiro comando
        // da run. Coalescer DEPOIS faz cada caractere contribuir para o
        // estado e o undo reverter tudo de uma vez.
        command.Execute();

        if (!_sealCoalesce && _undo.Last is { Value: { } lastEntry } && command.TryCoalesce(lastEntry.Command))
        {
            _redo.Clear();
            Changed?.Invoke(this, EventArgs.Empty);
            // O anterior incorporou este. Descarta a entrada nova.
            return;
        }

        // Limpa redo: empilhar novo comando invalida qualquer redo pendente
        // (armadilha 4). Undo/redo linear e' "execute, undo, execute" — nao
        // "execute, undo, execute outro, redo do primeiro".
        _redo.Clear();
        _sealCoalesce = false;

        var versionBefore = _currentVersion;
        var versionAfter = _nextVersion++;
        var entry = new CommandStackEntry(command, versionBefore, versionAfter);
        _currentVersion = versionAfter;
        _undo.AddLast(entry);

        // Aplica limite, descartando do MAIS ANTIGO (armadilha 12).
        while (_undo.Count > _undoLimit)
        {
            var oldest = _undo.First!;
            _undo.RemoveFirst();
            OldestEntryDiscarded?.Invoke(
                this,
                new OldestUndoDiscardedEventArgs(oldest.Value.Command.Description));
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Desfaz a ultima entrada da pilha de undo e a move para a redo stack.
    /// </summary>
    /// <returns><c>true</c> se houve undo; <c>false</c> se a pilha estava vazia.</returns>
    public bool Undo()
    {
        if (_undo.Count == 0)
        {
            return false;
        }

        var entry = _undo.Last!.Value;
        _undo.RemoveLast();
        entry.Command.Undo();
        _currentVersion = entry.VersionBefore;
        _sealCoalesce = true;
        _redo.Push(entry);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Refaz a ultima entrada desfeita e a move de volta para a undo stack.
    /// </summary>
    public bool Redo()
    {
        if (_redo.Count == 0)
        {
            return false;
        }

        var entry = _redo.Pop();
        entry.Command.Execute();
        _currentVersion = entry.VersionAfter;
        _sealCoalesce = true;
        _undo.AddLast(entry);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Marca a versão atual da pilha como sincronizada com o último salvamento em disco,
    /// sem apagar o histórico de Desfazer/Refazer.
    /// </summary>
    public void MarkSaved()
    {
        _savedVersion = _currentVersion;
        _sealCoalesce = true;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Esvazia ambas as pilhas. Use em "Fechar" ou "Descartar alteracoes".
    /// </summary>
    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        TextCompositions.Clear();
        _currentVersion = _nextVersion++;
        _savedVersion = _currentVersion;
        _sealCoalesce = false;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Serializa todas as entradas para um iteravel de <see cref="CommandRecord"/>.
    /// </summary>
    /// <remarks>
    /// O journal grava <b>todos</b> os comandos da undo stack. Replay a partir
    /// do snapshot inicial reconstroi o estado. Entradas na redo stack NAO sao
    /// serializadas — um recovery sempre parte do zero.
    /// </remarks>
    public IEnumerable<CommandRecord> Snapshot() =>
        _undo.Select(e => e.Command.Serialize());

    private sealed record CommandStackEntry(ICommand Command, long VersionBefore, long VersionAfter);
}

/// <summary>Argumentos do evento <see cref="CommandStack.OldestEntryDiscarded"/>.</summary>
public sealed class OldestUndoDiscardedEventArgs : EventArgs
{
    public OldestUndoDiscardedEventArgs(string discardedDescription)
    {
        DiscardedDescription = discardedDescription;
    }

    public string DiscardedDescription { get; }
}

/// <summary>Opcoes de serializacao JSON para o journal.</summary>
public static class CommandJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };
}
