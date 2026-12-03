using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;

namespace PDFStudio.Core.Pdf;

internal sealed class PdfCatalogUpdate
{
    private readonly QpdfTool _tool = new();
    private readonly string _source;
    private readonly CancellationToken _token;
    private readonly string? _password;
    private readonly JsonObject _objects = new();
    public JsonObject Catalog { get; }
    public string NextReference { get; }

    public PdfCatalogUpdate(string source, CancellationToken token, string? password = null)
    {
        _source = source;
        _password = password;
        _token = token;
        var trailer = ReadObject("trailer");
        string root = (string)trailer[1]!["trailer"]!["value"]!["/Root"]!;
        NextReference = $"{checked((int)trailer[0]!["maxobjectid"]! + 1)} 0 R";
        Catalog = ReadDictionary(root);
        _objects["obj:" + root] = new JsonObject { ["value"] = Catalog };
    }

    private JsonNode ReadObject(string selector)
    {
        var read = _tool.Run(["--json-output", "--json-object=" + selector, "--json-stream-data=none", _source], _token, _password);
        if (!read.Success) throw new IOException(read.StandardError);
        return JsonNode.Parse(read.StandardOutput)!["qpdf"]!;
    }

    public JsonObject ReadDictionary(string reference) =>
        ReadValue(reference).AsObject();

    public JsonArray ReadArray(JsonObject owner, string key) => owner[key] switch
    {
        null => new JsonArray(),
        JsonArray items => items.DeepClone().AsArray(),
        JsonValue reference => ReadValue((string)reference!).AsArray(),
        _ => throw new InvalidDataException($"Lista de referências inválida ({key}).")
    };

    public IEnumerable<(string Reference, JsonObject Dictionary)> ReadDictionaries(IEnumerable<string> references)
    {
        foreach (var batch in references.Chunk(128))
        {
            string[] args = ["--json-output", "--json-stream-data=none",
                .. batch.Select(r => "--json-object=" + r[..^2].Replace(' ', ',')), _source];
            var read = _tool.Run(args, _token, _password);
            if (!read.Success) throw new IOException(read.StandardError);
            var objects = JsonNode.Parse(read.StandardOutput)!["qpdf"]![1]!;
            foreach (var reference in batch)
                yield return (reference, objects["obj:" + reference]!["value"]!.DeepClone().AsObject());
        }
    }

    public JsonNode ReadValue(string reference) =>
        ReadDefinition(reference)["value"]!.DeepClone();

    public JsonObject ReadDefinition(string reference) =>
        ReadObject(reference[..^2].Replace(' ', ','))[1]!["obj:" + reference]!.AsObject();

    public void SetDictionary(string reference, JsonObject dictionary) =>
        SetValue(reference, dictionary);

    public void SetValue(string reference, JsonNode value) =>
        _objects["obj:" + reference] = new JsonObject { ["value"] = value };

    public void SetStream(string reference, JsonObject dictionary, string dataFile) =>
        _objects["obj:" + reference] = new JsonObject { ["stream"] = new JsonObject { ["dict"] = dictionary, ["datafile"] = dataFile } };

    public void SetStream(string reference, JsonObject dictionary, ReadOnlySpan<byte> bytes) =>
        _objects["obj:" + reference] = new JsonObject { ["stream"] = new JsonObject { ["dict"] = dictionary, ["data"] = Convert.ToBase64String(bytes) } };

    public void Write(string workFolder, string destination, string minimumVersion, bool preserveStreamData = false)
    {
        var patch = Path.Combine(workFolder, "catalogo.json");
        QpdfTool.WriteObjectPatch(patch, _objects);
        var stage = Path.Combine(workFolder, "editado.pdf");
        var arguments = new List<string> { _source, "--update-from-json=" + patch, "--min-version=" + minimumVersion };
        if (preserveStreamData) arguments.Add("--stream-data=preserve");
        arguments.Add(stage);
        var saved = _tool.Run(arguments, _token, _password);
        if (!saved.Success) throw new IOException(saved.StandardError);
        _token.ThrowIfCancellationRequested();
        File.Move(stage, destination);
    }
}
