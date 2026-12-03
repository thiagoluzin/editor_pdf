using PDFStudio.DocumentModel;
using SkiaSharp;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Mede a largura de um trecho de texto em <b>em</b>: 1.0 = um em inteiro,
/// 0.5 = meio em. E a mesma unidade de
/// <c>TextEngine.MeasureEmAdvance</c>, que divide por 1000 justamente para
/// normalizar o corpo da fonte.
/// </summary>
/// <remarks>
/// <b>Armadilha de unidade.</b> O Skia mede com o corpo em 1000 e o resultado
/// e dividido por 1000, entao o valor aqui e uma <b>fracao</b>, nao "milésimos
/// de em". Devolver 500 para um caractere de meio em faz cada linha parecer
/// 1000x mais larga e o reflow recusa tudo — foi exatamente o primeiro bug
/// desta sessao, pego por teste.
/// </summary>
/// <remarks>
/// <para>
/// Existe para o <see cref="LayoutEngine"/> nao depender de uma fonte
/// instalada: a logica de quebra de linha e deterministica e testavel com um
/// medidor sintetico, enquanto o caminho de producao usa o Skia. A unidade e
/// importante — devolver pontos aqui faria o arredondamento da fonte instalada
/// contaminar a decisao de quebra.
/// </para>
/// </remarks>
public interface IGlyphMeasurer
{
    /// <summary>Largura do texto em unidades em (1000 = 1 em).</summary>
    double MeasureEm(string text);
}

/// <summary>
/// Medidor de producao: usa o Skia com a mesma typeface que o
/// <see cref="TextEngine"/> usou para decidir o nivel da edicao.
/// </summary>
/// <remarks>
/// <b>A typeface tem de ser a mesma dos dois lados.</b> Se o motor mede com
/// uma familia e o layout com outra, o texto pode caber na medida e nao caber
/// na pagina — o mesmo defeito que a S11 evitou ao expor
/// <c>TextEngine.FamilyOf</c>.
/// </remarks>
public sealed class SkiaGlyphMeasurer : IGlyphMeasurer
{
    private readonly SKTypeface? _typeface;

    public SkiaGlyphMeasurer(TextObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        _typeface = TextEngine.ResolveTypeface(obj, out _);
    }

    public double MeasureEm(string text) => TextEngine.MeasureEmAdvance(_typeface, text);
}

/// <summary>
/// Medidor que carrega a fonte <b>de um arquivo</b>, e nao de uma familia
/// instalada.
/// </summary>
/// <remarks>
/// <para>
/// <b>Para que serve.</b> A insercao de texto (S11b) mede com a fonte que vai
/// ser <b>gravada</b>, nao com a familia instalada: as duas podem ser versoes
/// diferentes da mesma familia, e medir com uma e gravar a outra faz o bloco
/// sair mais largo ou mais estreito do que o desenhado.
/// </para>
/// <para>
/// <b>Arquivo ilegivel nao lanca.</b> Devolve largura zero, e quem consome
/// decide — medir com zero faria tudo caber, entao o motor recusa a fonte antes
/// de chegar aqui (a checagem de <c>fsType</c> e de glifos abre o mesmo arquivo).
/// </para>
/// </remarks>
public sealed class SkiaFileGlyphMeasurer : IGlyphMeasurer, IDisposable
{
    private readonly SKTypeface? _typeface;

    public SkiaFileGlyphMeasurer(string fontFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fontFilePath);
        try
        {
            _typeface = SKTypeface.FromFile(fontFilePath);
        }
        catch (Exception)
        {
            _typeface = null;
        }
    }

    /// <summary>Verdadeiro quando o arquivo pode ser lido pelo Skia.</summary>
    public bool IsUsable => _typeface is not null;

    public double MeasureEm(string text) => TextEngine.MeasureEmAdvance(_typeface, text);

    public void Dispose() => _typeface?.Dispose();
}

/// <summary>Uma linha do bloco recomposto.</summary>
/// <param name="Text">Conteudo da linha, sem a quebra.</param>
/// <param name="WidthPt">Largura medida ao longo da direcao de avanco, em pontos.</param>
public sealed record ReflowLine(string Text, double WidthPt);

