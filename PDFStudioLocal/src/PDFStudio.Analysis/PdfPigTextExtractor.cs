using PDFStudio.Core.Pdf;
using UglyToad.PdfPig;

namespace PDFStudio.Analysis;

/// <summary>
/// Extrator de texto baseado em PdfPig (Apache-2.0).
/// </summary>
/// <remarks>
/// <para>
/// <b>O resultado sai sempre no espaco do MediaBox, sem rotacao</b>, mesmo
/// quando a pagina tem <c>/Rotate 90</c>. Isso e uma decisao, nao um acaso.
/// </para>
/// <para>
/// Medido na S06 com uma A4 com <c>/Rotate 90</c>: o PdfPig devolve
/// <c>Page.Width/Height</c> ja trocados (841,9 x 595,3) e as letras no espaco
/// da pagina exibida, com <c>TextOrientation = Rotate90</c>. Duas consequencias:
/// <list type="bullet">
/// <item><c>Page.GetWords()</c> deixa de agrupar: 127 "palavras" de uma letra
/// cada, contra 18 palavras na mesma pagina sem rotacao.</item>
/// <item><c>Letter.BoundingBox</c> fica desencontrado: a caixa vem ancorada no
/// canto superior do glifo e com largura/altura do glifo <i>nao</i> girado —
/// cerca de um corpo de letra fora do lugar.</item>
/// </list>
/// Os pontos da linha de base (<c>StartBaseLine</c>/<c>EndBaseLine</c>), porem,
/// sao girados exatamente como o PDFium desenha. Entao o caminho seguro e:
/// desfazer a rotacao nesses pontos e agrupar as palavras no espaco sem
/// rotacao, onde a regra de "mesma linha de base" volta a funcionar.
/// </para>
/// <para>
/// Quem converte essas caixas para pixels e a <see cref="PageGeometry"/>, que
/// aplica a rotacao uma unica vez.
/// </para>
/// </remarks>
public sealed class PdfPigTextExtractor : IPageTextExtractor, IDisposable
{
    private readonly string _filePath;
    private PdfDocument? _document;

    public PdfPigTextExtractor(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
    }

    public int PageCount => EnsureDocument().NumberOfPages;

    public int GetPageRotation(int pageIndex)
    {
        // PageRotationDegrees e um struct com Value em graus; nao e enum.
        return Normalize((int)EnsureDocument().GetPage(pageIndex + 1).Rotation.Value);
    }

    public PageText Extract(int pageIndex)
    {
        var page = EnsureDocument().GetPage(pageIndex + 1);

        var rotation = Normalize((int)page.Rotation.Value);
        var displayedWidth = page.Width;
        var displayedHeight = page.Height;

        // O PdfPig ja entrega o tamanho exibido (com rotacao). O MediaBox e o
        // mesmo par com os eixos trocados quando a rotacao e 90 ou 270.
        var mediaWidth = rotation is 90 or 270 ? displayedHeight : displayedWidth;
        var mediaHeight = rotation is 90 or 270 ? displayedWidth : displayedHeight;

        if (mediaWidth <= 0 || mediaHeight <= 0)
        {
            return new PageText(pageIndex, Array.Empty<WordBox>());
        }

        // Escala 1: aqui trabalha-se em pontos; o zoom e aplicado depois.
        var toMedia = new PageGeometry(mediaWidth, mediaHeight, rotation, 1.0);

        var letters = new List<UnrotatedLetter>(page.Letters.Count);

        foreach (var letter in page.Letters)
        {
            // O PdfPig usa Y para cima; a geometria usa Y para baixo.
            var start = toMedia.ToPoints(
                letter.StartBaseLine.X, displayedHeight - letter.StartBaseLine.Y);
            var end = toMedia.ToPoints(
                letter.EndBaseLine.X, displayedHeight - letter.EndBaseLine.Y);

            // A caixa do glifo vem com as medidas sem rotacao (verificado nas
            // quatro rotacoes), entao a altura serve como esta.
            var height = letter.BoundingBox.Height;
            if (height <= 0)
            {
                height = letter.FontSize;
            }

            letters.Add(new UnrotatedLetter(letter.Value, start, end, height));
        }

        var words = GroupIntoWords(letters);

        return new PageText(pageIndex, words, mediaWidth, mediaHeight, rotation);
    }

