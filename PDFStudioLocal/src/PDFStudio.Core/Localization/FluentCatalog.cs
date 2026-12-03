using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace PDFStudio.Core.Localization;

/// <summary>
/// Parser e repositório leve de catálogos Fluent (.ftl) para localização da interface.
/// Suporta comentários (#), mensagens (id = valor), continuações indentadas, atributos (id.attr = valor),
/// termos (-termo = valor), referências de termos ({-termo}) e variáveis ({$nome}).
/// </summary>
public sealed partial class FluentCatalog
{
    private readonly Dictionary<string, string> _messages;
    private readonly Dictionary<string, string> _terms;

    public string Locale { get; }

    public IReadOnlyDictionary<string, string> Messages => _messages;
    public IReadOnlyDictionary<string, string> Terms => _terms;

    private FluentCatalog(
        string locale,
        Dictionary<string, string> messages,
        Dictionary<string, string> terms)
    {
        Locale = locale;
        _messages = messages;
        _terms = terms;
    }

    public static FluentCatalog Parse(string locale, string ftlSource)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(locale);
        ArgumentNullException.ThrowIfNull(ftlSource);

        var messages = new Dictionary<string, string>(StringComparer.Ordinal);
        var terms = new Dictionary<string, string>(StringComparer.Ordinal);

        var lines = ftlSource.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        string? currentId = null;
        string? activeAttrKey = null;
        bool currentIsTerm = false;
        var currentValue = new StringBuilder();

        void FlushCurrent()
        {
            if (currentId is null) return;
            var key = activeAttrKey is null ? currentId : $"{currentId}.{activeAttrKey}";
            var value = currentValue.ToString().TrimEnd();
            if (currentIsTerm)
                terms[key] = value;
            else
                messages[key] = value;
            currentValue.Clear();
        }

        foreach (var rawLine in lines)
        {
            var line = rawLine;
            if (string.IsNullOrWhiteSpace(line))
            {
                if (currentId is not null && currentValue.Length > 0)
                    currentValue.Append('\n');
                continue;
            }

            if (line.TrimStart().StartsWith('#'))
                continue;

            bool indented = char.IsWhiteSpace(line[0]);
            if (indented && currentId is not null)
            {
                var trimmed = line.TrimStart();
                if (trimmed.StartsWith('.'))
                {
                    var eqIdx = trimmed.IndexOf('=');
                    if (eqIdx > 1)
                    {
                        FlushCurrent();
                        activeAttrKey = trimmed[1..eqIdx].Trim();
                        currentValue.Append(trimmed[(eqIdx + 1)..].TrimStart());
                        continue;
                    }
                }

                if (currentValue.Length > 0)
                    currentValue.Append(' ');
                currentValue.Append(trimmed.TrimEnd());
                continue;
            }

            FlushCurrent();
            activeAttrKey = null;

            var equalsIndex = line.IndexOf('=');
            if (equalsIndex <= 0)
            {
                currentId = null;
                continue;
            }

            var id = line[..equalsIndex].Trim();
            if (id.StartsWith('-'))
            {
                currentIsTerm = true;
                currentId = id[1..];
            }
            else
            {
                currentIsTerm = false;
                currentId = id;
            }

            currentValue.Append(line[(equalsIndex + 1)..].TrimStart());
        }

