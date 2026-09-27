using System.Globalization;
using PDFStudio.Layout;

namespace PDFStudio.Tables;

/// <summary>
/// Traduz a <see cref="LayoutTable"/> ja detectada pela S21 em uma
/// <see cref="SpreadsheetTable"/> pronta para o <see cref="ExcelExporter"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Consome a tabela, nao a re-detecta.</b> A deteccao (linhas/colunas/celulas)
/// e da S21; aqui so se decide o <i>tipo</i> de cada celula, se a primeira linha
/// e cabecalho e onde ha mesclagem. Isso mantem a regra do <c>INDICE.md</c>: a S22
/// nao repete o trabalho da S21.
/// </para>
/// <para>
/// <b>Inferencia de tipo por coluna, nao por celula.</b> Uma coluna de precos tem
/// todas as celulas como numero; decidir tipo celula a celula faria metade da
/// coluna vir texto. A coluna e do tipo se <b>todas</b> as celulas de dados
/// (fora o cabecalho) parsedm como aquele tipo. Precedencia: moeda &gt; percentual
/// &gt; data &gt; numero &gt; texto.
/// </para>
/// <para>
/// <b>pt-BR de verdade.</b> <c>1.250,00</c> = 1250,00 e <c>20.000</c> = 20000
/// (o ponto e separador de milhar). A soma no Excel tem de funcionar, entao o
/// valor gravado e o <see cref="double"/>, nunca a string.
/// </para>
/// </remarks>
public sealed class TableConverter
{
    private readonly CultureInfo _culture;

    public TableConverter(CultureInfo? culture = null)
    {
        _culture = culture ?? new CultureInfo("pt-BR");
    }

    /// <summary>Converte uma tabela detectada em planilha.</summary>
    public SpreadsheetTable Convert(LayoutTable table, TableConvertOptions? options = null)
    {
        options ??= TableConvertOptions.Default;
        var culture = options.Culture ?? _culture;

        // A celula nasce do trecho; o que importa aqui e o texto e o negrito.
        var rows = table.Rows
            .Select(r => r.Cells.Select(c => new RawCell(c.Text, IsBold(c))).ToList())
            .ToList();

        // Linhas totalmente vazias no fim nao sao da tabela.
        while (rows.Count > 0 && rows[^1].All(x => x.IsEmpty))
        {
            rows.RemoveAt(rows.Count - 1);
        }

        if (rows.Count == 0)
        {
            return new SpreadsheetTable([], false, []);
        }

        var columnCount = rows.Max(r => r.Count);
        foreach (var row in rows)
        {
            while (row.Count < columnCount)
            {
                row.Add(new RawCell(string.Empty, false));
            }
        }

        var hasHeader = options.DetectHeader && DetectHeader(rows, columnCount, culture);
        var headerSkip = hasHeader ? 1 : 0;

        var columnKinds = new CellKind[columnCount];
        for (var c = 0; c < columnCount; c++)
        {
            columnKinds[c] = InferColumnKind(rows, c, headerSkip, culture);
        }

        var merges = options.DetectMerges ? FindVerticalMerges(rows, columnCount, headerSkip) : [];
        var spanMap = new Dictionary<(int, int), (int, int)>();
        var covered = new HashSet<(int, int)>();
        foreach (var (r, c, rs, cs) in merges)
        {
            spanMap[(r, c)] = (rs, cs);
            for (var dr = 0; dr < rs; dr++)
            {
                for (var dc = 0; dc < cs; dc++)
                {
                    if (dr > 0 || dc > 0)
                    {
                        covered.Add((r + dr, c + dc));
                    }
                }
            }
        }

        var outRows = new List<IReadOnlyList<SpreadsheetCell>>();
        for (var r = 0; r < rows.Count; r++)
        {
            var cells = new List<SpreadsheetCell>();
            for (var c = 0; c < columnCount; c++)
            {
                if (covered.Contains((r, c)))
                {
                    cells.Add(new SpreadsheetCell(null, CellKind.Text));
                    continue;
                }

                var raw = rows[r][c];
                spanMap.TryGetValue((r, c), out var span);
                var rowSpan = span.Item1 == 0 ? 1 : span.Item1;
                var colSpan = span.Item2 == 0 ? 1 : span.Item2;

                if (hasHeader && r == 0)
                {
                    cells.Add(new SpreadsheetCell(raw.Text, CellKind.Text, raw.Text, rowSpan, colSpan));
                    continue;
                }

                if (raw.IsEmpty)
                {
                    cells.Add(new SpreadsheetCell(null, CellKind.Text, null, rowSpan, colSpan));
                    continue;
                }

                var (kind, value) = Typed(raw.Text, columnKinds[c], culture);
                cells.Add(new SpreadsheetCell(raw.Text, kind, value, rowSpan, colSpan));
            }

            outRows.Add(cells);
        }

        return new SpreadsheetTable(outRows, hasHeader, merges);
    }

    private static bool IsBold(LayoutTableCell cell)
    {
        foreach (var span in cell.Spans)
        {
            if (span.Text.Length > 0 && span.Style.Bold)
            {
                return true;
            }
        }

        return false;
    }