/// <summary>
/// Resultado do reflow: as linhas, a escala de fonte aplicada e a geometria
/// do bloco resultante.
/// </summary>
/// <param name="Lines">Linhas na ordem de leitura (a primeira fica na baseline original).</param>
/// <param name="FontScale">
/// Escala da fonte em relacao ao original (1.0 = tamanho original). So e
/// menor que 1 quando foi necessario reduzir para caber.
/// </param>
/// <param name="LineStepPt">Distancia entre baselines consecutivas, em pontos da pagina.</param>
/// <param name="BlockWidthPt">Largura do bloco (a maior linha).</param>
/// <param name="BlockHeightPt">Altura total do bloco, em pontos.</param>
/// <param name="LineStepTextUnits">
/// <see cref="LineStepPt"/> convertido para <b>unidades de texto</b> — e o
/// valor que o <c>Td</c> precisa, porque 1 unidade de texto na vertical vale
/// <c>vScale</c> pontos na pagina.
/// </param>
public sealed record ReflowLayout(
    IReadOnlyList<ReflowLine> Lines,
    double FontScale,
    double LineStepPt,
    double BlockWidthPt,
    double BlockHeightPt,
    double LineStepTextUnits);

/// <summary>Veredito do reflow.</summary>
/// <param name="CanApply">Verdadeiro quando ha solucao que caiba sem invadir vizinhos.</param>
/// <param name="Reason">Motivo legivel da recusa; nulo quando aplicavel.</param>
/// <param name="Layout">Geometria calculada; nula quando recusado.</param>
public sealed record ReflowResult(
    bool CanApply,
    string? Reason,
    ReflowLayout? Layout);

/// <summary>
/// Recompoe um bloco de texto que nao cabe numa linha: quebra em linhas,
/// reduz a fonte apenas se necessario e <b>recusa</b> quando a solucao invadiria
/// um objeto vizinho.
/// </summary>
/// <remarks>
/// <para>
/// <b>Sem efeito colateral (armadilha 5).</b> Tudo aqui e calculo: medir,
/// quebrar, testar colisao. Nada altera o <see cref="TextObject"/> nem o
/// documento. Quem aplica e a S12, com o plano ja resolvido — reflow parcial
/// que falha no meio deixaria o PDF em estado inconsistente.
/// </para>
/// <para>
/// <b>Largura nao e <c>FontSize x n</c> (armadilha 1).</b> Cada linha e medida
/// com o mesmo <see cref="IGlyphMeasurer"/> do motor, e o avanco ja carrega
/// <c>Tz</c>, kerning, <c>Tc</c> e <c>Tw</c>. A caixa disponivel e a aresta
/// <c>P0 -&gt; P1</c> do quadrilatero (extensao ao longo da leitura), nao a
/// largura do AABB — em texto inclinado o AABB mistura avanco e altura.
/// </para>
/// <para>
/// <b>Classe de escrita (armadilha 2).</b> Latin quebra no espaco; CJK quebra
/// entre caracteres. RTL nao e suportado e e <b>recusado</b> com mensagem —
/// inverter a direcao sem inverter a logica de quebra produziria texto
/// embaralhado, que e pior que recusar.
/// </para>
/// </remarks>
public static class LayoutEngine
{
    /// <summary>
    /// Piso da reducao de fonte: 80% do original. Abaixo disso o texto fica
    /// ilegivel e ainda assim pode nao caber — a especificacao manda parar e
    /// recusar, nao continuar encolhendo (armadilha 4).
    /// </summary>
    public const double MinFontScale = 0.80;

    /// <summary>Entrelinha quando o PDF nao declara <c>TL</c> (1,2 em = 120%).</summary>
    public const double DefaultLineHeightFactor = 1.2;

    /// <summary>Altura de ascendente usada na caixa do bloco (fracao do corpo).</summary>
    public const double AscentFactor = 0.80;

    /// <summary>Profundidade de descendente usada na caixa do bloco (fracao do corpo).</summary>
    public const double DescentFactor = 0.20;

    /// <summary>
    /// Area de intersecao (em pontos quadrados) tolerada antes de considerar
    /// invadir um vizinho. Anti-aliasing e arredondamento de caixa justificam
    /// alguns decimos; uma invacao real e ordens de grandeza maior.
    /// </summary>
    public const double CollisionTolerancePt2 = 1.0;

    /// <summary>
    /// Escalas de fonte tentadas, da original ao piso. A reducao so acontece
    /// quando a quebra pura nao resolve.
    /// </summary>
    private static readonly double[] FontScaleSteps = [1.0, 0.95, 0.90, 0.85, MinFontScale];

