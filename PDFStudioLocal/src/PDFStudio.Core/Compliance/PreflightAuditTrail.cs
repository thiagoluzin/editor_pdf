using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;

namespace PDFStudio.Core.Compliance;

public sealed record PreflightAuditRecord(
    string Profile,
    bool Passed,
    string TimestampUtc,
    string EngineVersion,
    string DocumentSha256,
    IReadOnlyList<string> Issues);

/// <summary>
/// Embute e lê trilha de auditoria de preflight (anexo JSON + entrada /PieceInfo no catálogo PDF).
/// </summary>
public static class PreflightAuditTrail
{
    public const string AttachmentKey = "__pdfstudio_preflight_audit.json";
    public const string AttachmentFileName = "preflight-audit-trail.json";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static async Task<PreflightAuditRecord> RunAndEmbedAsync(
        string sourcePdf,
        string destinationPdf,
        string profile,
        CancellationToken ct = default)
    {
        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDest = Path.GetFullPath(destinationPdf);
        if (!File.Exists(fullSource)) throw new FileNotFoundException("PDF não encontrado.", fullSource);
        if (string.Equals(fullSource, fullDest, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um destino diferente da origem.");

        var sourceBytes = await File.ReadAllBytesAsync(fullSource, ct).ConfigureAwait(false);
        var sha256 = Convert.ToHexString(SHA256.HashData(sourceBytes));
        var issues = await Task.Run(() => PreflightDroplet.InspectSingleFile(fullSource, profile, ct), ct).ConfigureAwait(false);

        var record = new PreflightAuditRecord(
            profile,
            issues.Count == 0,
            DateTimeOffset.UtcNow.ToString("O"),
            "PDFStudioLocal/1.0",
            sha256,
            issues);

        var stageDir = Directory.CreateTempSubdirectory("pdfstudio-audit-");
        try
        {
            var jsonPath = Path.Combine(stageDir.FullName, AttachmentFileName);
            var attachedPdf = Path.Combine(stageDir.FullName, "attached.pdf");
            var finalPdf = Path.Combine(stageDir.FullName, "audited.pdf");

            await File.WriteAllTextAsync(jsonPath, JsonSerializer.Serialize(record, JsonOptions), Encoding.UTF8, ct).ConfigureAwait(false);
            var qpdf = new QpdfTool();
            var addRes = qpdf.Run(
                [
                    fullSource,
                    "--add-attachment",
                    jsonPath,
                    "--key=" + AttachmentKey,
                    "--filename=" + AttachmentFileName,
                    "--mimetype=application/json",
                    "--description=PDF Studio Preflight Audit Trail",
                    "--replace",
                    "--",
                    attachedPdf
                ],
                ct);
            if (!addRes.Success)
                throw new IOException(string.IsNullOrWhiteSpace(addRes.StandardError) ? "Falha ao anexar trilha de auditoria." : addRes.StandardError.Trim());

            // Atualiza /PieceInfo /PDFStudioPreflight no catálogo
            var expanded = Path.Combine(stageDir.FullName, "expanded.pdf");
            var expRes = qpdf.Run([attachedPdf, "--object-streams=disable", expanded], ct);
            var patchBase = expRes.Success ? expanded : attachedPdf;
            var baseBytes = await File.ReadAllBytesAsync(patchBase, ct).ConfigureAwait(false);

            using var reader = PdfTextObjectReader.OpenSignatureSnapshot(baseBytes);
            int rootObjNum = reader.RootObjectNumber();
            var catalogDict = reader.DictionaryOf(rootObjNum)
                ?? throw new InvalidDataException("Catálogo PDF ausente.");
            int maxObj = Math.Max(reader.HighestIndexedObject, PdfAEngine.FindMaxObjectNumber(Encoding.Latin1.GetString(baseBytes), reader.HighestIndexedObject));

            var cleanProfile = profile.Replace("(", "\\(").Replace(")", "\\)");
            var pieceDict = $"<< /PDFStudioPreflight << /LastModified ({record.TimestampUtc}) /Private << /Profile ({cleanProfile}) /Passed {(record.Passed ? "true" : "false")} /IssueCount {record.Issues.Count} >> >> >>";
            var updatedCatalog = PdfAEngine.SetEntry(catalogDict, "PieceInfo", pieceDict);

            PdfAEngine.AppendIncrementalObjects(
                baseBytes,
                finalPdf,
                [(rootObjNum, Encoding.Latin1.GetBytes($"{rootObjNum} {reader.GenerationOf(rootObjNum)} obj\n{updatedCatalog}\nendobj\n"))],
                maxObj,
                rootObjNum,
                reader);

            var destDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
            File.Move(finalPdf, fullDest, overwrite: true);
            return record;
        }
        finally
        {
            try { stageDir.Delete(recursive: true); } catch { }
        }
    }

    public static PreflightAuditRecord? TryRead(string pdfPath, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(pdfPath);
        if (!File.Exists(full)) return null;

        var qpdf = new QpdfTool();
        var show = qpdf.Run(["--show-attachment=" + AttachmentKey, full], ct);
        if (!show.Success || string.IsNullOrWhiteSpace(show.StandardOutput))
            return null;

        return JsonSerializer.Deserialize<PreflightAuditRecord>(show.StandardOutput);
    }
}
