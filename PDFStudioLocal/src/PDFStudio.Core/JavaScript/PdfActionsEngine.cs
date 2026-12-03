using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Forms;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Split;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.JavaScript;

public enum DocumentActionTrigger
{
    WillClose,
    WillSave,
    DidSave,
    WillPrint,
    DidPrint
}

public enum PageActionTrigger
{
    PageOpen,
    PageClose
}

public enum SubmitFormFormat
{
    Fdf,
    HtmlForm,
    Xfdf,
    Pdf
}

public sealed record LaunchActionInfo(string TargetPath, string? Parameters, bool IsRiskyExtension);

public sealed record SubmitFormAction(
    string TargetUrl,
    SubmitFormFormat Format,
    bool IncludeEmptyFields = false,
    IReadOnlyList<string>? FieldFilter = null);

public sealed record SubmitFormPayload(
    string TargetUrl,
    string ContentType,
    string Body,
    SubmitFormFormat Format);

public sealed record PdfScriptEntry(
    string Id,
    string Scope,
    string Name,
    string Code,
    int TargetObjectNumber,
    string TriggerKey,
    int? PageIndex = null)
{
    public string Header => $"{Scope} · {Name}";
}

/// <summary>
/// Ações de documento (/AA WC/WS/DS/WP/DP), ações de página (/O /C), links JS, Launch (/S /Launch), SubmitForm e edição unificada de scripts.
/// </summary>
public static class PdfActionsEngine
{
    private static readonly (DocumentActionTrigger Trigger, string Key, string Label)[] DocumentTriggerMap =
    [
        (DocumentActionTrigger.WillClose, "WC", "Antes de fechar (WillClose)"),
        (DocumentActionTrigger.WillSave, "WS", "Antes de salvar (WillSave)"),
        (DocumentActionTrigger.DidSave, "DS", "Após salvar (DidSave)"),
        (DocumentActionTrigger.WillPrint, "WP", "Antes de imprimir (WillPrint)"),
        (DocumentActionTrigger.DidPrint, "DP", "Após imprimir (DidPrint)")
    ];

    private static readonly (PageActionTrigger Trigger, string Key, string Label)[] PageTriggerMap =
    [
        (PageActionTrigger.PageOpen, "O", "Ao abrir página (PageOpen)"),
        (PageActionTrigger.PageClose, "C", "Ao sair da página (PageClose)")
    ];

    private static readonly (string Key, string Label)[] WidgetTriggerMap =
    [
        ("K", "Digitação (Keystroke)"),
        ("F", "Formatação (Format)"),
        ("V", "Validação (Validate)"),
        ("C", "Cálculo (Calculate)"),
        ("Fo", "Ao focar (Focus)"),
        ("Bl", "Ao desfocar (Blur)")
    ];

    public static IReadOnlyDictionary<DocumentActionTrigger, string> ReadDocumentActions(string pdfPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(File.ReadAllBytes(pdfPath));
        var catalog = reader.DictionaryOf(reader.RootObjectNumber());
        if (catalog is null) return new Dictionary<DocumentActionTrigger, string>();

        var aaDict = reader.DictionaryEntry(catalog, "AA");
        var result = new Dictionary<DocumentActionTrigger, string>();
        if (string.IsNullOrEmpty(aaDict)) return result;

        foreach (var (trigger, key, _) in DocumentTriggerMap)
        {
            if (ReadActionJs(reader, aaDict, key) is { Length: > 0 } js)
                result[trigger] = js;
        }
        return result;
    }

