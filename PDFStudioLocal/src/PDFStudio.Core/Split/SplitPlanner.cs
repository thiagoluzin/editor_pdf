using System.Globalization;

namespace PDFStudio.Core.Split;

/// <summary>Como o documento é dividido.</summary>
public enum SplitMode
{
    /// <summary>Uma faixa digitada pelo usuário vira um arquivo (<c>1-10, 15, 32-74</c>).</summary>
    Range,

    /// <summary>Blocos de N páginas.</summary>
    FixedSize,

    /// <summary>Um arquivo por página.</summary>
    OnePerPage,

    /// <summary>Um arquivo por marcador (bookmark).</summary>
    Bookmark,
    FileSize,
}

/// <summary>Opções escolhidas na tela.</summary>
/// <param name="Mode">Modo da divisão.</param>
/// <param name="OutputDirectory">Diretório de destino.</param>
/// <param name="NamePattern">
/// Padrão do nome: <c>{n}</c> é o número da parte com zero-padding e
/// <c>{titulo}</c> é o título do marcador sanitizado.
/// </param>
/// <param name="RangeSpec">Faixas (modo <see cref="SplitMode.Range"/>).</param>
/// <param name="PagesPerFile">Páginas por arquivo (modo <see cref="SplitMode.FixedSize"/>).</param>
/// <param name="BookmarkLevel">
/// Nível do marcador que abre arquivo. <b>1</b> é o padrão e é decisão
/// explícita: marcador aninhado vira parte do arquivo do pai, não arquivo novo.
/// </param>
/// <param name="Overwrite">Permitir sobrescrever arquivo existente.</param>
/// <param name="SourceHasUnsavedEdits">
/// O documento aberto tem edições não salvas. O split lê o <b>arquivo em
/// disco</b>, então essas edições ficam de fora — e isso é avisado, não
/// escondido (armadilha nº 11 da S17).
/// </param>
public sealed record SplitOptions(
    SplitMode Mode,
    string OutputDirectory,
    string NamePattern = "documento_parte_{n}.pdf",
    string? RangeSpec = null,
    int PagesPerFile = 1,
    int BookmarkLevel = 1,
    bool Overwrite = false,
    bool SourceHasUnsavedEdits = false,
    long MaxBytes = 0);

/// <summary>Um arquivo do resultado.</summary>
public sealed record SplitPart(int Index, IReadOnlyList<int> PageNumbers, string FileName, string? Title)
{
    public int PageCount => PageNumbers.Count;

    public int FirstPage => PageNumbers.Count == 0 ? 0 : PageNumbers[0];

    public int LastPage => PageNumbers.Count == 0 ? 0 : PageNumbers[^1];
}

/// <summary>
/// O que vai ser gravado, antes de gravar.
/// </summary>
/// <remarks>
/// O plano é decidido <b>inteiro</b> antes do primeiro arquivo existir: é o que
/// permite detectar nome longo demais, colisão dentro da operação e
/// sobrescrita antes de tocar no disco (armadilhas 4, 7 e 8 da S17).
/// </remarks>
public sealed record SplitPlan(
    SplitMode Mode,
    SplitOptions Options,
    IReadOnlyList<SplitPart> Parts,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> ExistingPaths)
{
    public bool HasErrors => Errors.Count > 0;

    public int PartCount => Parts.Count;

    public int TotalPages => Parts.Sum(p => p.PageCount);

    /// <summary>Caminhos já ocupados: o chamador pergunta <b>uma vez</b> pelo conjunto.</summary>
    public bool NeedsOverwriteConfirmation => ExistingPaths.Count > 0;
}

/// <summary>
/// Decide a divisão. Não lê o disco além do necessário e não grava nada.
/// </summary>
public static class SplitPlanner
{
    /// <summary>
    /// Teto do Windows para um caminho. O valor útil é 259 porque o
    /// terminador nulo conta.
    /// </summary>
    public const int MaxPathLength = 259;

