namespace PDFStudio.Core.Editing;

/// <summary>
/// Acao de edicao reversivel aplicada ao documento.
/// </summary>
/// <remarks>
/// <para>
/// Sessao S10: undo/redo com memento (armadilha 1), coalescing (armadilha 3),
/// journal (armadilhas 2/11) e teste par Execute/Undo (armadilha 15).
/// </para>
/// <para>
/// <b>Nao confundir com <c>ICommand</c> do WPF/MVVM.</b> O contrato de edicao
/// tem um semantica de <i>undo</i> propria, separada do comando de UI. O
/// <c>RelayCommand</c> do CommunityToolkit continua sendo usado na camada
/// de ViewModel; este tipo mora na camada Core e nao conhece WPF.
/// </para>
/// </remarks>
public interface ICommand
{
    /// <summary>Descricao humana para a UI ("Editar 'Relatorio'").</summary>
    string Description { get; }

    /// <summary>
    /// Aplica o comando. Deve ser tudo-ou-nada (armadilha 5): ou o documento
    /// termina no estado novo, ou termina no estado velho. Nao levantar
    /// excecao no meio.
    /// </summary>
    void Execute();

    /// <summary>
    /// Reverte para o estado exato de antes do <see cref="Execute"/>.
    /// Implementado por <b>memento</b> (estado anterior capturado no construtor),
    /// nunca por replay inverso (armadilha 1).
    /// </summary>
    void Undo();

    /// <summary>
    /// Junta este comando com o anterior quando ambos forem da mesma classe e
    /// puderem ser combinados (ex.: caracteres digitados seguidos). Devolve
    /// <c>true</c> se aceitou a juncao (e descartou o anterior); senao, a pilha
    /// empilha os dois separadamente.
    /// </summary>
    /// <remarks>
    /// <b>Armadilha 3.</b> Digitar "Thiago" sem coalesce explode a pilha em
    /// 7 entradas. O criterio da S10: 200 ms sem digitacao, OU mesmo bloco de
    /// texto, OU tecla nao-caractere (Enter, Backspace longo) nao coalesce.
    /// </remarks>
    bool TryCoalesce(ICommand previous) => false;

    /// <summary>
    /// Serializacao para o journal. Cada comando e idempotente no formato e
    /// carrega o hash do objeto (armadilha 2).
    /// </summary>
    CommandRecord Serialize();
}

/// <summary>
/// Registro de comando no journal (<c>edits.jsonl</c>). E o que vai pro disco
/// e o que o recovery le.
/// </summary>
/// <param name="Version">Versao do formato do registro. Mudou? Bump + migracao (armadilha 11).</param>
/// <param name="Timestamp">UTC ISO 8601, monotonicamente nao-necessario (e sequencial dentro da sessao).</param>
/// <param name="Type">Nome qualificado do tipo de comando (resolvido por <c>Type.GetType</c>).</param>
/// <param name="ObjectHash">Hash do objeto afetado, para detectar conflito entre journal e PDF.</param>
/// <param name="Payload">Serializacao especifica do comando (JSON).</param>
public sealed record CommandRecord(
    int Version,
    string Timestamp,
    string Type,
    string ObjectHash,
    string Payload);