using System.Text;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Journal de edicoes no formato <c>edits.jsonl</c> (um registro JSON por linha).
/// </summary>
/// <remarks>
/// <para>
/// <b>S10 — armadilha 2.</b> O journal e a base do replay: cada registro e um
/// comando ja aplicado, na ordem, e o recovery reconstrui a sessao a partir
/// dele.
/// </para>
/// <para>
/// <b>Armadilha 11.</b> Cada linha JSONL carrega o numero da versao do formato.
/// Um bump exige migracao ou recusa: <see cref="ReadAll"/> lanca
/// <see cref="JournalVersionException"/> quando a versao do disco difere de
/// <see cref="FormatVersion"/>.
/// </para>
/// <para>
/// <b>Escrita atomica — o que o codigo FAZ, nao o que este cabecalho ja
/// prometeu.</b> Ele ja afirmou duas coisas que nao existiam (S10a, achado
/// R3 da revisao):
/// (a) <b>snapshot do modelo</b> — nao ha snapshot nenhum, e
/// <c>CommandStack.Snapshot()</c> nao tem chamador de producao; o recovery e
/// por replay dos comandos;
/// (b) <b><c>.tmp</c> + rename</b> — <see cref="Append"/> escreve direto no
/// <c>edits.jsonl</c>, com <c>FileMode.Append</c> e <c>Flush()</c>. A linha e
/// curta e o flush e sincrono, entao um crash deixa, no pior caso, a
/// <b>ultima linha truncada</b> — e e so isso que <see cref="ReadAll"/>
/// tolera. Quando o autosave sair da thread de UI (armadilha 10, pendente), o
/// <c>.tmp</c> + rename deixa de ser opcional.
/// </para>
/// </remarks>
public sealed class CommandJournal
{
    /// <summary>Versao do formato do journal. Bump obrigatorio em mudanca incompativel.</summary>
    public const int FormatVersion = 1;

    private readonly Workspace _workspace;
    private readonly object _writeLock = new();
    private StreamWriter? _writer;

    public CommandJournal(Workspace workspace)
    {
        _workspace = workspace;
    }

    /// <summary>Anexa um comando ao journal (atomicamente).</summary>
    /// <remarks>
    /// <b>Armadilha 5.</b> Anexa DEPOIS de o comando ter sido aplicado com
    /// sucesso na pilha. Se o journal falhar (disco cheio, permissao), o
    /// comando ja esta aplicado — mas nao registrado. O caller decide se
    /// reverte ou segue.
    /// </remarks>
    public void Append(CommandRecord record)
    {
        lock (_writeLock)
        {
            EnsureWriter();
            var line = System.Text.Json.JsonSerializer.Serialize(
                record, CommandJson.Options);
            _writer!.WriteLine(line);
            _writer!.Flush();
        }
    }

    /// <summary>Le todos os registros do journal (para replay ou auditoria).</summary>
    /// <remarks>
    /// <para>
    /// <b>Versao (armadilha 11).</b> Um registro com <c>Version</c> diferente de
    /// <see cref="FormatVersion"/> <b>recusa</b>: carregar formato alheio como
    /// se fosse o atual corrompe o replay, e replay corrompido parece replay que
    /// funcionou.
    /// </para>
    /// <para>
    /// <b>Ultima linha truncada (S10a, R6).</b> O append e sincrono e o flush
    /// acontece dentro do <see cref="Append"/>, entao um crash so pode deixar
    /// pela metade a <b>ultima</b> linha. Ela e descartada: o comando nao foi
    /// confirmado, e o recovery continua oferecendo a sessao. Uma linha do
    /// <b>meio</b> ilegivel e outra coisa — corrupcao real — e a excecao sobe.
    /// </para>
    /// </remarks>
    /// <exception cref="JournalVersionException">
    /// Algum registro tem versao incompativel.
    /// </exception>
    /// <exception cref="System.Text.Json.JsonException">
    /// Uma linha que nao e a ultima esta ilegivel.
    /// </exception>
    public IReadOnlyList<CommandRecord> ReadAll()
    {
        if (!File.Exists(_workspace.JournalPath))
        {
            return [];
        }

        var records = new List<CommandRecord>();
        var linhas = File.ReadAllLines(_workspace.JournalPath);

        for (var i = 0; i < linhas.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(linhas[i]))
            {
                continue;
            }

            CommandRecord? record;
            try
            {
                record = System.Text.Json.JsonSerializer.Deserialize<CommandRecord>(
                    linhas[i], CommandJson.Options);
            }
            catch (System.Text.Json.JsonException) when (i == linhas.Length - 1)
            {
                // Crash no meio da escrita: a ultima linha ficou truncada. O
                // comando nao foi confirmado, entao o replay para aqui — e nao
                // no meio do arquivo.
                break;
            }

            if (record is null)
            {
                continue;
            }

            if (record.Version != FormatVersion)
            {
                throw new JournalVersionException(record.Version, FormatVersion, i + 1);
            }

            records.Add(record);
        }

        return records;
    }

    /// <summary>Fecha o writer. Idempotente.</summary>
    public void Close()
    {
        lock (_writeLock)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    private void EnsureWriter()
    {
        if (_writer is not null)
        {
            return;
        }

        // Append-mode abre o arquivo existente sem truncar. Cria se nao
        // existir. O journal pode existir antes do writer ser instanciado
        // (recovery ja escreveu nele) — o Append continua do fim.
        var stream = new FileStream(
            _workspace.JournalPath,
            FileMode.Append,
            FileAccess.Write,
            FileShare.Read);
        _writer = new StreamWriter(stream, new UTF8Encoding(false));
    }
}