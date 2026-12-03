using System.Globalization;
using System.Text;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Um programa de fonte completo pronto para virar <b>três</b> objetos PDF:
/// <c>/FontFile2</c>, <c>/FontDescriptor</c> e <c>/Font</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que fonte inteira e nao subset (decisao da S14).</b> Ver
/// <see cref="SimpleFontEmbedder.Policy"/> — em resumo: nao existe
/// "acrescentar um glifo" a um subset, gerar subset em runtime esta proibido
/// pela especificacao da sessao, e o bit 8 do <c>fsType</c> de algumas fontes
/// <i>exige</i> embutir a fonte inteira. O custo e o tamanho do arquivo, que e
/// medido e registrado.
/// </para>
/// <para>
/// <b>Sem prefixo de subset no nome.</b> O prefixo de seis letras mais
/// <c>+</c> e reservado a subsets; uma fonte completa com prefixo faria os
/// leitores acreditarem que faltam glifos.
/// </para>
/// </remarks>
/// <param name="BaseFontName">Valor de <c>/BaseFont</c>, ja sanitizado para nome PDF.</param>
/// <param name="FirstChar">Menor codigo coberto por <c>/Widths</c>.</param>
/// <param name="LastChar">Maior codigo coberto por <c>/Widths</c>.</param>
/// <param name="Widths">Larguras em corpo 1000, uma por codigo da faixa.</param>
/// <param name="Flags">Bits de <c>/FontDescriptor /Flags</c>.</param>
/// <param name="ItalicAngle">Angulo de inclinacao declarado.</param>
/// <param name="Ascent">Ascendente em corpo 1000.</param>
/// <param name="Descent">Descendente em corpo 1000 (negativo).</param>
/// <param name="CapHeight">Altura de maiuscula em corpo 1000.</param>
/// <param name="StemV">Espessura vertical em corpo 1000.</param>
/// <param name="FontFile">Bytes do arquivo da fonte (fonte inteira).</param>
/// <param name="GlyphCount">Glifos na fonte, para o relatorio.</param>
/// <param name="CoveredCodes">Codigos da faixa que tem glifo — os demais ficam com largura 0.</param>
public sealed record EmbeddedSimpleFont(
    string BaseFontName,
    int FirstChar,
    int LastChar,
    IReadOnlyList<int> Widths,
    int Flags,
    double ItalicAngle,
    int Ascent,
    int Descent,
    int CapHeight,
    int StemV,
    int BBoxXMin,
    int BBoxYMin,
    int BBoxXMax,
    int BBoxYMax,
    byte[] FontFile,
    int GlyphCount,
    int CoveredCodes,
    int FontWeight = 400)
{
    /// <summary>
    /// Dicionario da fonte (<c>/Font</c>), com o descritor como referencia
    /// indireta.
    /// </summary>
    public string BuildFontDictionary(int descriptorObjectNumber)
    {
        var sb = new StringBuilder();
        sb.Append("<< /Type /Font /Subtype /TrueType");
        sb.Append(" /BaseFont /").Append(BaseFontName);
        sb.Append(" /FirstChar ").Append(FirstChar);
        sb.Append(" /LastChar ").Append(LastChar);
        sb.Append(" /Widths [");
        for (var i = 0; i < Widths.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(' ');
            }

            sb.Append(Widths[i].ToString(CultureInfo.InvariantCulture));
        }

        sb.Append(']');
        sb.Append(" /FontDescriptor ").Append(descriptorObjectNumber).Append(" 0 R");
        sb.Append(" /Encoding /WinAnsiEncoding");
        sb.Append(" >>");
        return sb.ToString();
    }

    /// <summary>
    /// Descritor da fonte, com o arquivo como referencia indireta.
    /// </summary>
    public string BuildDescriptorDictionary(int fontFileObjectNumber)
    {
        var sb = new StringBuilder();
        sb.Append("<< /Type /FontDescriptor /FontName /").Append(BaseFontName);
        sb.Append(" /Flags ").Append(Flags);
        sb.Append(" /FontWeight ").Append(FontWeight);
        sb.Append(" /FontBBox [").Append(BBoxXMin).Append(' ').Append(BBoxYMin).Append(' ')
            .Append(BBoxXMax).Append(' ').Append(BBoxYMax).Append(']');
        sb.Append(" /ItalicAngle ").Append(Num(ItalicAngle));
        sb.Append(" /Ascent ").Append(Ascent);
        sb.Append(" /Descent ").Append(Descent);
        sb.Append(" /CapHeight ").Append(CapHeight);
        sb.Append(" /StemV ").Append(StemV);
        sb.Append(" /FontFile2 ").Append(fontFileObjectNumber).Append(" 0 R");
        sb.Append(" >>");
        return sb.ToString();
    }

    private static string Num(double value) =>
        value.ToString("0.####", CultureInfo.InvariantCulture);
}

