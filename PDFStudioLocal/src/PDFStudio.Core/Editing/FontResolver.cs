using System.Text;
using PDFStudio.DocumentModel;
using SkiaSharp;

namespace PDFStudio.Core.Editing;

/// <summary>De onde veio a fonte escolhida para substituir a original.</summary>
public enum FontSubstitutionSource
{
    /// <summary>A própria família do PDF, instalada no sistema.</summary>
    OriginalInstalled = 1,

    /// <summary>Outra família, mas com métricas medidas dentro da tolerância.</summary>
    MetricEquivalent = 2,

    /// <summary>Mesma classe tipográfica (serif/sans/mono) e largura parecida.</summary>
    CompatibleFamily = 3,

    /// <summary>Nada melhor encontrado; família genérica que cobre os glifos.</summary>
    GenericFallback = 4,
}

/// <summary>
/// Métricas <b>medidas</b> de uma fonte, normalizadas para corpo 1000.
/// </summary>
/// <remarks>
/// <b>Armadilha nº 4 da S14: o nome da fonte mente.</b>
/// <c>/BaseFont /ABCDEE+ArialMT</c> é Arial por convenção, mas o subset pode ter
/// sido reembutido com outro nome — e a "Arial" instalada hoje não é
/// necessariamente a Arial que gerou o PDF. Por isso a comparação é por
/// <b>métrica medida</b> (avanço do 'n', do 'o', altura-x e altura de
/// maiúscula), nunca pelo nome.
/// </remarks>
public sealed record FontMetrics(
    double AdvanceOfN,
    double AdvanceOfO,
    double XHeight,
    double CapHeight,
    double Ascent,
    double Descent)
{
    /// <summary>
    /// Distância relativa (0 = idêntica) até outra métrica.
    /// </summary>
    public double DistanceTo(FontMetrics other)
    {
        static double Rel(double a, double b) =>
            (a <= 0 && b <= 0) ? 0 : Math.Abs(a - b) / Math.Max(Math.Abs(a), Math.Abs(b));

        return Math.Max(
            Math.Max(Rel(AdvanceOfN, other.AdvanceOfN), Rel(AdvanceOfO, other.AdvanceOfO)),
            Math.Max(Rel(XHeight, other.XHeight), Rel(CapHeight, other.CapHeight)));
    }
}

/// <summary>
/// O registro de uma substituição de fonte, reprodutível.
/// </summary>
/// <remarks>
/// <b>Armadilha nº 12.</b> Sem registrar <b>como</b> a escolha foi feita
/// (métricas e motivo), reabrir o documento e editar de novo pode escolher
/// outra fonte — e o resultado muda entre sessões. Tudo o que decidiu a escolha
/// está aqui.
/// </remarks>
/// <param name="OriginalFamily">Família pedida pelo PDF.</param>
/// <param name="UsedFamily">Família que será usada.</param>
/// <param name="Source">De onde a escolha veio.</param>
/// <param name="Reason">Motivo legível da escolha.</param>
/// <param name="OriginalMetrics">Métricas da original (nulas se não instalada).</param>
/// <param name="UsedMetrics">Métricas da escolhida.</param>
/// <param name="MetricDistance">Distância relativa entre as duas (0 = iguais).</param>
/// <param name="IsMetricCompatible">Dentro da tolerância — pode substituir sem refluir a linha.</param>
/// <param name="EmbeddingAllowed">A licença da fonte permite embutir.</param>
/// <param name="EmbeddingBlockReason">Por que não pode embutir (quando não pode).</param>
/// <param name="FontFilePath">
/// Arquivo da fonte escolhida, quando localizado. É o que a embutida (S14) vai
/// gravar como <c>/FontFile2</c>; sem ele não há o que embutir, e o plano
/// recusa em vez de prometer um caractere que não vai aparecer.
/// </param>
public sealed record FontSubstitution(
    string OriginalFamily,
    string UsedFamily,
    FontSubstitutionSource Source,
    string Reason,
    FontMetrics? OriginalMetrics,
    FontMetrics UsedMetrics,
    double MetricDistance,
    bool IsMetricCompatible,
    bool EmbeddingAllowed,
    string? EmbeddingBlockReason,
    string? FontFilePath = null);