    /// <summary>Montagem de um plano a partir do documento.</summary>
    public static SplitPlan Plan(
        SplitOptions options,
        int pageCount,
        IReadOnlyList<PdfBookmark>? bookmarks = null,
        IReadOnlyList<long>? pageBytes = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();
        var warnings = new List<string>();

        if (pageCount <= 0)
        {
            errors.Add("o documento não tem páginas.");
            return new SplitPlan(options.Mode, options, [], errors, warnings, []);
        }

        if (string.IsNullOrWhiteSpace(options.OutputDirectory))
        {
            errors.Add("escolha o diretório de destino.");
            return new SplitPlan(options.Mode, options, [], errors, warnings, []);
        }

        if (options.SourceHasUnsavedEdits)
        {
            warnings.Add(
                "o documento tem edições não salvas: o split usa o arquivo em disco, que ainda não tem essas edições. Salve antes se quiser incluí-las.");
        }

        var parts = options.Mode switch
        {
            SplitMode.Range => PlanByRange(options, pageCount, errors),
            SplitMode.FixedSize => PlanByFixedSize(options, pageCount, errors),
            SplitMode.OnePerPage => PlanByFixedSize(options with { PagesPerFile = 1 }, pageCount, errors),
            SplitMode.Bookmark => PlanByBookmark(options, pageCount, bookmarks, errors, warnings),
            SplitMode.FileSize => PlanByFileSize(options, pageCount, pageBytes, errors),
            _ => [],
        };

        if (errors.Count > 0)
        {
            return new SplitPlan(options.Mode, options, [], errors, warnings, []);
        }

        var named = Name(options, parts, errors);
        if (errors.Count > 0)
        {
            return new SplitPlan(options.Mode, options, [], errors, warnings, []);
        }

        var existing = ExistingPaths(options, named);

        if (existing.Count > 0)
        {
            warnings.Add(options.Overwrite
                ? FormattableString.Invariant($"{existing.Count} arquivo(s) já existem e serão sobrescritos.")
                : FormattableString.Invariant($"{existing.Count} arquivo(s) já existem e não serão sobrescritos."));
        }

        return new SplitPlan(options.Mode, options, named, errors, warnings, existing);
    }

    private static List<SplitPart> PlanByFileSize(SplitOptions options, int count, IReadOnlyList<long>? bytes, List<string> errors)
    {
        if (options.MaxBytes <= 0) { errors.Add("Informe um limite de tamanho positivo em MB."); return []; }
        if (bytes?.Count != count) { errors.Add("Aguardando a medição das páginas."); return []; }
        var parts = new List<SplitPart>();
        int start = 0;
        long total = 0;
        for (int i = 0; i < count; i++)
        {
            if (bytes[i] > options.MaxBytes)
            {
                errors.Add($"A página {i + 1} sozinha ocupa {bytes[i]:N0} bytes. Aumente o limite ou comprima o PDF.");
                return [];
            }
            if (total > options.MaxBytes - bytes[i])
            {
                parts.Add(new(parts.Count + 1, Enumerable.Range(start + 1, i - start).ToArray(), "", null));
                start = i;
                total = 0;
            }
            total += bytes[i];
        }
        parts.Add(new(parts.Count + 1, Enumerable.Range(start + 1, count - start).ToArray(), "", null));
        return parts;
    }

    private static List<SplitPart> PlanByRange(
        SplitOptions options, int pageCount, List<string> errors)
    {
        var parsed = PageRangeParser.Parse(options.RangeSpec, pageCount);

        foreach (var error in parsed.Errors)
        {
            errors.Add(error.ToString());
        }

        if (parsed.HasErrors || parsed.Ranges.Count == 0)
        {
            return [];
        }

        var index = 0;
        return parsed.Ranges
            .Select(range => new SplitPart(++index, range.Pages, string.Empty, null))
            .ToList();
    }