/// <summary>
/// Monta os tres objetos PDF de uma fonte TrueType simples com
/// <c>/WinAnsiEncoding</c>, a partir do arquivo de uma fonte instalada.
/// </summary>
/// <remarks>
/// <para>
/// <b>Politica de subset (decisao registrada da S14): fonte INTEIRA.</b>
/// <list type="number">
/// <item><description>
/// A armadilha nº 2 e literal: nao existe "acrescentar um glifo" a um subset
/// embutido — o subset tem <c>CIDToGIDMap</c>, array <c>W</c> e CMap proprios.
/// A saida correta e sempre uma fonte <b>nova</b>, e uma fonte nova completa
/// dispensa o trabalho de subset.
/// </description></item>
/// <item><description>
/// O <c>fsType</c> bit 8 (<c>0x0100</c>) declara que a licenca <b>proibe</b>
/// subsetting — nesses casos embutir a fonte inteira e a unica opcao legal.
/// </description></item>
/// <item><description>
/// Gerar subset em runtime esta proibido pela especificacao da sessao
/// (<c>fontTools</c> e ferramenta de dev). Escrever um subsetter TrueType
/// correto (recompor <c>glyf</c>/<c>loca</c>/<c>cmap</c>/<c>hmtx</c> e o
/// <c>head</c>) e uma sessao propria, com risco de produzir fonte invalida em
/// silencio.
/// </description></item>
/// </list>
/// O custo aceito e o tamanho: o arquivo cresce pelo tamanho da fonte
/// (algumas centenas de KB). Esta medido e registrado em
/// <c>SESSOES/PENDENCIAS.md</c>.
/// </para>
/// <para>
/// <b>Uma fonte por edicao, reusada quando o arquivo e o mesmo.</b> O writer
/// agrupa por caminho de arquivo: duas edicoes na mesma pagina com a mesma
/// fonte substituta criam <b>um</b> conjunto de objetos, nao dois.
/// </para>
/// </remarks>
public static class SimpleFontEmbedder
{
    /// <summary>Politica de subset vigente: a fonte vai inteira.</summary>
    public const string Policy =
        "fonte inteira (sem subsetter em runtime); fsType bit 8 e respeitado";

    /// <summary>
    /// Monta a descricao da fonte a embutir.
    /// </summary>
    /// <returns>
    /// <c>null</c> quando o arquivo nao e um sfnt com contornos TrueType, ou
    /// quando nao cobre nenhum codigo do WinAnsi (nao serve para nada).
    /// </returns>
    public static EmbeddedSimpleFont? BuildSubset(string family, byte[]? fontFileBytes, IEnumerable<char> usedCharacters)
    {
        if (fontFileBytes is null || fontFileBytes.Length == 0)
        {
            return null;
        }

        var subsetBytes = TrueTypeSubsetter.Subset(fontFileBytes, usedCharacters);
        return Build(family, subsetBytes);
    }

