using System.Globalization;
using System.Text;
using PDFStudio.DocumentModel;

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
    string Text);

/// <summary>O texto invisivel de uma pagina (S19).</summary>
public sealed record SearchablePageText(int PageIndex, IReadOnlyList<SearchableTextLine> Lines);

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
    public static SearchablePageText FromOcr(OcrPage page, double pageWidthPt, double pageHeightPt)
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
            if (!objeto.HasText)
            {
                continue;
            }

            linhas.Add(new SearchableTextLine(
                X: objeto.X * escala,
                BaselineY: pageHeightPt - (objeto.Baseline * escala),
                Width: objeto.Width * escala,
                FontSize: Math.Max(1.0, objeto.FontSizeEstimate * escala),
                Text: objeto.Text));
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

    /// <summary>
    /// Verdadeiro quando o content stream e uma camada pesquisavel nossa.
    /// </summary>
    /// <remarks>
    /// A marca tem de estar no <b>comeco</b> do stream (tolerando espaco em
    /// branco antes). Procurar a marca em qualquer posicao classificaria como
    /// nossa uma pagina que apenas <i>mencione</i> o texto — por exemplo um PDF
    /// deste proprio projeto cujo conteudo foi colado dentro de outro.
    /// </remarks>
    public static bool IsOcrLayer(ReadOnlySpan<byte> contentStream)
    {
        var i = 0;
        while (i < contentStream.Length && IsPdfWhitespace(contentStream[i]))
        {
            i++;
        }

        var marca = Encoding.ASCII.GetBytes(LayerMarker);
        if (contentStream.Length - i < marca.Length)
        {
            return false;
        }

        return contentStream.Slice(i, marca.Length).SequenceEqual(marca);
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
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentException.ThrowIfNullOrWhiteSpace(fontResourceName);

        var sb = new StringBuilder();
        sb.Append(LayerMarker).Append('\n');
        sb.Append("q\n");
        foreach (var linha in lines)
        {
            if (linha.Text.Length == 0)
            {
                continue;
            }

            sb.Append(CultureInfo.InvariantCulture, $"BT\n/{fontResourceName} {linha.FontSize:0.###} Tf\n");
            sb.Append("3 Tr\n");

            var escala = EscalaHorizontal(linha);
            if (Math.Abs(escala - 100.0) > 0.5)
            {
                sb.Append(CultureInfo.InvariantCulture, $"{escala:0.##} Tz\n");
            }

            sb.Append(CultureInfo.InvariantCulture, $"{linha.X:0.###} {linha.BaselineY:0.###} Td\n");
            sb.Append('(').Append(Escapar(linha.Text)).Append(") Tj\n");
            sb.Append("ET\n");
        }

        sb.Append("Q\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    /// <summary>
    /// Escala horizontal para o texto ocupar <see cref="SearchableTextLine.Width"/>.
    /// </summary>
    /// <remarks>
    /// A largura natural e <b>estimada</b> em 0,5 em por caractere, que e a
    /// media da Helvetica. Nao e exato, e nao precisa ser: o texto e invisivel e
    /// o destaque da busca tolera alguns pontos. O que o limite evita e o
    /// absurdo — um <c>Tz</c> de 5% ou de 800% por uma estimativa ruim, que
    /// produziria destaque de tamanho ridiculo.
    /// </remarks>
    private static double EscalaHorizontal(SearchableTextLine linha)
    {
        var natural = 0.5 * linha.FontSize * Math.Max(1, linha.Text.Length);
        if (natural <= 0 || linha.Width <= 0)
        {
            return 100.0;
        }

        return Math.Clamp((linha.Width / natural) * 100.0, 20.0, 300.0);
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
