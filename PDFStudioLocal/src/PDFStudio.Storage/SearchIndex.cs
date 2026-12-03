using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using PDFStudio.Core;

namespace PDFStudio.Storage;

/// <summary>
/// Uma ocorrencia de um termo ou frase em uma pagina.
/// </summary>
/// <param name="PageIndex">Indice zero-based da pagina.</param>
/// <param name="WordIndex">Posicao da primeira palavra na pagina, na ordem do texto extraido.</param>
/// <param name="StartChar">Indice do caractere inicial dentro da primeira palavra (para highlight).</param>
/// <param name="Length">Numero de caracteres cobertos pelo destaque na primeira palavra.</param>
/// <param name="WordCount">Quantidade de palavras consecutivas cobertas (1 para termo simples, N para frase).</param>
public readonly record struct SearchHit(
    int PageIndex,
    int WordIndex,
    int StartChar,
    int Length,
    int WordCount = 1);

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
/// achar o <c>WordBox</c> correspondente e desenhar o destaque. Para buscas com
/// multiplas palavras (ex.: <c>"nota fiscal"</c>), o primeiro token filtra
/// candidatos via FTS5 e o indice composto <c>hits_page_word</c> confirma a
/// sequencia adjacente <c>(page, word + k)</c>.
/// </para>
/// </remarks>
public sealed class SearchIndex : IDisposable
{
    /// <summary>
    /// Versao do esquema. Se mudar, o banco existente e descartado e recriado:
    /// e dado derivado (contrato §2), nao ha o que migrar.
    /// </summary>
    private const int SchemaVersion = 4;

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
        try
        {
            connection.Open();
            Exec(connection, "PRAGMA journal_mode = WAL;");
            Exec(connection, "PRAGMA synchronous = NORMAL;");
            if (ReadUserVersion(connection) != SchemaVersion)
            {
                Exec(connection, "BEGIN IMMEDIATE;");
                try
                {
                    if (ReadUserVersion(connection) != SchemaVersion)
                    {
                        DropSchema(connection);
                        CreateSchema(connection);
                        Exec(connection, $"PRAGMA user_version = {SchemaVersion};");
                    }
                    Exec(connection, "COMMIT;");
                }
                catch { Exec(connection, "ROLLBACK;"); throw; }
            }
            return new SearchIndex(connection);
        }
        catch { connection.Dispose(); throw; }
    }

    private static void CreateSchema(SqliteConnection connection)
    {
        Exec(connection, "CREATE TABLE completed_pages(page INTEGER PRIMARY KEY);");
        Exec(connection, """
            CREATE TABLE IF NOT EXISTS hits (
                id    INTEGER PRIMARY KEY,
                page  INTEGER NOT NULL,
                word  INTEGER NOT NULL,
                term  TEXT    NOT NULL
            );
            """);

        // Page replacement seeks by page, and phrase verification seeks (page, word).
        Exec(connection, "CREATE INDEX IF NOT EXISTS hits_page_word ON hits(page, word);");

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
        Exec(connection, "DROP TABLE IF EXISTS completed_pages;");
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

            using var complete = _connection.CreateCommand();
            complete.Transaction = transaction;
            complete.CommandText = "INSERT OR IGNORE INTO completed_pages VALUES($page)";
            complete.Parameters.AddWithValue("$page", pageIndex);
            complete.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    /// <summary>
    /// Número de páginas contíguas indexadas desde a primeira, incluindo páginas sem texto.
    /// </summary>
    public int IndexedPageCount
    {
        get
        {
            lock (_gate)
            {
                EnsureOpen();
                using var command = _connection.CreateCommand();
                command.CommandText = """
                    SELECT CASE WHEN EXISTS(SELECT 1 FROM completed_pages WHERE page=0) THEN
                      (SELECT MIN(p.page+1) FROM completed_pages p
                       WHERE NOT EXISTS(SELECT 1 FROM completed_pages n WHERE n.page=p.page+1)) ELSE 0 END;
                    """;
                return Convert.ToInt32(command.ExecuteScalar() ?? 0);
            }
        }
    }

    /// <summary>
    /// Procura o termo ou frase e devolve as ocorrencias ordenadas por pagina e
    /// posicao (a ordem que o usuario espera ao apertar Enter).
    /// </summary>
    /// <param name="query">
    /// Texto a procurar. Um token simples busca por prefixo no FTS5; multiplos
    /// tokens localizam sequencias adjacentes de palavras na mesma pagina.
    /// </param>
    /// <param name="limit">Limite maximo de ocorrencias.</param>
    public IReadOnlyList<SearchHit> Query(string query, int limit = 5000) => Query(query, limit, false);

    public IReadOnlyList<SearchHit> Query(string query, int limit, bool matchCase, bool wholeWords = false)
    {
        lock (_gate)
        {
            EnsureOpen();
            ArgumentException.ThrowIfNullOrEmpty(query);

            var tokens = ExtractQueryTokens(query);
            if (tokens.Count == 0)
            {
                return Array.Empty<SearchHit>();
            }

            if (tokens.Count == 1)
            {
                return QuerySingleToken(tokens[0], limit, matchCase, wholeWords);
            }

            return QueryPhrase(tokens, limit, matchCase, wholeWords);
        }
    }

    private IReadOnlyList<SearchHit> QuerySingleToken(string needle, int limit, bool matchCase, bool wholeWords)
    {
        var match = BuildSingleMatch(needle);
        using var command = _connection.CreateCommand();
        command.CommandText =
            "SELECT h.page, h.word, h.term FROM terms t " +
            "JOIN hits h ON h.id = t.rowid " +
            "WHERE terms MATCH $q ORDER BY h.page, h.word LIMIT $limit;";
        command.Parameters.AddWithValue("$q", match);
        command.Parameters.AddWithValue("$limit", matchCase || wholeWords ? -1 : limit);

        var results = new List<SearchHit>();
        using (var reader = command.ExecuteReader())
        {
            while ((limit < 0 || results.Count < limit) && reader.Read())
            {
                var term = reader.GetString(2);
                int start, length = needle.Length;
                if (matchCase || wholeWords)
                {
                    if (!FindToken(term, needle, matchCase, wholeWords, out start, out length)) continue;
                }
                else start = FindFoldedIndex(term, needle);
                results.Add(new SearchHit(reader.GetInt32(0), reader.GetInt32(1), start, length, 1));
            }
        }

        return results;
    }

    private IReadOnlyList<SearchHit> QueryPhrase(IReadOnlyList<string> tokens, int limit, bool matchCase, bool wholeWords)
    {
        var firstFolded = FoldDiacritics(tokens[0]);
        var foldedTokens = new string[tokens.Count];
        for (var i = 0; i < tokens.Count; i++)
        {
            foldedTokens[i] = FoldDiacritics(tokens[i]);
        }

        var anchors = new List<(int Page, int Word, string Term)>();
        using (var anchorCmd = _connection.CreateCommand())
        {
            anchorCmd.CommandText =
                "SELECT h.page, h.word, h.term FROM terms t " +
                "JOIN hits h ON h.id = t.rowid " +
                "WHERE terms MATCH $q;";
            anchorCmd.Parameters.AddWithValue("$q", BuildSingleMatch(tokens[0]));

            using var reader = anchorCmd.ExecuteReader();
            while (reader.Read())
            {
                anchors.Add((reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2)));
            }
        }

        if (anchors.Count == 0)
        {
            return Array.Empty<SearchHit>();
        }

        anchors.Sort(static (a, b) =>
        {
            var byPage = a.Page.CompareTo(b.Page);
            return byPage != 0 ? byPage : a.Word.CompareTo(b.Word);
        });

        using var followCmd = _connection.CreateCommand();
        followCmd.CommandText =
            "SELECT word, term FROM hits " +
            "WHERE page = $page AND word > $startWord AND word <= $endWord " +
            "ORDER BY word;";
        var pageParam = followCmd.Parameters.Add("$page", SqliteType.Integer);
        var startParam = followCmd.Parameters.Add("$startWord", SqliteType.Integer);
        var endParam = followCmd.Parameters.Add("$endWord", SqliteType.Integer);

        var results = new List<SearchHit>();
        foreach (var anchor in anchors)
        {
            if (results.Count >= limit)
            {
                break;
            }

            int anchorStart = FindFoldedIndex(anchor.Term, tokens[0]), anchorLength = tokens[0].Length;
            if (!WordMatchesToken(anchor.Term, firstFolded, isLastToken: false) ||
                ((matchCase || wholeWords) && !FindToken(anchor.Term, tokens[0], matchCase, true, out anchorStart, out anchorLength)))
            {
                continue;
            }

            pageParam.Value = anchor.Page;
            startParam.Value = anchor.Word;
            endParam.Value = anchor.Word + tokens.Count - 1;

            var matched = 1;
            using (var reader = followCmd.ExecuteReader())
            {
                while (reader.Read() && matched < tokens.Count)
                {
                    var expectedWordIndex = anchor.Word + matched;
                    if (reader.GetInt32(0) != expectedWordIndex)
                    {
                        break;
                    }

                    var candidateTerm = reader.GetString(1);
                    var isLast = matched == tokens.Count - 1;
                    if (!WordMatchesToken(candidateTerm, foldedTokens[matched], isLast) ||
                        ((matchCase || wholeWords) && !FindToken(candidateTerm, tokens[matched], matchCase, wholeWords || !isLast, out _, out _)))
                    {
                        break;
                    }

                    matched++;
                }
            }

            if (matched == tokens.Count)
            {
                results.Add(new SearchHit(anchor.Page, anchor.Word, anchorStart, anchorLength, tokens.Count));
            }
        }

        return results;
    }

    /// <summary>
    /// Monta a expressao FTS5 do primeiro/unico token como prefixo entre aspas.
    /// </summary>
    internal static string BuildMatch(string query)
    {
        var tokens = ExtractQueryTokens(query);
        return tokens.Count == 0 ? string.Empty : BuildSingleMatch(tokens[0]);
    }

    private static string BuildSingleMatch(string token) =>
        "\"" + token.ToLowerInvariant() + "\"*";

    private static List<string> ExtractQueryTokens(string query)
    {
        var list = new List<string>();
        foreach (var raw in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var cleaned = TrimPunctuation(raw.Trim('*').Replace("\"", string.Empty));
            if (cleaned.Length > 0)
            {
                list.Add(cleaned);
            }
        }

        return list;
    }

    private static bool WordMatchesToken(string rawWord, string foldedToken, bool isLastToken)
    {
        var foldedWord = FoldDiacritics(TrimPunctuation(rawWord));
        if (foldedWord.Length == 0)
        {
            return false;
        }

        // Em frase multi-palavra, os tokens anteriores ao ultimo devem casar a
        // palavra (ou prefixo caso venham colados com pontuacao interna), e o
        // ultimo aceita prefixo para que digitar "nota fisc" ja encontre "nota fiscal".
        return isLastToken
            ? foldedWord.StartsWith(foldedToken, StringComparison.Ordinal)
            : string.Equals(foldedWord, foldedToken, StringComparison.Ordinal)
              || foldedWord.StartsWith(foldedToken + "-", StringComparison.Ordinal)
              || foldedWord.StartsWith(foldedToken + "/", StringComparison.Ordinal);
    }

    private static bool FindToken(string text, string needle, bool matchCase, bool whole, out int start, out int length)
    {
        var options = CompareOptions.IgnoreNonSpace | (matchCase ? CompareOptions.None : CompareOptions.IgnoreCase);
        var comparison = CultureInfo.InvariantCulture.CompareInfo;
        for (int offset = 0; offset < text.Length;)
        {
            int index = comparison.IndexOf(text.AsSpan(offset), needle.AsSpan(), options, out length);
            if (index < 0 || length == 0) break;
            start = offset + index;
            int end = start + length;
            if ((start == 0 || !WordCharacter(text, start - 1)) && (!whole || end == text.Length || !WordCharacter(text, end)))
                return true;
            offset = start + 1;
        }
        start = length = 0;
        return false;
    }

    private static bool WordCharacter(string text, int index)
    {
        if (index > 0 && char.IsLowSurrogate(text[index]) && char.IsHighSurrogate(text[index - 1])) index--;
        return Rune.TryGetRuneAt(text, index, out var rune) && (Rune.IsLetterOrDigit(rune) || rune.Value == '_' ||
            Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark);
    }

    private static string TrimPunctuation(string value)
    {
        var start = 0;
        var end = value.Length - 1;
        while (start <= end && char.IsPunctuation(value[start]))
        {
            start++;
        }

        while (end >= start && char.IsPunctuation(value[end]))
        {
            end--;
        }

        return start > end ? string.Empty : value[start..(end + 1)];
    }

    private static string FoldDiacritics(string text)
    {
        var normalized = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    private static int FindFoldedIndex(string term, string needle)
    {
        var direct = term.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
        if (direct >= 0)
        {
            return direct;
        }

        var foldedTerm = FoldDiacritics(term);
        var foldedNeedle = FoldDiacritics(needle);
        var foldedIdx = foldedTerm.IndexOf(foldedNeedle, StringComparison.Ordinal);
        return foldedIdx < 0 ? 0 : Math.Min(foldedIdx, Math.Max(0, term.Length - 1));
    }

    private void EnsureOpen()
    {
        if (Volatile.Read(ref _closing) != 0) throw new ObjectDisposedException(nameof(SearchIndex));
    }

    private static int ReadUserVersion(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar() ?? 0);
    }

    private static void Exec(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closing, 1) != 0) return;
        ClosingForTest?.Invoke();
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _connection.Close();
            SqliteConnection.ClearPool(_connection);
            _connection.Dispose();
        }
    }
}
