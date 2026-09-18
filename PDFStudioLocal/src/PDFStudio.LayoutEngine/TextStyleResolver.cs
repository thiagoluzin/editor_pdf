using PDFStudio.DocumentModel;

namespace PDFStudio.Layout;

/// <summary>
/// Traduz a identidade tipografica do PDF para o vocabulario do Word.
/// </summary>
/// <remarks>
/// <para>
/// <b>O nome do PDF nao e o nome que o Word entende.</b> O que chega aqui e
/// <c>/BaseFont</c>: <c>BCDEEE+Arial-BoldMT</c>, <c>BCDGEE+TimesNewRomanPSMT</c>,
/// <c>Aptos Narrow</c>, <c>Helvetica</c>. O Word procura "Arial", "Times New
/// Roman", "Aptos Narrow". Sem esta traducao o DOCX sai com familias
/// desconhecidas e o usuario ve a fonte de fallback do Word em tudo.
/// </para>
/// <para>
/// <b>Prefixo de subset nao e nome.</b> <c>BCDEEE+</c> e o que o produtor
/// escreveu para dizer "so os glifos usados estao aqui"; ele muda a cada
/// arquivo e nao tem relacao com a fonte. Passa-lo adiante daria uma familia
/// diferente por documento.
/// </para>
/// <para>
/// <b>O estilo tambem sai do nome, nao so do descritor.</b> Medido no corpus:
/// <c>hard-09</c> e <c>real-03</c> tem fontes cujo <c>/FontDescriptor</c> nao
/// declara peso, mas cujo <c>/BaseFont</c> diz <c>-BoldMT</c> — confiar so no
/// peso perderia o negrito. E o inverso tambem acontece: <c>real-01</c> declara
/// <c>700</c> no descritor <i>e</i> <c>-BoldMT</c> no nome. As duas fontes de
/// sinal sao unidas com <b>ou</b>.
/// </para>
/// </remarks>
internal static class TextStyleResolver
{
    /// <summary>Marcadores de peso no nome da fonte.</summary>
    private static readonly string[] BoldMarkers = ["bold", "black", "heavy", "semibold", "demibold"];

    /// <summary>Marcadores de inclinacao no nome da fonte.</summary>
    private static readonly string[] ItalicMarkers = ["italic", "oblique"];

    /// <summary>Sufixos de fundicao que sobram no nome depois de tirar o estilo.</summary>
    private static readonly string[] FoundrySuffixes = ["psmt", "ps", "mt"];

    /// <summary>
    /// Nomes de familia conhecidos, indexados pelo nome sem espacos e em
    /// minusculas. A chave e o que sobra depois de tirar o prefixo de subset e o
    /// sufixo de estilo.
    /// </summary>
    private static readonly Dictionary<string, string> KnownFamilies = new(StringComparer.OrdinalIgnoreCase)
    {
        ["arial"] = "Arial",
        ["helvetica"] = "Arial",
        ["arialnarrow"] = "Arial Narrow",
        ["times"] = "Times New Roman",
        ["timesnewroman"] = "Times New Roman",
        ["courier"] = "Courier New",
        ["couriernew"] = "Courier New",
        ["aptos"] = "Aptos",
        ["aptosnarrow"] = "Aptos Narrow",
        ["aptosdisplay"] = "Aptos Display",
        ["calibri"] = "Calibri",
        ["cambria"] = "Cambria",
        ["georgia"] = "Georgia",
        ["verdana"] = "Verdana",
        ["tahoma"] = "Tahoma",
        ["segoeui"] = "Segoe UI",
        ["consolas"] = "Consolas",
        ["symbol"] = "Symbol",
        ["zapfdingbats"] = "ZapfDingbats",
    };

    /// <summary>Familias monoespacejadas — o exportador preserva a largura fixa.</summary>
    private static readonly HashSet<string> Monospaced = new(StringComparer.OrdinalIgnoreCase)
    {
        "Courier New",
        "Consolas",
        "Menlo",
        "Monaco",
        "DejaVu Sans Mono",
    };

    /// <summary>Estilo de um objeto de texto.</summary>
    public static LayoutTextStyle Resolve(TextObject text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var raw = text.Font?.BaseFont;
        var family = Family(raw);

        // O estilo sai do nome COMPLETO (com o sufixo de estilo), nao do nome ja
        // limpo: "-BoldMT" e justamente o que o `Clean` descarta.
        var styled = WithoutSubset(raw).Replace(" ", string.Empty);
        var bold = text.FontWeight >= 600 || ContainsAny(styled, BoldMarkers);
        var italic = text.FontStyle != FontStyle.Normal || ContainsAny(styled, ItalicMarkers);

        // Cor nao resolvida (/Pattern) nao tem valor: `FillColor` carrega so um
        // preenchimento de seguranca. Exportar preto e a escolha menos errada —
        // e o relatorio registra o bloco como baixa confianca.
        var color = text.FillColorUnresolved ? ModelColor.Black : text.FillColor;

        return new LayoutTextStyle(
            family,
            text.FontSize > 0 ? text.FontSize : LayoutTextStyle.Fallback.FontSizePt,
            bold,
            italic,
            color,
            family is not null && Monospaced.Contains(family));
    }

    /// <summary>Familia para o Word, ou nulo quando o PDF nao diz qual e.</summary>
    public static string? Family(string? baseFont)
    {
        var clean = WithoutSubset(baseFont);
        if (clean.Length == 0)
        {
            return null;
        }

        var compact = clean.Replace(" ", string.Empty);

        if (KnownFamilies.TryGetValue(compact, out var known))
        {
            return known;
        }

        // Sufixo de estilo colado ao nome ("ArialBold", "TimesNewRomanItalic").
        foreach (var marker in BoldMarkers.Concat(ItalicMarkers))
        {
            if (compact.Length > marker.Length &&
                compact.EndsWith(marker, StringComparison.OrdinalIgnoreCase) &&
                KnownFamilies.TryGetValue(compact[..^marker.Length], out var semEstilo))
            {
                return semEstilo;
            }
        }

        // Sufixo de fundicao ("TimesNewRomanPS", "ArialMT").
        foreach (var suffix in FoundrySuffixes)
        {
            if (compact.Length > suffix.Length &&
                compact.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                KnownFamilies.TryGetValue(compact[..^suffix.Length], out var semFundicao))
            {
                return semFundicao;
            }
        }

        // Desconhecida: devolve o nome como esta (sem o prefixo de subset e sem o
        // sufixo depois do hifen), para o Word tentar resolver sozinho.
        var dash = clean.IndexOf('-');
        return dash > 0 ? clean[..dash].Trim() : clean;
    }

    /// <summary>Nome sem o prefixo de subset (<c>BCDEEE+</c>).</summary>
    private static string WithoutSubset(string? baseFont)
    {
        var name = (baseFont ?? string.Empty).Trim();
        var plus = name.IndexOf('+');

        // O prefixo de subset tem ate seis caracteres; um "+" mais adiante e
        // parte do nome da fonte, nao um prefixo.
        return plus is >= 0 and <= 6 ? name[(plus + 1)..].Trim() : name;
    }

    private static bool ContainsAny(string name, string[] markers) =>
        markers.Any(m => name.Contains(m, StringComparison.OrdinalIgnoreCase));
}