        FlushCurrent();
        return new FluentCatalog(locale.Trim(), messages, terms);
    }

    public FluentCatalog MergeOverlay(FluentCatalog overlay)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        var mergedMessages = new Dictionary<string, string>(_messages, StringComparer.Ordinal);
        foreach (var pair in overlay._messages)
            mergedMessages[pair.Key] = pair.Value;

        var mergedTerms = new Dictionary<string, string>(_terms, StringComparer.Ordinal);
        foreach (var pair in overlay._terms)
            mergedTerms[pair.Key] = pair.Value;

        return new FluentCatalog(Locale, mergedMessages, mergedTerms);
    }

    public bool TryFormat(
        string key,
        IReadOnlyDictionary<string, object?>? args,
        out string formatted)
    {
        if (!_messages.TryGetValue(key, out var pattern))
        {
            formatted = "";
            return false;
        }

        formatted = FormatPattern(pattern, args);
        return true;
    }

    internal string FormatPattern(string pattern, IReadOnlyDictionary<string, object?>? args)
    {
        return PlaceableRegex().Replace(pattern, match =>
        {
            var token = match.Groups["expr"].Value.Trim();
            if (token.StartsWith('-'))
            {
                var termKey = token[1..];
                return _terms.TryGetValue(termKey, out var termValue) ? termValue : match.Value;
            }

            if (token.StartsWith('$'))
            {
                var varName = token[1..];
                if (args is not null && args.TryGetValue(varName, out var argValue))
                    return argValue?.ToString() ?? "";
                return match.Value;
            }

            return match.Value;
        });
    }

    [GeneratedRegex(@"\{\s*(?<expr>[^\}]+?)\s*\}")]
    private static partial Regex PlaceableRegex();
}

