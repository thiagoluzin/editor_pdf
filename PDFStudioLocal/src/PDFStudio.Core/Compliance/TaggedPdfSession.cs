using System.Text.Json.Nodes;

namespace PDFStudio.Core.Compliance;

public sealed record CharacterMappingFinding(int Page, string Font, int Count, Pdf.PdfRect? FirstBounds = null);

public sealed class TaggedPdfSession : IDisposable
{
    public sealed record Tag(int Object, int Generation, int? Parent, int? ParentGeneration, int Depth, int? Page, string Type, JsonObject Properties)
    {
        public string Display => new string(' ', Math.Min(Depth, 24) * 3) + Type +
            (Page is { } page ? $" · pág. {page}" : "") + (Properties["title"] is { } title ? $" · {title}" : "");
    }
    public static IReadOnlyDictionary<string, string> Properties { get; } = new Dictionary<string, string>
    {
        ["type"] = "Função", ["title"] = "Título", ["actual_text"] = "Texto para leitura",
        ["alternate_text"] = "Texto alternativo", ["language"] = "Idioma", ["summary"] = "Resumo da tabela", ["scope"] = "Escopo do cabeçalho"
    };
    private readonly DirectoryInfo _folder;
    private readonly string _source;
    private readonly List<string> _history = [];
    private int _current;
    public int UndoCount => _current;
    public string CurrentRevisionPath => Path.Combine(_folder.FullName, _history[_current]);
    public bool CanUndo => _current > 0;
    public bool CanRedo => _current + 1 < _history.Count;

    public TaggedPdfSession(string source)
    {
        _source = Path.GetFullPath(source);
        _folder = Directory.CreateTempSubdirectory("pdfstudio-tags-");
        try
        {
            File.Copy(_source, Path.Combine(_folder.FullName, "original.pdf"));
            _history.Add("original.pdf");
        }
        catch { _folder.Delete(true); throw; }
    }

    public async Task<IReadOnlyList<Tag>> ReadAsync(CancellationToken token)
    {
        var tags = new List<Tag>();
        int? offset = 0;
        while (offset.HasValue)
        {
            var reply = await RunAsync(_history[_current], "accessibility_tags", new() { ["limit"] = 1000, ["offset"] = offset.Value }, false, token);
            foreach (var item in reply["tags"]!.AsArray().OfType<JsonObject>())
                tags.Add(new((int)item["object"]!, (int)item["generation"]!, (int?)item["parent"]?["object"],
                    (int?)item["parent"]?["generation"], (int)item["depth"]!, (int?)item["page"], (string)item["type"]!, item));
            var next = (int?)reply["next"];
            if (next <= offset) throw new InvalidDataException("Paginação inválida na estrutura de tags.");
            offset = next;
        }
        return tags;
    }

    public async Task<JsonObject> CheckAsync(CancellationToken token, IReadOnlyList<int>? pages = null,
        Func<string,IReadOnlyList<int>?,CancellationToken,IReadOnlyList<CharacterMappingFinding>>? inspectCharacters = null)
    {
        string path = CurrentRevisionPath;
        var report = await CheckPagesAsync(false, pages, token).ConfigureAwait(false);
        if (inspectCharacters == null) return report;
        var findings = await Task.Run(() => inspectCharacters(path,pages,token),token).ConfigureAwait(false);
        AddCharacterFindings(report, findings);
        return report;
    }