    /// <summary>
    /// Calcula o reflow de <paramref name="newText"/> dentro da caixa de
    /// <paramref name="obj"/>.
    /// </summary>
    /// <param name="obj">Objeto cuja caixa limita o bloco.</param>
    /// <param name="newText">Texto novo.</param>
    /// <param name="obstacles">
    /// Caixas dos <b>outros</b> objetos da pagina. O bloco nao pode invadi-las.
    /// </param>
    /// <param name="measurer">Medidor de glifos.</param>
    /// <param name="availableWidth">Largura de avanço confirmada pelo motor para o trecho original.</param>
    public static ReflowResult Reflow(
        TextObject obj,
        string newText,
        IReadOnlyList<ModelBounds>? obstacles,
        IGlyphMeasurer measurer, double? availableWidth = null)
    {
        ArgumentNullException.ThrowIfNull(obj);
        ArgumentNullException.ThrowIfNull(measurer);
        newText ??= string.Empty;

        if (newText.Length == 0)
        {
            return Refuse("texto vazio: nao ha o que recompor.");
        }

        if (TryGetXObjectName(obj.SourceStreamId, out var xobjectName) &&
            (obj.FormPath.Count == 0 || !obj.IsNativelyEditable))
        {
            return Refuse(
                $"Não foi possível isolar a ocorrência do Form XObject '{xobjectName}' para recompor o texto.");
        }
        if (obj.FollowsTextAdvance || obj.NextShowUsesAdvance)
            return Refuse("Este trecho compartilha a posição de escrita com o texto vizinho.");
        if (obj.HasExplicitClip || (int)obj.TextRenderMode >= 4)
            return Refuse("O trecho usa uma máscara de recorte que limita as novas linhas.");

        // Armadilha 2: RTL inverte a direcao da leitura. Recusar e honesto;
        // embaralhar nao e.
        if (ContainsRtl(newText))
        {
            return Refuse(
                "texto com escrita RTL (arabe/hebraico): a direcao inverte e " +
                "esta sessao so recompoe blocos LTR.");
        }

        var m = obj.TransformMatrix;
        var hScale = Math.Sqrt((m.A * m.A) + (m.B * m.B));
        var vScale = Math.Sqrt((m.C * m.C) + (m.D * m.D));

        if (hScale <= 0 || vScale <= 0 || !(obj.TextLineUnitScale > 0))
        {
            return Refuse("matriz de texto degenerada: sem escala nao ha como medir.");
        }

        var available = availableWidth ?? TextEngine.AvailableWidthAlongAdvance(obj);
        if (available <= 0)
        {
            return Refuse("a caixa do objeto tem largura zero: nao ha onde recompor.");
        }

        var collided = false;
        var clipped = false;
        var outsidePage = false;
        double paragraphStep = 0;
        if (obstacles is PageEditObstacles context && newText.AsSpan().ContainsAny('\r', '\n'))
            (available, paragraphStep) = context.OriginalParagraphLayout(obj, available);

        foreach (var scale in FontScaleSteps)
        {
            var lines = Wrap(newText, obj, measurer, hScale * scale, scale, available);
            if (lines is null)
            {
                continue; // alguma unidade indivisivel nao cabe nesta escala
            }

            var step = obj.LineSpacing <= 0 && paragraphStep > 0 ? paragraphStep * scale : LineStepPt(obj, vScale, scale);
            var blockWidth = lines.Max(l => l.WidthPt);
            var block = BlockBounds(obj, blockWidth, step, lines.Count, vScale * scale);
            if (obj.FormPath.Any(form => !form.ContainsPageBounds(block)))
            {
                clipped = true;
                continue;
            }

            if (obstacles is PageEditObstacles pageSpace)
            {
                block = pageSpace.DisplayBounds(block, obj.MoveOffset);
                if (pageSpace.ExtendsBeyondPage(block))
                {
                    outsidePage = true;
                    collided |= Collides(block, obstacles, obj.BoundingBox);
                    continue;
                }
            }
            if (Collides(block, obstacles, obj.BoundingBox))
            {
                collided = true;
                continue; // tenta uma escala menor antes de desistir
            }

            var height = (lines.Count * step) + (vScale * scale * DescentFactor);

            return new ReflowResult(
                true,
                null,
                new ReflowLayout(
                    lines,
                    scale,
                    step,
                    blockWidth,
                    height,
                    step / obj.TextLineUnitScale));
        }

        if (clipped && !collided) return Refuse("As novas linhas ultrapassariam a área visível do bloco gráfico.");
        if (outsidePage && !collided) return Refuse("As novas linhas ultrapassariam a borda visível da página.");
        return Refuse(collided
            ? $"recompor o bloco invadiria um objeto vizinho (tentado ate " +
              $"{MinFontScale * 100:0.#}% do corpo original). Edite manualmente."
            : $"nao coube nem reduzindo a fonte a {MinFontScale * 100:0.#}% do original. " +
              "Edite manualmente.");
    }

