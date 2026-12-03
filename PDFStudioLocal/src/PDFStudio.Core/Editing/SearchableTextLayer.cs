using System.Globalization;
using System.Text;
using System.Text.Json;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokenization;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Core.Editing;

/// <summary>Uma linha de texto <b>invisivel</b> da camada pesquisavel (S19).</summary>
/// <param name="X">Esquerda da linha, em pontos PDF.</param>
/// <param name="BaselineY">Linha de base, em pontos PDF (Y para cima).</param>
/// <param name="Width">Largura que o texto deve ocupar, em pontos.</param>
/// <param name="FontSize">Corpo em pontos.</param>
/// <param name="Text">Texto reconhecido.</param>
/// <remarks>
/// <b>Por que guardar a largura e nao so a posicao.</b> O texto invisivel e o
/// que o leitor usa para desenhar o retangulo de destaque da busca. Se ele nao
/// ocupar a mesma largura da linha na imagem, o destaque sai curto ou estourado
/// — e o usuario ve a busca "achar" no lugar errado. A largura aqui e o alvo;
/// o escritor usa <c>Tz</c> para chegar nela.
/// </remarks>
public sealed record SearchableTextLine(
    double X,
    double BaselineY,
    double Width,
    double FontSize,
    string Text)
{
    public double RotationRadians { get; init; }
    public ScannedLineAppearance? Appearance { get; init; }
}

/// <summary>O texto invisivel de uma pagina (S19).</summary>
public sealed record SearchablePageText(int PageIndex, IReadOnlyList<SearchableTextLine> Lines)
{
    public ModelMatrix? DisplayToPage { get; init; }
}

/// <summary>
/// Converte o resultado do OCR em texto invisivel posicionado na pagina.
/// </summary>
/// <remarks>
/// <para>
/// <b>Onde acontece a troca de espaco.</b> O <see cref="OcrPage"/> vem em
/// <b>pixels de bitmap, Y para baixo</b>; o PDF e <b>pontos, Y para cima</b>.
/// Fazer essa conta em dois lugares e o tipo de duplicacao que produz texto
/// invisivel desenhado de cabeca para baixo — e como ele e invisivel, ninguem
/// nota ate a busca nao achar.
/// </para>
/// <para>
/// <b>Por que a escala vem da largura so.</b> O bitmap foi renderizado a partir
/// da pagina, entao <c>largura / bitmapLargura</c> e a mesma razao da altura.
/// Usar as duas separadamente esconderia um bitmap com proporcao errada em vez
/// de denunciar.
/// </para>
/// </remarks>
public static class SearchableTextLayerBuilder
{
    private static readonly Lazy<double[]> HelveticaAdvances = new(() =>
    {
        var widths = new double[256];
        Array.Fill(widths, 0.5);
        var metrics = UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14.GetAdobeFontMetrics("Helvetica");
        foreach (var (code, name) in UglyToad.PdfPig.Fonts.Encodings.WinAnsiEncoding.Instance.CodeToNameMap)
            if ((uint)code < widths.Length && metrics.CharacterMetrics.TryGetValue(name, out var metric))
                widths[code] = metric.Width.X / 1000.0;
        return widths;
    });

