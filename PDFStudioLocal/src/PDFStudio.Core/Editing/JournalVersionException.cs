using System.Globalization;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Um registro do journal tem <c>Version</c> incompativel com a versao que este
/// codigo le (S10a, achado R3-c da revisao da S10).
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que isto existe.</b> <see cref="CommandJournal.ReadAll"/> nunca olhava
/// <c>record.Version</c>. Um journal com <c>"version":99</c> — de um build mais
/// novo, ou de uma migracao que nao rodou — carregava em silencio e o replay
/// executaria comandos de um formato que o codigo nao entende. E exatamente o
/// que o DoD complementar da armadilha 11 proibe: <i>nunca carrega formato
/// antigo como se fosse novo</i>. O teste <c>Armadilha11_VersaoFormatada_CarregaTudo</c>
/// nunca fazia bump — era round-trip com nome de migracao.
/// </para>
/// <para>
/// <b>Por que excecao, e nao um status como o do manifesto.</b> O manifesto
/// devolve <see cref="WorkspaceRecoveryStatus.ManifestVersionMismatch"/> porque
/// a UI decide o que fazer. Aqui nao ha decisao util: devolver uma lista
/// <b>curta</b> (pulando o registro estranho) e pior que recusar, porque lista
/// curta e replay corrompido — e replay corrompido parece replay que funcionou.
/// Quem chama que trate: migrar, ou descartar a sessao.
/// </para>
/// <para>
/// <b>O numero da linha vai na mensagem</b> porque o journal e append-only e
/// pode ter milhares de registros: "versao errada" sem dizer onde obriga a
/// abrir o arquivo e procurar.
/// </para>
/// </remarks>
public sealed class JournalVersionException : Exception
{
    /// <summary>
    /// Monta a excecao com as duas versoes e a linha do registro.
    /// </summary>
    /// <param name="encontrada">A versao que estava no disco.</param>
    /// <param name="esperada">A versao que este codigo le (<see cref="CommandJournal.FormatVersion"/>).</param>
    /// <param name="linha">Numero da linha (1-based) dentro do <c>edits.jsonl</c>.</param>
    public JournalVersionException(int encontrada, int esperada, int linha)
        : base(Mensagem(encontrada, esperada, linha))
    {
        Encontrada = encontrada;
        Esperada = esperada;
        Linha = linha;
    }

    /// <summary>A versao que estava no disco.</summary>
    public int Encontrada { get; }

    /// <summary>A versao que este codigo le.</summary>
    public int Esperada { get; }

    /// <summary>Linha (1-based) do registro recusado.</summary>
    public int Linha { get; }

    private static string Mensagem(int encontrada, int esperada, int linha) =>
        string.Format(
            CultureInfo.InvariantCulture,
            "O registro da linha {0} do journal tem a versao {1}, e este codigo le a versao {2}. " +
            "Carregar formato antigo (ou novo) como se fosse o atual corrompe o replay " +
            "(armadilha 11): migrar o journal ou descartar a sessao.",
            linha,
            encontrada,
            esperada);
}
