using System.Collections.Frozen;

namespace PDFStudio.Core.Merge;

/// <summary>Tipo de entrada aceito pela tela CRIAR PDF.</summary>
public enum MergeItemKind
{
    /// <summary>Já é PDF: entra direto no merge, sem normalização.</summary>
    Pdf,

    /// <summary>Imagem (JPG/PNG/WEBP/TIFF/BMP): vira uma ou mais páginas.</summary>
    Image,

    /// <summary>TXT: vira uma ou mais páginas de texto com fonte fixa.</summary>
    Text,

    /// <summary>DOCX/XLSX/PPTX: depende de conversor externo (ver S16a).</summary>
    Office,

    /// <summary>Extensão desconhecida.</summary>
    Unsupported,

    PostScript,
}

/// <summary>
/// Um arquivo na lista do merge, com o resultado do seu processamento.
/// </summary>
/// <remarks>
/// <b>S16.</b> O item <b>não</b> é removido da lista quando falha: a
/// armadilha 22 exige que o relatório mostre o que falhou e por quê, e um
/// item que desaparece em silêncio e exatamente o oposto disso.
/// </remarks>
public sealed class MergeItem
{
    public static IReadOnlySet<string> OfficeExtensions { get; } = new[]
        { ".doc", ".docx", ".odt", ".rtf", ".xls", ".xlsx", ".ods", ".ppt", ".pptx", ".odp",
          ".md", ".markdown", ".htm", ".html" }
        .ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    public required string Path { get; init; }
    public string? OriginalPath { get; init; }
    public string? PageSelection { get; init; }

    public MergeItemKind Kind { get; init; }

    /// <summary>Motivo legível da falha. <c>null</c> = item processado.</summary>
    public string? FailureReason { get; set; }

    /// <summary>Aviso que não impede o item de entrar (DPI baixo, /AcroForm...).</summary>
    public string? Warning { get; set; }

    /// <summary>Páginas que este item contribuiu para o resultado.</summary>
    public int PageCount { get; set; }

    /// <summary>Caminho do PDF normalizado (intermediário). <c>null</c> para PDF de entrada.</summary>
    public string? NormalizedPath { get; set; }

    public bool Failed => FailureReason is not null;

    public string FileName => System.IO.Path.GetFileName(OriginalPath ?? Path);

    /// <summary>Classifica pelo sufixo. Não abre o arquivo.</summary>
    public static MergeItemKind Classify(string path)
    {
        var extension = System.IO.Path.GetExtension(path);
        if (extension.Length == 0)
        {
            return MergeItemKind.Unsupported;
        }

        return extension.ToLowerInvariant() switch
        {
            ".pdf" => MergeItemKind.Pdf,
            ".ps" or ".eps" => MergeItemKind.PostScript,
            ".jpg" or ".jpeg" or ".png" or ".webp" or ".tif" or ".tiff" or ".bmp" => MergeItemKind.Image,
            ".txt" => MergeItemKind.Text,
            _ when OfficeExtensions.Contains(extension) => MergeItemKind.Office,
            _ => MergeItemKind.Unsupported,
        };
    }
}

/// <summary>
/// Resultado do merge inteiro.
/// </summary>
public sealed class MergeReport
{
    /// <summary>Caminho do PDF gerado. <c>null</c> se nada foi gravado.</summary>
    public string? OutputPath { get; init; }

    public required IReadOnlyList<MergeItem> Items { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];

    public bool Canceled { get; init; }

    public int PageCount { get; init; }

    public IReadOnlyList<MergeItem> Failed => Items.Where(i => i.Failed).ToList();

    public bool HasFailures => Failed.Count > 0;

    /// <summary>
    /// Texto do relatório mostrado na UI. Uma linha por item, falhas primeiro.
    /// </summary>
    public string ToDisplayText()
    {
        var lines = new List<string>();
        var failed = Failed;
        if (failed.Count > 0)
        {
            lines.Add($"{failed.Count} de {Items.Count} arquivo(s) não entraram:");
            lines.AddRange(failed.Select(i => $"  • {i.FileName}: {i.FailureReason}"));
            lines.Add("");
        }

        lines.AddRange(Items.Where(i => !i.Failed && i.Warning is not null)
            .Select(i => $"Aviso — {i.FileName}: {i.Warning}"));
        lines.AddRange(Warnings.Select(w => $"Aviso: {w}"));

        if (!Canceled && OutputPath is not null)
        {
            lines.Add($"");
            lines.Add($"PDF criado: {OutputPath} ({PageCount} página(s), {Items.Count - failed.Count} de {Items.Count} arquivo(s))");
        }

        return string.Join(Environment.NewLine, lines);
    }
}
