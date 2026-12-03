using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using System.Text;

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
    private PdfFileReader? _reader;
    private IDisposable? _revision;

    public PdfPigTextExtractor(string filePath) : this(filePath, null) { }

    private readonly bool _readStyles;

    public PdfPigTextExtractor(string filePath, IDisposable? revision, bool readStyles = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
        _revision = revision;
        _readStyles = readStyles;
    }

    public int PageCount => EnsureDocument().NumberOfPages;
    internal bool IsEncrypted => EnsureDocument().IsEncrypted;

    public int GetPageRotation(int pageIndex)
    {
        // PageRotationDegrees e um struct com Value em graus; nao e enum.
        return Normalize((int)EnsureDocument().GetPage(pageIndex + 1).Rotation.Value);
    }

    public PageText Extract(int pageIndex) => Extract(pageIndex, out _);

    internal PageText Extract(int pageIndex, out PageGeometry geometry, Action<WordBox, int[]>? indexGlyphs = null)
    {
        var document = EnsureDocument();
        var page = document.GetPage(pageIndex + 1);
        var frame = PdfPageDisplayFrame.Read(document, page);
        var rotation = frame.Rotation;
        var displayedWidth = rotation is 90 or 270 ? frame.Crop.Height : frame.Crop.Width;
        var displayedHeight = rotation is 90 or 270 ? frame.Crop.Width : frame.Crop.Height;

        // O PdfPig ja entrega o tamanho exibido (com rotacao). O MediaBox e o
        // mesmo par com os eixos trocados quando a rotacao e 90 ou 270.
        var mediaWidth = rotation is 90 or 270 ? displayedHeight : displayedWidth;
        var mediaHeight = rotation is 90 or 270 ? displayedWidth : displayedHeight;

        if (mediaWidth <= 0 || mediaHeight <= 0)
        {
            geometry = default;
            return new PageText(pageIndex, Array.Empty<WordBox>());
        }

        // Escala 1: aqui trabalha-se em pontos; o zoom e aplicado depois.
        geometry = new PageGeometry(mediaWidth, mediaHeight, rotation, 1.0);

        var letters = new List<UnrotatedLetter>(page.Letters.Count);
        var replacements = new Dictionary<Letter, SelectionReplacement>(ReferenceEqualityComparer.Instance);
        foreach (var marked in page.GetMarkedContents()) Index(marked, null);
        void Index(MarkedContentElement element, SelectionReplacement? inherited)
        {
            var span = inherited ?? (element.ActualText is { } text ? new SelectionReplacement(text) : null);
            if (span is not null)
                foreach (var glyph in element.Letters) replacements[glyph] = span;
            foreach (var child in element.Children) Index(child, span);
        }

        for (int glyph = 0; glyph < page.Letters.Count; glyph++)
        {
            var letter = page.Letters[glyph];
            // O PdfPig usa Y para cima; a geometria usa Y para baixo.
            var start = geometry.ToPoints(
                letter.StartBaseLine.X + frame.FromExtractor.E, displayedHeight - letter.StartBaseLine.Y - frame.FromExtractor.F);
            var end = geometry.ToPoints(
                letter.EndBaseLine.X + frame.FromExtractor.E, displayedHeight - letter.EndBaseLine.Y - frame.FromExtractor.F);

            // A caixa do glifo vem com as medidas sem rotacao (verificado nas
            // quatro rotacoes), entao a altura serve como esta.
            var height = letter.BoundingBox.Height;
            if (height <= 0)
            {
                height = letter.FontSize;
            }

            SelectionTypeface? style = null;
            if (_readStyles)
            {
                string face = letter.FontName ?? "";
                bool bold = letter.FontDetails.IsBold || letter.FontDetails.Weight >= 600 || face.Contains("Bold", StringComparison.OrdinalIgnoreCase);
                bool italic = letter.FontDetails.IsItalic || face.Contains("Italic", StringComparison.OrdinalIgnoreCase) || face.Contains("Oblique", StringComparison.OrdinalIgnoreCase);
                style = new(face, letter.PointSize, bold, italic, PdfAnalyzer.TryToModelColor(letter.FillColor, out _));
            }
            letters.Add(new UnrotatedLetter(letter.Value, start, end, height, style, replacements.GetValueOrDefault(letter), glyph));
        }

        // Horizontal blocks can be spatially sorted. For rotated text, retain the
        // PDF's glyph sequence and measure advances along the writing direction.
        var words = new List<WordBox>();
        for (int start = 0; start < letters.Count;)
        {
            bool horizontal = letters[start].Horizontal;
            int end = start + 1;
            while (end < letters.Count && letters[end].Horizontal == horizontal) end++;
            var block = start == 0 && end == letters.Count ? letters : letters.GetRange(start, end - start);
            words.AddRange(GroupIntoWords(block, horizontal, indexGlyphs));
            start = end;
        }

        return new PageText(pageIndex, words, mediaWidth, mediaHeight, rotation);
    }

    /// <summary>
    /// Junta letras em palavras no espaco sem rotacao, onde a linha de base e
    /// horizontal e a regra de agrupamento e simples.
    /// </summary>
    private static List<WordBox> GroupIntoWords(List<UnrotatedLetter> letters, bool horizontal, Action<WordBox,int[]>? indexGlyphs)
    {
        var words = new List<WordBox>(Math.Max(1, letters.Count / 5));

        // Ordem de leitura: de cima para baixo (Y maior primeiro) e, na mesma
        // linha, da esquerda para a direita.
        if (horizontal) letters.Sort(static (a, b) =>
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
                var span = buffer[0].Replacement;
                if (span is not null) span.WordCount++;
                var logical = span?.LogicalWord(text) ?? text;
                var runs = buffer[0].Style is null ? null : StyledRuns(buffer);
                if (logical != text && runs is { Count: > 0 })
                    runs = runs.Count == 1 ? [new(logical, runs[0].Style)] : LogicalRuns(buffer, logical);
                var bounds = Bounds(buffer);
                var quad = OrientedBounds(buffer);
                var word = new WordBox(logical,bounds) { Runs = runs, Replacement = span, OrientedBounds = quad,
                    CharacterPositions = CharacterPositions(buffer,text,logical,bounds,quad) };
                words.Add(word);
                indexGlyphs?.Invoke(word, buffer.Where(l => !string.IsNullOrWhiteSpace(l.Value)).Select(l => l.Glyph).ToArray());
            }

            buffer.Clear();
        }

        return words;
    }

    private static double[]? CharacterPositions(List<UnrotatedLetter> letters, string visual, string logical, PdfRect bounds, ModelQuad? quad)
    {
        if (visual.Length == 0) return null;
        var a = quad?.P0 ?? new ModelPoint(bounds.Left,bounds.Bottom);
        var b = quad?.P1 ?? new ModelPoint(bounds.Right,bounds.Bottom);
        double dx = b.X-a.X, dy = b.Y-a.Y, denominator = dx*dx + dy*dy;
        if (denominator <= 0) return null;
        double Project(PdfPoint p) => Math.Clamp(((p.X-a.X)*dx + (p.Y-a.Y)*dy)/denominator,0,1);
        var positions = new double[logical.Length+1];
        bool reverse = logical != visual && logical.Any(c => c is >= '\u0590' and <= '\u08ff');
        int offset = 0;
        foreach (var letter in reverse ? letters.AsEnumerable().Reverse() : letters)
        {
            int units = letter.Value?.Count(c => !char.IsWhiteSpace(c)) ?? 0;
            if (units == 0) continue;
            if (offset + units > logical.Length) return null;
            double from = Project(reverse ? letter.End : letter.Start), to = Project(reverse ? letter.Start : letter.End);
            for (int n=0;n<units;n++) positions[offset++] = from + (to-from)*n/units;
            positions[offset] = to;
        }
        return offset == logical.Length ? positions : null;
    }

    private static List<StyledWordRun> StyledRuns(List<UnrotatedLetter> letters)
    {
        var runs = new List<StyledWordRun>();
        var text = new System.Text.StringBuilder();
        SelectionTypeface? previous = null;
        foreach (var letter in letters)
        {
            if (string.IsNullOrWhiteSpace(letter.Value) || letter.Style is null) continue;
            if (previous != letter.Style && previous is not null)
            {
                runs.Add(new(text.ToString(), previous));
                text.Clear();
            }
            foreach (char ch in letter.Value) if (!char.IsWhiteSpace(ch)) text.Append(ch);
            previous = letter.Style;
        }
        if (previous is not null) runs.Add(new(text.ToString(), previous));
        return runs;
    }

    private static List<StyledWordRun> LogicalRuns(List<UnrotatedLetter> visual, string logical)
    {
        var byCharacter = new Dictionary<Rune, Queue<SelectionTypeface>>();
        for (int i = visual.Count - 1; i >= 0; i--)
        {
            if (visual[i].Style is not { } style) continue;
            foreach (var rune in (visual[i].Value ?? "").EnumerateRunes())
            {
                if (!byCharacter.TryGetValue(rune, out var queue)) byCharacter[rune] = queue = new();
                queue.Enqueue(style);
            }
        }
        var ordered = new List<UnrotatedLetter>();
        foreach (var rune in logical.EnumerateRunes())
        {
            var style = byCharacter.TryGetValue(rune, out var queue) && queue.TryDequeue(out var found) ? found : visual[0].Style;
            ordered.Add(visual[0] with { Value = rune.ToString(), Style = style });
        }
        return StyledRuns(ordered);
    }

    /// <summary>Caixa da palavra: uniao das linhas de base das letras.</summary>
    private static PdfRect Bounds(IReadOnlyList<UnrotatedLetter> letters)
    {
        var left = double.MaxValue;
        var right = double.MinValue;
        var bottom = double.MaxValue;
        var top = double.MinValue;

        foreach (var letter in letters)
        {
            var (dx, dy) = letter.Direction;
            double offsetX = -dy * letter.Height, offsetY = dx * letter.Height;
            left = Math.Min(left, Math.Min(letter.Start.X, letter.End.X) + Math.Min(0, offsetX));
            right = Math.Max(right, Math.Max(letter.Start.X, letter.End.X) + Math.Max(0, offsetX));
            bottom = Math.Min(bottom, Math.Min(letter.Start.Y, letter.End.Y) + Math.Min(0, offsetY));
            top = Math.Max(top, Math.Max(letter.Start.Y, letter.End.Y) + Math.Max(0, offsetY));
        }

        if (left > right)
        {
            return PdfRect.Empty;
        }

        return new PdfRect(left, bottom, right - left, top - bottom);
    }

    private static ModelQuad? OrientedBounds(IReadOnlyList<UnrotatedLetter> letters)
    {
        if(letters[0].Horizontal) return null;
        var (ux,uy)=letters[0].Direction;
        double left=double.PositiveInfinity,right=double.NegativeInfinity,bottom=left,top=right;
        void Include(double x,double y)
        {
            double along=ux*x+uy*y, across=-uy*x+ux*y;
            left=Math.Min(left,along); right=Math.Max(right,along);
            bottom=Math.Min(bottom,across); top=Math.Max(top,across);
        }
        foreach(var letter in letters)
        {
            var (dx,dy)=letter.Direction;
            foreach(var p in new[]{letter.Start,letter.End})
            {
                Include(p.X,p.Y);
                Include(p.X-dy*letter.Height,p.Y+dx*letter.Height);
            }
        }
        ModelPoint PointAt(double u,double v)=>new(ux*u-uy*v,uy*u+ux*v);
        return new(PointAt(left,top),PointAt(right,top),PointAt(right,bottom),PointAt(left,bottom));
    }

    /// <summary>
    /// Letra e letra seguinte pertencem a mesma palavra?
    /// </summary>
    private static bool IsSameWord(UnrotatedLetter current, UnrotatedLetter next)
    {
        if (current.Replacement != next.Replacement) return false;
        if (string.IsNullOrEmpty(next.Value) || char.IsWhiteSpace(next.Value[0]))
        {
            return false;
        }

        if (string.IsNullOrEmpty(current.Value) || char.IsWhiteSpace(current.Value[0]))
        {
            return false;
        }

        var body = Math.Max(current.Height, next.Height);
        var (dx, dy) = current.Direction;
        var (nx, ny) = next.Direction;
        double x = next.Start.X - current.End.X, y = next.Start.Y - current.End.Y;
        double gap = x * dx + y * dy;
        return dx * nx + dy * ny > 0.98 && Math.Abs(y * dx - x * dy) <= body * 0.5
            && gap <= body * 0.35 && (current.Horizontal || gap >= -body * 0.5);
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

            foreach (char ch in letter.Value)
                if (!char.IsWhiteSpace(ch)) builder.Append(ch);
        }

        return builder.ToString();
    }

    private static int Normalize(int rotation)
    {
        var normalized = ((rotation % 360) + 360) % 360;
        return normalized is 0 or 90 or 180 or 270 ? normalized : 0;
    }

    private PdfDocument EnsureDocument() => (_reader ??= new PdfFileReader(_filePath)).Document;

    public void Dispose()
    {
        try { Interlocked.Exchange(ref _reader, null)?.Dispose(); }
        finally { Interlocked.Exchange(ref _revision, null)?.Dispose(); }
    }

    /// <summary>Uma letra ja no espaco do MediaBox (sem rotacao).</summary>
    private readonly record struct UnrotatedLetter(
        string? Value, PdfPoint Start, PdfPoint End, double Height, SelectionTypeface? Style, SelectionReplacement? Replacement, int Glyph)
    {
        internal bool Horizontal => End.X >= Start.X && Math.Abs(End.Y - Start.Y) < 0.000001;
        internal (double X, double Y) Direction
        {
            get
            {
                if (Horizontal) return (1, 0);
                double x = End.X - Start.X, y = End.Y - Start.Y;
                double length = Math.Sqrt(x * x + y * y);
                return length > 0 ? (x / length, y / length) : (1, 0);
            }
        }
    }
}