    public static void WriteDocumentActions(
        string sourcePath,
        string destinationPath,
        IReadOnlyDictionary<DocumentActionTrigger, string> scripts,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentNullException.ThrowIfNull(scripts);
        token.ThrowIfCancellationRequested();

        var sourceBytes = File.ReadAllBytes(sourcePath);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(sourceBytes);
        int rootObjNum = reader.RootObjectNumber();
        var catalogDict = reader.DictionaryOf(rootObjNum)
            ?? throw new NotSupportedException("Catálogo do PDF indisponível.");

        var updatedCatalog = ApplyAdditionalActions(reader, catalogDict,
            DocumentTriggerMap.ToDictionary(t => t.Key, t => scripts.GetValueOrDefault(t.Trigger)));

        var objects = new List<(int ObjNum, byte[] BodyBytes)>
        {
            (rootObjNum, Encoding.Latin1.GetBytes($"{rootObjNum} {reader.GenerationOf(rootObjNum)} obj\n{updatedCatalog}\nendobj\n"))
        };
        PdfAEngine.AppendIncrementalObjects(sourceBytes, destinationPath, objects, reader.HighestIndexedObject, rootObjNum, reader);
    }

    public static PdfJavaScriptExecutionResult ExecuteDocumentAction(
        string pdfPath,
        DocumentActionTrigger trigger,
        PdfJavaScriptContext context,
        string? folderJsPath = null)
    {
        var actions = ReadDocumentActions(pdfPath);
        if (!actions.TryGetValue(trigger, out var code))
            return new PdfJavaScriptExecutionResult(true, null, null, null, false, null, context.ConsoleLines, context.Alerts, context.Trace);
        return ExecuteJavaScriptAction(code, context, isProtectedView: false, folderJsPath);
    }

    public static IReadOnlyDictionary<PageActionTrigger, string> ReadPageActions(string pdfPath, int pageIndex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(File.ReadAllBytes(pdfPath));
        var (pageObjNum, pageDict) = ResolvePage(reader, pageIndex);
        _ = pageObjNum;
        var aaDict = reader.DictionaryEntry(pageDict, "AA");
        var result = new Dictionary<PageActionTrigger, string>();
        if (string.IsNullOrEmpty(aaDict)) return result;

        foreach (var (trigger, key, _) in PageTriggerMap)
        {
            if (ReadActionJs(reader, aaDict, key) is { Length: > 0 } js)
                result[trigger] = js;
        }
        return result;
    }

    public static void WritePageActions(
        string sourcePath,
        string destinationPath,
        int pageIndex,
        string? openJs,
        string? closeJs,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        token.ThrowIfCancellationRequested();

        var sourceBytes = File.ReadAllBytes(sourcePath);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(sourceBytes);
        int rootObjNum = reader.RootObjectNumber();
        var (pageObjNum, pageDict) = ResolvePage(reader, pageIndex);

        var updates = new Dictionary<string, string?>
        {
            ["O"] = openJs,
            ["C"] = closeJs
        };
        var updatedPage = ApplyAdditionalActions(reader, pageDict, updates);
        var objects = new List<(int ObjNum, byte[] BodyBytes)>
        {
            (pageObjNum, Encoding.Latin1.GetBytes($"{pageObjNum} {reader.GenerationOf(pageObjNum)} obj\n{updatedPage}\nendobj\n"))
        };
        PdfAEngine.AppendIncrementalObjects(sourceBytes, destinationPath, objects, reader.HighestIndexedObject, rootObjNum, reader);
    }

    public static PdfJavaScriptExecutionResult ExecutePageAction(
        string pdfPath,
        int pageIndex,
        PageActionTrigger trigger,
        PdfJavaScriptContext context,
        string? folderJsPath = null)
    {
        var actions = ReadPageActions(pdfPath, pageIndex);
        if (!actions.TryGetValue(trigger, out var code))
            return new PdfJavaScriptExecutionResult(true, null, null, null, false, null, context.ConsoleLines, context.Alerts, context.Trace);
        return ExecuteJavaScriptAction(code, context, isProtectedView: false, folderJsPath);
    }

    public static void WriteLinkJavaScriptAction(
        string sourcePath,
        string destinationPath,
        int pageIndex,
        ModelBounds rect,
        string script,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(script);
        token.ThrowIfCancellationRequested();

        string actionDict = $"<< /S /JavaScript /JS {PdfDictionaryText.TextString(script)} >>";
        AppendPageLinkAnnotation(sourcePath, destinationPath, pageIndex, rect, actionDict, token);
    }

