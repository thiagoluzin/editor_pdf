using System.Text.Json.Nodes;
using System.Diagnostics;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Merge;

namespace PDFStudio.Core.Pdf;

public static partial class PdfPortfolio
{
    public sealed record SourceFile(string Path, string Folder = "")
    {
        public IReadOnlyDictionary<string, string> Values { get; init; } = new Dictionary<string, string>();
    }
    public sealed record Field(string Key, string Title, string Type = "S");
    public sealed record Schema(IReadOnlyList<Field> Fields, string? SortBy = null, bool Descending = false);
    public sealed record Member(string Key, string Name, string? Description)
    {
        public string Folder { get; init; } = "";
        public string Details { get; init; } = "";
        public string? Relationship { get; init; }
        internal string? StreamReference { get; init; }
        public bool IsNamedAttachment => StreamReference is null;
        internal string? Specification { get; init; }
    }
    public sealed record Contents(IReadOnlyList<Member> Members, string? InitialKey, bool Tiles)
    {
        public IReadOnlyList<string> Folders { get; init; } = [];
    }

    public static Contents ReadContents(string path, CancellationToken token)
    {
        var qpdf = new QpdfTool();
        JsonNode Read(params string[] args)
        {
            var result = qpdf.Run([.. args, Path.GetFullPath(path)], token);
            if (!result.Success) throw new IOException(result.StandardError.Trim());
            return JsonNode.Parse(result.StandardOutput)!;
        }
        var index = Read("--json", "--json-key=attachments", "--json-key=qpdf", "--json-stream-data=none");
        var objects = index["qpdf"]![1]!.AsObject();
        JsonNode? Dereference(JsonNode? node) => ResolveObject(objects, node);
        var attachments = MembersFrom(index);
        var catalog = Dereference(index["qpdf"]?[1]?["trailer"]?["value"]?["/Root"]) as JsonObject;
        var collection = Dereference(catalog?["/Collection"]) as JsonObject;
        var key = (string?)Dereference(collection?["/D"]);
        var view = new Contents(attachments, key?.StartsWith("u:", StringComparison.Ordinal) == true ? key[2..] : null,
            (string?)collection?["/View"] == "/T");
        var names = index["attachments"]!.AsObject();
        if (collection is not null && new[] { "/Folders", "/Schema", "/Sort" }.Any(k => collection[k] is not null))
            view = ReadCollection(view, names, collection, objects);
        return WithAssociatedFiles(view, catalog, objects, names, token);
    }

    public static IReadOnlyList<Member> ListMembers(string path, CancellationToken token)
    {
        return ReadContents(path, token).Members;
    }

    private static IReadOnlyList<Member> MembersFrom(JsonNode document) =>
        document["attachments"]!.AsObject().Select(pair =>
            new Member(pair.Key, (string?)pair.Value?["preferredname"] ?? pair.Key, (string?)pair.Value?["description"])
            { Specification = (string?)pair.Value?["filespec"] }).ToList();

