using System.Collections.Generic;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Pagina de codigos do <c>/WinAnsiEncoding</c> (ISO 32000-1, Anexo D), nos
/// dois sentidos.
/// </summary>
/// <remarks>
/// <para>
/// <b>O byte nao e o codepoint.</b> Na faixa <c>0x80-0x9F</c> o Windows-1252
/// diverge do Latin-1 e do Unicode: o euro (U+20AC) e <c>0x80</c>, o apice curvo
/// (U+2019) e <c>0x92</c>. Escrever o codepoint direto produziria o caractere
/// errado justamente nos sinais que mais aparecem em texto comercial.
/// </para>
/// <para>
/// <b>Por que e uma classe e nao um metodo privado do motor.</b> A S11 so
/// precisava do sentido caractere → byte (para escrever). A S14 precisa tambem
/// do inverso: para montar o <c>/Widths</c> de uma fonte nova, cada codigo da
/// faixa tem de ser traduzido para o caractere que ele desenha, senao a largura
/// sai associada ao glifo errado. Duas tabelas copiadas divergiriam — a mesma
/// armadilha que a S09 fechou com o avaliador de editabilidade unico.
/// </para>
/// <para>
/// Os cinco slots sem caractere atribuido (<c>0x81</c>, <c>0x8D</c>, <c>0x8F</c>,
/// <c>0x90</c>, <c>0x9D</c>) ficam de fora de proposito: escrever um byte ali
/// produz glifo indefinido.
/// </para>
/// </remarks>
public static class WinAnsiEncoding
{
    /// <summary>Menor codigo com glifo garantido na pagina de codigos.</summary>
    public const int FirstChar = 32;

    /// <summary>Maior codigo da pagina de codigos (0xFF).</summary>
    public const int LastChar = 255;

    /// <summary>
    /// Converte um caractere para o byte do Windows-1252.
    /// </summary>
    /// <returns><c>false</c> quando o caractere nao existe nesta pagina de codigos.</returns>
    public static bool TryToByte(char ch, out byte value)
    {
        // ASCII imprimivel e Latin-1 alto: identidade.
        if (ch is >= ' ' and <= '~' || ch is >= (char)0xA0 and <= (char)0xFF)
        {
            value = (byte)ch;
            return true;
        }

        switch (ch)
        {
            case '€': value = 0x80; return true;   // EURO SIGN
            case '‚': value = 0x82; return true;   // SINGLE LOW-9 QUOTATION MARK
            case 'ƒ': value = 0x83; return true;   // LATIN SMALL LETTER F WITH HOOK
            case '„': value = 0x84; return true;   // DOUBLE LOW-9 QUOTATION MARK
            case '…': value = 0x85; return true;   // HORIZONTAL ELLIPSIS
            case '†': value = 0x86; return true;   // DAGGER
            case '‡': value = 0x87; return true;   // DOUBLE DAGGER
            case 'ˆ': value = 0x88; return true;   // MODIFIER LETTER CIRCUMFLEX ACCENT
            case '‰': value = 0x89; return true;   // PER MILLE SIGN
            case 'Š': value = 0x8A; return true;   // LATIN CAPITAL LETTER S WITH CARON
            case '‹': value = 0x8B; return true;   // SINGLE LEFT-POINTING ANGLE QUOTATION MARK
            case 'Œ': value = 0x8C; return true;   // LATIN CAPITAL LIGATURE OE
            case 'Ž': value = 0x8E; return true;   // LATIN CAPITAL LETTER Z WITH CARON
            case '‘': value = 0x91; return true;   // LEFT SINGLE QUOTATION MARK
            case '’': value = 0x92; return true;   // RIGHT SINGLE QUOTATION MARK
            case '“': value = 0x93; return true;   // LEFT DOUBLE QUOTATION MARK
            case '”': value = 0x94; return true;   // RIGHT DOUBLE QUOTATION MARK
            case '•': value = 0x95; return true;   // BULLET
            case '–': value = 0x96; return true;   // EN DASH
            case '—': value = 0x97; return true;   // EM DASH
            case '˜': value = 0x98; return true;   // SMALL TILDE
            case '™': value = 0x99; return true;   // TRADE MARK SIGN
            case 'š': value = 0x9A; return true;   // LATIN SMALL LETTER S WITH CARON
            case '›': value = 0x9B; return true;   // SINGLE RIGHT-POINTING ANGLE QUOTATION MARK
            case 'œ': value = 0x9C; return true;   // LATIN SMALL LIGATURE OE
            case 'ž': value = 0x9E; return true;   // LATIN SMALL LETTER Z WITH CARON
            case 'Ÿ': value = 0x9F; return true;   // LATIN CAPITAL LETTER Y WITH DIAERESIS
            default: value = 0; return false;
        }
    }

    /// <summary>
    /// Caractere que o codigo desenha, ou <c>'\0'</c> quando o slot nao tem
    /// caractere atribuido.
    /// </summary>
    public static char ToChar(int code)
    {
        if (code is >= 0x20 and <= 0x7E || code is >= 0xA0 and <= 0xFF)
        {
            return (char)code;
        }

        return code switch
        {
            0x80 => '€',
            0x82 => '‚',
            0x83 => 'ƒ',
            0x84 => '„',
            0x85 => '…',
            0x86 => '†',
            0x87 => '‡',
            0x88 => 'ˆ',
            0x89 => '‰',
            0x8A => 'Š',
            0x8B => '‹',
            0x8C => 'Œ',
            0x8E => 'Ž',
            0x91 => '‘',
            0x92 => '’',
            0x93 => '“',
            0x94 => '”',
            0x95 => '•',
            0x96 => '–',
            0x97 => '—',
            0x98 => '˜',
            0x99 => '™',
            0x9A => 'š',
            0x9B => '›',
            0x9C => 'œ',
            0x9E => 'ž',
            0x9F => 'Ÿ',
            _ => '\0',
        };
    }

    /// <summary>Codigos com caractere atribuido, na ordem.</summary>
    public static IEnumerable<int> MappedCodes()
    {
        for (var code = FirstChar; code <= LastChar; code++)
        {
            if (ToChar(code) != '\0')
            {
                yield return code;
            }
        }
    }
}
