using System.Xml.Linq;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Merge;

namespace PDFStudio.Analysis;

public sealed record PrintInspectionReport(string DocumentName, PrintInspectionProfile Profile, IReadOnlyList<string> Issues,
    IReadOnlyList<PrintBoxIssue>? Corrections = null)
{
    public string Text => string.Join("\n", new[] { Profile.Name, DocumentName,
        Issues.Count == 0 ? "As regras selecionadas passaram em todas as páginas." : $"{Issues.Count} ocorrência(s)" }.Concat(Issues)
        .Concat(Corrections is { Count: > 0 } changes
            ? new[] { "", $"Correções na cópia verificada ({changes.Count})" }
                .Concat(changes.Select(c => $"Página {c.Page} · {c.Message}"))
            : []));

    public void Save(string destination)
    {
        var target = Path.GetFullPath(destination);
        var folder = Path.GetDirectoryName(target)!;
        var stage = Path.Combine(folder, ".pdfstudio-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            switch (Path.GetExtension(target).ToLowerInvariant())
            {
                case ".xml":
                    new XDocument(new XElement("verificacao",
                        new XAttribute("documento", DocumentName), new XAttribute("perfil", Profile.Name),
                        new XElement("regras", new XAttribute("fontesIncorporadas", Profile.RequireEmbeddedFonts),
                            new XAttribute("ppiMinimo", Profile.MinimumImagePpi), new XAttribute("corpoMinimoPt", Profile.MinimumTextPt),
                            new XAttribute("larguraMm", Profile.PageWidthMm), new XAttribute("alturaMm", Profile.PageHeightMm),
                            new XAttribute("toleranciaMm", Profile.PageToleranceMm),
                            Profile.BoxRules == PrintBoxRule.None ? null : new XAttribute("caixas", Profile.BoxRules),
                            Profile.PdfXProfile == null ? null : new XAttribute("pdfX", Profile.PdfXProfile)),
                        Corrections is { Count: > 0 } changes ? new XElement("correcoes", new XAttribute("total", changes.Count),
                            changes.Select(c => new XElement("correcao", new XAttribute("pagina", c.Page),
                                new XAttribute("caixa", c.Key), new XAttribute("regra", c.Rule), c.Message))) : null,
                        new XElement("ocorrencias", new XAttribute("total", Issues.Count), Issues.Select(i => new XElement("ocorrencia", i))))).Save(stage);
                    break;
                case ".pdf":
                    var input = Path.GetTempFileName();
                    try
                    {
                        File.WriteAllText(input, Text);
                        var result = TextToPdfNormalizer.Normalize(input, stage, MergeOptions.A4);
                        if (result.FailureReason is { } reason) throw new IOException(reason);
                    }
                    finally { File.Delete(input); }
                    break;
                case ".txt":
                    File.WriteAllText(stage, Text.ReplaceLineEndings(Environment.NewLine));
                    break;
                default:
                    throw new InvalidDataException("Escolha PDF, XML ou TXT para salvar o relatório.");
            }
            File.Move(stage, target, true);
        }
        finally { File.Delete(stage); }
    }
}