    public static async Task ExtractAsync(string source, Member item, string destination, CancellationToken token)
    {
        var file = Path.GetFullPath(destination);
        if (file.Equals(Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase)) throw new IOException("Escolha um destino diferente do portfólio.");
        var stage = Path.Combine(Path.GetDirectoryName(file)!, ".pdfstudio-" + Guid.NewGuid().ToString("N") + ".tmp");
        var executable = new QpdfTool().ExecutablePath ?? throw new FileNotFoundException("qpdf não está instalado.");
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        if (item.StreamReference is { } reference)
        {
            info.ArgumentList.Add("--show-object=" + reference[..^2].Replace(' ', ','));
            info.ArgumentList.Add("--filtered-stream-data");
        }
        else info.ArgumentList.Add("--show-attachment=" + item.Key);
        info.ArgumentList.Add(Path.GetFullPath(source));
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(info) ?? throw new IOException("Falha ao abrir o anexo.");
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            await using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                await process.StandardOutput.BaseStream.CopyToAsync(output, token).ConfigureAwait(false);
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            var message = await error.ConfigureAwait(false);
            if (process.ExitCode != 0) throw new IOException(message.Trim());
            token.ThrowIfCancellationRequested();
            File.Move(stage, file, true);
        }
        finally
        {
            if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync().ConfigureAwait(false); }
            if (File.Exists(stage)) File.Delete(stage);
        }
    }

    public static void Create(string output, IReadOnlyList<string> files, string? cover, bool tiles, CancellationToken token) =>
        CreateOrganized(output, files.Select(f => new SourceFile(f)).ToArray(), cover, tiles, token);

    public static void CreateOrganized(string output, IReadOnlyList<SourceFile> files, string? cover, bool tiles, CancellationToken token, Schema? schema = null)
    {
        if (files.Count == 0) throw new ArgumentException("Adicione ao menos um arquivo ao portfólio.");
        var destination = Path.GetFullPath(output);
        var inputs = files.Select(f => Path.GetFullPath(f.Path)).ToArray();
        var folders = files.Select(f => CanonicalFolder(f.Folder)).ToArray();
        bool grouped = folders.Any(f => f.Length > 0);
        if (inputs.Append(cover).OfType<string>().Any(p => Path.GetFullPath(p).Equals(destination, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Escolha um destino diferente da capa e dos anexos.");
        var stage = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(destination)!, ".pdfstudio-" + Guid.NewGuid().ToString("N")));
        var qpdf = new QpdfTool();
        string Run(params string[] args)
        {
            var result = qpdf.Run(args, token);
            if (!result.Success) throw new IOException(result.StandardError.Trim());
            return result.StandardOutput;
        }
        try
        {
            if (cover is null)
            {
                var text = Path.Combine(stage.FullName, "capa.txt");
                File.WriteAllLines(text, new[] { Path.GetFileNameWithoutExtension(destination), "" }.Concat(inputs.Select((p, i) => folders[i].Length == 0 ? Path.GetFileName(p) : folders[i] + "/" + Path.GetFileName(p))));
                cover = Path.Combine(stage.FullName, "capa.pdf");
                var result = TextToPdfNormalizer.Normalize(text, cover, MergeOptions.A4);
                if (result.Failed) throw new IOException(result.FailureReason);
            }
            var info = JsonNode.Parse(Run("--json", "--json-key=attachments", "--json-key=qpdf", "--json-object=trailer", cover))!;
            var root = (string?)info["qpdf"]?[1]?["trailer"]?["value"]?["/Root"] ?? throw new InvalidDataException("Capa sem catálogo PDF.");
            var catalog = JsonNode.Parse(Run("--json-output", "--json-object=" + root.Replace(" R", "").Replace(' ', ','), cover))!;
            var dict = catalog["qpdf"]![1]!["obj:" + root]!["value"]!.AsObject();
            JsonObject? coverObjects = null;
            if (dict["/Collection"] is not null)
                coverObjects = JsonNode.Parse(Run("--json-output", "--json-stream-data=none", cover))!["qpdf"]![1]!.AsObject();
            var existing = dict["/Collection"] is JsonValue cref ? coverObjects?["obj:" + cref]?["value"] : dict["/Collection"];
            var collection = existing?.DeepClone().AsObject() ?? new JsonObject { ["/Type"] = "/Collection" };
            collection["/View"] = tiles ? "/T" : "/D";
            dict["/Collection"] = collection;
            grouped |= collection["/Folders"] is not null;
            var ids = grouped ? WriteFolders(catalog, collection, folders, coverObjects) : null;
            collection.Remove("/D");
            if (schema is not null) ApplySchema(collection, coverObjects, schema);
            var attachmentKeys = new List<string>();
            var names = info["attachments"]!.AsObject().Select(p => p.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var patch = Path.Combine(stage.FullName, "catalog.json");
            var generated = Path.Combine(stage.FullName, "portfolio.pdf");
            var args = new List<string> { Path.GetFullPath(cover), "--update-from-json=" + patch, grouped ? "--min-version=2.0" : "--min-version=1.7" };
            for (int i = 0; i < inputs.Length; i++)
            {
                var file = inputs[i];
                token.ThrowIfCancellationRequested();
                var name = Path.GetFileName(file);
                var prefix = ids is null ? "" : FormattableString.Invariant($"<{ids[folders[i]]}>");
                for (var n = 2; !names.Add(prefix + name); n++)
                    name = $"{Path.GetFileNameWithoutExtension(file)} ({n}){Path.GetExtension(file)}";
                attachmentKeys.Add(prefix + name);
                collection["/D"] ??= "u:" + prefix + name;
                args.AddRange(["--add-attachment", file, "--key=" + prefix + name, "--filename=" + name, "--"]);
            }
            File.WriteAllText(patch, catalog.ToJsonString());
            args.Add(generated);
            var argFile = Path.Combine(stage.FullName, "args.txt");
            File.WriteAllLines(argFile, args);
            Run("@" + argFile);
            if (schema is not null && files.Any(f => f.Values.Count > 0))
            {
                var listing = JsonNode.Parse(Run("--json", "--json-key=attachments", generated))!["attachments"]!;
                var refs = attachmentKeys.Select(k => listing[k]!["filespec"]!.ToString()).ToArray();
                var options = new List<string> { "--json-output", "--json-stream-data=none" };
                options.AddRange(refs.Select(id => "--json-object=" + id[..^2].Replace(' ', ',')));
                options.Add(generated);
                File.WriteAllLines(argFile, options);
                var details = JsonNode.Parse(Run("@" + argFile))!;
                for (int i = 0; i < files.Count; i++)
                {
                    var attributes = new JsonObject();
                    foreach (var field in schema.Fields)
                        if (files[i].Values.TryGetValue(field.Key, out var value) && !string.IsNullOrWhiteSpace(value))
                            attributes["/" + field.Key] = FieldValue(field, value);
                    if (attributes.Count > 0) details["qpdf"]![1]!["obj:" + refs[i]]!["value"]!["/CI"] = attributes;
                }
                File.WriteAllText(patch, details.ToJsonString());
                var revised = Path.Combine(stage.FullName, "dados.pdf");
                Run(generated, "--update-from-json=" + patch, revised);
                generated = revised;
            }
            Run("--check", generated);
            token.ThrowIfCancellationRequested();
            File.Move(generated, destination, overwrite: true);
        }
        finally { Directory.Delete(stage.FullName, recursive: true); }
    }
}
