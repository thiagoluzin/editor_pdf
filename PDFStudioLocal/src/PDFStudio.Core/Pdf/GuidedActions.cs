using System.Text.Json;
using System.Text.Json.Nodes;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Redaction;
using PDFStudio.Security;
using UglyToad.PdfPig;

namespace PDFStudio.Core.Pdf;

public sealed record GuidedStep(string Step, string? Arg = null, bool Ask = false);
public sealed record GuidedStepType(string Id, string Label, bool UsesText = false);
public sealed class GuidedFileSkippedException() : Exception("Arquivo pulado pelo usuário.");
public sealed record GuidedAction(string Name, GuidedStep[] Steps)
{
    public static IReadOnlyList<GuidedStepType> Types { get; } = [
        new("recognize_text","Reconhecer texto (OCR)"), new("reduce_file_size","Reduzir tamanho"),
        new("remove_hidden_information","Remover informações ocultas"), new("sanitize","Sanitizar documento"),
        new("flatten_comments","Incorporar comentários à página"), new("flatten_fields","Incorporar campos à página"),
        new("add_watermark","Adicionar marca d’água",true), new("add_header","Adicionar cabeçalho",true),
        new("add_footer","Adicionar rodapé",true), new("set_title","Definir título",true),
        new("detect_form_fields","Detectar campos de formulário"), new("run_javascript","Executar JavaScript",true),
        new("autotag_document","Gerar tags de acessibilidade"), new("set_language","Definir idioma do documento",true),
        new("fix_accessibility","Corrigir título exibido e ordem de tabulação"),
        new("pdfa2b","Converter e validar PDF/A-2b"), new("linearize","Linearizar para leitura progressiva"),
        new("instruction","Mostrar instrução",true)
    ];
    public static IReadOnlyList<GuidedAction> BuiltIns { get; } = [
        new("Preparar para distribuição", [new("flatten_comments"), new("flatten_fields"), new("remove_hidden_information")]),
        new("Otimizar documentos digitalizados", [new("recognize_text"), new("reduce_file_size")]),
        new("Numerar páginas", [new("add_footer", "Página <<1>> de <<n>>")]),
        new("Tornar acessível", [new("autotag_document"), new("set_language", "pt-BR"), new("fix_accessibility")]),
        new("Arquivar documentos em PDF/A-2b", [new("pdfa2b")]),
        new("Preparar para publicação na web", [new("reduce_file_size"), new("linearize")])
    ];

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Steps is not { Length: > 0 })
            throw new InvalidDataException("Informe um nome e inclua pelo menos uma etapa.");
        foreach (var step in Steps)
        {
            var type = Types.FirstOrDefault(t => t.Id == step?.Step) ?? throw new InvalidDataException("A ação contém uma etapa desconhecida.");
            if (step!.Ask && (!type.UsesText || type.Id == "instruction")) throw new InvalidDataException($"A etapa «{type.Label}» não recebe texto durante a execução.");
            if (type.UsesText && !step.Ask && string.IsNullOrWhiteSpace(step.Arg)) throw new InvalidDataException($"Preencha o texto da etapa «{type.Label}».");
        }
    }

    public static GuidedAction Read(string path)
    {
        using var file = File.OpenRead(path);
        var action = JsonSerializer.Deserialize<GuidedAction>(file) ?? throw new InvalidDataException("Arquivo de ação vazio.");
        action.Validate();
        return action;
    }

    public void Write(string path, bool replace)
    {
        Validate();
        if (!string.Equals(Path.GetExtension(path), ".pdfacao", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Use a extensão .pdfacao para salvar a ação.");
        string stage = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".acao-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(file, this);
            File.Move(stage, path, replace);
        }
        finally { File.Delete(stage); }
    }

    public async Task<string> ApplyToCopyAsync(string source, string destinationFolder, CancellationToken token,
        Func<GuidedStep, CancellationToken, Task<string?>>? prompt = null)
    {
        Validate();
        var folder = new DirectoryInfo(destinationFolder);
        if (!folder.Exists) throw new DirectoryNotFoundException(folder.FullName);
        var stage = folder.CreateSubdirectory($".pdfstudio-acao-{Guid.NewGuid():N}");
        try
        {
            await PdfCraftCommands.StageAsync(source, stage, "entrada.pdf", token).ConfigureAwait(false);
            var generated = Path.Combine(stage.FullName, "entrada.pdf");
            var nativeSteps = new List<GuidedStep>();
            async Task FlushAsync(int index)
            {
                if (nativeSteps.Count == 0) return;
                generated = await RunNativeStepsAsync(stage, generated, $"grupo-{index}", nativeSteps, token).ConfigureAwait(false);
                nativeSteps.Clear();
            }
            for (int i = 0; i < Steps.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var step = Steps[i];
                if (step.Ask || step.Step == "instruction")
                {
                    await FlushAsync(i).ConfigureAwait(false);
                    if (prompt == null) throw new InvalidOperationException("A ação precisa de uma resposta do usuário.");
                    var answer = await prompt(step, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (answer == null) throw new GuidedFileSkippedException();
                    if (step.Step == "instruction") continue;
                    if (string.IsNullOrWhiteSpace(answer)) throw new InvalidDataException("A etapa requer um texto.");
                    step = step with { Arg = answer, Ask = false };
                }
                if (step.Step is not ("pdfa2b" or "linearize" or "sanitize" or "remove_hidden_information"
                        or "autotag_document" or "set_language" or "fix_accessibility"))
                {
                    nativeSteps.Add(step);
                    continue;
                }
                await FlushAsync(i).ConfigureAwait(false);
                var next = Path.Combine(stage.FullName, $"etapa-{i}.pdf");
                if (step.Step is "sanitize" or "remove_hidden_information")
                    await PdfSanitization.SaveCopyAsync(generated, next, token).ConfigureAwait(false);
                else if (step.Step == "autotag_document")
                {
                    using var tagged = new TaggedPdfSession(generated);
                    try { await tagged.AutoTagAsync(token).ConfigureAwait(false); }
                    catch (InvalidDataException ex) when (ex.Message.Contains("já tem uma árvore de tags", StringComparison.OrdinalIgnoreCase)) { }
                    await tagged.TagFieldsAsync(token).ConfigureAwait(false);
                    await tagged.SaveCopyAsync(next, token).ConfigureAwait(false);
                }
                else if (step.Step == "set_language")
                {
                    string lang = string.IsNullOrWhiteSpace(step.Arg) ? "pt-BR" : step.Arg.Trim();
                    await PdfCraftCommands.OnDocumentAsync(generated, [
                        new JsonObject { ["tool"] = "accessibility_fix", ["args"] = new JsonObject { ["doc"] = 1, ["rule"] = "primary-language", ["value"] = lang } }
                    ], next, token).ConfigureAwait(false);
                }
                else if (step.Step == "fix_accessibility")
                {
                    string title;
                    using (var pdf = PdfDocument.Open(generated, PdfReadOptions.Create()))
                        title = pdf.Information.Title ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(title))
                    {
                        var fallback = Path.GetFileNameWithoutExtension(source);
                        title = string.IsNullOrWhiteSpace(fallback) ? "Documento" : fallback;
                    }
                    await PdfCraftCommands.OnDocumentAsync(generated, [
                        new JsonObject { ["tool"] = "accessibility_fix", ["args"] = new JsonObject { ["doc"] = 1, ["rule"] = "title", ["value"] = title } },
                        new JsonObject { ["tool"] = "accessibility_fix", ["args"] = new JsonObject { ["doc"] = 1, ["rule"] = "tab-order" } }
                    ], next, token).ConfigureAwait(false);
                }
                else
                    await PrintCopyExporter.ExportAsync(generated, next, step.Step == "pdfa2b" ? "PDF/A-2b" : PrintCopyExporter.FastWebView, null, token).ConfigureAwait(false);
                File.Delete(generated);
                generated = next;
            }
            await FlushAsync(Steps.Length).ConfigureAwait(false);
            string name = Path.GetFileNameWithoutExtension(source);
            for (int copy = 1; ; copy++)
            {
                token.ThrowIfCancellationRequested();
                string output = Path.Combine(folder.FullName, copy == 1 ? name + ".pdf" : $"{name} ({copy}).pdf");
                try { File.Move(generated, output); return output; }
                catch (IOException) when (File.Exists(output) || Directory.Exists(output)) { }
            }
        }
        finally { stage.Delete(true); }
    }

    private static async Task<string> RunNativeStepsAsync(DirectoryInfo stage, string input, string outputFolder,
        List<GuidedStep> group, CancellationToken token)
    {
        var steps = new JsonArray();
        foreach (var step in group)
        {
            var item = new JsonObject { ["step"] = step.Step };
            if (step.Arg != null) item["arg"] = step.Arg;
            steps.Add(item);
        }
        var relative = Path.GetRelativePath(stage.FullName, input);
        var report = await PdfCraftCommands.RunAsync(stage, [new JsonObject { ["tool"] = "action_run",
            ["args"] = new JsonObject { ["paths"] = new JsonArray(relative), ["folder"] = outputFolder, ["steps"] = steps } }], token).ConfigureAwait(false);
        var result = report[0]?["result"]?[0]?["files"]?[0];
        if (result?["error"] is { } error) throw new InvalidDataException(error.ToString());
        if (result?["log"] is not JsonArray log || log.Count != group.Count)
            throw new InvalidDataException("O motor não confirmou todas as etapas da ação.");
        var output = Path.Combine(stage.FullName, outputFolder, Path.GetFileName(input));
        if (!File.Exists(output)) throw new IOException("O motor não gravou a cópia da etapa.");
        File.Delete(input);
        return output;
    }
}
