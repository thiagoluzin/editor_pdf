using System.Text;
using Microsoft.Data.Sqlite;
using PDFStudio.Core;

namespace PDFStudio.Storage;

/// <summary>
/// Uma ocorrencia de um termo em uma pagina.
/// </summary>
/// <param name="PageIndex">Indice zero-based da pagina.</param>
/// <param name="WordIndex">Posicao da palavra na pagina, na ordem do texto extraido.</param>
/// <param name="StartChar">Indice do caractere inicial dentro da palavra (para highlight).</param>
/// <param name="Length">Numero de caracteres cobertos pelo destaque.</param>
public readonly record struct SearchHit(int PageIndex, int WordIndex, int StartChar, int Length);

/// <summary>
/// Indice de busca em SQLite + FTS5 (Microsoft.Data.Sqlite, MIT).
/// </summary>
/// <remarks>
/// <para>
/// <b>Um banco por documento.</b> O arquivo vive em
/// <c>%LOCALAPPDATA%\PDFStudioLocal\cache\search</c> com nome derivado do
/// <c>DocumentFingerprint</c>: abrir o mesmo arquivo duas vezes reaproveita o
/// indice sem reconstruir.
/// </para>
/// <para>
/// <b>Uma linha por palavra</b>, nao por caractere. O FTS5 casa a linha com o
/// termo; a linha carrega <c>(page, word)</c>, que e tudo que a UI precisa para
/// achar o <c>WordBox</c> correspondente e desenhar o destaque. Guardar um
/// caractere por linha (tentativa anterior) nao funciona: uma busca por
/// "pdf" viraria uma busca de frase dentro de uma linha de um caractere.
/// </para>
/// <para>
/// O FTS5 e montado como tabela de <b>conteudo externo</b> sobre <c>hits</c>.
/// Motivo: FTS5 puro nao aceita <c>DELETE ... WHERE page = ?</c> nem restricoes
/// de coluna na DDL (o que derrubou a versao anterior com "term NOT NULL").
/// Com conteudo externo, <c>hits</c> e uma tabela comum — apaga, substitui e
/// consulta do jeito normal — e as triggers mantem o indice em sincronia.
/// </para>
/// </remarks>
public sealed class SearchIndex : IDisposable
{
    /// <summary>
    /// Versao do esquema. Se mudar, o banco existente e descartado e recriado:
    /// e dado derivado (contrato §2), nao ha o que migrar.
    /// </summary>
    private const int SchemaVersion = 2;

    private readonly SqliteConnection _connection;
    private readonly object _gate = new();
    private int _closing;
    internal Action? ClosingForTest;
    private bool _disposed;

    private SearchIndex(SqliteConnection connection) => _connection = connection;

    /// <summary>
    /// Abre ou cria o indice de um documento.
    /// </summary>
    /// <param name="contentKey">Chave estavel do conteudo (fingerprint do arquivo).</param>
    /// <param name="rootDirectory">Pasta do banco; padrao e a cache da aplicacao.</param>
    public static SearchIndex OpenOrCreate(string contentKey, string? rootDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentKey);

