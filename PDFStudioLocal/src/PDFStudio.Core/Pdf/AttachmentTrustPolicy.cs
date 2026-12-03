namespace PDFStudio.Core.Pdf;

/// <summary>
/// Resultado da avaliação de segurança para abertura de um anexo incorporado no PDF.
/// </summary>
public sealed record AttachmentTrustDecision(bool IsBlocked, string NormalizedExtension, string Reason);

/// <summary>
/// Política local de confiança para anexos de PDF: bloqueia abertura de executáveis,
/// scripts e formatos de alto risco no Windows.
/// </summary>
public static class AttachmentTrustPolicy
{
    private static readonly HashSet<string> DefaultRiskyExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ade", ".adp", ".appref-ms", ".bas", ".bat", ".chm", ".cmd", ".com", ".cpl",
        ".crt", ".dll", ".exe", ".hlp", ".hta", ".img", ".inf", ".ins", ".iso", ".isp",
        ".jar", ".js", ".jse", ".lnk", ".mdb", ".mde", ".msc", ".msi", ".msp", ".ocx",
        ".pcd", ".pif", ".ps1", ".psm1", ".reg", ".scr", ".sct", ".sh", ".shb", ".sys",
        ".url", ".vb", ".vbe", ".vbs", ".vhd", ".vhdx", ".vxd", ".wsf", ".wsh"
    };

    public static IReadOnlySet<string> RiskyExtensions => DefaultRiskyExtensions;

    /// <summary>
    /// Normaliza o nome do anexo (removendo espaços e pontos finais enganosos) e extrai a extensão efetiva.
    /// </summary>
    public static string NormalizeExtension(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return string.Empty;
        var leaf = Path.GetFileName(fileName.Trim().Replace('/', '\\'));
        var cleaned = leaf.TrimEnd(' ', '.');
        var dot = cleaned.LastIndexOf('.');
        return dot >= 0 && dot < cleaned.Length - 1 ? cleaned[dot..].ToLowerInvariant() : string.Empty;
    }

    /// <summary>
    /// Avalia se o anexo deve ser bloqueado antes da extração ou abertura.
    /// </summary>
    public static AttachmentTrustDecision Evaluate(
        string? fileName,
        bool enforcePolicy = true,
        IEnumerable<string>? extraBlocked = null,
        IEnumerable<string>? allowedOverride = null)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return new AttachmentTrustDecision(
                IsBlocked: enforcePolicy,
                NormalizedExtension: string.Empty,
                Reason: enforcePolicy ? "O anexo não possui um nome de arquivo válido." : string.Empty);
        }

        if (fileName.IndexOf('\0') >= 0)
        {
            return new AttachmentTrustDecision(
                IsBlocked: true,
                NormalizedExtension: string.Empty,
                Reason: "Nome de anexo inválido com caractere nulo.");
        }

        var ext = NormalizeExtension(fileName);
        if (!enforcePolicy)
        {
            return new AttachmentTrustDecision(false, ext, string.Empty);
        }

        if (allowedOverride is not null &&
            allowedOverride.Any(a => string.Equals(NormalizeRuleExtension(a), ext, StringComparison.OrdinalIgnoreCase)))
        {
            return new AttachmentTrustDecision(false, ext, string.Empty);
        }

        bool isRisky = DefaultRiskyExtensions.Contains(ext) ||
            (extraBlocked is not null && extraBlocked.Any(b => string.Equals(NormalizeRuleExtension(b), ext, StringComparison.OrdinalIgnoreCase)));

        if (isRisky)
        {
            return new AttachmentTrustDecision(
                IsBlocked: true,
                NormalizedExtension: ext,
                Reason: $"A abertura do anexo “{Path.GetFileName(fileName.Trim())}” foi bloqueada porque o tipo {ext} pode executar código potencialmente perigoso.");
        }

        return new AttachmentTrustDecision(false, ext, string.Empty);
    }

    /// <summary>
    /// Verdadeiro apenas quando o anexo é um documento PDF seguro para pré-visualização interna.
    /// </summary>
    public static bool IsPreviewablePdf(string? fileName, bool enforcePolicy = true)
    {
        var decision = Evaluate(fileName, enforcePolicy);
        return !decision.IsBlocked && string.Equals(decision.NormalizedExtension, ".pdf", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeRuleExtension(string ext)
    {
        var trimmed = ext.Trim();
        return trimmed.StartsWith('.') ? trimmed.ToLowerInvariant() : "." + trimmed.ToLowerInvariant();
    }
}