    /// <summary>
    /// Junta letras em palavras no espaco sem rotacao, onde a linha de base e
    /// horizontal e a regra de agrupamento e simples.
    /// </summary>
    private static List<WordBox> GroupIntoWords(List<UnrotatedLetter> letters)
    {
        var words = new List<WordBox>(Math.Max(1, letters.Count / 5));

        // Ordem de leitura: de cima para baixo (Y maior primeiro) e, na mesma
        // linha, da esquerda para a direita.
        letters.Sort(static (a, b) =>
        {
            var byLine = b.Start.Y.CompareTo(a.Start.Y);
            return byLine != 0 ? byLine : a.Start.X.CompareTo(b.Start.X);
        });

        var buffer = new List<UnrotatedLetter>(8);

        for (var i = 0; i < letters.Count; i++)
        {
            var letter = letters[i];
            buffer.Add(letter);

            var next = i + 1 < letters.Count ? letters[i + 1] : (UnrotatedLetter?)null;
            if (next is not null && IsSameWord(letter, next.Value))
            {
                continue;
            }

            var text = BuildWordText(buffer);
            if (text.Length > 0)
            {
                words.Add(new WordBox(text, Bounds(buffer)));
            }

            buffer.Clear();
        }

        return words;
    }

    /// <summary>Caixa da palavra: uniao das linhas de base das letras.</summary>
    private static PdfRect Bounds(IReadOnlyList<UnrotatedLetter> letters)
    {
        var left = double.MaxValue;
        var right = double.MinValue;
        var bottom = double.MaxValue;
        var height = 0.0;

        foreach (var letter in letters)
        {
            left = Math.Min(left, Math.Min(letter.Start.X, letter.End.X));
            right = Math.Max(right, Math.Max(letter.Start.X, letter.End.X));
            bottom = Math.Min(bottom, Math.Min(letter.Start.Y, letter.End.Y));
            height = Math.Max(height, letter.Height);
        }

        if (left > right)
        {
            return PdfRect.Empty;
        }

        return new PdfRect(left, bottom, right - left, height);
    }

    /// <summary>
    /// Letra e letra seguinte pertencem a mesma palavra?
    /// </summary>
    private static bool IsSameWord(UnrotatedLetter current, UnrotatedLetter next)
    {
        if (next.Value is null || char.IsWhiteSpace(next.Value[0]))
        {
            return false;
        }

        if (current.Value is null || char.IsWhiteSpace(current.Value[0]))
        {
            return false;
        }

        // Mesma linha: a linha de base nao pode variar mais que meio corpo.
        if (Math.Abs(current.Start.Y - next.Start.Y) > Math.Max(current.Height, next.Height) * 0.5)
        {
            return false;
        }

        // Espaco horizontal grande demais => palavra nova.
        var gap = Math.Min(next.Start.X, next.End.X) - Math.Max(current.Start.X, current.End.X);
        var body = Math.Max(current.Height, next.Height);

        return gap <= body * 0.35;
    }

    private static string BuildWordText(IReadOnlyList<UnrotatedLetter> letters)
    {
        var builder = new System.Text.StringBuilder(letters.Count);
        foreach (var letter in letters)
        {
            if (string.IsNullOrEmpty(letter.Value))
            {
                continue;
            }

            var ch = letter.Value[0];
            if (char.IsWhiteSpace(ch))
            {
                continue;
            }

            builder.Append(ch);
        }

        return builder.ToString();
    }

    private static int Normalize(int rotation)
    {
        var normalized = ((rotation % 360) + 360) % 360;
        return normalized is 0 or 90 or 180 or 270 ? normalized : 0;
    }

    private PdfDocument EnsureDocument() => _document ??= PdfDocument.Open(_filePath);

    public void Dispose()
    {
        _document?.Dispose();
        _document = null;
    }

    /// <summary>Uma letra ja no espaco do MediaBox (sem rotacao).</summary>
    private readonly record struct UnrotatedLetter(
        string? Value, PdfPoint Start, PdfPoint End, double Height);
}