        var directory = rootDirectory ?? AppPaths.SearchIndexDirectory;
        Directory.CreateDirectory(directory);

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, contentKey + ".sqlite"),
            Mode = SqliteOpenMode.ReadWriteCreate,
        };

        var connection = new SqliteConnection(builder.ToString());
        connection.Open();

        // Dado derivado: se a maquina cair no meio da indexacao, o pior que
        // acontece e reconstruir. Nao vale pagar fsync por pagina indexada.
        Exec(connection, "PRAGMA journal_mode = WAL;");
        Exec(connection, "PRAGMA synchronous = OFF;");

        if (ReadUserVersion(connection) != SchemaVersion)
        {
            DropSchema(connection);
            CreateSchema(connection);
            Exec(connection, $"PRAGMA user_version = {SchemaVersion};");
        }

        return new SearchIndex(connection);
    }

    private static void CreateSchema(SqliteConnection connection)
    {
        Exec(connection, """
            CREATE TABLE IF NOT EXISTS hits (
                id    INTEGER PRIMARY KEY,
                page  INTEGER NOT NULL,
                word  INTEGER NOT NULL,
                term  TEXT    NOT NULL
            );
            """);

        // Page replacement must seek its own rows rather than scan all previous
        // pages on every insertion (quadratic work for large documents).
        Exec(connection, "CREATE INDEX IF NOT EXISTS hits_page ON hits(page);");

        Exec(connection, """
            CREATE VIRTUAL TABLE IF NOT EXISTS terms USING fts5(
                term,
                content = 'hits',
                content_rowid = 'id',
                tokenize = 'unicode61 remove_diacritics 2'
            );
            """);

        Exec(connection, """
            CREATE TRIGGER IF NOT EXISTS hits_ai AFTER INSERT ON hits BEGIN
                INSERT INTO terms(rowid, term) VALUES (new.id, new.term);
            END;
            """);

        Exec(connection, """
            CREATE TRIGGER IF NOT EXISTS hits_ad AFTER DELETE ON hits BEGIN
                INSERT INTO terms(terms, rowid, term) VALUES ('delete', old.id, old.term);
            END;
            """);

        Exec(connection, """
            CREATE TRIGGER IF NOT EXISTS hits_au AFTER UPDATE ON hits BEGIN
                INSERT INTO terms(terms, rowid, term) VALUES ('delete', old.id, old.term);
                INSERT INTO terms(rowid, term) VALUES (new.id, new.term);
            END;
            """);
    }

    private static void DropSchema(SqliteConnection connection)
    {
        Exec(connection, "DROP TRIGGER IF EXISTS hits_ai;");
        Exec(connection, "DROP TRIGGER IF EXISTS hits_ad;");
        Exec(connection, "DROP TRIGGER IF EXISTS hits_au;");
        Exec(connection, "DROP TABLE IF EXISTS terms;");
        Exec(connection, "DROP TABLE IF EXISTS hits;");
    }

    /// <summary>
    /// Insere as palavras de uma pagina. Idempotente: chamar duas vezes com o
    /// mesmo <paramref name="pageIndex"/> substitui o conteudo da pagina.
    /// </summary>
    public void InsertPage(int pageIndex, IReadOnlyList<string> words)
    {
        lock (_gate)
        {
            EnsureOpen();

            using var transaction = _connection.BeginTransaction();

            using (var delete = _connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM hits WHERE page = $page;";
                delete.Parameters.AddWithValue("$page", pageIndex);
                delete.ExecuteNonQuery();
            }

            using (var insert = _connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = "INSERT INTO hits(page, word, term) VALUES ($page, $word, $term);";
                var page = insert.Parameters.Add("$page", SqliteType.Integer);
                var word = insert.Parameters.Add("$word", SqliteType.Integer);
                var term = insert.Parameters.Add("$term", SqliteType.Text);
                page.Value = pageIndex;

                for (var w = 0; w < words.Count; w++)
                {
                    var text = words[w];
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        continue;
                    }

                    word.Value = w;
                    term.Value = text;
                    insert.ExecuteNonQuery();
                }
            }

            transaction.Commit();
        }
    }

    /// <summary>
    /// Quantas paginas ja estao indexadas. -1 se o indice nunca foi construido.
    /// </summary>
    public int IndexedPageCount
    {
        get
        {
            lock (_gate)
            {
                EnsureOpen();
                using var command = _connection.CreateCommand();
                command.CommandText = "SELECT COUNT(DISTINCT page) FROM hits;";
                return Convert.ToInt32(command.ExecuteScalar() ?? 0);
            }
        }
    }

    /// <summary>
    /// Procura o termo e devolve as ocorrencias, ordenadas por pagina e posicao
    /// (a ordem que o usuario espera ao apertar Enter).
    /// </summary>
    /// <param name="query">
    /// Texto a procurar. Cada token vira um prefixo ("pdf" acha "pdfoo");
    /// varios tokens sao combinados com AND.
    /// </param>
    /// <param name="limit">Limite maximo de ocorrencias.</param>
    public IReadOnlyList<SearchHit> Query(string query, int limit = 5000)
    {
        lock (_gate)
        {
            EnsureOpen();
            ArgumentException.ThrowIfNullOrEmpty(query);

            var match = BuildMatch(query);
            if (match.Length == 0)
            {
                return Array.Empty<SearchHit>();
            }

            using var command = _connection.CreateCommand();
            command.CommandText =
                "SELECT h.page, h.word, h.term FROM terms t " +
                "JOIN hits h ON h.id = t.rowid " +
                "WHERE terms MATCH $q ORDER BY rank LIMIT $limit;";
            command.Parameters.AddWithValue("$q", match);
            command.Parameters.AddWithValue("$limit", limit);

            // O primeiro token e a referencia para o offset dentro da palavra.
            var needle = FirstToken(query);

            var results = new List<SearchHit>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var term = reader.GetString(2);
                var start = term.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
                results.Add(new SearchHit(reader.GetInt32(0), reader.GetInt32(1), start < 0 ? 0 : start, needle.Length));
            }

            // ORDER BY rank embaralha; a navegacao (Enter/Shift+Enter) precisa da
            // ordem de leitura.
            results.Sort(static (a, b) =>
            {
                var byPage = a.PageIndex.CompareTo(b.PageIndex);
                return byPage != 0 ? byPage : a.WordIndex.CompareTo(b.WordIndex);
            });

            return results;
        }
    }

    /// <summary>
    /// Monta a expressao FTS5. Cada token do usuario vira um prefixo entre
    /// aspas — aspas porque o texto do usuario nao e confiavel como sintaxe.
    /// </summary>
    internal static string BuildMatch(string query)
    {
        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var builder = new StringBuilder();

        foreach (var raw in tokens)
        {
            var token = raw.Trim('*').Replace("\"", string.Empty);
            if (token.Length == 0)
            {
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append(" AND ");
            }

            builder.Append('"').Append(token.ToLowerInvariant()).Append('"').Append('*');
        }

        return builder.ToString();
    }

    private static string FirstToken(string query)
    {
        foreach (var raw in query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var token = raw.Trim('*').Replace("\"", string.Empty);
            if (token.Length > 0)
            {
                return token.ToLowerInvariant();
            }
        }

        return string.Empty;
    }

    private static void Exec(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static int ReadUserVersion(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar() ?? 0);
    }

    public void Dispose()
    {
        // Reject queued operations as soon as shutdown is requested. The owner
        // awaits its workers before calling this; direct callers must not close
        // an active index on the UI thread. An admitted transaction finishes first.
        Interlocked.Exchange(ref _closing, 1);
        ClosingForTest?.Invoke();
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _connection.Dispose();
        }
    }

    private void EnsureOpen() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _closing) != 0, this);
}