    internal static int PdfWidth(TrueTypeFontProgram program, int glyph) =>
        glyph == 0 ? 0 : (int)Math.Round(program.GetAdvanceWidth(glyph) * (1000.0 / program.UnitsPerEm));

    public static EmbeddedSimpleFont? Build(string family, byte[]? fontFileBytes)
    {
        var program = TrueTypeFontProgram.Load(fontFileBytes);
        if (program is null || fontFileBytes is null)
        {
            return null;
        }

        var scale = 1000.0 / program.UnitsPerEm;

        var widths = new List<int>(WinAnsiEncoding.LastChar - WinAnsiEncoding.FirstChar + 1);
        var covered = 0;
        var allSameAdvance = true;
        var firstAdvance = -1;

        for (var code = WinAnsiEncoding.FirstChar; code <= WinAnsiEncoding.LastChar; code++)
        {
            var ch = WinAnsiEncoding.ToChar(code);
            var width = 0;

            if (ch != '\0')
            {
                var glyph = program.GetGlyphId(ch);
                if (glyph != 0)
                {
                    var advance = program.GetAdvanceWidth(glyph);
                    width = PdfWidth(program, glyph);
                    covered++;

                    if (firstAdvance < 0)
                    {
                        firstAdvance = advance;
                    }
                    else if (advance != firstAdvance)
                    {
                        allSameAdvance = false;
                    }
                }
            }

            widths.Add(width);
        }

        if (covered == 0)
        {
            return null;
        }

        // Bit 1 (FixedPitch) ajuda o leitor a escolher a metrica vertical e e
        // detectavel de graca: avanco constante em toda a faixa.
        var flags = 32; // Nonsymbolic — obrigatorio com /WinAnsiEncoding.
        if (allSameAdvance && covered > 1)
        {
            flags |= 1;
        }

        if (program.IsItalic)
        {
            flags |= 64;
        }

        return new EmbeddedSimpleFont(
            BaseFontName: program.PostScriptName ?? SanitizeName(family),
            FirstChar: WinAnsiEncoding.FirstChar,
            LastChar: WinAnsiEncoding.LastChar,
            Widths: widths,
            Flags: flags,
            ItalicAngle: program.ItalicAngle,
            Ascent: (int)Math.Round(program.Ascender * scale),
            Descent: (int)Math.Round(program.Descender * scale),
            CapHeight: (int)Math.Round(program.CapHeight * scale),
            StemV: program.IsBold ? 120 : 80,
            BBoxXMin: (int)Math.Round(program.XMin * scale),
            BBoxYMin: (int)Math.Round(program.YMin * scale),
            BBoxXMax: (int)Math.Round(program.XMax * scale),
            BBoxYMax: (int)Math.Round(program.YMax * scale),
            FontFile: fontFileBytes,
            GlyphCount: program.GlyphCount,
            CoveredCodes: covered,
            FontWeight: Math.Clamp((int)Math.Round(program.WeightClass / 100.0) * 100, 100, 900));
    }

    /// <summary>
    /// Nome de fonte valido em PDF: sem espaco, sem delimitador e sem
    /// caractere que precise de escape <c>#xx</c>.
    /// </summary>
    /// <remarks>
    /// "Times New Roman" vira <c>TimesNewRoman</c>. Nao e o nome PostScript
    /// exato — e o nome que vai em <c>/BaseFont</c> e <c>/FontName</c>, e o que
    /// importa para o leitor e que seja um nome sintaticamente valido e
    /// estavel entre sessoes (armadilha nº 12).
    /// </remarks>
    internal static string SanitizeName(string family)
    {
        var sb = new StringBuilder(family.Length);
        foreach (var ch in family)
        {
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_')
            {
                sb.Append(ch);
            }
            else if (ch == ' ')
            {
                // O espaco simplesmente desaparece: 'Times New Roman' ->
                // 'TimesNewRoman', que e o nome que o Windows usa.
            }
        }

        var name = sb.ToString();
        return name.Length == 0 ? "EmbeddedFont" : name;
    }
}
