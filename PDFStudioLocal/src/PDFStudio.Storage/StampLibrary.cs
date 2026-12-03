using Microsoft.Data.Sqlite;
using PDFStudio.Core;
using PDFStudio.Core.Annotations;

namespace PDFStudio.Storage;

public sealed record StampEntry(long Id, string Name);

public sealed class StampLibrary : IDisposable
{
    private readonly SqliteConnection _db;

    public StampLibrary(string? path = null)
    {
        path ??= Path.Combine(AppPaths.LocalAppDataRoot, "carimbos.sqlite");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true, Pooling = false }.ToString());
        try
        {
            _db.Open();
            using var schema = Command("""
                CREATE TABLE IF NOT EXISTS categories(id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL COLLATE NOCASE UNIQUE);
                CREATE TABLE IF NOT EXISTS stamps(id INTEGER PRIMARY KEY AUTOINCREMENT, category INTEGER NOT NULL REFERENCES categories(id),
                    name TEXT NOT NULL COLLATE NOCASE, format TEXT NOT NULL, ratio REAL NOT NULL, art BLOB NOT NULL, preview BLOB NOT NULL,
                    UNIQUE(category,name));
                INSERT OR IGNORE INTO categories(name) SELECT 'Meus carimbos' WHERE NOT EXISTS (SELECT 1 FROM categories);
                """);
            schema.ExecuteNonQuery();
        }
        catch { _db.Dispose(); throw; }
    }

    private SqliteCommand Command(string sql, params (string Key, object Value)[] parameters)
    {
        var command = _db.CreateCommand();
        command.CommandText = sql;
        foreach (var (key, value) in parameters) command.Parameters.AddWithValue(key, value);
        return command;
    }

    private static string Name(string value) => string.IsNullOrWhiteSpace(value)
        ? throw new ArgumentException("Informe um nome.") : value.Trim();

    public IReadOnlyList<StampEntry> Entries(long? category = null)
    {
        using var command = category.HasValue
            ? Command("SELECT id,name FROM stamps WHERE category=$id ORDER BY name", ("$id", category.Value))
            : Command("SELECT id,name FROM categories ORDER BY name");
        using var reader = command.ExecuteReader();
        var entries = new List<StampEntry>();
        while (reader.Read()) entries.Add(new(reader.GetInt64(0), reader.GetString(1)));
        return entries;
    }

    public long AddCategory(string name)
    {
        using var cmd = Command("INSERT INTO categories(name) VALUES($name) RETURNING id", ("$name", Name(name)));
        return (long)cmd.ExecuteScalar()!;
    }

    public long Import(long category, CustomStamp art, byte[] preview)
    {
        using var cmd = Command("""
            INSERT INTO stamps(category,name,format,ratio,art,preview) VALUES($cat,$name,$format,$ratio,$art,$preview) RETURNING id
            """, ("$cat",category), ("$name", Name(art.Name)), ("$format",art.Format), ("$ratio",art.AspectRatio),
            ("$art",art.Content), ("$preview",preview));
        return (long)cmd.ExecuteScalar()!;
    }

    public void RenameCategory(long id, string name) =>
        Update("UPDATE categories SET name=$name WHERE id=$id", ("$id",id), ("$name",Name(name)));
    public void EditStamp(long id, long category, string name) =>
        Update("UPDATE stamps SET name=$name, category=$cat WHERE id=$id", ("$id",id), ("$cat",category), ("$name",Name(name)));
    public void DeleteStamp(long id) => Update("DELETE FROM stamps WHERE id=$id", ("$id",id));
    public void DeleteEmptyCategory(long id) => Update("DELETE FROM categories WHERE id=$id", ("$id",id));

    private void Update(string sql, params (string Key, object Value)[] args)
    {
        using var cmd = Command(sql, args);
        if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("O item já foi removido da biblioteca.");
    }

    public CustomStamp Read(long id)
    {
        using var cmd = Command("SELECT name,format,ratio,art FROM stamps WHERE id=$id", ("$id",id));
        using var r = cmd.ExecuteReader();
        if (!r.Read()) throw new InvalidOperationException("O carimbo já foi removido da biblioteca.");
        return new(r.GetString(0), r.GetString(1), r.GetDouble(2), (byte[])r[3]);
    }

    public byte[]? Preview(long id)
    {
        using var cmd = Command("SELECT preview FROM stamps WHERE id=$id", ("$id",id));
        return cmd.ExecuteScalar() as byte[];
    }

    public void Dispose() => _db.Dispose();
}
