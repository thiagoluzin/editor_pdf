using System.Globalization;
using System.Text;

namespace PDFStudio.Tests.Unit.Support;

/// <summary>
/// A parte de <b>texto</b> do <see cref="SyntheticPdf"/>: paginas com linhas em
/// posicao e corpo conhecidos, para exercitar o motor de layout (S21).
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que isto existe.</b> O corpus real nao tem <b>nenhuma</b> amostra
/// multicoluna nem de cabecalho/rodape repetido — e sao dois itens do DoD da
/// S21. Depender do LibreOffice para gerar essas amostras seria pior: o proprio
/// escopo proibe usar o LibreOffice como conversor, e um gerador externo nao
/// deixa a posicao de cada linha sob controle do teste. Aqui a linha esta onde o
/// teste disse que ela esta.
/// </para>
/// <para>
/// <b>Fonte padrao 14, sem embutir.</b> <c>Helvetica</c> e
/// <c>Helvetica-Bold</c> com <c>/WinAnsiEncoding</c> bastam: o PDF fica com
/// poucos KB, o PdfPig le o texto sem <c>/ToUnicode</c> (e o caso que a S21
/// precisa, nao o contrario) e acentos em Latin-1 passam. Fonte embutida traria
/// um <c>FontFile</c> que nao muda nada no que os testes medem.
/// </para>
    /// <para>
    /// <b>Um <c>Tj</c> por linha e o caso facil; um por glifo e o caso real.</b> O
    /// Word emite poucos objetos por linha, mas o Chromium emite <b>um por
    /// glifo</b> — foi medido na S21: 219 objetos numa unica pagina de
    /// <c>real-01</c>. O parametro <c>oneOperatorPerGlyph</c> existe para que a
    /// reconstrucao de linha seja testada contra o caso dificil, e nao so contra o
    /// facil.
    /// </para>
    /// <para>
    /// <b>No modo por glifo a fonte e <c>Courier</c>, e isso e medido, nao
    /// estetico.</b> Para emitir um glifo por operador e preciso avancar a pena
    /// depois de cada um, e o avanco tem de ser <b>exatamente</b> a largura da
    /// caixa que o leitor vai calcular — senao o motor de layout ve uma lacuna
    /// entre dois caracteres da mesma palavra e insere um espaco no meio dela. A
    /// Helvetica e proporcional: um avanco fixo de <c>0,5 em</c> deixa lacunas de
    /// ate <c>3,06 pt</c> (depois de um <c>i</c>, que mede 0,222 em, com corpo
    /// 11) contra um limiar de <c>0,28 x 11 = 3,08 pt</c> — o teste passaria por
    /// <b>0,02 pt</b> de margem, e a primeira mudanca de limiar o derrubaria sem
    /// que nada de real tivesse piorado. O Courier mede <c>0,6 em</c> em todo
    /// caractere: avanco e largura coincidem, a lacuna e zero por construcao.
    /// </para>
    /// </remarks>
internal static partial class SyntheticPdf
{
    /// <summary>Largura do A4 em pontos (595 x 842 e o arredondamento usual).</summary>
    public const double A4Width = 595;

    /// <summary>Altura do A4 em pontos.</summary>
    public const double A4Height = 842;

    /// <summary>
    /// Uma linha de texto, na posicao e no corpo que o teste escolheu.
    /// </summary>
    /// <param name="X">Posicao X da <b>origem da linha</b> (o inicio do texto), em pontos.</param>
    /// <param name="Y">Linha de base, em pontos, com o Y crescendo para cima (convencao do PDF).</param>
    /// <param name="Text">Texto da linha.</param>
    /// <param name="FontSize">Corpo em pontos.</param>
    /// <param name="Bold">Usa <c>/F2</c> (Helvetica-Bold) em vez de <c>/F1</c>.</param>
    public readonly record struct TextLine(
        double X,
        double Y,
        string Text,
        double FontSize = 11,
        bool Bold = false);

    /// <summary>PDF de uma pagina com as linhas dadas.</summary>
    public static byte[] BuildText(
        IReadOnlyList<TextLine> lines,
        double width = A4Width,
        double height = A4Height,
        bool oneOperatorPerGlyph = false) =>
        BuildText([lines], width, height, oneOperatorPerGlyph);

