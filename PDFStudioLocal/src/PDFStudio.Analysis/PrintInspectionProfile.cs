using PDFStudio.Core.Compliance;
using PDFStudio.DocumentModel;

namespace PDFStudio.Analysis;

public sealed record PrintFinding(int? Page, string Message, string? ObjectId = null, string? StreamId = null, ModelBounds? Bounds = null,
    PrintBoxIssue? Correction = null)
{
    public string ReportLine => Page is { } number ? $"Página {number} · {Message}" : Message;
}

public sealed record PrintInspectionProfile
{
    public int FormatVersion { get; init; } = 1;
    public string Name { get; init; } = "Prova de impressão";
    public string? PdfXProfile { get; init; }
    public bool RequireEmbeddedFonts { get; init; } = true;
    public double MinimumImagePpi { get; init; } = 300;
    public double MinimumTextPt { get; init; }
    public double PageWidthMm { get; init; }
    public double PageHeightMm { get; init; }
    public double PageToleranceMm { get; init; } = 1;
    public PrintBoxRule BoxRules { get; init; }

    public void Validate()
    {
        if (FormatVersion != 1 || string.IsNullOrWhiteSpace(Name) || Name.Length > 120)
            throw new InvalidDataException("Nome ou versão do perfil inválido.");
        if (PdfXProfile is not null && !PrintPreflight.Profiles.Contains(PdfXProfile))
            throw new InvalidDataException("Perfil PDF/X desconhecido.");
        if ((BoxRules & ~PrintBoxRule.All) != 0) throw new InvalidDataException("O perfil contém uma correção de caixas desconhecida.");
        if (new[] { MinimumImagePpi, MinimumTextPt, PageWidthMm, PageHeightMm, PageToleranceMm }.Any(v => !double.IsFinite(v) || v < 0) ||
            (PageWidthMm == 0) != (PageHeightMm == 0))
            throw new InvalidDataException("Informe valores positivos para as duas dimensões da página ou use zero nas duas.");
    }

    public static PrintInspectionProfile Load(string path) => PrintProfileFile.Open(path).Rules;

    public void Save(string path) => new PrintProfileFile(this).Save(path);

    public IReadOnlyList<string> Inspect(string source, CancellationToken token = default) =>
        InspectObjects(source, token).Select(issue => issue.ReportLine).ToArray();

    public IReadOnlyList<PrintFinding> InspectObjects(string source, CancellationToken token = default)
    {
        Validate();
        var issues = new List<PrintFinding>();
        foreach (var issue in PrintBoxCorrections.Check(source,BoxRules,token))
            issues.Add(new(issue.Page,issue.Message,Correction: issue.Rule == PrintBoxRule.None ? null : issue));
        if (PdfXProfile is not null) issues.AddRange(PrintPreflight.Inspect(source, PdfXProfile, token).Select(message => new PrintFinding(null, message)));
        var analysis = new PdfAnalyzer().Analyze(source, token);
        foreach (var page in analysis.Pages)
        {
            token.ThrowIfCancellationRequested();
            int number = page.PageIndex + 1;
            if (page.AnalysisFailed || page.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error ||
                d.Code is AnalysisCodes.StreamNotDecodable or AnalysisCodes.ObjectFailed or AnalysisCodes.FormRecursionStopped))
                issues.Add(new(number, "há objetos cuja inspeção ficou incompleta."));
            double width = page.WidthPt * 25.4 / 72, height = page.HeightPt * 25.4 / 72;
            if (PageWidthMm > 0 && (Math.Abs(width - PageWidthMm) > PageToleranceMm || Math.Abs(height - PageHeightMm) > PageToleranceMm))
                issues.Add(new(number, $"tamanho {width:0.##} × {height:0.##} mm, esperado {PageWidthMm:0.##} × {PageHeightMm:0.##} mm."));
            var fonts = new HashSet<string>(StringComparer.Ordinal);
            foreach (var text in page.TextObjects)
            {
                if (RequireEmbeddedFonts && text.Font?.IsEmbedded != true && fonts.Add(text.Font?.BaseFont ?? "?"))
                    issues.Add(new(number, $"fonte sem incorporação confirmada ({text.Font?.BaseFont ?? "desconhecida"}).", text.Id, text.SourceStreamId, text.BoundingBox));
                if (MinimumTextPt > 0 && text.FontSize < MinimumTextPt)
                    issues.Add(new(number, $"texto {text.Id} com {text.FontSize:0.##} pt, mínimo {MinimumTextPt:0.##} pt.", text.Id, text.SourceStreamId, text.BoundingBox));
            }
            if (MinimumImagePpi <= 0) continue;
            foreach (var image in page.ImageObjects)
            {
                if (image.EffectiveResolution is not { } resolution)
                {
                    issues.Add(new(number, $"não foi possível medir a resolução de {image.Id}.", image.Id, image.SourceStreamId, image.BoundingBox));
                    continue;
                }
                var ppi = Math.Min(resolution.Horizontal, resolution.Vertical);
                if (ppi + 0.0001 < MinimumImagePpi)
                    issues.Add(new(number, $"imagem {image.Id} com {ppi:0.#} ppi, mínimo {MinimumImagePpi:0.#} ppi.", image.Id, image.SourceStreamId, image.BoundingBox));
            }
        }
        return issues;
    }
}
