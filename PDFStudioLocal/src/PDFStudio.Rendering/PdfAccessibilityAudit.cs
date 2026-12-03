using System.Text.Json.Nodes;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Split;

namespace PDFStudio.Rendering;

public sealed record PdfAccessibilityAudit(JsonObject Report, IReadOnlyList<CharacterMappingFinding> Locations)
{
    public static async Task<PdfAccessibilityAudit> CheckFileAsync(string path, string? password, string pageRange, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var document = await Task.Run(() => (PdfiumDocument)new PdfiumDocumentService().Open(path, password), token).ConfigureAwait(false);
        IReadOnlyList<int>? pages = null;
        if (!string.IsNullOrWhiteSpace(pageRange))
        {
            var parsed = PageRangeParser.Parse(pageRange, document.PageCount);
            if (parsed.HasErrors) throw new ArgumentException(parsed.Errors[0].Message);
            pages = parsed.Pages;
        }
        var report = await AccessibilityFileCheck.RunAsync(path, password, pages, token).ConfigureAwait(false);
        var findings = await Task.Run(() => PdfCharacterEncoding.Inspect(document, pages, token), token).ConfigureAwait(false);
        TaggedPdfSession.AddCharacterFindings(report, findings);
        ApplyReaderPermissions(report, document);
        return new(report, findings);
    }

    private static void ApplyReaderPermissions(JsonObject report, PdfiumDocument document)
    {
        // R2 uses bit 5 for both uses. R3 and later record accessibility separately in bit 10.
        bool copy = !document.IsEncrypted || (document.ReaderPermissions & (1u << 4)) != 0;
        bool assistive = document.SecurityRevision <= 2 ? copy : (document.ReaderPermissions & (1u << 9)) != 0;
        var rule = report["results"]!.AsArray().Single(r => (string?)r?["rule"] == "permission-flag")!;
        string previous = (string)rule["status"]!;
        string status = assistive ? "passed" : "failed";
        if (previous != status)
        {
            report[previous] = (int)report[previous]! - 1;
            report[status] = (int)report[status]! + 1;
            rule["status"] = status;
        }
        string message = document.IsEncrypted
            ? $"O PDF registra leitura assistiva {(assistive ? "permitida" : "restrita")} e cópia de texto {(copy ? "permitida" : "restrita")} (R{document.SecurityRevision})."
            : "O arquivo permite leitura assistiva e cópia de texto.";
        rule["findings"] = new JsonArray(new JsonObject { ["message"] = message });
    }
}