    public static SearchablePageText FromOcr(OcrPage page, double pageWidthPt, double pageHeightPt,
        IReadOnlyDictionary<string, string>? corrections = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (pageWidthPt <= 0 || pageHeightPt <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pageWidthPt),
                $"Pagina com tamanho invalido ({pageWidthPt}x{pageHeightPt} pt).");
        }

        if (page.BitmapWidth <= 0)
        {
            throw new ArgumentException(
                "O resultado do OCR nao informa a largura do bitmap; nao ha como converter pixels em pontos.",
                nameof(page));
        }

        var escala = pageWidthPt / page.BitmapWidth;
        var linhas = new List<SearchableTextLine>(page.Objects.Count);
        foreach (var objeto in page.Objects)
        {
            string text = corrections?.GetValueOrDefault(objeto.Id, objeto.Text) ?? objeto.Text;
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            var quad = objeto.Quad;
            var appearance = ScannedLineAppearance.From(objeto, page.BitmapWidth, page.BitmapHeight);
            if (quad != OcrQuad.Empty && objeto.Height > 0 &&
                (quad.TopLeft.Y != quad.TopRight.Y || quad.TopRight.X < quad.TopLeft.X))
            {
                double fraction = Math.Clamp((objeto.Baseline - objeto.Y) / objeto.Height, 0, 1);
                static OcrPoint Along(OcrPoint top, OcrPoint bottom, double t) =>
                    new(top.X + t * (bottom.X - top.X), top.Y + t * (bottom.Y - top.Y));
                var left = Along(quad.TopLeft, quad.BottomLeft, fraction);
                var right = Along(quad.TopRight, quad.BottomRight, fraction);
                double scaleY = page.BitmapHeight > 0 ? pageHeightPt / page.BitmapHeight : escala;
                double dx = (right.X - left.X) * escala, dy = (left.Y - right.Y) * scaleY;
                double width = Math.Sqrt(dx * dx + dy * dy);
                if (width > 0)
                {
                    double height = Math.Abs(dx * (quad.TopLeft.Y - quad.BottomLeft.Y) * scaleY -
                        dy * (quad.BottomLeft.X - quad.TopLeft.X) * escala) / width;
                    double baseline = pageHeightPt - left.Y * scaleY;
                    // A small detector wobble on a level line makes some PDF readers
                    // split punctuation into separate words. Center the baseline
                    // when both ends are already within 5% of one glyph height of it.
                    bool level = dx > 0 && Math.Abs(dy) <= height * 0.1;
                    double sourceHeight = quad.LineHeight;
                    linhas.Add(new SearchableTextLine(left.X * escala, level ? baseline + dy / 2 : baseline, width,
                        Math.Max(1, objeto.FontSizeEstimate * (sourceHeight > 0 ? height / sourceHeight : scaleY)), text)
                        { RotationRadians = level ? 0 : Math.Atan2(dy, dx), Appearance = appearance });
                    continue;
                }
            }
            linhas.Add(new SearchableTextLine(
                X: objeto.X * escala,
                BaselineY: pageHeightPt - (objeto.Baseline * escala),
                Width: objeto.Width * escala,
                FontSize: Math.Max(1.0, objeto.FontSizeEstimate * escala),
                Text: text) { Appearance = appearance });
        }

        return new SearchablePageText(page.PageIndex, linhas);
    }

    /// <summary>
    /// Marca a camada pesquisavel no proprio content stream.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que um comentario e nao uma chave no dicionario.</b> O stream e um
    /// comentario PDF (<c>%</c> ate o fim da linha) — o leitor ignora, e nenhum
    /// operador muda. Uma chave nova no dicionario do stream correria o risco de
    /// ser recusada por validador ou de colidir com o que o produtor original
    /// escreveu.
    /// </para>
    /// <para>
    /// <b>Para que serve (S20).</b> Editar uma regiao de pagina escaneada
    /// <b>regera</b> a camada: o texto antigo nao pode continuar na pagina, senao
    /// a busca acha <c>R$ 500,00</c> e <c>R$ 750,00</c> no mesmo documento e o
    /// usuario nao sabe em qual acreditar. Para tirar a camada anterior do
    /// <c>/Contents</c> e preciso reconhece-la, e a unica marca que ela carrega e
    /// esta.
    /// </para>
    /// </remarks>
    public const string LayerMarker = "%PDFStudio-OCR-Layer";
    private const string AppearanceMarker = "%PDFStudio-Line-1 ";
    private static readonly JsonSerializerOptions AppearanceJson = new() { IgnoreReadOnlyProperties = true };

    public static IReadOnlyList<ScannedLineAppearance> ReadAppearances(ReadOnlySpan<byte> content)
    {
        var lines = new List<ScannedLineAppearance>();
        foreach (var range in content.Split((byte)'\n'))
        {
            var line = content[range];
            if (!line.StartsWith("%PDFStudio-Line-1 "u8)) continue;
            if (line.Length > 4096) return [];
            try
            {
                var appearance = JsonSerializer.Deserialize<ScannedLineAppearance>(line[AppearanceMarker.Length..], AppearanceJson);
                if (appearance == null) return [];
                lines.Add(appearance);
            }
            catch (JsonException) { return []; }
        }
        return lines;
    }

    /// <summary>
    /// Verdadeiro quando o content stream e uma camada pesquisavel nossa.
    /// </summary>
    /// <remarks>
    /// A marca tem de estar no <b>comeco</b> do stream (tolerando espaco em
    /// branco antes). Procurar a marca em qualquer posicao classificaria como
    /// nossa uma pagina que apenas <i>mencione</i> o texto — por exemplo um PDF
    /// deste proprio projeto cujo conteudo foi colado dentro de outro.
    /// </remarks>
    internal static bool HasLayerMarker(ReadOnlySpan<byte> contentStream)
    {
        var i = 0;
        while (i < contentStream.Length && IsPdfWhitespace(contentStream[i]))
        {
            i++;
        }

        var body = contentStream[i..];
        return body.StartsWith("%PDFStudio-OCR-Layer"u8) && body.Length > LayerMarker.Length &&
            body[LayerMarker.Length] is 10 or 13;
    }

    public static bool IsOcrLayer(ReadOnlySpan<byte> contentStream)
    {
        if (!HasLayerMarker(contentStream)) return false;
        // Editors can add visible drawing inside this stream or concatenate other page content.
        // Detach only the single graphics state containing our invisible text.
        var scanner = new CoreTokenScanner(new MemoryInputBytes(contentStream.ToArray()), true, StackDepthGuard.Infinite,
            ScannerScope.None, new Dictionary<NameToken, IReadOnlyList<NameToken>>(),
            useLenientParsing: true, isStream: false, isCMapParser: false);
        bool opened = false, closed = false, invisible = false, hasText = false;
        IToken? previous = null;
        try
        {
            while (scanner.MoveNext())
            {
                var token = scanner.CurrentToken;
                if (token is CommentToken) continue;
                if (closed) return false;
                if (token is OperatorToken op)
                {
                    switch (op.Data)
                    {
                        case "q" when !opened: opened = true; break;
                        case "Q" when opened: closed = true; break;
                        case "Tr" when previous is NumericToken { Double: 3 }: invisible = true; break;
                        case "Tj" when opened && invisible: hasText = true; break;
                        case "BT" or "ET" or "Tf" or "Tc" or "Ts" or "Tw" or "Tz" or "cm" or "Td" or "Tm" when opened: break;
                        default: return false;
                    }
                }
                previous = token;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return false; }
        return closed && hasText;
    }

    private static bool IsPdfWhitespace(byte b) =>
        b is 0 or 9 or 10 or 12 or 13 or 32;

    /// <summary>
    /// Monta o content stream de uma pagina: <c>Tr 3</c> (invisivel) dentro de
    /// <c>q</c>/<c>Q</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que <c>Tr 3</c> e nao texto da cor do fundo.</b> Texto da cor do
    /// fundo e <b>visivel</b> para o leitor: aparece na selecao, no copiar e
    /// colar, e em cima de uma foto escura vira um borrão claro. <c>Tr 3</c> e o
    /// modo que a especificacao define como "nao pinte nada, mas mantenha o
    /// texto" — e justamente o que a camada pesquisavel precisa.
    /// </para>
    /// <para>
    /// <b>Por que <c>q</c>/<c>Q</c> em volta.</b> O estado grafico persiste
    /// entre os content streams de uma pagina. Escrever <c>3 Tr</c> sem
    /// restaurar faria o texto dos streams seguintes — inclusive de uma futura
    /// edicao — nascer invisivel. <c>Q</c> devolve o estado, inclusive o modo de
    /// renderizacao.
    /// </para>
    /// <para>
    /// <b>Escala horizontal (<c>Tz</c>).</b> O alvo e a largura da linha na
    /// imagem. Sem <c>Tz</c> o texto invisivel teria a largura que a Helvetica
    /// produz no corpo estimado, que raramente e a da linha original.
    /// </para>
    /// </remarks>
    public static byte[] BuildContentStream(IReadOnlyList<SearchableTextLine> lines, string fontResourceName)
        => BuildContentStream(lines, fontResourceName, null);

    internal static byte[] BuildContentStream(IReadOnlyList<SearchableTextLine> lines, string fontResourceName,
        IReadOnlyDictionary<Rune, ushort>? codes, ModelMatrix? displayToPage = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentException.ThrowIfNullOrWhiteSpace(fontResourceName);

        var sb = new StringBuilder();
        sb.Append(LayerMarker).Append('\n');
        sb.Append("q\n");
        if (displayToPage is { } m && m != ModelMatrix.Identity)
            sb.Append(CultureInfo.InvariantCulture, $"{m.A:0.######} {m.B:0.######} {m.C:0.######} {m.D:0.######} {m.E:0.######} {m.F:0.######} cm\n");
        sb.Append("BT\n0 Tc\n0 Tw\n0 Ts\nET\n");
        foreach (var linha in lines)
        {
            if (linha.Text.Length == 0)
            {
                continue;
            }

            if (linha.Appearance is { } appearance)
                sb.Append(AppearanceMarker).Append(JsonSerializer.Serialize(appearance, AppearanceJson)).Append('\n');
            sb.Append(CultureInfo.InvariantCulture, $"BT\n/{fontResourceName} {linha.FontSize:0.###} Tf\n");
            sb.Append("3 Tr\n");

            var escala = EscalaHorizontal(linha, codes is not null);
            sb.Append(CultureInfo.InvariantCulture, $"{escala:0.####} Tz\n");

            if (linha.RotationRadians != 0)
            {
                double cos = Math.Cos(linha.RotationRadians), sin = Math.Sin(linha.RotationRadians);
                sb.Append(CultureInfo.InvariantCulture, $"{cos:0.######} {sin:0.######} {-sin:0.######} {cos:0.######} {linha.X:0.###} {linha.BaselineY:0.###} Tm\n");
            }
            else sb.Append(CultureInfo.InvariantCulture, $"{linha.X:0.###} {linha.BaselineY:0.###} Td\n");
            if (codes is null) sb.Append('(').Append(Escapar(linha.Text)).Append(") Tj\n");
            else
            {
                sb.Append('<');
                foreach (var rune in linha.Text.EnumerateRunes()) sb.Append(CultureInfo.InvariantCulture, $"{codes[rune]:X4}");
                sb.Append("> Tj\n");
            }
            sb.Append("ET\n");
        }

        sb.Append("Q\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    /// <summary>
    /// Escala horizontal para o texto ocupar <see cref="SearchableTextLine.Width"/>.
    /// </summary>
    private static double EscalaHorizontal(SearchableTextLine linha, bool embedded)
    {
        double em = embedded ? 0.5 * linha.Text.EnumerateRunes().Count()
            : linha.Text.Sum(c => HelveticaAdvances.Value[c is '\r' or '\n' or '\t' ? ' ' : c <= 255 ? c : '?']);
        var natural = em * linha.FontSize;
        if (natural <= 0 || linha.Width <= 0)
        {
            return 100.0;
        }

        return linha.Width / natural * 100.0;
    }

    /// <summary>
    /// Escapa os caracteres que terminam a string do PDF e rebaixa o que nao
    /// cabe no WinAnsi.
    /// </summary>
    /// <remarks>
    /// Um parentese sem escape <b>fecha a string antes da hora</b> e o operador
    /// seguinte vira texto — o PDF ate abre, mas a pagina fica corrompida de um
    /// jeito que so aparece no leitor. E o tipo de falha que passa por teste que
    /// nao le a pagina de volta.
    /// </remarks>
    public static string Escapar(string texto)
    {
        var sb = new StringBuilder(texto.Length + 8);
        foreach (var c in texto)
        {
            switch (c)
            {
                case '\\':
                    sb.Append("\\\\");
                    break;
                case '(':
                    sb.Append("\\(");
                    break;
                case ')':
                    sb.Append("\\)");
                    break;
                case '\r':
                case '\n':
                case '\t':
                    sb.Append(' ');
                    break;
                default:
                    sb.Append(c <= 0xFF ? c : '?');
                    break;
            }
        }

        return sb.ToString();
    }
}
