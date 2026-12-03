using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using PDFStudio.Core;

namespace PDFStudio.Analysis;

public static class FolderSearchIndex
{
    private static string DatabasePath(string root, bool recursive, bool englishStems, string? cache)
    {
        var key = $"{(OperatingSystem.IsWindows() ? root.ToUpperInvariant() : root)}|{recursive}|{englishStems}";
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".sqlite";
        return Path.Combine(cache ?? Path.Combine(AppPaths.SearchIndexDirectory, "pastas"), name);
    }

    public static void Clear(string folder, bool recursive, string? cache = null)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        foreach (var stems in new[] { false, true })
        {
            var path = DatabasePath(root, recursive, stems, cache);
            if (File.Exists(path)) File.Delete(path);
        }
    }

    public static FolderPdfSearch.Result Find(string folder, string expression, bool recursive, bool englishStems,
        CancellationToken token, IProgress<string>? progress = null, string? cache = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        token.ThrowIfCancellationRequested();
        var path = DatabasePath(root, recursive, englishStems, cache);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        var tokenizer = englishStems ? "porter unicode61" : "unicode61";
        cmd.CommandText = $"""
            PRAGMA secure_delete=ON;
            CREATE TABLE IF NOT EXISTS files(path TEXT PRIMARY KEY, digest BLOB NOT NULL, first_row INTEGER, last_row INTEGER);
            CREATE VIRTUAL TABLE IF NOT EXISTS pages USING fts5(body, path UNINDEXED, page UNINDEXED, tokenize='{tokenizer}');
            INSERT INTO pages(pages,rank) VALUES('secure-delete',1);
            CREATE TEMP TABLE present(path TEXT PRIMARY KEY);
            """;
        cmd.ExecuteNonQuery();
        // Parse before reading the folder so a typo in a query returns immediately.
        cmd.CommandText = "SELECT rowid FROM pages WHERE pages MATCH $expression LIMIT 1";
        cmd.Parameters.AddWithValue("$expression", expression);
        try { cmd.ExecuteScalar(); }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 1)
        { throw new ArgumentException("Expressão inválida. Confira os parênteses, as aspas e os operadores AND, OR, NOT e NEAR.", ex); }

        List<string> unread = [];
        int read = 0;
        FolderPdfSearch.Visit(root, recursive, token, progress, unread, (file, relative) =>
        {
            // Writers cannot replace this revision between hashing and text extraction.
            using var source = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
            var digest = SHA256.HashData(source);
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$path", relative);
            cmd.CommandText = "SELECT digest FROM files WHERE path=$path";
            if (cmd.ExecuteScalar() is not byte[] previous || !previous.AsSpan().SequenceEqual(digest))
            {
                tx.Save("reindex");
                try
                {
                    cmd.CommandText = """
                        DELETE FROM pages WHERE rowid BETWEEN (SELECT first_row FROM files WHERE path=$path)
                            AND (SELECT last_row FROM files WHERE path=$path);
                        DELETE FROM files WHERE path=$path;
                        """;
                    cmd.ExecuteNonQuery();
                    using var pdf = new PdfPigTextExtractor(file.FullName);
                    if (pdf.IsEncrypted) throw new IOException("PDF protegido. O conteúdo permanece fora do índice.");
                    int pages = pdf.PageCount;
                    long first = 0, last = 0;
                    cmd.CommandText = "INSERT INTO pages(body,path,page) VALUES($body,$path,$page); SELECT last_insert_rowid();";
                    var body = cmd.Parameters.Add("$body", SqliteType.Text);
                    var page = cmd.Parameters.Add("$page", SqliteType.Integer);
                    for (int i = 0; i < pages; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        body.Value = string.Join(" ", pdf.Extract(i).Words.Select(w => w.Text));
                        page.Value = i + 1;
                        last = (long)cmd.ExecuteScalar()!;
                        if (i == 0) first = last;
                    }
                    cmd.CommandText = "INSERT INTO files VALUES($path,$digest,$first,$last)";
                    cmd.Parameters.AddWithValue("$digest", digest);
                    cmd.Parameters.AddWithValue("$first", first);
                    cmd.Parameters.AddWithValue("$last", last);
                    cmd.ExecuteNonQuery();
                    tx.Release("reindex");
                }
                catch { tx.Rollback("reindex"); tx.Release("reindex"); throw; }
            }
            cmd.CommandText = "INSERT INTO present VALUES($path)";
            cmd.ExecuteNonQuery();
            read++;
        });
        cmd.Parameters.Clear();
        cmd.CommandText = """
            DELETE FROM pages WHERE rowid IN
                (SELECT pages.rowid FROM files JOIN pages ON pages.rowid BETWEEN files.first_row AND files.last_row
                 WHERE files.path NOT IN (SELECT path FROM present));
            DELETE FROM files WHERE path NOT IN (SELECT path FROM present);
            """;
        cmd.ExecuteNonQuery();
        var marker = Guid.NewGuid().ToString("N");
        cmd.CommandText = """
            SELECT path,page,highlight(pages,0,$marker,''),snippet(pages,0,'','','…',18)
            FROM pages WHERE pages MATCH $expression ORDER BY path COLLATE NOCASE, CAST(page AS INTEGER);
            """;
        cmd.Parameters.AddWithValue("$marker", marker);
        cmd.Parameters.AddWithValue("$expression", expression);
        List<FolderPdfSearch.Hit> hits = [];
        using (var rows = cmd.ExecuteReader())
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                var relative = rows.GetString(0);
                int count = rows.GetString(2).AsSpan().Count(marker);
                hits.Add(new(Path.Combine(root, relative), relative, rows.GetInt32(1), count, rows.GetString(3)));
            }
        token.ThrowIfCancellationRequested();
        tx.Commit();
        return new(read, hits, unread);
    }
}
