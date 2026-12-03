using System.Globalization;

namespace PDFStudio.DocumentModel;

/// <summary>
/// Identidade tipografica de uma fonte usada por uma pagina, resolvida a partir
/// do dicionario de recursos (<c>/Resources /Font</c>).
/// </summary>
/// <remarks>
/// <para>
/// A identidade vem do <b>dicionario do PDF</b>, nao do nome que o extrator de
/// texto informa. Medido na S07 em <c>hard-09</c>: o PdfPig 0.1.16 devolve
/// <c>Times-Roman</c> para letras desenhadas com <c>/F2</c>, cujo
/// <c>/BaseFont</c> real e <c>ABCDEE+ArialMT</c>. Confiar no nome do extrator
/// daria uma fonte errada no painel de propriedades e no journal da S11.
/// </para>
/// <para>
/// <see cref="Subtype"/> e <see cref="Encoding"/> sao os valores literais do
/// PDF (<c>Type1</c>, <c>TrueType</c>, <c>Type0</c>, <c>Type3</c>;
/// <c>WinAnsiEncoding</c>, <c>Identity-H</c>, ...), sem traducao: e o vocabulario
/// que o usuario ve no inspetor (S09).
/// </para>
/// </remarks>
public sealed class FontInfo
{
    /// <summary>Nome do recurso como aparece no content stream, sem a barra (<c>F1</c>).</summary>
    public required string ResourceName { get; init; }

    /// <summary>Valor de <c>/BaseFont</c>, incluindo o prefixo de subset quando houver.</summary>
    public string BaseFont { get; init; } = string.Empty;

    /// <summary>Valor de <c>/Subtype</c> do dicionario da fonte.</summary>
    public string Subtype { get; init; } = string.Empty;

    /// <summary>
    /// Descricao de <c>/Encoding</c>: nome (<c>WinAnsiEncoding</c>,
    /// <c>Identity-H</c>, ...), <c>Differences</c> quando o encoding e um
    /// dicionario com diferencas, ou <c>(sem /Encoding)</c>.
    /// </summary>
    public string Encoding { get; init; } = string.Empty;

    /// <summary>Verdadeiro quando a fonte tem <c>/ToUnicode</c>.</summary>
    public bool HasToUnicode { get; init; }

    /// <summary>
    /// Mapa reverso <c>Unicode -&gt; CID</c> extraido do stream <c>/ToUnicode</c>
    /// em fontes <c>Type0</c>, ou <c>null</c> quando nao foi extraido (ex.: fonte
    /// simples ou objeto sintetico de teste sem stream).
    /// </summary>
    public IReadOnlyDictionary<int, ushort>? UnicodeToCid { get; init; }
    public IReadOnlyDictionary<ushort, int>? RecoveredCidText { get; init; }
    public bool HasCidTextMapping => HasToUnicode || RecoveredCidText is { Count: > 0 };

    /// <summary>Deslocamento vertical padrão e exceções do CIDFont, em milésimos de em.</summary>
    public double DefaultVerticalAdvance { get; init; } = -1000;
    public IReadOnlyDictionary<int, byte>? SimpleCharacterCodes { get; init; }
    public IReadOnlyDictionary<int, double>? HorizontalWidths { get; init; }
    public double? DefaultHorizontalWidth { get; init; }
    public IReadOnlyDictionary<ushort, double>? VerticalAdvances { get; init; }
    public bool VerticalMetricsReadable { get; init; }

    /// <summary>
    /// Verdadeiro quando <c>/BaseFont</c> tem prefixo de subset (<c>ABCDEE+</c>),
    /// ou seja: o arquivo guarda apenas os glifos usados, nao a fonte inteira.
    /// </summary>
    public bool IsSubset { get; init; }

    /// <summary>Prefixo de subset sem o <c>+</c> (ex.: <c>ABCDEE</c>), ou vazio.</summary>
    public string SubsetPrefix { get; init; } = string.Empty;

    /// <summary>Verdadeiro quando o <c>/FontDescriptor</c> aponta para um <c>/FontFile*</c>.</summary>
    public bool IsEmbedded { get; init; }

    /// <summary>
    /// Menor codigo coberto por <c>/Widths</c> (<c>/FirstChar</c>), ou <c>-1</c>
    /// quando a fonte nao declara a faixa.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Nao e metadado decorativo: e o sinal de glifo ausente.</b> Num
    /// <b>subset</b> a faixa declara exatamente os codigos que vieram embutidos:
    /// um codigo fora dela nao tem glifo no programa da fonte, e o leitor desenha
    /// <c>.notdef</c> — o quadrado vazio. E exatamente o caso do subset estreito.
    /// </para>
    /// <para>
    /// Medido em <c>hard-09-fontes-std14-subset.pdf</c>: <c>/F2</c> e
    /// <c>/ABCDEE+ArialMT</c> com <c>/FirstChar 32 /LastChar 126</c> e
    /// <b>sem <c>/Widths</c></b> — 'ç' (<c>0xE7</c>) esta fora, e o unico caminho
    /// correto e <b>trocar de fonte</b> (S14), nao reescrever o byte.
    /// </para>
    /// <para>
    /// <b>A faixa e lida independentemente de <c>/Widths</c>.</b> O corpus prova
    /// que os dois nao andam juntos: um produtor pode declarar a faixa e omitir o
    /// array. Amarrar a leitura ao <c>/Widths</c> desligaria a deteccao no proprio
    /// arquivo que ela existe para pegar.
    /// </para>
    /// </remarks>
    public int FirstChar { get; init; } = -1;

    /// <summary>Maior codigo da faixa declarada (<c>/LastChar</c>), ou <c>-1</c>.</summary>
    public int LastChar { get; init; } = -1;