    /// <summary>
    /// PDF com as paginas dadas, cada uma com as suas linhas.
    /// </summary>
    /// <param name="pages">Uma lista de linhas por pagina.</param>
    /// <param name="width">Largura da pagina em pontos.</param>
    /// <param name="height">Altura da pagina em pontos.</param>
    /// <param name="oneOperatorPerGlyph">
    /// Quando verdadeiro, cada caractere vira um <c>Tj</c> proprio, como o
    /// Chromium faz. O texto reconstruido tem de ser o mesmo.
    /// </param>
    public static byte[] BuildText(
        IReadOnlyList<IReadOnlyList<TextLine>> pages,
        double width = A4Width,
        double height = A4Height,
        bool oneOperatorPerGlyph = false)
    {
        ArgumentNullException.ThrowIfNull(pages);

        var pageCount = pages.Count;
        var firstContent = 6 + pageCount;
        var fontRegular = 3 + pageCount;
        var fontBold = 4 + pageCount;
        var fontMono = 5 + pageCount;

        var kids = string.Join(' ', Enumerable.Range(0, pageCount).Select(i => $"{3 + i} 0 R"));

        var bodies = new List<(int Num, byte[] Body)>
        {
            (1, Latin1("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, Latin1($"<< /Type /Pages /Kids [{kids}] /Count {pageCount} >>")),
        };

        for (var i = 0; i < pageCount; i++)
        {
            bodies.Add((3 + i, Latin1(
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {Num(width)} {Num(height)}] " +
                $"/Resources << /Font << /F1 {fontRegular} 0 R /F2 {fontBold} 0 R /F3 {fontMono} 0 R >> >> " +
                $"/Contents {firstContent + i} 0 R >>")));
        }

        bodies.Add((fontRegular, Latin1(
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")));

        bodies.Add((fontBold, Latin1(
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>")));

        bodies.Add((fontMono, Latin1(
            "<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding " +
            CourierWidths + " >>")));

        for (var i = 0; i < pageCount; i++)
        {
            var content = Latin1(ContentOf(pages[i], oneOperatorPerGlyph));
            bodies.Add((firstContent + i, Stream($"<< /Length {content.Length} >>", content)));
        }

        return Write(bodies);
    }

    /// <summary>Avanco de cada caractere do Courier, em ems (0,6 em para todo glifo).</summary>
    private const double CourierAdvanceEm = 0.6;

    /// <summary>
    /// <c>/Widths</c> da fonte monoespacejada: 0,6 em para todo codigo de 32 a 255.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Declarar a tabela e realista, mas NAO faz o leitor medir o avanco.</b>
    /// Foi medido: com ou sem <c>/Widths</c>, o PdfPig devolve a caixa do objeto
    /// pela <b>tinta</b> das letras — <c>1,56 pt</c> para <c>:</c> e <c>.</c>
    /// (dois pontos e um ponto), <c>5,57 pt</c> para <c>a</c>, <c>6,6 pt</c> para
    /// o espaco. A tabela fica porque todo PDF real de fonte embutida a traz, e
    /// omiti-la seria uma fixture mais pobre do que o mundo.
    /// </para>
    /// <para>
    /// <b>Consequencia, e ela esta registrada em <c>PENDENCIAS.md</c>:</b> com
    /// <b>um objeto por glifo</b>, um caractere de tinta estreita no fim de um
    /// objeto deixa uma lacuna ate o proximo de <c>6,6 - 1,56 = 5,04 pt</c> em
    /// alguns pares — acima do limiar de espaco do motor
    /// (<c>0,28 x 11 = 3,08 pt</c>) — e o texto sai <c>"aco : i ."</c>. Isso
    /// <b>nao acontece no corpus</b>: varridas as 109 linhas dos 24 PDFs, nenhuma
    /// tem espaco espurio. O motivo e que nenhum produtor real isola um
    /// <c>:</c> ou um <c>.</c> num objeto proprio — o Chromium emite runs de
    /// estilo (a linha medida de <c>real-01</c> sai em 3 objetos, um deles com 56
    /// letras, e o <c>:</c> esta dentro dele). O modo por glifo desta fixture
    /// continua valendo para o que ela mede — N objetos na mesma linha de base
    /// viram <b>uma</b> linha — e os textos dela evitam a pontuacao isolada.
    /// </para>
    /// </remarks>
    private static readonly string CourierWidths =
        "/FirstChar 32 /LastChar 255 /Widths [" +
        string.Join(' ', Enumerable.Repeat("600", 255 - 32 + 1)) + "]";

    private static string ContentOf(IReadOnlyList<TextLine> lines, bool oneOperatorPerGlyph)
    {
        var sb = new StringBuilder();

        foreach (var line in lines)
        {
            // No modo por glifo a fonte tem de ser a monoespacejada: ver o
            // comentario da classe.
            var font = oneOperatorPerGlyph ? "/F3 " : line.Bold ? "/F2 " : "/F1 ";

            sb.Append("BT ").Append(font)
              .Append(Num(line.FontSize)).Append(" Tf ")
              .Append(Num(line.X)).Append(' ').Append(Num(line.Y)).Append(" Td ");

            if (!oneOperatorPerGlyph)
            {
                sb.Append('(').Append(Escape(line.Text)).Append(") Tj ");
            }
            else
            {
                var advance = line.FontSize * CourierAdvanceEm;

                for (var i = 0; i < line.Text.Length; i++)
                {
                    sb.Append('(').Append(Escape(line.Text[i].ToString())).Append(") Tj ");

                    if (i < line.Text.Length - 1)
                    {
                        sb.Append(Num(advance)).Append(" 0 Td ");
                    }
                }
            }

            sb.Append("ET\n");
        }

        return sb.ToString();
    }

    /// <summary>Numero no formato que o PDF espera: ponto decimal, sem separador de milhar.</summary>
    private static string Num(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>
    /// Escapa o que quebraria a string literal do PDF.
    /// </summary>
    /// <remarks>
    /// <b>Parentese sem escape nao da erro: ele desloca o texto em silencio.</b>
    /// Um <c>)</c> cru fecha a string antes da hora e o resto da linha vira
    /// operador; o leitor nao reclama e o teste medeia outra coisa.
    /// </remarks>
    private static string Escape(string text)
    {
        if (!text.Any(c => c is '(' or ')' or '\\'))
        {
            return text;
        }

        var sb = new StringBuilder(text.Length + 4);
        foreach (var c in text)
        {
            if (c is '(' or ')' or '\\')
            {
                sb.Append('\\');
            }

            sb.Append(c);
        }

        return sb.ToString();
    }
}