    private static bool DetectHeader(List<List<RawCell>> rows, int columnCount, CultureInfo culture)
    {
        if (rows.Count < 2)
        {
            return false;
        }

        var first = rows[0];
        for (var c = 0; c < columnCount; c++)
        {
            if (first[c].IsEmpty)
            {
                return false;
            }
        }

        // Linha toda em negrito e o cabecalho mais comum.
        if (first.All(c => c.IsBold))
        {
            return true;
        }

        // Caso tipico de planilha: a linha 0 e texto e a linha 1 ja e numerica.
        for (var c = 0; c < columnCount; c++)
        {
            var header = rows[0][c];
            var data = rows[1][c];
            if (!header.IsEmpty && !IsTyped(header.Text, culture) && !data.IsEmpty && IsTyped(data.Text, culture))
            {
                return true;
            }
        }

        return false;
    }

    private static CellKind InferColumnKind(List<List<RawCell>> rows, int column, int headerSkip, CultureInfo culture)
    {
        var data = new List<RawCell>();
        for (var r = headerSkip; r < rows.Count; r++)
        {
            var cell = rows[r][column];
            if (!cell.IsEmpty)
            {
                data.Add(cell);
            }
        }

        if (data.Count == 0)
        {
            return CellKind.Text;
        }

        if (data.All(c => IsCurrency(c.Text)))
        {
            return CellKind.Currency;
        }

        if (data.All(c => IsPercentage(c.Text)))
        {
            return CellKind.Percentage;
        }

        if (data.All(c => IsDate(c.Text, culture)))
        {
            return CellKind.Date;
        }

        // Identificadores como 001 nao podem perder os zeros ao virar numero.
        if (data.Any(c => HasLeadingZeroIdentifier(c.Text)))
        {
            return CellKind.Text;
        }

        if (data.All(c => IsNumber(c.Text, culture)))
        {
            return CellKind.Number;
        }

        return CellKind.Text;
    }

    private static List<(int Row, int Column, int RowSpan, int ColSpan)> FindVerticalMerges(
        List<List<RawCell>> rows, int columnCount, int startRow)
    {
        var result = new List<(int, int, int, int)>();

        for (var c = 0; c < columnCount; c++)
        {
            var r = startRow;
            while (r < rows.Count)
            {
                if (!rows[r][c].IsEmpty)
                {
                    var span = 1;
                    var k = r + 1;
                    while (k < rows.Count && rows[k][c].IsEmpty)
                    {
                        span++;
                        k++;
                    }

                    if (span > 1)
                    {
                        result.Add((r, c, span, 1));
                    }

                    r = k;
                }
                else
                {
                    r++;
                }
            }
        }

        return result;
    }

    private static (CellKind Kind, object? Value) Typed(string text, CellKind columnKind, CultureInfo culture)
    {
        return columnKind switch
        {
            CellKind.Currency when ParseCurrency(text, culture, out var v) => (CellKind.Currency, v),
            CellKind.Percentage when ParsePercentage(text, culture, out var v) => (CellKind.Percentage, v),
            CellKind.Date when ParseDate(text, culture, out var v) => (CellKind.Date, v),
            CellKind.Number when ParseNumber(text, culture, out var v) => (CellKind.Number, v),
            _ => (CellKind.Text, text),
        };
    }

    private static bool IsTyped(string text, CultureInfo culture) =>
        IsCurrency(text) || IsPercentage(text) || IsNumber(text, culture) || IsDate(text, culture);

    private static bool IsCurrency(string text)
    {
        var s = text.Trim();
        if (s.Length == 0)
        {
            return false;
        }

        // O marcador de moeda pode vir como "R$", "R$ " ou "r$".
        var idx = s.IndexOf("r$", StringComparison.OrdinalIgnoreCase);
        return idx >= 0;
    }

    private static bool ParseCurrency(string text, CultureInfo culture, out double value)
    {
        value = 0;
        var s = text.Trim();
        var idx = s.IndexOf("r$", StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return false;
        }

        s = (s[..idx] + s[(idx + 2)..]).Trim();
        return double.TryParse(s, NumberStyles.Number, culture, out value);
    }

    private static bool IsPercentage(string text)
    {
        var s = text.Trim();
        return s.Length > 0 && s.EndsWith('%');
    }

    private static bool ParsePercentage(string text, CultureInfo culture, out double value)
    {
        value = 0;
        var s = text.Trim();
        if (!s.EndsWith('%'))
        {
            return false;
        }

        s = s[..^1].Trim();
        if (!double.TryParse(s, NumberStyles.Number, culture, out var raw))
        {
            return false;
        }

        value = raw / 100.0;
        return true;
    }

    private static bool IsDate(string text, CultureInfo culture) => ParseDate(text, culture, out _);

    private static bool ParseDate(string text, CultureInfo culture, out DateTime value) =>
        DateTime.TryParseExact(
            text.Trim(),
            ["dd/MM/yyyy", "dd/MM/yy", "d/M/yyyy"],
            culture,
            DateTimeStyles.None,
            out value);

    private static bool IsNumber(string text, CultureInfo culture) => ParseNumber(text, culture, out _);

    private static bool HasLeadingZeroIdentifier(string text)
    {
        var value = text.Trim();
        return value.Length > 1 && value[0] == '0' && value.All(char.IsAsciiDigit);
    }

    private static bool ParseNumber(string text, CultureInfo culture, out double value) =>
        double.TryParse(text.Trim(), NumberStyles.Number, culture, out value);

    /// <summary>Celula crua lida da tabela: texto e se veio em negrito.</summary>
    private sealed record RawCell(string Text, bool IsBold)
    {
        public bool IsEmpty => string.IsNullOrWhiteSpace(Text);
    }
}
