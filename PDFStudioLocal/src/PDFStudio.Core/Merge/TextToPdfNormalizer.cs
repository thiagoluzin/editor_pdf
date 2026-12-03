using System.Text;
using SkiaSharp;

namespace PDFStudio.Core.Merge;

/// <summary>
/// TXT → PDF intermediário, com fonte fixa e quebra de página por linha.
/// </summary>
/// <remarks>
/// <para>
/// <b>S16.</b> Usa fonte base-14 (<c>Courier</c>), que o visualizador já tem:
/// evita embutir fonte do host e, com isso, todo o problema de subset que a
/// S14 enfrentou para escrever <c>ç</c>. Texto de bloco de notas não precisa
/// de tipografia.
/// </para>
/// <para>
/// <b>RTF não entra aqui.</b> Não existe parser de RTF no repositório; o item
/// é classificado como <see cref="MergeItemKind.Unsupported"/> e aparece no
/// relatório com motivo legível, em vez de virar página em branco.
/// </para>
/// </remarks>
public static class TextToPdfNormalizer
{
    /// <summary>Corpo do texto, em pontos.</summary>
    public const float FontSize = 11f;

    /// <summary>Entrelinha (1,4 × corpo) — 11 pt com 15,4 pt de altura de linha.</summary>
    public const float LineHeightFactor = 1.4f;

    public static NormalizationResult Normalize(
        string textPath, string outputPdfPath, MergeOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(textPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPdfPath);
        ArgumentNullException.ThrowIfNull(options);

        string text;
        try
        {
            text = ReadText(File.ReadAllBytes(textPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return NormalizationResult.Fail($"não foi possível ler o arquivo ({ex.Message})");
        }

        using var typeface = SKTypeface.FromFamilyName("Courier New", SKFontStyle.Normal)
            ?? SKTypeface.FromFamilyName("Consolas", SKFontStyle.Normal)
            ?? SKTypeface.Default;

        // SkiaSharp 4 separou a fonte da tinta: SKFont guarda tipo e corpo,
        // SKPaint guarda cor e antialiasing. Medir e desenhar usam o SKFont.
        using var font = new SKFont(typeface, FontSize);
        using var paint = new SKPaint
        {
            Color = SKColors.Black,
            IsAntialias = true,
        };

        var usableWidth = (float)(options.PageWidthPt - (2 * options.MarginPt));
        var lineHeight = FontSize * LineHeightFactor;
        var linesPerPage = Math.Max(1, (int)((options.PageHeightPt - (2 * options.MarginPt)) / lineHeight));

        // Quebrar antes de paginar: uma linha de 300 caracteres vira 3 linhas
        // e pode ser a diferença entre 1 e 2 páginas.
        var wrapped = Wrap(text, font, usableWidth);
        var pageCount = Math.Max(1, (int)Math.Ceiling(wrapped.Count / (double)linesPerPage));

        try
        {
            using var output = File.OpenWrite(outputPdfPath);
            using var document = SKDocument.CreatePdf(output)
                ?? throw new InvalidOperationException("SKDocument.CreatePdf devolveu nulo.");

            for (var page = 0; page < pageCount; page++)
            {
                using var canvas = document.BeginPage((float)options.PageWidthPt, (float)options.PageHeightPt);
                canvas.Clear(SKColors.White);

                var first = page * linesPerPage;
                var last = Math.Min(wrapped.Count, first + linesPerPage);
                var y = (float)options.MarginPt + FontSize;

                for (var i = first; i < last; i++)
                {
                    canvas.DrawText(wrapped[i], (float)options.MarginPt, y, SKTextAlign.Left, font, paint);
                    y += lineHeight;
                }

                document.EndPage();
            }

            document.Close();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return NormalizationResult.Fail($"falha ao gerar a página ({ex.Message})");
        }

        return new NormalizationResult(pageCount, null, null);
    }

    /// <summary>
    /// Reconhece as marcas de ordem de bytes do Unicode. Sem marca, tenta UTF-8 e depois Windows-1252.
    /// </summary>
    public static string ReadText(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        foreach (var encoding in BomEncodings)
        {
            var preamble = encoding.Preamble;
            if (bytes.AsSpan().StartsWith(preamble)) return encoding.GetString(bytes.AsSpan(preamble.Length));
        }

        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                .GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetString(bytes);
        }
    }

    private static readonly Encoding[] BomEncodings =
        [Encoding.UTF32, new UTF32Encoding(bigEndian: true, byteOrderMark: true), Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF8];

    /// <summary>
    /// Quebra o texto em linhas que cabem na largura útil.
    /// </summary>
    /// <remarks>
    /// Quebra por palavra; palavra sozinha maior que a linha é quebrada por
    /// caractere — truncar seria perder conteúdo em silêncio.
    /// </remarks>
    public static List<string> Wrap(string text, SKFont font, float usableWidth)
    {
        var result = new List<string>();
        if (text.Length == 0)
        {
            result.Add(string.Empty);
            return result;
        }

        var paragraphs = text.ReplaceLineEndings("\n").Split('\n');
        foreach (var paragraph in paragraphs)
        {
            if (paragraph.Length == 0)
            {
                result.Add(string.Empty);
                continue;
            }

            var current = string.Empty;
            foreach (var word in paragraph.Split(' '))
            {
                var candidate = current.Length == 0 ? word : current + " " + word;
                if (font.MeasureText(candidate) <= usableWidth)
                {
                    current = candidate;
                    continue;
                }

                if (current.Length > 0)
                {
                    result.Add(current);
                    current = string.Empty;
                }

                // Palavra que nao cabe inteira: quebra por caractere.
                if (font.MeasureText(word) > usableWidth)
                {
                    var piece = string.Empty;
                    foreach (var c in word)
                    {
                        var next = piece + c;
                        if (font.MeasureText(next) > usableWidth && piece.Length > 0)
                        {
                            result.Add(piece);
                            piece = string.Empty;
                        }

                        piece += c;
                    }

                    current = piece;
                    continue;
                }

                current = word;
            }

            if (current.Length > 0 || paragraph.Length == 0)
            {
                result.Add(current);
            }
        }

        return result;
    }
}