    // ------------------------------------------------------------- quebra --

    /// <summary>
    /// Quebra o texto em linhas que caibam em <paramref name="available"/>.
    /// Devolve <c>null</c> quando alguma unidade indivisivel nao cabe.
    /// </summary>
    private static List<ReflowLine>? Wrap(
        string text,
        TextObject obj,
        IGlyphMeasurer measurer,
        double hScale,
        double scale,
        double available)
    {
        if (text.AsSpan().ContainsAny('\r', '\n'))
        {
            var result = new List<ReflowLine>();
            foreach (var paragraph in text.ReplaceLineEndings("\n").Split('\n'))
            {
                if (paragraph.Length == 0) { result.Add(new ReflowLine("", 0)); continue; }
                var wrapped = Wrap(paragraph, obj, measurer, hScale, scale, available);
                if (wrapped is null) return null;
                result.AddRange(wrapped);
            }
            return result;
        }
        var perCharacter = ContainsCjk(text);
        var units = WrapUnits(text, perCharacter);

        if (units.Count == 0)
        {
            return null;
        }

        var lines = new List<ReflowLine>();
        string? current = null;

        foreach (var unit in units)
        {
            if (current is null)
            {
                // Primeira unidade da linha: se ela sozinha nao cabe, esta
                // escala nao resolve (precisa reduzir a fonte).
                if (Measure(unit, obj, measurer, hScale, scale) > available)
                {
                    return null;
                }

                current = unit;
                continue;
            }

            var candidate = perCharacter ? current + unit : current + " " + unit;
            if (Measure(candidate, obj, measurer, hScale, scale) <= available)
            {
                current = candidate;
                continue;
            }

            lines.Add(new ReflowLine(current, Measure(current, obj, measurer, hScale, scale)));
            current = unit;

            if (Measure(unit, obj, measurer, hScale, scale) > available)
            {
                return null;
            }
        }

        if (current is not null)
        {
            lines.Add(new ReflowLine(current, Measure(current, obj, measurer, hScale, scale)));
        }

        return lines;
    }

    /// <summary>
    /// Largura de uma linha candidata, em pontos da pagina, ao longo do avanco.
    /// </summary>
    /// <remarks>
    /// <c>Tc</c> e <c>Tw</c> vivem em unidades de texto e acompanham a reducao
    /// da fonte, por isso entram multiplicados pela escala (armadilha 3: texto
    /// justificado distribui espaco entre palavras e o avanco nominal nao serve).
    /// </remarks>
    private static double Measure(
        string line,
        TextObject obj,
        IGlyphMeasurer measurer,
        double hScale,
        double scale) =>
        TextEngine.DeclaredWidth(obj, line, hScale) ??
            ((measurer.MeasureEm(line) * hScale) + (TextEngine.SpacingAdvance(obj, line) * scale));

    /// <summary>
    /// Distancia entre baselines: <c>TL</c> declarado quando existe, senao
    /// 1,2 em. Acompanha a escala da fonte.
    /// </summary>
    private static double LineStepPt(TextObject obj, double vScale, double scale)
    {
        var declared = obj.LineSpacing;
        var step = declared > 0 ? declared * obj.TextLineUnitScale : (vScale * DefaultLineHeightFactor);
        return step * scale;
    }

    // ---------------------------------------------------------- geometria --

