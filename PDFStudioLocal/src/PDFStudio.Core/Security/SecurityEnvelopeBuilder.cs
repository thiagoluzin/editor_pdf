using System.Text;
using System.Text.Json.Nodes;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Split;
using PDFStudio.Security;
using SkiaSharp;

namespace PDFStudio.Core.Security;

public sealed record SecurityEnvelopeOptions(
    string Subject,
    string Sender,
    string CoverMessage,
    string Password,
    IReadOnlyList<string> AttachmentPaths,
    string? OwnerPassword = null);

public sealed record SecurityEnvelopeInfo(
    bool IsSecurityEnvelope,
    string? Subject,
    int AttachmentCount,
    IReadOnlyList<string> AttachmentNames,
    bool AttachmentsEncrypted);

/// <summary>
/// Constrói e abre envelopes de segurança PDF: folha de rosto pública combinada com anexos protegidos (/EFF AES-128).
/// </summary>
public static class SecurityEnvelopeBuilder
{
    public static Task<string> CreateEnvelopeAsync(
        string destinationPdf,
        SecurityEnvelopeOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.Password))
            throw new ArgumentException("Informe uma senha para proteger os anexos do envelope.", nameof(options));
        if (options.AttachmentPaths is not { Count: > 0 })
            throw new ArgumentException("Inclua pelo menos um arquivo anexo no envelope.", nameof(options));

        var fullDest = Path.GetFullPath(destinationPdf);
        return Task.Run(() =>
        {
            var stage = Directory.CreateTempSubdirectory("pdfstudio-envelope-");
            try
            {
                var coverPdf = Path.Combine(stage.FullName, "cover.pdf");
                GenerateCoverPdf(coverPdf, options);

                var current = coverPdf;
                int step = 0;
                var qpdf = new QpdfTool();

                foreach (var attachment in options.AttachmentPaths)
                {
                    ct.ThrowIfCancellationRequested();
                    var fullAtt = Path.GetFullPath(attachment);
                    if (!File.Exists(fullAtt))
                        throw new FileNotFoundException("Anexo não encontrado.", fullAtt);

                    var fileName = Path.GetFileName(fullAtt);
                    var next = Path.Combine(stage.FullName, $"att-{++step}.pdf");
                    var res = qpdf.Run(
                        [
                            current,
                            "--add-attachment",
                            fullAtt,
                            "--key=" + fileName,
                            "--filename=" + fileName,
                            "--description=Envelope attachment",
                            "--replace",
                            "--",
                            next
                        ],
                        ct);
                    if (!res.Success)
                        throw new IOException(res.StandardError.Trim());
                    current = next;
                }

                // Marca /PieceInfo /PDFStudioSecurityEnvelope no catálogo
                var unpacked = Path.Combine(stage.FullName, "unpacked.pdf");
                var unpRes = qpdf.Run([current, "--object-streams=disable", unpacked], ct);
                var patchBase = unpRes.Success ? unpacked : current;
                var bytes = File.ReadAllBytes(patchBase);
                using (var reader = PdfTextObjectReader.OpenSignatureSnapshot(bytes))
                {
                    int rootObj = reader.RootObjectNumber();
                    var catalogDict = reader.DictionaryOf(rootObj) ?? throw new InvalidDataException("Catálogo ausente.");
                    int maxObj = Math.Max(reader.HighestIndexedObject, PdfAEngine.FindMaxObjectNumber(Encoding.Latin1.GetString(bytes), reader.HighestIndexedObject));

                    var escSubject = PdfLiteral(options.Subject);
                    var escSender = PdfLiteral(options.Sender);
                    var updatedCat = PdfAEngine.SetEntry(
                        catalogDict,
                        "PieceInfo",
                        $"<< /PDFStudioSecurityEnvelope << /Private << /Subject {escSubject} /Sender {escSender} >> >> >>");

                    var marked = Path.Combine(stage.FullName, "marked.pdf");
                    PdfAEngine.AppendIncrementalObjects(
                        bytes,
                        marked,
                        [(rootObj, Encoding.Latin1.GetBytes($"{rootObj} {reader.GenerationOf(rootObj)} obj\n{updatedCat}\nendobj\n"))],
                        maxObj,
                        rootObj,
                        reader);
                    current = marked;
                }

                var encryptedPdf = Path.Combine(stage.FullName, "envelope.pdf");
                var protector = new PdfProtector();
                var protRes = protector.Protect(
                    current,
                    encryptedPdf,
                    new ProtectionOptions(
                        SenhaAbertura: options.Password,
                        SenhaPermissao: options.OwnerPassword ?? options.Password,
                        Bits: 128,
                        Permissoes: PdfPermissions.Padrao)
                    {
                        SomenteAnexos = true
                    },
                    ct);
                if (!protRes.Sucesso)
                    throw new IOException(protRes.Mensagem);

                var destDir = Path.GetDirectoryName(fullDest);
                if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
                File.Move(encryptedPdf, fullDest, overwrite: true);
                return fullDest;
            }
            finally
            {
                try { stage.Delete(recursive: true); } catch { }
            }
        }, ct);
    }

    public static SecurityEnvelopeInfo Inspect(string pdfPath, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(pdfPath);
        if (!File.Exists(full)) throw new FileNotFoundException("PDF não encontrado.", full);

        var inspector = new PdfProtectionInspector();
        var status = inspector.Inspect(full);
        var members = PdfPortfolio.ListMembers(full, ct);

        string? subject = null;
        bool isEnvelope = status.SomenteAnexosCriptografados;
        var qpdf = new QpdfTool();
        var res = qpdf.Run(["--json", "--json-key=qpdf", "--json-stream-data=none", full], ct);
        if (!string.IsNullOrWhiteSpace(res.StandardOutput))
        {
            var objects = JsonNode.Parse(res.StandardOutput)?["qpdf"]?[1]?.AsObject();
            var rootRef = objects?["trailer"]?["value"]?["/Root"]?.ToString();
            if (rootRef is not null && objects?["obj:" + rootRef]?["value"]?["/PieceInfo"]?["/PDFStudioSecurityEnvelope"]?["/Private"] is JsonObject priv)
            {
                isEnvelope = true;
                var raw = priv["/Subject"]?.ToString();
                if (!string.IsNullOrEmpty(raw))
                    subject = raw.StartsWith("u:", StringComparison.Ordinal) ? raw[2..] : raw;
            }
        }

        return new SecurityEnvelopeInfo(
            isEnvelope,
            subject,
            members.Count,
            members.Select(m => m.Name).ToArray(),
            status.SomenteAnexosCriptografados);
    }

    public static async Task<IReadOnlyList<string>> ExtractEncryptedAttachmentsAsync(
        string envelopePdf,
        string password,
        string destinationFolder,
        CancellationToken ct = default)
    {
        var fullSource = Path.GetFullPath(envelopePdf);
        var outDir = Directory.CreateDirectory(Path.GetFullPath(destinationFolder)).FullName;
        var stage = Directory.CreateTempSubdirectory("pdfstudio-env-open-");
        try
        {
            var decryptedPdf = Path.Combine(stage.FullName, "decrypted.pdf");
            var unprotector = new PdfUnprotector();
            var unp = unprotector.RemoverSenha(fullSource, decryptedPdf, password, ct);
            if (!unp.Sucesso)
                throw new InvalidOperationException(unp.Mensagem);

            var members = PdfPortfolio.ListMembers(decryptedPdf, ct);
            var extracted = new List<string>(members.Count);
            foreach (var member in members)
            {
                var target = Path.Combine(outDir, member.Name);
                await PdfPortfolio.ExtractAsync(decryptedPdf, member, target, ct).ConfigureAwait(false);
                extracted.Add(target);
            }
            return extracted;
        }
        finally
        {
            try { stage.Delete(recursive: true); } catch { }
        }
    }

    private static void GenerateCoverPdf(string path, SecurityEnvelopeOptions options)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var doc = SKDocument.CreatePdf(stream);
        using var canvas = doc.BeginPage(595f, 842f);
        canvas.Clear(SKColors.White);

        using var bannerPaint = new SKPaint { Color = new SKColor(28, 55, 95) };
        canvas.DrawRect(0, 0, 595f, 92f, bannerPaint);

        using var titleFont = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold), 20f);
        using var bodyFont = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Normal), 12f);
        using var whitePaint = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var darkPaint = new SKPaint { Color = SKColors.Black, IsAntialias = true };

        canvas.DrawText("Envelope de Segurança PDF", 42f, 44f, SKTextAlign.Left, titleFont, whitePaint);
        canvas.DrawText($"Assunto: {options.Subject}", 42f, 70f, SKTextAlign.Left, bodyFont, whitePaint);

        float y = 135f;
        canvas.DrawText($"Remetente: {options.Sender}", 42f, y, SKTextAlign.Left, bodyFont, darkPaint);
        y += 28f;
        canvas.DrawText(options.CoverMessage, 42f, y, SKTextAlign.Left, bodyFont, darkPaint);
        y += 36f;
        canvas.DrawText("Arquivos protegidos neste envelope:", 42f, y, SKTextAlign.Left, bodyFont, darkPaint);
        y += 22f;
        foreach (var file in options.AttachmentPaths)
        {
            canvas.DrawText($"• {Path.GetFileName(file)}", 54f, y, SKTextAlign.Left, bodyFont, darkPaint);
            y += 20f;
        }

        doc.EndPage();
        doc.Close();
    }

    private static string PdfLiteral(string text) =>
        "(" + text.Replace("\\", "\\\\", StringComparison.Ordinal)
                  .Replace("(", "\\(", StringComparison.Ordinal)
                  .Replace(")", "\\)", StringComparison.Ordinal) + ")";
}
