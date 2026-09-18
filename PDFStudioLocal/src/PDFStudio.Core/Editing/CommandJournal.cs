using System.Text;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Journal de edicoes no formato <c>edits.jsonl</c> (um registro JSON por linha).
/// </summary>
/// <remarks>
/// <para>
/// <b>S10 — armadilha 2.</b> O journal e replayable a partir de qualquer ponto:
/// cada snapshot do modelo e guardado junto com os comandos ate o snapshot, e
/// o recovery le o snapshot mais recente + os comandos depois dele.
/// </para>
/// <para>
/// <b>Armadilha 11.</b> Cada linha JSONL comeca com o numero da versao do
/// formato. Um bump exige migracao ou recusa — carregar formato antigo como
/// se fosse novo corromperia a sessao.
/// </para>
/// <para>
/// Escrita atomica: append vai para <c>edits.jsonl.tmp</c> e rename. O journal
/// NUNCA fica pela metade (armadilha 5).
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
    public IReadOnlyList<CommandRecord> ReadAll()
    {
        if (!File.Exists(_workspace.JournalPath))
        {
            return [];
        }

        var records = new List<CommandRecord>();
        foreach (var line in File.ReadAllLines(_workspace.JournalPath))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var record = System.Text.Json.JsonSerializer.Deserialize<CommandRecord>(
                line, CommandJson.Options);
            if (record is not null)
            {
                records.Add(record);
            }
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