    public static void AddCharacterFindings(JsonObject report, IReadOnlyList<CharacterMappingFinding> findings)
    {
        if (findings.Count == 0) return;
        var rule = report["results"]!.AsArray().Single(r => (string?)r!["rule"] == "character-encoding")!;
        string previous = (string)rule["status"]!;
        if (previous != "failed")
        {
            report[previous] = (int)report[previous]! - 1;
            report["failed"] = (int)report["failed"]! + 1;
            rule["status"] = "failed";
        }
        foreach (var finding in findings)
        {
            rule["findings"]!.AsArray().Add(new JsonObject { ["page"] = finding.Page,
                ["message"] = $"Fonte {finding.Font} · {finding.Count} caractere(s) sem correspondência Unicode confiável no texto extraído." });
        }
    }
    public Task<JsonObject> FindUntaggedAsync(CancellationToken token, IReadOnlyList<int>? pages = null) =>
        CheckPagesAsync(true, pages, token);
    private Task<JsonObject> CheckPagesAsync(bool untaggedOnly, IReadOnlyList<int>? pages, CancellationToken token)
    {
        var args = new JsonObject();
        if (!untaggedOnly) args["all"] = true;
        if (pages is not null) args["pages"] = System.Text.Json.JsonSerializer.SerializeToNode(pages);
        return RunAsync(_history[_current], untaggedOnly ? "accessibility_find_untagged" : "accessibility_check", args, false, token);
    }
    public Task<JsonObject> ContentAsync(Tag tag, CancellationToken token) =>
        RunAsync(_history[_current], "accessibility_tag_content", new() { ["object"] = tag.Object, ["generation"] = tag.Generation }, false, token);

    public Task AutoTagAsync(CancellationToken token) => ChangeAsync("accessibility_autotag_apply", new(), token);
    public Task TagFieldsAsync(CancellationToken token) => ChangeAsync("accessibility_autotag_form_fields", new(), token);
    public Task ConvertLayoutTableAsync(Tag table, CancellationToken token) => ChangeAsync("accessibility_layout_table_to_blocks",
        new() { ["object"] = table.Object, ["generation"] = table.Generation }, token);
    public Task MarkArtifactAsync(Tag tag, CancellationToken token) => ChangeAsync("accessibility_mark_tag_artifact",
        new() { ["object"] = tag.Object, ["generation"] = tag.Generation }, token);
    public Task SetAsync(Tag tag, string property, string value, CancellationToken token) =>
        SetPropertiesAsync([(tag, property, value)], token);

    public Task SetPropertiesAsync(IEnumerable<(Tag Tag, string Property, string Value)> edits, CancellationToken token)
    {
        var commands = new List<(string Tool, JsonObject Args)>();
        foreach (var (tag, property, value) in edits)
        {
            if (!Properties.ContainsKey(property)) throw new ArgumentOutOfRangeException(nameof(edits), property, "Propriedade desconhecida.");
            commands.Add(("accessibility_set_tag_property", new() { ["object"] = tag.Object, ["generation"] = tag.Generation,
                ["property"] = property, ["value"] = value }));
        }
        return commands.Count == 0 ? Task.CompletedTask : ChangeAsync(commands, token);
    }
    public Task MoveAsync(Tag tag, Tag sibling, bool before, CancellationToken token) =>
        ChangeAsync("accessibility_move_tag", new() { ["object"] = tag.Object, ["generation"] = tag.Generation,
            ["anchor"] = sibling.Object, ["anchor_generation"] = sibling.Generation, ["placement"] = before ? "before" : "after" }, token);
    public void Undo() { if (CanUndo) _current--; }
    public void Redo() { if (CanRedo) _current++; }