/// <summary>
/// Gerenciador global de localização Fluent (.ftl) e detecção de direção RTL.
/// </summary>
public sealed class LocalizationCatalog
{
    private static readonly ConcurrentDictionary<string, FluentCatalog> BuiltInCatalogs = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, FluentCatalog> OverlayCatalogs = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> RtlPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "ar", "he", "iw", "fa", "ur", "ps", "sd", "ug", "yi", "dv"
    };

    private static string _currentLocale = "pt-BR";

    static LocalizationCatalog()
    {
        RegisterBuiltIn("pt-BR", BuiltInPtBr);
        RegisterBuiltIn("en-US", BuiltInEnUs);
        RegisterBuiltIn("es-ES", BuiltInEsEs);
        RegisterBuiltIn("ar", BuiltInAr);
        RegisterBuiltIn("he", BuiltInHe);
    }

    public static LocalizationCatalog Default { get; } = new();

    public static event EventHandler<string>? LocaleChanged;

    public static string CurrentLocale
    {
        get => _currentLocale;
        private set => _currentLocale = value;
    }

    public static void SetLocale(string locale)
    {
        var normalized = string.IsNullOrWhiteSpace(locale) ? "pt-BR" : locale.Trim();
        if (string.Equals(_currentLocale, normalized, StringComparison.OrdinalIgnoreCase))
            return;
        CurrentLocale = normalized;
        LocaleChanged?.Invoke(null, normalized);
    }

    public static bool IsRightToLeftLocale(string? locale)
    {
        if (string.IsNullOrWhiteSpace(locale)) return false;
        var normalized = locale.Trim();
        var dash = normalized.IndexOf('-');
        var primary = dash > 0 ? normalized[..dash] : normalized;
        return RtlPrefixes.Contains(primary);
    }

    public static void RegisterBuiltIn(string locale, string ftlSource)
    {
        BuiltInCatalogs[locale.Trim()] = FluentCatalog.Parse(locale, ftlSource);
    }

    public static int LoadOverlayDirectory(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
            return 0;

        int loaded = 0;
        foreach (var file in Directory.EnumerateFiles(directoryPath, "*.ftl", SearchOption.TopDirectoryOnly))
        {
            var locale = Path.GetFileNameWithoutExtension(file);
            if (string.IsNullOrWhiteSpace(locale)) continue;
            var source = File.ReadAllText(file, Encoding.UTF8);
            var parsed = FluentCatalog.Parse(locale, source);
            OverlayCatalogs[locale] = BuiltInCatalogs.TryGetValue(locale, out var baseCat)
                ? baseCat.MergeOverlay(parsed)
                : parsed;
            loaded++;
        }

        return loaded;
    }

    public static IReadOnlyList<string> AvailableLocales =>
        BuiltInCatalogs.Keys
            .Concat(OverlayCatalogs.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public static string GetString(
        string? locale,
        string key,
        IReadOnlyDictionary<string, object?>? args = null)
    {
        if (string.IsNullOrWhiteSpace(key)) return "";
        var effectiveLocale = string.IsNullOrWhiteSpace(locale) ? _currentLocale : locale.Trim();

        foreach (var candidate in FallbackChain(effectiveLocale))
        {
            if (OverlayCatalogs.TryGetValue(candidate, out var overlay) && overlay.TryFormat(key, args, out var overlayText))
                return overlayText;
            if (BuiltInCatalogs.TryGetValue(candidate, out var builtIn) && builtIn.TryFormat(key, args, out var builtInText))
                return builtInText;
        }

        return key;
    }

    public static string GetCurrentString(string key, IReadOnlyDictionary<string, object?>? args = null) =>
        GetString(_currentLocale, key, args);

    private static IEnumerable<string> FallbackChain(string locale)
    {
        yield return locale;
        var dash = locale.IndexOf('-');
        if (dash > 0)
        {
            var prefix = locale[..dash];
            yield return prefix;
            foreach (var known in BuiltInCatalogs.Keys)
            {
                if (known.StartsWith(prefix + "-", StringComparison.OrdinalIgnoreCase))
                    yield return known;
            }
        }
        if (!string.Equals(locale, "pt-BR", StringComparison.OrdinalIgnoreCase))
            yield return "pt-BR";
    }

    private const string BuiltInPtBr = """
        ### Catálogo Fluent padrão em Português (Brasil)
        -brand-name = PDF Studio Local
        app-title = { -brand-name }
        menu-file = Arquivo
        menu-edit = Editar
        menu-view = Exibir
        menu-tools = Ferramentas
        menu-help = Ajuda
        status-ready = Pronto
        status-pages = { $count } página(s)
        prefs-title = Preferências do PDF Studio Local
        prefs-schema-tab = Esquema
        custom-commands-title = Comandos personalizados e conjuntos de ferramentas
        embedded-index-title = Índice de pesquisa incorporado
        """;

    private const string BuiltInEnUs = """
        ### English (United States) Fluent catalog
        -brand-name = PDF Studio Local
        app-title = { -brand-name }
        menu-file = File
        menu-edit = Edit
        menu-view = View
        menu-tools = Tools
        menu-help = Help
        status-ready = Ready
        status-pages = { $count } page(s)
        prefs-title = PDF Studio Local Preferences
        prefs-schema-tab = Schema
        custom-commands-title = Custom Commands & Tool Sets
        embedded-index-title = Embedded Search Index
        """;

    private const string BuiltInEsEs = """
        ### Catálogo Fluent en Español
        -brand-name = PDF Studio Local
        app-title = { -brand-name }
        menu-file = Archivo
        menu-edit = Editar
        menu-view = Ver
        menu-tools = Herramientas
        menu-help = Ayuda
        status-ready = Listo
        status-pages = { $count } página(s)
        prefs-title = Preferencias de PDF Studio Local
        prefs-schema-tab = Esquema
        custom-commands-title = Comandos personalizados y conjuntos de herramientas
        embedded-index-title = Índice de búsqueda incrustado
        """;

    private const string BuiltInAr = """
        ### Arabic (RTL) Fluent catalog
        -brand-name = PDF Studio Local
        app-title = { -brand-name }
        menu-file = ملف
        menu-edit = تحرير
        menu-view = عرض
        menu-tools = أدوات
        menu-help = مساعدة
        status-ready = جاهز
        status-pages = { $count } صفحة
        prefs-title = تفضيلات PDF Studio Local
        prefs-schema-tab = مخطط التفضيلات
        custom-commands-title = الأوامر المخصصة ومجموعات الأدوات
        embedded-index-title = فهرس البحث المضمن
        """;

    private const string BuiltInHe = """
        ### Hebrew (RTL) Fluent catalog
        -brand-name = PDF Studio Local
        app-title = { -brand-name }
        menu-file = קובץ
        menu-edit = עריכה
        menu-view = תצוגה
        menu-tools = כלים
        menu-help = עזרה
        status-ready = מוכן
        status-pages = { $count } עמודים
        prefs-title = העדפות PDF Studio Local
        prefs-schema-tab = סכימת העדפות
        custom-commands-title = פקודות מותאמות אישית וערכות כלים
        embedded-index-title = אינדקס חיפוש מוטמע
        """;
}