    /// <summary>
    /// Caixa do bloco recomposto no espaco da pagina, a partir das direcoes da
    /// propria matriz de texto.
    /// </summary>
    /// <remarks>
    /// O bloco cresce <b>para baixo</b> (linhas seguintes ficam abaixo da
    /// baseline original) e para a direita ao longo do avanco. As direcoes
    /// <c>u</c> (avanco) e <c>v</c> (para cima) saem normalizadas das colunas
    /// da matriz — e nao de um angulo — para valer tambem com skew.
    /// </remarks>
    internal static ModelBounds BlockBounds(
        TextObject obj,
        double width,
        double step,
        int lineCount,
        double vScaleEff)
    {
        var m = obj.TransformMatrix;
        var hScale = Math.Sqrt((m.A * m.A) + (m.B * m.B));
        var vScale = Math.Sqrt((m.C * m.C) + (m.D * m.D));

        var ux = hScale > 0 ? m.A / hScale : 1;
        var uy = hScale > 0 ? m.B / hScale : 0;
        var vx = vScale > 0 ? m.C / vScale : 0;
        var vy = vScale > 0 ? m.D / vScale : 1;

        var ox = m.E;
        var oy = m.F;

        var ascent = vScaleEff * AscentFactor;
        var down = ((lineCount - 1) * step) + (vScaleEff * DescentFactor);

        return ModelBounds.FromPoints(
        [
            (ox - (vx * down), oy - (vy * down)),
            (ox + (ux * width) - (vx * down), oy + (uy * width) - (vy * down)),
            (ox + (ux * width) + (vx * ascent), oy + (uy * width) + (vy * ascent)),
            (ox + (vx * ascent), oy + (vy * ascent)),
        ]);
    }

    private static bool Collides(
        ModelBounds block,
        IReadOnlyList<ModelBounds>? obstacles,
        ModelBounds self)
    {
        if (obstacles is null)
        {
            return false;
        }

        foreach (var other in obstacles)
        {
            if (other.IsEmpty || !block.IntersectsWith(other))
            {
                continue;
            }

            // A caixa do proprio objeto participa do bloco por construcao.
            if (SameBox(other, self))
            {
                continue;
            }

            if (IntersectionArea(block, other) > CollisionTolerancePt2)
            {
                return true;
            }
        }

        return false;
    }

    private static double IntersectionArea(ModelBounds a, ModelBounds b)
    {
        var overlapX = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        var overlapY = Math.Min(a.Top, b.Top) - Math.Max(a.Bottom, b.Bottom);

        return overlapX <= 0 || overlapY <= 0 ? 0 : overlapX * overlapY;
    }

    private static bool SameBox(ModelBounds a, ModelBounds b) =>
        Math.Abs(a.Left - b.Left) < 0.01 &&
        Math.Abs(a.Bottom - b.Bottom) < 0.01 &&
        Math.Abs(a.Width - b.Width) < 0.01 &&
        Math.Abs(a.Height - b.Height) < 0.01;

    // ------------------------------------------------------------- texto --

    private static bool TryGetXObjectName(string sourceStreamId, out string name)
    {
        // Gramatica: p{pagina}/c{n} para a propria pagina; p0/c0/Fm1 quando o
        // operador vive dentro de um Form XObject.
        var parts = sourceStreamId.Split('/');
        if (parts.Length > 2 && parts[^1].Length > 0)
        {
            name = parts[^1];
            return true;
        }

        name = string.Empty;
        return false;
    }

    private static bool ContainsRtl(string text)
    {
        foreach (var c in text)
        {
            if (c is >= '\u0590' and <= '\u05FF' ||   // hebraico
                c is >= '\u0600' and <= '\u06FF' ||   // arabe
                c is >= '\uFB1D' and <= '\uFDFF')
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Verdadeiro quando o texto tem escrita CJK (quebra por caractere).
    /// </summary>
    /// <remarks>
    /// <c>internal</c> porque o <see cref="InsertionLayout"/> (S11b) quebra
    /// linhas pela <b>mesma</b> regra: duas copias da faixa Unicode divergiriam
    /// na primeira revisao, e o reflow e a insercao passariam a discordar sobre
    /// onde a linha quebra.
    /// </remarks>
    internal static List<string> WrapUnits(string text, bool perCharacter)
    {
        if (!perCharacter) return text.Length == 0 ? [] : text.Split(' ').ToList();
        var units = new List<string>();
        var elements = System.Globalization.StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext()) units.Add(elements.GetTextElement());
        return units;
    }

    internal static bool ContainsCjk(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is >= 0x2e80 and <= 0x9fff or >= 0xac00 and <= 0xd7af
                or >= 0xf900 and <= 0xfaff or >= 0x20000 and <= 0x2fa1f or >= 0x30000 and <= 0x323af)
            {
                return true;
            }
        }

        return false;
    }

    private static ReflowResult Refuse(string reason) => new(false, reason, null);
}