    public async Task SaveCopyAsync(string destination, CancellationToken token)
    {
        var path = Path.GetFullPath(destination);
        if (path.Equals(_source, StringComparison.OrdinalIgnoreCase)) throw new IOException("Escolha outro nome para a cópia.");
        var tmp = Path.Combine(Path.GetDirectoryName(path)!, ".pdfstudio-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var input = File.OpenRead(CurrentRevisionPath))
            await using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                await input.CopyToAsync(output, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(tmp, path, true);
        }
        finally { File.Delete(tmp); }
    }

    private Task ChangeAsync(string tool, JsonObject args, CancellationToken token) => ChangeAsync([(tool, args)], token);

    public Task<Dictionary<string,string>> ReadRoleMapAsync(CancellationToken token) =>
        Task.Run(() => StructureRoleMap.Read(CurrentRevisionPath, token), token);

    public Task<StructureClassMap> ReadClassMapAsync(Tag? tag, CancellationToken token) =>
        Task.Run(() => new StructureClassMap(CurrentRevisionPath, tag == null ? null : $"{tag.Object} {tag.Generation} R", token), token);

    public Task<TaggedTableEditor> ReadTablesAsync(IReadOnlyList<Tag> tags, CancellationToken token) =>
        Task.Run(() => new TaggedTableEditor(CurrentRevisionPath,tags,token),token);

    public Task EditCellAsync(TaggedTableEditor editor, TaggedTableEditor.Change change, CancellationToken token) =>
        ChangeRevisionAsync((source,path) => Task.Run(() => editor.Write(source,path,change,token),token),token);

    public Task EditClassAsync(StructureClassMap map, StructureClassMap.Change change, CancellationToken token) =>
        ChangeRevisionAsync((source, path) => Task.Run(() => map.Write(source, path, change, token), token), token);

    public Task SetRoleMapAsync(IReadOnlyDictionary<string,string> map, CancellationToken token) =>
        ChangeRevisionAsync((original,path) => Task.Run(() => StructureRoleMap.Write(original,path,map,token),token), token);

    private Task ChangeAsync(IReadOnlyList<(string Tool, JsonObject Args)> commands, CancellationToken token) =>
        ChangeRevisionAsync(async (original,path) =>
        {
            var tool = commands[0].Tool;
            bool? updated = tool == "accessibility_autotag_form_fields"
                ? await Task.Run(() => PdfStructureEditor.TagFields(original, path, token), token).ConfigureAwait(false) : null;
            if (updated == false) return false;
            if (!updated.HasValue)
            {
                await using (var input = File.OpenRead(original))
                await using (var output = File.Create(path))
                    await input.CopyToAsync(output, token).ConfigureAwait(false);
                try { await RunAsync(Path.GetFileName(path), commands, true, token).ConfigureAwait(false); }
                catch (InvalidDataException ex) when (tool == "accessibility_autotag_apply" &&
                    (ex.Message.Contains("unsupported or painted operator", StringComparison.OrdinalIgnoreCase) ||
                     ex.Message.Contains("form fields need their own tags", StringComparison.OrdinalIgnoreCase)))
                {
                    await Task.Run(() => PaintedPageTags.Apply(original, path, token), token).ConfigureAwait(false);
                }
            }
            return true;
        },token);

    private async Task ChangeRevisionAsync(Func<string,string,Task<bool>> write, CancellationToken token)
    {
        var candidate = Guid.NewGuid().ToString("N") + ".pdf";
        var path = Path.Combine(_folder.FullName, candidate);
        try
        {
            if (!await write(CurrentRevisionPath,path).ConfigureAwait(false)) return;
            token.ThrowIfCancellationRequested();
        }
        catch { File.Delete(path); throw; }
        if (CanRedo)
        {
            foreach (var file in _history.Skip(_current + 1)) File.Delete(Path.Combine(_folder.FullName, file));
            _history.RemoveRange(_current + 1, _history.Count - _current - 1);
        }
        _history.Add(candidate);
        _current++;
    }

    private Task<JsonObject> RunAsync(string input, string tool, JsonObject args, bool write, CancellationToken token) =>
        RunAsync(input, [(tool, args)], write, token);

    private async Task<JsonObject> RunAsync(string input, IReadOnlyList<(string Tool, JsonObject Args)> commands, bool write, CancellationToken token)
    {
        var steps = new JsonArray(new JsonObject { ["tool"] = "doc_open", ["args"] = new JsonObject { ["path"] = input } });
        foreach (var (tool, args) in commands)
        {
            args["doc"] = 1;
            steps.Add(new JsonObject { ["tool"] = tool, ["args"] = args });
        }
        if (write) steps.Add(new JsonObject { ["tool"] = "doc_save", ["args"] = new JsonObject { ["doc"] = 1 } });
        var results = await PdfCraftCommands.RunAsync(_folder, steps, token).ConfigureAwait(false);
        return results[1]!["result"]![0]!.AsObject();
    }

    public void Dispose() => _folder.Delete(true);
}