    private static List<SplitPart> PlanByFixedSize(
        SplitOptions options, int pageCount, List<string> errors)
    {
        var size = options.PagesPerFile;
        if (size < 1)
        {
            errors.Add("o número de páginas por arquivo tem de ser pelo menos 1.");
            return [];
        }

        var parts = new List<SplitPart>();
        var index = 0;

        for (var start = 1; start <= pageCount; start += size)
        {
            var end = Math.Min(start + size - 1, pageCount);
            parts.Add(new SplitPart(
                ++index, Enumerable.Range(start, end - start + 1).ToList(), string.Empty, null));
        }

        return parts;
    }

    private static List<SplitPart> PlanByBookmark(
        SplitOptions options,
        int pageCount,
        IReadOnlyList<PdfBookmark>? bookmarks,
        List<string> errors,
        List<string> warnings)
    {
        var level = Math.Max(1, options.BookmarkLevel);

        if (bookmarks is null || bookmarks.Count == 0)
        {
            errors.Add("o documento não tem marcadores.");
            return [];
        }

        // Marcador sem destino não vira arquivo vazio: entra como aviso e sai
        // da contagem (armadilha nº 2 da S17).
        var unresolved = bookmarks.Count(b => !b.Resolves);
        if (unresolved > 0)
        {
            warnings.Add(FormattableString.Invariant(
                $"{unresolved} marcador(es) sem destino válido não abrem arquivo."));
        }

        var marks = bookmarks
            .Where(b => b.Resolves && b.Level <= level)
            .OrderBy(b => b.OneBasedPage!.Value)
            .ThenBy(b => b.Level)
            .ToList();

        if (marks.Count == 0)
        {
            errors.Add(FormattableString.Invariant(
                $"nenhum marcador de nível {level} aponta para uma página do documento."));
            return [];
        }

        var parts = new List<SplitPart>();
        var index = 0;

        for (var i = 0; i < marks.Count; i++)
        {
            // A primeira parte começa na página 1: as páginas anteriores ao
            // primeiro marcador entram nela, em vez de desaparecerem.
            var start = i == 0 ? 1 : marks[i].OneBasedPage!.Value;
            var end = i + 1 < marks.Count ? marks[i + 1].OneBasedPage!.Value - 1 : pageCount;

            if (end < start)
            {
                warnings.Add(FormattableString.Invariant(
                    $"os marcadores '{marks[i].Title}' e '{marks[i + 1].Title}' caem na mesma página {start}; o segundo não abre arquivo."));
                continue;
            }

            parts.Add(new SplitPart(
                ++index, Enumerable.Range(start, end - start + 1).ToList(), string.Empty, marks[i].Title));
        }

        return parts;
    }

