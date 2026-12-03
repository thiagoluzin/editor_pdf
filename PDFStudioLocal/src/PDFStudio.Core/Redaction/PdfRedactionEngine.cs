using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Redaction;

public enum RedactionPreset
{
    Custom = 0,
    Cpf = 1,
    Cnpj = 2,
    Email = 3,
    PhoneBr = 4,
    AllSensitiveBrazil = 5,
}

public sealed record RedactionMatch(
    PageModel Page,
    TextObject TargetObject,
    string MatchedValue,
    string SanitizedText,
    ModelBounds BlackoutBounds)
{
    public IReadOnlyList<string> Terms { get; init; } = [MatchedValue];
}

/// <summary>
/// Motor de Redação Real (Fase 6): detecta padrões sensíveis (CPF, CNPJ, e-mail, telefone ou regex/termo),
/// sanitiza o texto subjacente no content stream e insere tarja preta opaca irreversível ao salvar.
/// </summary>
public static partial class PdfRedactionEngine
{
    [GeneratedRegex(@"\b\d{3}\.?\d{3}\.?\d{3}-?\d{2}\b", RegexOptions.Compiled)]
    private static partial Regex CpfRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9]{2}\.?[A-Za-z0-9]{3}\.?[A-Za-z0-9]{3}/?[A-Za-z0-9]{4}-?[0-9]{2}\b", RegexOptions.Compiled)]
    private static partial Regex CnpjRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}\b", RegexOptions.Compiled)]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"(?:\+55\s?)?(?:\(?\d{2}\)?\s?)?\d{4,5}-?\d{4}\b", RegexOptions.Compiled)]
    private static partial Regex PhoneBrRegex();

    public static bool ContainsSensitivePattern(string text) =>
        CpfRegex().IsMatch(text) || CnpjRegex().IsMatch(text) || EmailRegex().IsMatch(text) || PhoneBrRegex().IsMatch(text);

    public static IReadOnlyList<RedactionMatch> FindCandidates(
        IReadOnlyList<PageModel> pages,
        RedactionPreset preset,
        string? customTerm = null,
        bool isRegex = false)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var regexes = ResolvePatterns(preset, customTerm, isRegex);
        if (regexes.Count == 0)
        {
            return [];
        }

        var results = new List<RedactionMatch>();
        foreach (var page in pages)
        {
            foreach (var obj in page.TextObjects.Concat(page.InsertedTextObjects))
            {
                if (obj.IsDeleted || obj.IsInvisible || string.IsNullOrWhiteSpace(obj.CurrentText))
                {
                    continue;
                }

                var original = obj.CurrentText;
                var updated = original;
                var matchedSamples = new List<string>();
                ModelBounds? firstSubBox = null;

                foreach (var rx in regexes)
                {
                    var matches = rx.Matches(updated);
                    if (matches.Count == 0)
                    {
                        continue;
                    }

                    foreach (Match m in matches)
                    {
                        matchedSamples.Add(m.Value);
                        firstSubBox ??= EstimateMatchBounds(obj.BoundingBox, updated.Length, m.Index, m.Length);
                    }

                    updated = rx.Replace(updated, string.Empty);
                }

                if (matchedSamples.Count > 0)
                {
                    var sanitized = string.IsNullOrWhiteSpace(updated) ? string.Empty : updated.TrimEnd();
                    var blackout = string.IsNullOrEmpty(sanitized)
                        ? obj.BoundingBox
                        : firstSubBox ?? obj.BoundingBox;

                    results.Add(new RedactionMatch(
                        page,
                        obj,
                        string.Join(", ", matchedSamples),
                        sanitized,
                        blackout) { Terms = matchedSamples });
                }
            }
        }

        return results;
    }

    public static IReadOnlyList<Regex> ResolvePatterns(RedactionPreset preset, string? customTerm, bool isRegex, bool matchCase = false)
    {
        switch (preset)
        {
            case RedactionPreset.Cpf:
                return [CpfRegex()];
            case RedactionPreset.Cnpj:
                return [CnpjRegex()];
            case RedactionPreset.Email:
                return [EmailRegex()];
            case RedactionPreset.PhoneBr:
                return [PhoneBrRegex()];
            case RedactionPreset.AllSensitiveBrazil:
                return [CpfRegex(), CnpjRegex(), EmailRegex(), PhoneBrRegex()];
            default:
                if (string.IsNullOrWhiteSpace(customTerm))
                {
                    return [];
                }
                var pattern = isRegex ? customTerm : Regex.Escape(customTerm);
                return [new Regex(pattern, RegexOptions.CultureInvariant | (matchCase ? RegexOptions.None : RegexOptions.IgnoreCase),
                    TimeSpan.FromSeconds(1))];
        }
    }

    private static ModelBounds EstimateMatchBounds(ModelBounds full, int totalLen, int matchIndex, int matchLength)
    {
        if (totalLen <= 0 || matchLength >= totalLen)
        {
            return full;
        }

        var startRatio = Math.Clamp((double)matchIndex / totalLen, 0, 1);
        var left = full.Left + full.Width * startRatio;
        var width = full.Width * matchLength / totalLen;
        return new ModelBounds(
            left,
            full.Bottom,
            Math.Min(Math.Max(12, width), Math.Max(0, full.Right - left)),
            full.Height);
    }
}

/// <summary>
/// Comando desfazível na sessão para aplicar Redação Real (sanitiza texto + adiciona tarja preta opaca).
/// </summary>
public sealed class ApplyRedactionCommand : ICommand
{
    private readonly List<(PageModel Page, TextObject Obj, string OldText, string NewText, PdfAnnotationItem Blackout)> _entries;
    private readonly DateTimeOffset _timestamp = DateTimeOffset.UtcNow;

    public ApplyRedactionCommand(IReadOnlyList<RedactionMatch> matches)
    {
        ArgumentNullException.ThrowIfNull(matches);
        _entries = matches.Select(m => (
            m.Page,
            m.TargetObject,
            m.TargetObject.CurrentText,
            m.SanitizedText,
            new PdfAnnotationItem
            {
                PageIndex = m.Page.PageIndex,
                Kind = PdfAnnotationKind.Redaction,
                Bounds = m.BlackoutBounds,
                Color = ModelColor.Black,
                Opacity = 1.0,
                Text = "REDIGIDO",
                RedactedTerms = m.Terms,
            })).ToList();
    }

    public string Description => $"Redigir {_entries.Count} ocorrência(s) sensível(is)";

    public void Execute()
    {
        foreach (var (page, obj, _, newText, blackout) in _entries)
        {
            obj.CurrentText = newText;
            if (!page.Annotations.Contains(blackout))
            {
                page.Annotations.Add(blackout);
            }
        }
    }

    public void Undo()
    {
        for (var i = _entries.Count - 1; i >= 0; i--)
        {
            var (page, obj, oldText, _, blackout) = _entries[i];
            obj.CurrentText = oldText;
            page.Annotations.Remove(blackout);
        }
    }

    public bool TryCoalesce(ICommand previous) => false;

    public CommandRecord Serialize() => new(
        CommandRecordConstants.CurrentVersion,
        _timestamp.ToString("o", CultureInfo.InvariantCulture),
        typeof(ApplyRedactionCommand).FullName!,
        $"redact:{_entries.Count}",
        JsonSerializer.Serialize(new { Count = _entries.Count }, CommandJson.Options));
}