/// <summary>
/// Escolhe a fonte que cobre os caracteres que o subset do PDF não tem.
/// </summary>
public interface IFontResolver
{
    /// <summary>
    /// Resolve uma substituta para <paramref name="original"/> que tenha glifo
    /// para <b>todos</b> os caracteres de <paramref name="neededText"/>.
    /// </summary>
    /// <returns>
    /// A melhor candidata, ou <c>null</c> quando nenhuma fonte cobre os glifos —
    /// caso em que o chamador <b>recusa</b> (nunca digita com glifo faltando).
    /// </returns>
    FontSubstitution? Resolve(FontInfo? original, string neededText);
}

/// <summary>
/// Resolvedor padrão: tenta a família original, depois equivalentes métricos,
/// depois a mesma classe tipográfica e por fim um fallback genérico.
/// </summary>
/// <remarks>
/// <para>
/// <b>Cobertura por GID, não por caractere (armadilha nº 5).</b> O .NET trabalha
/// em UTF-16 e a fonte em GID via cmap: 'ç' pode ser <c>U+00E7</c>
/// (precomposto) ou 'c' + cedilha (composto). O texto é normalizado para
/// <b>NFC</b> antes de procurar, e a cobertura é verificada por GID — GID 0 é
/// <c>.notdef</c>, o quadrado vazio que o usuário só descobre depois de salvar.
/// </para>
/// <para>
/// <b>Candidatas.</b> A lista é deliberadamente <b>curada</b>, não "todas as
/// fontes instaladas": varrer centenas de famílias exigiria criar centenas de
/// typefaces por edição. Estão aqui as famílias presentes em praticamente todo
/// Windows e as genéricas de cobertura ampla. É uma limitação registrada.
/// </para>
/// </remarks>
public sealed class FontResolver : IFontResolver
{
    /// <summary>
    /// Tolerância para considerar duas fontes metricamente equivalentes (2%).
    /// </summary>
    /// <remarks>
    /// <b>Armadilha nº 1.</b> Trocar a fonte muda a largura do glifo, e isso
    /// reflui o resto da linha: se a candidata não tiver as mesmas larguras,
    /// todas as posições seguintes ficam erradas. Dentro desta tolerância a
    /// substituição é segura; fora dela, a edição tem de ser recusada ou as
    /// posições recalculadas.
    /// </remarks>
    public const double MetricTolerance = 0.02;

    /// <summary>Corpo usado na medição (1000 = 1 em), igual ao do PDF.</summary>
    private const float MeasureEm = 1000f;

    /// <summary>
    /// Famílias candidatas, em ordem de preferência. As três primeiras da cauda
    /// são cobertura genérica ampla.
    /// </summary>
    private static readonly string[] CandidateFamilies =
    [
        "Arial", "Times New Roman", "Courier New", "Calibri", "Cambria",
        "Consolas", "Verdana", "Tahoma", "Georgia", "Helvetica",
        "DejaVu Sans", "DejaVu Serif", "DejaVu Sans Mono",
    ];

    private readonly IFontFileLocator _locator;

    public FontResolver(IFontFileLocator? locator = null)
    {
        _locator = locator ?? new WindowsFontFileLocator();
    }