    /// <summary>
    /// Aplica o padrão de nome, com zero-padding e deduplicação.
    /// </summary>
    /// <remarks>
    /// <b>Armadilha nº 10 da S17.</b> Sem zero-padding, <c>parte_2</c> vem
    /// depois de <c>parte_10</c> na ordem alfabética da pasta e o usuário
    /// perde a ordem das páginas. A largura é o número de dígitos do total
    /// (mínimo 2): 500 partes → <c>001</c>.
    /// </remarks>
    private static List<SplitPart> Name(
        SplitOptions options, List<SplitPart> parts, List<string> errors)
    {
        var width = Math.Max(2, parts.Count.ToString(CultureInfo.InvariantCulture).Length);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var named = new List<SplitPart>(parts.Count);

        foreach (var part in parts)
        {
            var number = part.Index.ToString("D" + width.ToString(CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture);

            string? title = null;
            var name = options.NamePattern.Replace("{n}", number, StringComparison.Ordinal)
                .Replace("{inicio}", part.PageNumbers[0].ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("{fim}", part.PageNumbers[^1].ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

            if (name.Contains("{titulo}", StringComparison.Ordinal))
            {
                title = FileNameSanitizer.Deduplicate(
                    FileNameSanitizer.Sanitize(part.Title), used);
                name = name.Replace("{titulo}", title, StringComparison.Ordinal);
            }

            if (!name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                name += ".pdf";
            }

            // Nome vazio ou só inválido: o padrão do usuário pode ser "{titulo}"
            // com título vazio. Cai no nome do número, nunca em arquivo sem nome.
            var sanitized = FileNameSanitizer.Sanitize(Path.GetFileNameWithoutExtension(name));
            if (sanitized.Length == 0 || string.Equals(sanitized, FileNameSanitizer.FallbackName, StringComparison.Ordinal))
            {
                name = "parte_" + number + ".pdf";
            }
            else
            {
                name = sanitized + ".pdf";
            }

            named.Add(part with { FileName = name, Title = title });
        }

        // Armadilha nº 7 (reforço): um padrão sem token de unicidade (nem {n}
        // nem {titulo} que diferencie) gera o mesmo nome para partes distintas.
        // Pegar aqui, não na gravação — na gravação o arquivo já foi parcialmente
        // escrito e o conjunto sai incompleto (armadilha 8).
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in named)
        {
            if (!usedNames.Add(part.FileName))
            {
                errors.Add(FormattableString.Invariant(
                    $"o padrão de nome gera nomes repetidos ('{part.FileName}'); inclua {{n}} ou {{titulo}}."));
                break;
            }
        }

        errors.AddRange(TooLongPaths(options, named));
        return named;
    }

    /// <summary>
    /// MAX_PATH: um caminho de 260 caracteres ou mais <b>não</b> é gravável.
    /// </summary>
    /// <remarks>
    /// <b>Armadilha nº 4 da S17.</b> 500 arquivos num diretório já longo
    /// estouram o limite e o sintoma é uma exceção no meio do lote — depois
    /// de metade dos arquivos escritos. Detectar no plano transforma isso em
    /// recusa antes do primeiro arquivo.
    /// </remarks>
    private static List<string> TooLongPaths(SplitOptions options, List<SplitPart> parts)
    {
        var tooLong = new List<string>();

        // Pior caso do diretório de estágio: o pipeline grava primeiro dentro de
        // outputDirectory/.pdfstudio-split-XXXXXXXX/ (prefixo fixo do
        // SplitPipeline), que acrescenta ~27 caracteres ao caminho. Se o caminho
        // de estágio estourar, a gravação falha no meio do lote — depois de
        // parte dos arquivos escritos (armadilha nº 4, reforço: validar o
        // estágio, não só o destino final).
        var stagingPrefix = SplitPipeline.StagingPrefix + "XXXXXXXX";

        foreach (var part in parts)
        {
            var staged = Path.Combine(options.OutputDirectory, stagingPrefix, part.FileName);
            if (staged.Length > MaxPathLength)
            {
                tooLong.Add(FormattableString.Invariant(
                    $"'{part.FileName}' passa do limite do Windows no diretório de estágio ({staged.Length} de {MaxPathLength} caracteres). Escolha um diretório mais curto."));
                continue;
            }

            var full = Path.Combine(options.OutputDirectory, part.FileName);
            if (full.Length > MaxPathLength)
            {
                tooLong.Add(FormattableString.Invariant(
                    $"'{part.FileName}' passa do limite do Windows ({full.Length} de {MaxPathLength} caracteres). Escolha um diretório mais curto."));
            }
        }

        return tooLong;
    }

    private static List<string> ExistingPaths(SplitOptions options, List<SplitPart> parts)
    {
        var existing = new List<string>();
        if (!Directory.Exists(options.OutputDirectory))
        {
            return existing;
        }

        foreach (var part in parts)
        {
            var full = Path.Combine(options.OutputDirectory, part.FileName);
            if (File.Exists(full))
            {
                existing.Add(full);
            }
        }

        return existing;
    }
}