    /// <summary>Verdadeiro quando o dicionario da fonte traz um <c>/Widths</c>.</summary>
    /// <remarks>
    /// Fato sobre o arquivo, sem juizo: as Standard 14 e as fontes com
    /// <c>/Differences</c> frequentemente nao declaram o array. Quem decide se um
    /// codigo tem glifo e <see cref="IsGlyphAbsentFor(int)"/>.
    /// </remarks>
    public bool HasWidths { get; init; }

    /// <summary>
    /// Verdadeiro quando o codigo <b>nao tem glifo</b> na fonte do PDF: e um
    /// <b>subset</b> e o codigo esta fora da faixa declarada.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>O portao e <see cref="IsSubset"/>, nao o <c>/Widths</c>.</b> Num subset
    /// o programa da fonte so carrega os glifos que o produtor usou, e a faixa
    /// declarada e o unico registro disso. Numa fonte <b>completa</b> a mesma
    /// situacao e outra coisa: o codigo fora da faixa ainda tem glifo no programa
    /// — o que falta e a <i>largura</i>, e o texto sai sobreposto. Chamar isso de
    /// "glifo ausente" seria diagnosticar errado, e trocar de fonte nao
    /// consertaria um defeito de avanco.
    /// </para>
    /// <para>
    /// <b>Conservador na duvida:</b> sem <see cref="IsSubset"/>, ou sem faixa
    /// declarada, devolve <c>false</c> e a edicao segue o caminho normal. O lado
    /// seguro e <b>nao</b> recusar — quem edita texto comum nao pode cair em
    /// reconstrucao de fonte por falta de metadado.
    /// </para>
    /// <para>
    /// <b>Limite conhecido.</b> Um subset que declare faixa larga (0-255) e mesmo
    /// assim nao tenha o glifo passa por aqui. Fechar isso exige ler o <c>cmap</c>
    /// do programa embutido — registrado em <c>SESSOES/PENDENCIAS.md</c>.
    /// </para>
    /// </remarks>
    public bool IsGlyphAbsentFor(int code) =>
        IsSubset && FirstChar >= 0 && LastChar >= FirstChar &&
        (code < FirstChar || code > LastChar);

    /// <summary>Chave do arquivo de fonte embutido: <c>FontFile</c>, <c>FontFile2</c> ou <c>FontFile3</c>.</summary>
    public string? EmbeddedFileKey { get; init; }
    public long EmbeddedStreamNumber { get; init; }
    public int EmbeddedStreamGeneration { get; init; }

    /// <summary>Peso declarado em <c>/FontDescriptor /FontWeight</c> (400 quando ausente).</summary>
    public int Weight { get; init; } = 400;

    /// <summary>Verdadeiro para fontes "Standard 14" (Helvetica, Times, Courier, Symbol, ZapfDingbats) sem arquivo embutido.</summary>
    public bool IsStandard14 { get; init; }

    /// <summary>Referencia indireta do dicionario da fonte (<c>6 0 R</c>), quando conhecida.</summary>
    public string? Reference { get; init; }

    /// <summary>Verdadeiro para fontes <c>Type3</c> (glifos desenhados por procedimento).</summary>
    public bool IsType3 => string.Equals(Subtype, "Type3", StringComparison.Ordinal);

    /// <summary>
    /// Estado de embutimento, na forma que o inspetor (S09) e a edicao (S11)
    /// precisam — nao como um booleano.
    /// </summary>
    /// <remarks>
    /// <b>Armadilha nº 11 da S09.</b> O caso que mais engana e
    /// <see cref="FontEmbeddingState.Missing"/>: um PDF com <c>ABCDEE+ArialMT</c>
    /// e sem <c>/FontFile2</c> <b>parece</b> ter fonte embutida (tem nome de
    /// subset) e nao tem. O contrario tambem vale:
    /// <see cref="FontEmbeddingState.Standard14"/> nao e defeito, e sim o
    /// comportamento exigido pela spec.
    /// </remarks>
    public FontEmbeddingState EmbeddingState
    {
        get
        {
            // Type3 nao tem arquivo de fonte: os glifos SAO procedimentos de
            // desenho dentro do PDF. Perguntar "esta embutida?" nao se aplica.
            if (IsType3)
            {
                return FontEmbeddingState.NotApplicable;
            }

            if (IsEmbedded)
            {
                return IsSubset ? FontEmbeddingState.EmbeddedSubset : FontEmbeddingState.Embedded;
            }

            return IsStandard14 ? FontEmbeddingState.Standard14 : FontEmbeddingState.Missing;
        }
    }

    /// <summary>Verdadeiro para fontes compostas (<c>Type0</c>/CID).</summary>
    public bool IsCid => string.Equals(Subtype, "Type0", StringComparison.Ordinal);

    /// <summary>Negrito, pelo <c>/FontDescriptor</c> ou pelo peso.</summary>
    public bool IsBold => Weight >= 600;

    /// <summary>Italico, pelo angulo de inclinacao declarado.</summary>
    public bool IsItalic { get; init; }

    /// <summary>Angulo de inclinacao (<c>/ItalicAngle</c>); 0 quando ausente.</summary>
    public double ItalicAngle { get; init; }

    /// <summary>Sentido de escrita inferido do encoding (Identity-V = vertical).</summary>
    public WritingMode WritingMode =>
        Encoding.Contains("Identity-V", StringComparison.OrdinalIgnoreCase)
            ? WritingMode.Vertical
            : WritingMode.Horizontal;

    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"/{ResourceName} {BaseFont} ({Subtype}, {Encoding}{(IsSubset ? ", subset" : string.Empty)}{(IsEmbedded ? ", embutida" : ", nao embutida")})");
}