    public FontSubstitution? Resolve(FontInfo? original, string neededText)
    {
        if (string.IsNullOrEmpty(neededText))
        {
            return null;
        }

        // Armadilha 5: comparar por glifo, com o texto normalizado para NFC.
        var normalized = neededText.Normalize(NormalizationForm.FormC);
        var needed = normalized.EnumerateRunes().Where(rune => !Rune.IsWhiteSpace(rune)).Distinct().ToArray();
        if (needed.Length == 0)
        {
            return null;
        }

        var originalFamily = TextEngine.FamilyFromBaseFont(original?.BaseFont);
        var weight = original?.Weight ?? 400;
        var italic = original?.IsItalic == true;
        using var style = new SKFontStyle(weight, 5, italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
        using var originalTypeface = Installed(originalFamily, style);
        var originalMetrics = originalTypeface is null ? null : Measure(originalTypeface);

        FontSubstitution? best = null;

        foreach (var family in CandidatesFor(originalFamily, needed).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var path = _locator.Locate(family, weight, italic);
            if (!HasTrueTypeOutlines(path)) continue;
            using var typeface = path is null ? Installed(family, style) : SKTypeface.FromFile(path);
            if (typeface is null || !HasAllGlyphs(typeface, needed)) continue;

            var metrics = Measure(typeface);
            var distance = originalMetrics is null ? 0.0 : originalMetrics.DistanceTo(metrics);

            var substitution = Build(
                originalFamily, family, metrics, originalMetrics, distance, path);

            // Prefere a de menor distância métrica; em empate, a que aparece
            // primeiro na lista de candidatas (ordem estável = reprodutível).
            if (substitution.EmbeddingAllowed && substitution.Source == FontSubstitutionSource.OriginalInstalled &&
                distance <= 0.000001) return substitution;
            if (best is null || substitution.EmbeddingAllowed && !best.EmbeddingAllowed ||
                substitution.EmbeddingAllowed == best.EmbeddingAllowed && substitution.MetricDistance < best.MetricDistance)
            {
                best = substitution;
            }
        }

        return best;
    }

    /// <summary>
    /// A família original primeiro (se instalada), depois as candidatas fixas —
    /// ordem estável para a escolha ser reprodutível.
    /// </summary>
    private static IEnumerable<string> CandidatesFor(string originalFamily, Rune[] needed)
    {
        if (!string.IsNullOrEmpty(originalFamily))
        {
            yield return originalFamily;
        }

        foreach (var family in CandidateFamilies) yield return family;
        foreach (var rune in needed.Where(r => r.Value > 255))
        {
            using var matching = SKFontManager.Default.MatchCharacter(rune.Value);
            if (matching is not null) yield return matching.FamilyName;
        }
    }

    private static FontSubstitution Build(
        string originalFamily,
        string usedFamily,
        FontMetrics usedMetrics,
        FontMetrics? originalMetrics,
        double distance,
        string? fontFilePath)
    {
        var sameFamily = string.Equals(originalFamily, usedFamily, StringComparison.OrdinalIgnoreCase);

        // Armadilha nº 1, o lado que engana: com a familia original ausente do
        // sistema nao existe termo de comparacao, e o codigo antigo tratava isso
        // como distancia ZERO — ou seja, afirmava "metricas compativeis" sem ter
        // medido nada. Distancia desconhecida nao e distancia pequena: sem a
        // original instalada a substituicao PODE refluir a linha, e quem decide
        // gravar tem de saber disso.
        var measurable = originalMetrics is not null;
        var compatible = measurable && distance <= MetricTolerance;

        FontSubstitutionSource source;
        string reason;

        if (sameFamily)
        {
            source = FontSubstitutionSource.OriginalInstalled;
            reason = $"a propria familia do PDF ('{usedFamily}') esta instalada e cobre os glifos";
        }
        else if (!measurable)
        {
            source = FontSubstitutionSource.CompatibleFamily;
            reason = $"a familia original ('{originalFamily}') nao esta instalada: " +
                     "a distancia metrica nao pode ser medida, entao a substituicao pode refluir a linha";
        }
        else if (compatible)
        {
            source = FontSubstitutionSource.MetricEquivalent;
            reason = $"metricas compativeis (distancia {distance * 100:0.##}% <= " +
                     $"{MetricTolerance * 100:0.#}%): nao reflui o resto da linha";
        }
        else
        {
            source = FontSubstitutionSource.CompatibleFamily;
            reason = $"mesma classe tipografica, mas metricas divergem " +
                     $"({distance * 100:0.##}%): substituir reflui a linha";
        }

        var verdict = FontEmbeddingPolicy.Evaluate(fontFilePath);

        return new FontSubstitution(
            OriginalFamily: originalFamily,
            UsedFamily: usedFamily,
            Source: source,
            Reason: reason,
            OriginalMetrics: originalMetrics,
            UsedMetrics: usedMetrics,
            MetricDistance: distance,
            IsMetricCompatible: compatible,
            EmbeddingAllowed: verdict.Allowed,
            EmbeddingBlockReason: verdict.Reason,
            FontFilePath: fontFilePath);
    }

    /// <summary>Typeface instalada com esse nome, ou nula.</summary>
    private static SKTypeface? Installed(string family, SKFontStyle style)
    {
        if (string.IsNullOrWhiteSpace(family) || !TextEngine.IsFamilyInstalled(family))
        {
            return null;
        }

        return SKTypeface.FromFamilyName(family, style);
    }

    /// <summary>
    /// Verdadeiro quando o arquivo da fonte e um sfnt com contornos TrueType.
    /// </summary>
    /// <remarks>
    /// Le so os quatro primeiros bytes. <c>OTTO</c> (contornos CFF) e
    /// <c>ttcf</c> (colecao) nao podem virar <c>/FontFile2</c> — embutir assim
    /// produz um PDF que os leitores abrem e desenham errado. Caminho nulo
    /// devolve <c>true</c>: "nao ha arquivo" e uma decisao da politica de
    /// licenca, nao do formato, e misturar as duas esconderia o motivo real.
    /// </remarks>
    internal static bool HasTrueTypeOutlines(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return true;
        }

        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[4];
            if (stream.Read(header) < 4)
            {
                return false;
            }

            var tag = (uint)((header[0] << 24) | (header[1] << 16) | (header[2] << 8) | header[3]);
            return tag is 0x00010000 or 0x74727565;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Verdadeiro quando a fonte tem glifo (GID != 0) para todos os caracteres.
    /// </summary>
    /// <remarks>
    /// GID 0 é <c>.notdef</c> — o quadrado vazio. É exatamente o que a
    /// armadilha nº 10 manda evitar: nunca digitar com glifo faltando.
    /// </remarks>
    internal static bool HasAllGlyphs(SKTypeface typeface, Rune[] needed)
    {
        // SKTypeface.GetGlyph esta obsoleto no SkiaSharp 4: a API viva e a do
        // SKFont. ContainsGlyph ja devolve "tem glifo != .notdef", que e
        // exatamente o que a armadilha nº 10 exige verificar.
        using var font = new SKFont(typeface, MeasureEm)
        {
            Hinting = SKFontHinting.None,
            Subpixel = true,
            LinearMetrics = true,
        };

        foreach (var c in needed)
        {
            if (!font.ContainsGlyph(c.Value))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Métricas medidas da typeface, em corpo 1000.</summary>
    internal static FontMetrics Measure(SKTypeface typeface)
    {
        using var font = new SKFont(typeface, MeasureEm)
        {
            Hinting = SKFontHinting.None,
            Subpixel = true,
            LinearMetrics = true,
        };

        font.GetFontMetrics(out var m);

        return new FontMetrics(
            AdvanceOfN: font.MeasureText("n"),
            AdvanceOfO: font.MeasureText("o"),
            // O Skia reporta algumas métricas com sinal; o que importa é a
            // magnitude na comparação.
            XHeight: Math.Abs(m.XHeight),
            CapHeight: Math.Abs(m.CapHeight),
            Ascent: m.Ascent,
            Descent: m.Descent);
    }
}