    public static IReadOnlyList<string> ReadLinkJavaScriptActions(string pdfPath, int pageIndex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(File.ReadAllBytes(pdfPath));
        var (_, pageDict) = ResolvePage(reader, pageIndex);
        var list = new List<string>();
        foreach (int annotObj in ReadPageAnnotationRefs(reader, pageDict))
        {
            var annotDict = reader.DictionaryOf(annotObj);
            if (annotDict is null) continue;
            var action = reader.DictionaryEntry(annotDict, "A");
            if (action is null || !string.Equals(ReadName(action, "S"), "JavaScript", StringComparison.Ordinal))
                continue;
            if (ReadJsField(reader, action) is { Length: > 0 } code)
                list.Add(code);
        }
        return list;
    }

    public static PdfJavaScriptExecutionResult ExecuteJavaScriptAction(
        string script,
        PdfJavaScriptContext context,
        bool isProtectedView,
        string? folderJsPath = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (isProtectedView)
        {
            return new PdfJavaScriptExecutionResult(
                false, null, "Ações JavaScript estão bloqueadas no modo de exibição protegida.", null,
                false, null, context.ConsoleLines, context.Alerts, context.Trace);
        }

        var engine = new PdfJavaScriptEngine();
        if (!string.IsNullOrEmpty(folderJsPath) || Directory.Exists(FolderLevelJavaScriptLoader.DefaultFolderPath))
            FolderLevelJavaScriptLoader.ExecuteFolderScripts(engine, context, folderJsPath);
        return engine.Execute(script, context);
    }

    public static void WriteLinkLaunchAction(
        string sourcePath,
        string destinationPath,
        int pageIndex,
        ModelBounds rect,
        string targetFile,
        string? parameters = null,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetFile);
        token.ThrowIfCancellationRequested();

        string winEntry = string.IsNullOrWhiteSpace(parameters)
            ? string.Empty
            : $" /Win << /F {PdfDictionaryText.TextString(targetFile)} /P {PdfDictionaryText.TextString(parameters)} >>";
        string actionDict = $"<< /S /Launch /F {PdfDictionaryText.TextString(targetFile)}{winEntry} >>";
        AppendPageLinkAnnotation(sourcePath, destinationPath, pageIndex, rect, actionDict, token);
    }

    public static IReadOnlyList<LaunchActionInfo> ReadLaunchActions(string pdfPath, int pageIndex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(File.ReadAllBytes(pdfPath));
        var (_, pageDict) = ResolvePage(reader, pageIndex);
        var list = new List<LaunchActionInfo>();
        foreach (int annotObj in ReadPageAnnotationRefs(reader, pageDict))
        {
            var annotDict = reader.DictionaryOf(annotObj);
            if (annotDict is null) continue;
            var action = reader.DictionaryEntry(annotDict, "A");
            if (action is null || !string.Equals(ReadName(action, "S"), "Launch", StringComparison.Ordinal))
                continue;

            string? target = ReadStringValue(reader, action, "F");
            string? parameters = null;
            if (reader.DictionaryEntry(action, "Win") is { } winDict)
            {
                target ??= ReadStringValue(reader, winDict, "F");
                parameters = ReadStringValue(reader, winDict, "P");
            }
            if (!string.IsNullOrWhiteSpace(target))
            {
                bool risky = AttachmentTrustPolicy.Evaluate(target).IsBlocked;
                list.Add(new LaunchActionInfo(target, parameters, risky));
            }
        }
        return list;
    }

    public static (bool Launched, string Message) DispatchLaunchAction(
        LaunchActionInfo action,
        bool isProtectedView,
        Func<LaunchActionInfo, bool> confirmUser,
        Action<LaunchActionInfo> launcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(confirmUser);
        ArgumentNullException.ThrowIfNull(launcher);

        if (isProtectedView)
            return (false, "Abertura de arquivos externos (/Launch) bloqueada no modo de exibição protegida.");

        if (!confirmUser(action))
            return (false, "Abertura cancelada pelo usuário.");

        launcher(action);
        return (true, $"Ação /Launch executada para '{action.TargetPath}'.");
    }

    public static void WriteSubmitFormAction(
        string sourcePath,
        string destinationPath,
        string buttonFieldName,
        SubmitFormAction action,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(buttonFieldName);
        ArgumentNullException.ThrowIfNull(action);
        token.ThrowIfCancellationRequested();

        var sourceBytes = File.ReadAllBytes(sourcePath);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(sourceBytes);
        var field = AcroFormEngine.ReadFields(reader).FirstOrDefault(f => string.Equals(f.Name, buttonFieldName, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Campo '{buttonFieldName}' não encontrado no formulário.");
        int targetObj = field.ParentFieldObjectNumber > 0 ? field.ParentFieldObjectNumber : field.WidgetObjectNumber;
        var dict = reader.DictionaryOf(targetObj)
            ?? throw new InvalidDataException("Dicionário do botão de envio ausente.");

        int flags = action.Format switch
        {
            SubmitFormFormat.HtmlForm => 4,
            SubmitFormFormat.Xfdf => 32,
            SubmitFormFormat.Pdf => 256,
            _ => 0
        };
        if (action.IncludeEmptyFields) flags |= 2;

        string urlSpec = $"<< /Type /Filespec /FS /URL /F {PdfDictionaryText.TextString(action.TargetUrl)} >>";
        string submitDict = $"<< /S /SubmitForm /F {urlSpec} /Flags {flags.ToString(CultureInfo.InvariantCulture)} >>";
        var updated = PdfAEngine.SetEntry(dict, "A", submitDict);

        var objects = new List<(int ObjNum, byte[] BodyBytes)>
        {
            (targetObj, Encoding.Latin1.GetBytes($"{targetObj} {reader.GenerationOf(targetObj)} obj\n{updated}\nendobj\n"))
        };
        PdfAEngine.AppendIncrementalObjects(sourceBytes, destinationPath, objects, reader.HighestIndexedObject, reader.RootObjectNumber(), reader);
    }

    public static SubmitFormAction? ReadSubmitFormAction(string pdfPath, string buttonFieldName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(buttonFieldName);

        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(File.ReadAllBytes(pdfPath));
        var field = AcroFormEngine.ReadFields(reader).FirstOrDefault(f => string.Equals(f.Name, buttonFieldName, StringComparison.Ordinal));
        if (field is null) return null;

        int targetObj = field.ParentFieldObjectNumber > 0 ? field.ParentFieldObjectNumber : field.WidgetObjectNumber;
        var dict = reader.DictionaryOf(targetObj);
        var action = dict is null ? null : reader.DictionaryEntry(dict, "A");
        if (action is null || !string.Equals(ReadName(action, "S"), "SubmitForm", StringComparison.Ordinal))
            return null;

        string? url = null;
        if (reader.DictionaryEntry(action, "F") is { } fDict)
            url = ReadStringValue(reader, fDict, "F");
        else
            url = ReadStringValue(reader, action, "F");

        if (string.IsNullOrWhiteSpace(url)) return null;
        int flags = ReadInt(action, "Flags") ?? 0;
        var format = (flags & 256) != 0 ? SubmitFormFormat.Pdf
            : (flags & 32) != 0 ? SubmitFormFormat.Xfdf
            : (flags & 4) != 0 ? SubmitFormFormat.HtmlForm
            : SubmitFormFormat.Fdf;
        bool includeEmpty = (flags & 2) != 0;
        return new SubmitFormAction(url, format, includeEmpty);
    }

    public static SubmitFormPayload BuildSubmitPayload(
        SubmitFormAction action,
        IReadOnlyDictionary<string, string> fields)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(fields);

        var selected = fields
            .Where(kv => action.FieldFilter is null || action.FieldFilter.Contains(kv.Key, StringComparer.Ordinal))
            .Where(kv => action.IncludeEmptyFields || !string.IsNullOrEmpty(kv.Value))
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .ToArray();

        switch (action.Format)
        {
            case SubmitFormFormat.Xfdf:
            {
                XNamespace ns = "http://ns.adobe.com/xfdf/";
                var doc = new XDocument(
                    new XElement(ns + "xfdf",
                        new XAttribute(XNamespace.Xml + "space", "preserve"),
                        new XElement(ns + "fields",
                            selected.Select(kv => new XElement(ns + "field",
                                new XAttribute("name", kv.Key),
                                new XElement(ns + "value", kv.Value))))));
                return new SubmitFormPayload(action.TargetUrl, "application/vnd.adobe.xfdf", doc.ToString(SaveOptions.DisableFormatting), action.Format);
            }
            case SubmitFormFormat.HtmlForm:
            {
                string encoded = string.Join("&", selected.Select(kv =>
                    $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
                return new SubmitFormPayload(action.TargetUrl, "application/x-www-form-urlencoded", encoded, action.Format);
            }
            case SubmitFormFormat.Fdf:
            {
                var fieldDefs = string.Join(" ", selected.Select(kv =>
                    $"<< /T {PdfDictionaryText.TextString(kv.Key)} /V {PdfDictionaryText.TextString(kv.Value)} >>"));
                string fdf = $"%FDF-1.2\n1 0 obj\n<< /FDF << /Fields [{fieldDefs}] >> >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n";
                return new SubmitFormPayload(action.TargetUrl, "application/vnd.fdf", fdf, action.Format);
            }
            default:
                return new SubmitFormPayload(action.TargetUrl, "application/pdf", $"PDF-SUBMIT fields={selected.Length}", action.Format);
        }
    }

    public static (bool Sent, SubmitFormPayload? Payload, string Message) DispatchSubmitForm(
        SubmitFormAction action,
        IReadOnlyDictionary<string, string> fields,
        bool isProtectedView,
        Func<SubmitFormPayload, bool> confirmUser,
        Action<SubmitFormPayload> sender)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(confirmUser);
        ArgumentNullException.ThrowIfNull(sender);

        if (isProtectedView)
            return (false, null, "Envio de formulário bloqueado no modo de exibição protegida.");

        var payload = BuildSubmitPayload(action, fields);
        if (!confirmUser(payload))
            return (false, payload, "Envio de formulário cancelado pelo usuário.");

        sender(payload);
        return (true, payload, $"Formulário enviado para '{action.TargetUrl}' ({action.Format}).");
    }

    public static IReadOnlyList<PdfScriptEntry> ReadAllScripts(string pdfPath, bool includeEmptySlots = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(File.ReadAllBytes(pdfPath));
        int rootObj = reader.RootObjectNumber();
        var catalog = reader.DictionaryOf(rootObj);
        var entries = new List<PdfScriptEntry>();
        if (catalog is null) return entries;

        // 1. Document Actions (/Catalog /AA)
        var docAa = reader.DictionaryEntry(catalog, "AA");
        foreach (var (trigger, key, label) in DocumentTriggerMap)
        {
            string? code = docAa is null ? null : ReadActionJs(reader, docAa, key);
            if (!string.IsNullOrEmpty(code) || includeEmptySlots)
                entries.Add(new PdfScriptEntry($"doc:{key}", "Documento", label, code ?? string.Empty, rootObj, key));
        }

        // 2. Page Actions (/Page /AA)
        var pagesAt = PdfDictionaryText.FindTopLevelKey(catalog, "Pages");
        if (pagesAt >= 0)
        {
            var pagesRef = PdfDictionaryText.ReadReference(catalog, PdfDictionaryText.SkipWhitespace(catalog, pagesAt)).objNum;
            if (pagesRef > 0)
            {
                var tree = PdfPageTree.Read(pagesRef, reader);
                for (int i = 0; i < tree.PageOrder.Count; i++)
                {
                    int pageObj = tree.PageOrder[i];
                    var pageDict = tree.Leaves[pageObj].Dictionary;
                    var pageAa = reader.DictionaryEntry(pageDict, "AA");
                    foreach (var (_, key, label) in PageTriggerMap)
                    {
                        string? code = pageAa is null ? null : ReadActionJs(reader, pageAa, key);
                        if (!string.IsNullOrEmpty(code) || (includeEmptySlots && i == 0))
                            entries.Add(new PdfScriptEntry($"page:{i}:{key}", $"Página {i + 1}", label, code ?? string.Empty, pageObj, key, i));
                    }
                }
            }
        }

        // 3. Field / Widget Actions (/AA and /A)
        var seenFields = new HashSet<(int Obj, string Key)>();
        foreach (var field in AcroFormEngine.ReadFields(reader))
        {
            int obj = field.ParentFieldObjectNumber > 0 ? field.ParentFieldObjectNumber : field.WidgetObjectNumber;
            if (obj <= 0 || reader.DictionaryOf(obj) is not { } dict) continue;

            var aa = reader.DictionaryEntry(dict, "AA");
            if (aa is not null)
            {
                foreach (var (key, label) in WidgetTriggerMap)
                {
                    if (!seenFields.Add((obj, key))) continue;
                    string? code = ReadActionJs(reader, aa, key);
                    if (!string.IsNullOrEmpty(code))
                        entries.Add(new PdfScriptEntry($"field:{obj}:{key}", $"Campo '{field.Name}'", label, code, obj, key));
                }
            }
            if (seenFields.Add((obj, "A")))
            {
                string? aJs = ReadActionJs(reader, dict, "A");
                if (!string.IsNullOrEmpty(aJs))
                    entries.Add(new PdfScriptEntry($"field:{obj}:A", $"Campo '{field.Name}'", "Ao acionar (/A)", aJs, obj, "A"));
            }
        }

        return entries;
    }

    public static void SaveAllScripts(
        string sourcePath,
        string destinationPath,
        IReadOnlyList<PdfScriptEntry> scripts,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentNullException.ThrowIfNull(scripts);
        token.ThrowIfCancellationRequested();

        var sourceBytes = File.ReadAllBytes(sourcePath);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(sourceBytes);
        int rootObj = reader.RootObjectNumber();

        var objects = new List<(int ObjNum, byte[] BodyBytes)>();
        foreach (var group in scripts.Where(s => s.TargetObjectNumber > 0).GroupBy(s => s.TargetObjectNumber))
        {
            var dict = reader.DictionaryOf(group.Key);
            if (dict is null) continue;

            var updated = dict;
            var aaUpdates = new Dictionary<string, string?>();
            foreach (var entry in group)
            {
                if (entry.TriggerKey == "A" && entry.Scope.StartsWith("Campo", StringComparison.Ordinal))
                {
                    updated = string.IsNullOrWhiteSpace(entry.Code)
                        ? PdfDictionaryText.RemoveEntry(updated, "A")
                        : PdfAEngine.SetEntry(updated, "A", $"<< /S /JavaScript /JS {PdfDictionaryText.TextString(entry.Code)} >>");
                }
                else
                {
                    aaUpdates[entry.TriggerKey] = entry.Code;
                }
            }
            if (aaUpdates.Count > 0)
                updated = ApplyAdditionalActions(reader, updated, aaUpdates);

            if (!string.Equals(updated, dict, StringComparison.Ordinal))
                objects.Add((group.Key, Encoding.Latin1.GetBytes($"{group.Key} {reader.GenerationOf(group.Key)} obj\n{updated}\nendobj\n")));
        }

        if (objects.Count == 0)
        {
            File.Copy(sourcePath, destinationPath, overwrite: true);
            return;
        }

        PdfAEngine.AppendIncrementalObjects(sourceBytes, destinationPath, objects, reader.HighestIndexedObject, rootObj, reader);
    }

    private static void AppendPageLinkAnnotation(
        string sourcePath,
        string destinationPath,
        int pageIndex,
        ModelBounds rect,
        string actionDictionaryText,
        CancellationToken token)
    {
        var sourceBytes = File.ReadAllBytes(sourcePath);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(sourceBytes);
        int rootObjNum = reader.RootObjectNumber();
        var (pageObjNum, pageDict) = ResolvePage(reader, pageIndex);

        int linkObjNum = reader.HighestIndexedObject + 1;
        string linkDict = string.Create(
            CultureInfo.InvariantCulture,
            $"<< /Type /Annot /Subtype /Link /Rect [{rect.Left:0.###} {rect.Bottom:0.###} {rect.Right:0.###} {rect.Top:0.###}] /Border [0 0 0] /A {actionDictionaryText} >>");

        var updatedPage = AppendRefToArray(reader, pageDict, "Annots", $"{linkObjNum} 0 R");
        var objects = new List<(int ObjNum, byte[] BodyBytes)>
        {
            (linkObjNum, Encoding.Latin1.GetBytes($"{linkObjNum} 0 obj\n{linkDict}\nendobj\n")),
            (pageObjNum, Encoding.Latin1.GetBytes($"{pageObjNum} {reader.GenerationOf(pageObjNum)} obj\n{updatedPage}\nendobj\n"))
        };
        PdfAEngine.AppendIncrementalObjects(sourceBytes, destinationPath, objects, linkObjNum, rootObjNum, reader);
        _ = token;
    }

    private static string ApplyAdditionalActions(
        PdfTextObjectReader reader,
        string hostDict,
        IReadOnlyDictionary<string, string?> keyToScript)
    {
        var aa = reader.DictionaryEntry(hostDict, "AA") ?? "<< >>";
        foreach (var (key, script) in keyToScript)
        {
            if (string.IsNullOrWhiteSpace(script))
                aa = PdfDictionaryText.RemoveEntry(aa, key);
            else
                aa = PdfAEngine.SetEntry(aa, key, $"<< /S /JavaScript /JS {PdfDictionaryText.TextString(script)} >>");
        }

        return Regex.Replace(aa, @"\s+", "") == "<<>>"
            ? PdfDictionaryText.RemoveEntry(hostDict, "AA")
            : PdfAEngine.SetEntry(hostDict, "AA", aa);
    }

    private static (int PageObjNum, string PageDict) ResolvePage(PdfTextObjectReader reader, int pageIndex)
    {
        int rootObjNum = reader.RootObjectNumber();
        var catalogDict = reader.DictionaryOf(rootObjNum)
            ?? throw new NotSupportedException("Catálogo do PDF indisponível.");
        var pagesAt = PdfDictionaryText.FindTopLevelKey(catalogDict, "Pages");
        var pagesRef = pagesAt >= 0 ? PdfDictionaryText.ReadReference(catalogDict, PdfDictionaryText.SkipWhitespace(catalogDict, pagesAt)).objNum : -1;
        if (pagesRef <= 0)
            throw new InvalidDataException("Catálogo do PDF sem árvore /Pages.");
        var pageTree = PdfPageTree.Read(pagesRef, reader);
        if (pageTree.PageCount == 0)
            throw new InvalidDataException("O documento não possui páginas.");
        int clamped = Math.Clamp(pageIndex, 0, pageTree.PageCount - 1);
        int pageObjNum = pageTree.PageOrder[clamped];
        return (pageObjNum, pageTree.Leaves[pageObjNum].Dictionary);
    }

    private static IEnumerable<int> ReadPageAnnotationRefs(PdfTextObjectReader reader, string pageDict)
    {
        int at = PdfDictionaryText.FindTopLevelKey(pageDict, "Annots");
        if (at < 0) yield break;
        int i = PdfDictionaryText.SkipWhitespace(pageDict, at);
        string slice;
        if (i < pageDict.Length && pageDict[i] == '[')
        {
            int end = PdfDictionaryText.SkipValue(pageDict, i);
            slice = pageDict[i..end];
        }
        else
        {
            var (arrObj, _) = PdfDictionaryText.ReadReference(pageDict, i);
            slice = arrObj > 0 ? reader.ObjectBodyOf(arrObj) ?? "" : "";
        }
        foreach (Match m in Regex.Matches(slice, @"(\d+)\s+\d+\s+R"))
            yield return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    private static string AppendRefToArray(PdfTextObjectReader reader, string dict, string key, string newRef)
    {
        int at = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (at < 0)
            return PdfAEngine.SetEntry(dict, key, $"[{newRef}]");

        int vs = PdfDictionaryText.SkipWhitespace(dict, at);
        int ve = PdfDictionaryText.SkipValue(dict, vs);
        string merged;
        if (vs < dict.Length && dict[vs] == '[')
        {
            merged = "[" + dict[(vs + 1)..(ve - 1)].Trim() + " " + newRef + "]";
        }
        else
        {
            var objNum = PdfDictionaryText.ReadReference(dict, vs).objNum;
            var body = objNum > 0 ? reader.ObjectBodyOf(objNum) : null;
            int lb = body?.IndexOf('[') ?? -1;
            int rb = lb >= 0 ? body!.LastIndexOf(']') : -1;
            merged = lb >= 0 && rb > lb ? "[" + body![(lb + 1)..rb].Trim() + " " + newRef + "]" : "[" + newRef + "]";
        }
        return dict[..vs] + merged + dict[ve..];
    }

    private static string? ReadActionJs(PdfTextObjectReader reader, string containerDict, string actionKey)
    {
        var action = reader.DictionaryEntry(containerDict, actionKey);
        if (action is null || !string.Equals(ReadName(action, "S"), "JavaScript", StringComparison.Ordinal))
            return null;
        return ReadJsField(reader, action);
    }

    private static string? ReadJsField(PdfTextObjectReader reader, string actionDict) =>
        ReadStringValue(reader, actionDict, "JS");

    private static string? ReadStringValue(PdfTextObjectReader reader, string dict, string key)
    {
        int keyEnd = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (keyEnd < 0) return null;
        int i = PdfDictionaryText.SkipWhitespace(dict, keyEnd);
        if (i >= dict.Length) return null;
        if (dict[i] is '(' or '<')
        {
            int end = PdfDictionaryText.SkipValue(dict, i);
            return DecodePdfString(dict[i..end]);
        }
        var (objNum, gen) = PdfDictionaryText.ReadReference(dict, i);
        if (objNum <= 0) return null;
        return reader.ReadShortTextStream(objNum, gen, 1_048_576);
    }

    private static string? ReadName(string dict, string key)
    {
        int keyEnd = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (keyEnd < 0) return null;
        int i = PdfDictionaryText.SkipWhitespace(dict, keyEnd);
        if (i >= dict.Length || dict[i] != '/') return null;
        int s = i + 1;
        int e = s;
        while (e < dict.Length && !char.IsWhiteSpace(dict[e]) && dict[e] is not ('/' or '<' or '>' or '[' or ']')) e++;
        return e > s ? dict[s..e] : null;
    }

    private static int? ReadInt(string dict, string key)
    {
        int keyEnd = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (keyEnd < 0) return null;
        int i = PdfDictionaryText.SkipWhitespace(dict, keyEnd);
        int s = i;
        while (i < dict.Length && (char.IsAsciiDigit(dict[i]) || dict[i] == '-')) i++;
        return i > s && int.TryParse(dict.AsSpan(s, i - s), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;
    }

    private static string DecodePdfString(string token)
    {
        if (token.StartsWith("(", StringComparison.Ordinal) && token.EndsWith(")", StringComparison.Ordinal))
        {
            var inner = token[1..^1];
            var sb = new StringBuilder(inner.Length);
            for (int i = 0; i < inner.Length; i++)
            {
                if (inner[i] == '\\' && i + 1 < inner.Length)
                {
                    char n = inner[++i];
                    sb.Append(n switch { 'n' => '\n', 'r' => '\r', 't' => '\t', _ => n });
                }
                else
                {
                    sb.Append(inner[i]);
                }
            }
            return sb.ToString();
        }
        if (token.StartsWith("<FEFF", StringComparison.OrdinalIgnoreCase) && token.EndsWith(">", StringComparison.Ordinal))
            return Encoding.BigEndianUnicode.GetString(Convert.FromHexString(token[5..^1]));
        if (token.StartsWith("<", StringComparison.Ordinal) && token.EndsWith(">", StringComparison.Ordinal))
            return Encoding.Latin1.GetString(Convert.FromHexString(token[1..^1]));
        return token;
    }
}
