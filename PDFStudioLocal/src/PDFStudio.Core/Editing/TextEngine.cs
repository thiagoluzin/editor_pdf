using System.Globalization;
using System.Text;
using PDFStudio.DocumentModel;
using SkiaSharp;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Implementacao de <see cref="ITextEngine"/> que mede com SkiaSharp e produz
/// <see cref="TextEditLevel.Native"/> quando a nova string cabe na caixa
/// disponivel e todos os glifos existem no encoding do objeto.
/// </summary>
/// <remarks>
/// <para>
/// <b>Geometria.</b> Toda a medida vem de
/// <see cref="TextObject.TransformMatrix"/>, que o <c>ContentStreamWalker</c>
/// monta como <c>[Tfs*Th/100 0 0 Tfs 0 Ts] x Tm x CTM</c>. Portanto:
/// </para>
/// <list type="bullet">
/// <item><description>
/// <c>escala horizontal = hypot(A, B)</c> — pontos de pagina por unidade de
/// texto ao longo do avanco, <b>ja</b> com tamanho da fonte, <c>Tz</c>,
/// <c>Tm</c> e CTM. Aplicar <c>Tz</c> de novo contaria duas vezes.
/// </description></item>
/// <item><description>
/// <c>escala vertical = hypot(C, D)</c> — o tamanho efetivo em pontos; serve
/// de escala texto→pagina para <c>Tc</c> e <c>Tw</c>, que vivem em unidades
/// de texto nao escaladas pela fonte.
/// </description></item>
/// <item><description>
/// a direcao de avanco e <c>(A, B)</c> normalizada; a origem da linha de base
/// e <c>(E, F)</c>.
/// </description></item>
/// </list>
/// <para>
/// <b>Cuidado com as colunas.</b> <c>ModelMatrix</c> segue a convencao do PDF
/// de vetor-linha: <c>[x y 1] * M</c>, com <c>x' = A*x + C*y + E</c> e
/// <c>y' = B*x + D*y + F</c>. Logo a imagem do vetor unitario de avanco
/// <c>(1,0)</c> e <c>(A, B)</c> — <b>nao</b> <c>(A, C)</c>. Trocar as duas
/// colunas so se manifesta em texto girado ou com skew: em texto alinhado aos
/// eixos <c>B = C = 0</c> e qualquer das duas leituras da o mesmo numero, o
/// que e exatamente o tipo de erro que passa por todo o corpus e aparece no
/// primeiro PDF real.
/// </para>
/// <para>
/// <b>Largura disponivel.</b> Medida pela <b>projecao do quadrilatero na
/// direcao de avanco</b>, nao pela largura do AABB. Em texto inclinado o AABB
/// mistura avanco e altura (<c>w*cos + h*sin</c>) e superestima a caixa em
/// varias vezes — o mesmo efeito que ja foi medido em <c>hard-16</c> na S09.
/// Como o <see cref="ModelQuad"/> e o retangulo do proprio texto rotacionado,
/// projetar seus cantos no eixo de leitura devolve exatamente o avanco.
/// </para>
/// <para>
/// <b>Gravacao:</b> a S12 escreve no PDF. Aqui so se calcula o plano.
/// </para>
/// </remarks>
public sealed class TextEngine : ITextEngine
{
    private readonly IFontResolver _fontResolver;

    /// <summary>
    /// Catalogo de fontes instaladas (S11b), usado pela insercao de texto.
    /// </summary>
    /// <remarks>
    /// <b>Injetavel pelo mesmo motivo do resolvedor.</b> A lista depende da
    /// maquina; sem poder troca-la, o teste de insercao so rodaria em um
    /// computador que tivesse exatamente a fonte esperada.
    /// </remarks>
    private readonly IFontCatalog _fontCatalog;
    private readonly IComplexTextLayout? _complexLayout;
    private readonly Func<TextObject, string?>? _originalFace;

    /// <summary>
    /// resolvedor de fonte usado quando faltam glifos (S14).
    /// </summary>
    /// <remarks>
    /// <b>Injetavel de proposito.</b> A resolucao depende das fontes instaladas
    /// na maquina; sem poder troca-la, todo teste que encostasse em glifo
    /// faltante ficaria a merce do host. O padrao e o
    /// <see cref="FontResolver"/> real.
    /// </remarks>
    public TextEngine(IFontResolver? fontResolver = null, IFontCatalog? fontCatalog = null)
        : this(fontResolver, fontCatalog, null, null) { }

    public TextEngine(IFontResolver? fontResolver, IFontCatalog? fontCatalog,
        IComplexTextLayout? complexLayout, Func<TextObject, string?>? originalFace)
    {
        _fontResolver = fontResolver ?? new FontResolver();
        _fontCatalog = fontCatalog ?? new WindowsFontCatalog();
        _complexLayout = complexLayout;
        _originalFace = originalFace;
    }

    /// <summary>
    /// Tolerancia de encaixe: fracao da largura disponivel que a nova string
    /// pode exceder sem derrubar o plano para <see cref="TextEditLevel.Reflow"/>.
    /// </summary>
    /// <remarks>
    /// 5% porque a medida do Skia usa a fonte instalada no sistema, que pode
    /// nao ser exatamente a do PDF (subset, metricas revisadas). Sem tolerancia,
    /// um PDF legitimo cairia em Reflow por diferenca de arredondamento.
    /// </remarks>
    public const double FitTolerance = 0.05;

    /// <summary>Confianca quando a fonte do objeto nao esta instalada no sistema.</summary>
    public const double FallbackConfidence = 0.8;

    /// <summary>Confianca quando o encoding e aceito mas nao e WinAnsi.</summary>
    public const double UnverifiedEncodingConfidence = 0.95;

    /// <summary>Tamanho usado na medida: 1000 unidades por em, como o glyph space do PDF.</summary>
    private const float MeasureEm = 1000f;

    public TextEditPlan Edit(TextObject obj, string newText) => Edit(obj, newText, null);

    /// <summary>
    /// Versao com as caixas dos vizinhos: habilita a checagem de colisao do
    /// reflow (S13).
    /// </summary>
    public TextEditPlan Edit(TextObject obj, string newText, IReadOnlyList<ModelBounds>? obstacles)
    {
        ArgumentNullException.ThrowIfNull(obj);
        newText ??= string.Empty;

        var state = CaptureState(obj);
        var encoding = ResolveEncoding(obj.Encoding, obj.Font);
        var dropKerning = obj.ShowOperator is null && StartsWithTjArray(obj.SourceOperandBytes);

        // --- Recusas que nao dependem de medida -----------------------------

        // Regra unica de editabilidade (S09): Unknown/Vector => reconstrucao.
        // Nao ha segunda regra aqui — quem decide e o IEditCapabilityEvaluator,
        // cuja resposta chegou pronta no objeto.
        if (!obj.IsNativelyEditable)
        {
            return Reject(
                TextEditLevel.Reconstruction, obj, newText, state, encoding, dropKerning,
                obj.EditCapabilityReason ?? $"Objeto nao editavel nativamente ({obj.EditCapability}).");
        }

        if (obj.Confidence < 0.999)
        {
            return Reject(
                TextEditLevel.Reconstruction, obj, newText, state, encoding, dropKerning,
                $"Confianca {obj.Confidence:0.##} < 1: o texto pode estar mal decodificado " +
                $"({obj.ConfidenceReason ?? "sem motivo registrado"}).");
        }

        // Armadilha 7: Tr >= 3. Tr 3 e 7 sao invisiveis; 4, 5 e 6 alem de
        // desenhar alimentam o caminho de recorte. Nos cinco casos trocar o
        // texto muda mais do que o texto — muda o que a pagina inteira mostra.
        if ((int)obj.TextRenderMode >= 3)
        {
            var why = obj.IsInvisible
                ? "invisivel (camada de OCR ou texto fantasma)"
                : "usado como caminho de recorte";
            return Reject(
                TextEditLevel.Reconstruction, obj, newText, state, encoding, dropKerning,
                $"Tr {(int)obj.TextRenderMode} — texto {why}: trocar o conteudo " +
                "altera o que aparece na pagina inteira.");
        }

        if (obj.WritingMode != WritingMode.Horizontal)
            return PlanVerticalText(obj, newText, state, encoding);

        // Armadilha 6: sem /ToUnicode nao ha como saber se o codepoint que o
        // usuario digitou existe no CMap. Gravar bytes seria chute.
        if (encoding.kind == TextEncodingKind.HexString && obj.Font?.HasCidTextMapping != true)
        {
            return Reject(
                TextEditLevel.FontReconstruction, obj, newText, state, encoding, dropKerning,
                $"Encoding {encoding.name} sem /ToUnicode: nao ha como verificar os glifos " +
                "(S14 reconstrucao de fonte).");
        }

        if (encoding.kind == TextEncodingKind.Unsupported)
        {
            return Reject(
                TextEditLevel.FontReconstruction, obj, newText, state, encoding, dropKerning,
                $"Encoding '{obj.Encoding}' nao suportado nesta sessao " +
                "(so WinAnsi/Standard e Identity-* com /ToUnicode).");
        }

        // --- Medicao --------------------------------------------------------

        var m = obj.TransformMatrix;
        var hScale = Math.Sqrt((m.A * m.A) + (m.B * m.B));
        var vScale = Math.Sqrt((m.C * m.C) + (m.D * m.D));

        if (hScale <= 0 || vScale <= 0)
        {
            return Reject(
                TextEditLevel.Reconstruction, obj, newText, state, encoding, dropKerning,
                "Matriz de texto degenerada: sem escala nao ha como medir.");
        }

        var typeface = ResolveTypeface(obj, out var fontInstalled);
        var declaredWidth = DeclaredWidth(obj, newText, hScale);
        var measured = declaredWidth ?? (MeasureEmAdvance(typeface, newText) * hScale + SpacingAdvance(obj, newText));
        var available = AvailableWidth(obj, typeface, hScale);
        if (TryShapeEdit(obj, newText, state, hScale, available, obstacles) is { } shapedEdit)
            return shapedEdit;
        if (declaredWidth.HasValue && obstacles is PageEditObstacles pageSpace)
            available = pageSpace.AllowLineGrowth(obj, available, measured);

        var confidence = fontInstalled || declaredWidth.HasValue ? 1.0 : FallbackConfidence;
        if (encoding.kind == TextEncodingKind.Literal && !encoding.isWinAnsi && obj.Font?.SimpleCharacterCodes is null)
        {
            confidence = Math.Min(confidence, UnverifiedEncodingConfidence);
        }

        // --- Encoding e glifos faltando --------------------------------------

        var (encodedBytes, missing) = Encode(newText.ReplaceLineEndings(""), encoding, obj.Font);

        if (missing.Count > 0)
        {
            if (TryExtendOriginalEncoding(obj, newText, null, obstacles) is { } exact) return exact;
            // S14: tenta resolver uma fonte que cubra os glifos que faltam.
            // Nunca se digita com glifo faltando — o resultado seria .notdef
            // (o quadrado vazio) e o usuario so descobriria depois de salvar.
            var substitution = _fontResolver.Resolve(obj.Font, newText.ReplaceLineEndings(""));
            var baseReason = $"Glifo(s) ausente(s) no encoding {encoding.name}: {DescribeMissing(missing)}";

            if (substitution is null)
            {
                return Reject(
                    TextEditLevel.FontReconstruction, obj, newText, state, encoding, dropKerning,
                    $"{baseReason}. Nenhuma fonte instalada cobre todos os glifos: " +
                    "gravar produziria .notdef.",
                    missing, encodedBytes, measured, available, confidence);
            }

            var licenceNote = substitution.EmbeddingAllowed
                ? "licenca permite embutir"
                : $"licenca NAO permite embutir ({substitution.EmbeddingBlockReason})";

            var embedded = TryBuildEmbeddedPlan(
                obj, newText, state, encoding, dropKerning, substitution,
                baseReason, available, confidence, obstacles, out var blockReason);

            if (embedded is not null)
            {
                return embedded;
            }

            return Reject(
                TextEditLevel.FontReconstruction, obj, newText, state, encoding, dropKerning,
                $"{baseReason}. Fonte resolvida: '{substitution.UsedFamily}' — " +
                $"{substitution.Reason}; {licenceNote}. {blockReason}",
                missing, encodedBytes, measured, available, confidence, substitution);
        }

        var overflow = measured - available;
        var relative = available > 0 ? overflow / available : 1.0;

        if (relative > FitTolerance || newText.AsSpan().ContainsAny('\r', '\n'))
        {
            // S13: nao cabe numa linha. Tenta recompor o bloco (quebrar em
            // linhas, reduzir a fonte se necessario) antes de desistir.
            return BuildReflowPlan(
                obj, newText, state, encoding, dropKerning, obstacles,
                encodedBytes, overflow, relative, measured, available, confidence);
        }

        string? warning = null;
        var warnings = new List<string>();
        if (relative > 0)
        {
            warnings.Add($"apertada: excede {overflow:0.##} pt mas dentro da tolerancia");
        }
        if (!fontInstalled && !declaredWidth.HasValue)
        {
            warnings.Add($"fonte '{state.FontBaseFont}' nao instalada; medida aproximada");
        }
        if (dropKerning)
        {
            warnings.Add("kerning do TJ original descartado: os ajustes nao valem para a nova string");
        }
        if (warnings.Count > 0)
        {
            warning = string.Join("; ", warnings);
        }

        return new TextEditPlan(
            TextEditLevel.Native, true, newText, state, [], warning, confidence,
            encodedBytes, encoding.kind, measured, available, dropKerning);
    }

    private TextEditPlan? TryShapeEdit(TextObject obj, string newText, TextEditState state, double hScale,
        double available, IReadOnlyList<ModelBounds>? obstacles, TextStyleRequest? style = null,
        bool changedFamily = false, double sizeScale = 1)
    {
        var composite = new EncodingInfo(TextEncodingKind.HexString, "Identity-H", false);
        if (_complexLayout is null || newText.Length == 0 ||
            (UnsupportedCompositeCharacters(newText, composite).Length == 0 &&
             UnsupportedCompositeCharacters(obj.OriginalText, composite).Length == 0)) return null;
        var family = changedFamily ? style!.FontFamily! : FamilyOf(obj);
        var original = changedFamily ? null : _originalFace?.Invoke(obj);
        var file = changedFamily ? style!.FontFilePath : original ?? (_fontCatalog is WindowsFontCatalog
            ? WindowsFontCatalog.Find(family, state.FontWeight, state.FontIsItalic) : _fontCatalog.Find(family))?.GetEmbeddingPath();
        if (file is null || obj.ResourceName is null || !FontEmbeddingPolicy.Evaluate(file).Allowed)
            return Reject(TextEditLevel.FontReconstruction, obj, newText, state, composite, false,
                "A fonte necessária para compor esta linha não está disponível para incorporação.");
        try
        {
            var request = new TextInsertionRequest(obj.PageIndex, 0, 0, 1_000_000, newText.Normalize(),
                family, state.RawFontSize * sizeScale, state.FillColor, TextAlignment.Left, 0);
            var lines = _complexLayout.Shape(request, file);
            double width = lines.Max(l => l.WidthPt) * hScale / state.RawFontSize;
            if (obstacles is PageEditObstacles space) available = space.AllowLineGrowth(obj, available, width);
            if (lines.Count != 1 || width > available * (1 + FitTolerance))
                return Reject(TextEditLevel.Reflow, obj, newText, state, composite, false,
                    "O texto composto excede o espaço da linha.");
            var embedded = new EmbeddedFontPlan(family, file, obj.ResourceName) { UsesUnicodeFont = true };
            return new TextEditPlan(TextEditLevel.FontReconstruction, true, request.Text, state, [],
                null, 1, [], TextEncodingKind.HexString, width, available, false, EmbeddedFont: embedded,
                Style: style is null ? null : BuildStylePlan(obj, state, style, sizeScale, embedded))
                { ShapedLine = lines[0], PreservesShapedFace = original is not null };
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IOException or InvalidOperationException)
        {
            return Reject(TextEditLevel.FontReconstruction, obj, newText, state, composite, false, ex.Message);
        }
    }

    private static TextEditPlan PlanVerticalText(TextObject obj, string value, TextEditState state, EncodingInfo encoding,
        double sizeScale = 1)
    {
        TextEditPlan Refuse(string reason) => Reject(TextEditLevel.Reconstruction, obj, value, state, encoding, false,
            $"Escrita Vertical. {reason}");
        if (obj.Encoding != "Identity-V")
            return Refuse($"A codificação {obj.Encoding ?? "desconhecida"} não oferece o mapeamento Identity-V usado para editar esta coluna.");
        if (obj.Font is not { HasCidTextMapping: true, UnicodeToCid: not null,
            VerticalMetricsReadable: true } font || obj.ShowOperator is not ("Tj" or "TJ" or "'" or "\"") ||
            obj.RawFontSize <= 0 || !obj.TransformMatrix.TryInvert(out _))
            return Refuse("A fonte ou a posição dos caracteres não pôde ser verificada.");

        var source = obj.SourceOperandBytes;
        if (source.Length % 2 != 0 || obj.SpacingAdjustments.Any(a => a.Offset < 0 || a.Offset > source.Length || a.Offset % 2 != 0))
            return Refuse("Os códigos originais da coluna estão incompletos.");
        var (bytes, missing) = EncodeIdentityH(value, font);
        if (missing.Count != 0) return Refuse("A fonte vertical original não contém todos os caracteres digitados.");

        var original = Advance(source, 1) - obj.SpacingAdjustments.Sum(a => a.Amount);
        var spacing = obj.SpacingAdjustments.Where(a => a.Offset <= bytes.Length).ToList();
        var edited = Advance(bytes, sizeScale) - spacing.Sum(a => a.Amount) * sizeScale;
        if (edited < original - 0.001 || edited > 0.001)
            return Refuse("O texto ultrapassa o espaço disponível na coluna.");
        // TJ também posiciona o operador seguinte no mesmo BT. Conserve esse ponto após encurtar o texto.
        if (Math.Abs(edited - original) > 0.001)
            spacing.Add(new TextSpacingAdjustment(bytes.Length, (edited - original) / sizeScale));
        var m = obj.TransformMatrix;
        var scale = Math.Sqrt(m.C * m.C + m.D * m.D) / 1000;
        return new TextEditPlan(TextEditLevel.Native, true, value, state, [], null, 1, bytes,
            TextEncodingKind.HexString, -edited * scale, -original * scale, false) { EncodedSpacing = spacing };

        double Advance(byte[] codes, double scale)
        {
            var total = 0d;
            for (var i = 0; i < codes.Length; i += 2)
            {
                var cid = (ushort)((codes[i] << 8) | codes[i + 1]);
                total += font.VerticalAdvances?.GetValueOrDefault(cid, font.DefaultVerticalAdvance) ?? font.DefaultVerticalAdvance;
            }
            return total * scale + codes.Length / 2 * obj.LetterSpacing * 1000 / obj.RawFontSize;
        }
    }

    // ================================================== S11b: estilo ----

    /// <summary>
    /// Plano de edicao com <b>troca de estilo</b>: fonte, corpo e/ou cor.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Mede com o estilo novo, nao com o do arquivo.</b> Este e o ponto
    /// inteiro do metodo. Trocar 12 pt por 18 pt aumenta a largura em 50%; medir
    /// com o corpo antigo e gravar com o novo e o caminho mais curto para o texto
    /// vazar da caixa e passar por cima do vizinho.
    /// </para>
    /// <para>
    /// <b>Largura disponivel = o avanco do proprio texto no estilo novo.</b>
    /// Reestilizar um bloco nao muda a caixa que ele ocupa: um texto de 12 pt que
    /// passa para 14 pt continua sendo "o mesmo texto, maior". Comparar com o
    /// avanco do original medido na fonte e no corpo <i>novos</i> e o que faz
    /// "aumentei o corpo e o texto quebrou em duas linhas" nao acontecer sem
    /// motivo. Quando o texto novo e mais longo que o original, a comparacao
    /// falha e o reflow (S13) assume.
    /// </para>
    /// <para>
    /// <b>Nunca reescreve o estilo do resto do bloco.</b> O operador de cor e o
    /// <c>Tf</c> entram antes do trecho e <b>voltam</b> depois
    /// (<see cref="TextStylePlan.RestoreFillColorOperator"/> /
    /// <see cref="TextStylePlan.RestoreFontResourceName"/>): o texto seguinte do
    /// mesmo <c>BT</c>/<c>ET</c> continua com a fonte e a cor de antes.
    /// </para>
    /// </remarks>
    public TextEditPlan EditWithStyle(
        TextObject obj,
        string newText,
        TextStyleRequest? style,
        IReadOnlyList<ModelBounds>? obstacles)
        => obj is { IsInserted: true }
            ? PlanInsertion(EditPlanBuilder.InsertionRequestOf(obj, style) with { Text = newText })
            : PlanStyledEdit(obj, newText, style, obstacles, false);

    private TextEditPlan? TryExtendOriginalEncoding(TextObject obj, string value, TextStyleRequest? style,
        IReadOnlyList<ModelBounds>? obstacles)
    {
        if (obj.Encoding != "Identity-H" || _originalFace?.Invoke(obj) is not { } file) return null;
        var sameFace = (style ?? new TextStyleRequest()) with { FontFamily = FamilyOf(obj), FontFilePath = file };
        var plan = PlanStyledEdit(obj, value, sameFace, obstacles, true);
        return plan.CanApply ? plan : null;
    }

    private TextEditPlan PlanStyledEdit(TextObject obj, string newText, TextStyleRequest? style,
        IReadOnlyList<ModelBounds>? obstacles, bool extendOriginal)
    {
        ArgumentNullException.ThrowIfNull(obj);
        newText ??= string.Empty;

        if (style is null || style.IsEmpty)
        {
            return Edit(obj, newText, obstacles);
        }

        var state = CaptureState(obj);
        var encoding = ResolveEncoding(obj.Encoding, obj.Font);
        var dropKerning = obj.ShowOperator is null && StartsWithTjArray(obj.SourceOperandBytes);

        // --- Recusas que nao dependem de medida (mesmas da edicao comum) ----

        if (!obj.IsNativelyEditable)
        {
            return Reject(
                TextEditLevel.Reconstruction, obj, newText, state, encoding, dropKerning,
                obj.EditCapabilityReason ?? $"Objeto nao editavel nativamente ({obj.EditCapability}).");
        }

        if (obj.Confidence < 0.999)
        {
            return Reject(
                TextEditLevel.Reconstruction, obj, newText, state, encoding, dropKerning,
                $"Confianca {obj.Confidence:0.##} < 1: o texto pode estar mal decodificado " +
                $"({obj.ConfidenceReason ?? "sem motivo registrado"}).");
        }

        if ((int)obj.TextRenderMode >= 3)
        {
            return Reject(
                TextEditLevel.Reconstruction, obj, newText, state, encoding, dropKerning,
                $"Tr {(int)obj.TextRenderMode} — texto " +
                (obj.IsInvisible ? "invisivel (camada de OCR)" : "usado como caminho de recorte") +
                ": trocar o estilo alteraria o que a pagina inteira mostra.");
        }

        if (style.FontSizePt is { } requestedSize && (!double.IsFinite(requestedSize) || requestedSize <= 0))
        {
            return Reject(
                TextEditLevel.Reconstruction, obj, newText, state, encoding, dropKerning,
                "O corpo da fonte tem de ser maior que zero.");
        }

        if (style.FillColor is not null && obj.FillColorUnresolved)
        {
            return Reject(
                TextEditLevel.Reconstruction, obj, newText, state, encoding, dropKerning,
                "A cor original nao pode ser expressa em RGB (pattern). Trocar a cor apagaria " +
                "o padrao e nao haveria operador para restaurar depois — recusa, nao aviso.");
        }

        // --- Escala do corpo -------------------------------------------------

        var sizeScale = 1.0;
        if (style.FontSizePt is { } newSize)
        {
            if (obj.FontSize <= 0)
            {
                return Reject(
                    TextEditLevel.Reconstruction, obj, newText, state, encoding, dropKerning,
                    "O corpo efetivo do original e desconhecido: sem ele nao ha como converter " +
                    "o tamanho pedido no operando cru de Tf.");
            }

            sizeScale = newSize / obj.FontSize;
        }

        // --- Troca de familia -------------------------------------------------

        var fontChanging = extendOriginal || !string.IsNullOrEmpty(style.FontFamily) &&
            !string.Equals(FamilyOf(obj), style.FontFamily, StringComparison.OrdinalIgnoreCase);

        if (obj.WritingMode == WritingMode.Vertical)
        {
            if (fontChanging)
                return Reject(TextEditLevel.FontReconstruction, obj, newText, state, encoding, false,
                    "A troca de família requer uma fonte vertical com métricas para esta coluna.");
            var plan = PlanVerticalText(obj, newText, state, encoding, sizeScale);
            if (!plan.CanApply) return plan;
            return plan with { Style = BuildStylePlan(obj, state, style, sizeScale, null) };
        }

        // Quando a familia NAO muda, o encoding do arquivo continua valendo e as
        // checagens dele valem igual a edicao comum.
        if (!fontChanging)
        {
            if (encoding.kind == TextEncodingKind.HexString && obj.Font?.HasCidTextMapping != true)
            {
                return Reject(
                    TextEditLevel.FontReconstruction, obj, newText, state, encoding, dropKerning,
                    $"Encoding {encoding.name} sem /ToUnicode: nao ha como verificar os glifos.");
            }

            if (encoding.kind == TextEncodingKind.Unsupported)
            {
                return Reject(
                    TextEditLevel.FontReconstruction, obj, newText, state, encoding, dropKerning,
                    $"Encoding '{obj.Encoding}' nao suportado nesta sessao.");
            }
        }

        var m = obj.TransformMatrix;
        var hScale = Math.Sqrt((m.A * m.A) + (m.B * m.B));
        var vScale = Math.Sqrt((m.C * m.C) + (m.D * m.D));

        if (hScale <= 0 || vScale <= 0)
        {
            return Reject(
                TextEditLevel.Reconstruction, obj, newText, state, encoding, dropKerning,
                "Matriz de texto degenerada: sem escala nao ha como medir.");
        }

        if (TryShapeEdit(obj, newText, state, hScale, AvailableWidth(obj, ResolveTypeface(obj, out _), hScale),
                obstacles, style, fontChanging, sizeScale) is { } composed) return composed;

        EmbeddedFontPlan? embedded = null;
        string measurementText = newText;
        byte[] encodedBytes;
        IReadOnlyList<int> missingGlyphs = [];
        SKTypeface? typeface;
        bool fontInstalled;
        var effectiveEncoding = encoding;

        if (fontChanging)
        {
            var family = style.FontFamily!;
            var path = style.FontFilePath;

            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return Reject(
                    TextEditLevel.FontReconstruction, obj, newText, state, encoding, dropKerning,
                    $"A familia '{family}' nao tem arquivo localizado: sem o arquivo nao ha o que " +
                    "gravar como /FontFile2, e a fonte nova nao apareceria em outro computador.");
            }

            if (obj.RawFontSize <= 0 || string.IsNullOrEmpty(obj.ResourceName))
            {
                return Reject(
                    TextEditLevel.FontReconstruction, obj, newText, state, encoding, dropKerning,
                    "Falta o Tf cru ou o nome do recurso de fonte do operador: sem eles nao ha " +
                    "como reemitir o trecho com a fonte nova.");
            }

            var verdict = FontEmbeddingPolicy.Evaluate(path);
            if (!verdict.Allowed)
            {
                return Reject(
                    TextEditLevel.FontReconstruction, obj, newText, state, encoding, dropKerning,
                    $"A licenca de '{family}' nao permite embutir: {verdict.Reason}. " +
                    "Gravar violaria a licenca do fabricante — recusa, nao aviso.");
            }

            byte[] fontBytes;
            try
            {
                fontBytes = File.ReadAllBytes(path);
            }
            catch (Exception ex)
            {
                return Reject(
                    TextEditLevel.FontReconstruction, obj, newText, state, encoding, dropKerning,
                    $"O arquivo da fonte nao pode ser lido ({ex.GetType().Name}).");
            }

            var program = TrueTypeFontProgram.Load(fontBytes);
            if (program is null)
            {
                return Reject(
                    TextEditLevel.FontReconstruction, obj, newText, state, encoding, dropKerning,
                    $"O arquivo de '{family}' nao tem contornos TrueType (CFF ou colecao nao viram " +
                    "/FontFile2).");
            }

            measurementText = newText.Normalize(NormalizationForm.FormC);

            effectiveEncoding = EmbeddedEncoding(measurementText, program);
            if (UnsupportedCompositeCharacters(measurementText, effectiveEncoding) is { Length: > 0 } unsupported)
                return Reject(TextEditLevel.FontReconstruction, obj, newText, state, encoding, dropKerning,
                    $"O texto requer composição de glifos para {DescribeMissing(unsupported)}.", unsupported);

            var uncovered = MissingGlyphs(program, measurementText);
            if (uncovered.Length > 0)
            {
                return Reject(
                    TextEditLevel.FontReconstruction, obj, newText, state, encoding, dropKerning,
                    $"A fonte '{family}' nao tem glifo para {DescribeMissing(uncovered)}: " +
                    "gravar produziria o quadrado vazio (.notdef).",
                    uncovered);
            }

            var (bytes, stillMissing) = Encode(measurementText.ReplaceLineEndings(""), effectiveEncoding, null);
            if (stillMissing.Count > 0)
            {
                return Reject(
                    TextEditLevel.FontReconstruction, obj, newText, state, encoding, dropKerning,
                    $"A codificacao do texto novo falhou para {DescribeMissing(stillMissing)}.",
                    stillMissing);
            }

            encodedBytes = bytes;
            embedded = PlanEmbeddedFont(family, path, obj, program, measurementText);
            typeface = LoadTypefaceFromFile(path);
            fontInstalled = true;
        }
        else
        {
            var (bytes, missing) = Encode(newText.ReplaceLineEndings(""), encoding, obj.Font);
            encodedBytes = bytes;
            missingGlyphs = missing;
            typeface = ResolveTypeface(obj, out fontInstalled);

            if (missing.Count > 0)
            {
                if (TryExtendOriginalEncoding(obj, newText, style, obstacles) is { } exact) return exact;
                return Reject(
                    TextEditLevel.FontReconstruction, obj, newText, state, encoding, dropKerning,
                    $"Glifo(s) ausente(s) no encoding {encoding.name}: {DescribeMissing(missing)}. " +
                    "Troque tambem a fonte para uma que cubra esses caracteres.",
                    missing, encodedBytes);
            }
        }

        // --- Medicao com o estilo novo ---------------------------------------

        var hScaleEff = hScale * sizeScale;
        var vScaleEff = vScale * sizeScale;

        var declaredWidth = embedded is null ? DeclaredWidth(obj, measurementText, hScaleEff) : null;
        var measured = declaredWidth ?? (
            (MeasureEmAdvance(typeface, measurementText) * hScaleEff) +
            (SpacingAdvance(obj, measurementText) * sizeScale));

        var available = StyleAvailableWidth(obj, typeface, hScaleEff, sizeScale);
        if (obstacles is PageEditObstacles pageSpace)
            available = pageSpace.AllowLineGrowth(obj, available, measured);
        var confidence = fontInstalled || declaredWidth.HasValue ? 1.0 : FallbackConfidence;

        var stylePlan = BuildStylePlan(obj, state, style, sizeScale, embedded);

        // --- Reflow: so quando nao cabe ou quando invade um vizinho ----------

        var overflow = measured - available;
        var relative = available > 0 ? overflow / available : 1.0;

        if (relative > FitTolerance || measurementText.AsSpan().ContainsAny('\r', '\n') ||
            CollidesWithNeighbour(obj, measured, vScaleEff, obstacles))
        {
            return BuildStyledReflowPlan(
                obj, newText, state, encoding, dropKerning, obstacles, stylePlan, embedded,
                measurementText, effectiveEncoding, sizeScale, measured, available, confidence);
        }

        var warnings = new List<string>();
        if (relative > 0)
        {
            warnings.Add($"apertada: excede {overflow:0.##} pt mas dentro da tolerancia");
        }

        if (embedded is not null && !extendOriginal)
        {
            warnings.Add(
                $"fonte trocada para '{embedded.Family}' e embutida como recurso novo " +
                $"({SimpleFontEmbedder.Policy})");
        }

        if (style.FillColor is not null)
        {
            warnings.Add($"cor de preenchimento trocada para {style.FillColor}");
        }

        if (sizeScale != 1.0)
        {
            warnings.Add(
                $"corpo de {state.FontSize:0.##} pt para {state.FontSize * sizeScale:0.##} pt " +
                $"(Tf cru {state.RawFontSize:0.####} -> {state.RawFontSize * sizeScale:0.####})");
        }

        return new TextEditPlan(
            embedded is null ? TextEditLevel.Native : TextEditLevel.FontReconstruction,
            true, measurementText, state, missingGlyphs,
            warnings.Count > 0 ? string.Join("; ", warnings) : null,
            confidence, encodedBytes, effectiveEncoding.kind, measured, available, dropKerning,
            null, null, embedded, stylePlan) { PreservesShapedFace = extendOriginal && !dropKerning };
    }

    /// <summary>
    /// Reflow do bloco com o estilo novo aplicado (S11b).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A copia so serve para medir.</b> O <see cref="LayoutEngine"/> mede a
    /// partir do <see cref="TextObject"/>: a matriz da a escala e a fonte da a
    /// typeface. Em vez de duplicar a logica de quebra, monta-se uma copia com a
    /// matriz escalada e a familia nova e passa-se essa copia — o reflow da S13
    /// segue sem saber que existe troca de estilo.
    /// </para>
    /// <para>
    /// <b>Reducao automatica e recusa.</b> O reflow da S13 tenta reduzir a fonte
    /// ate 80% para fazer caber. Numa troca de estilo <b>explicita</b> isso seria
    /// contradizer o pedido: o usuario escreveu 18 pt e receberia 14 pt sem
    /// aviso. Quando a unica solucao exige reduzir, o plano <b>recusa</b> e diz
    /// qual corpo caberia.
    /// </para>
    /// </remarks>
    private static TextEditPlan BuildStyledReflowPlan(
        TextObject obj,
        string newText,
        TextEditState state,
        EncodingInfo encoding,
        bool dropKerning,
        IReadOnlyList<ModelBounds>? obstacles,
        TextStylePlan stylePlan,
        EmbeddedFontPlan? embedded,
        string measurementText,
        EncodingInfo effectiveEncoding,
        double sizeScale,
        double measured,
        double available,
        double confidence)
    {
        var m = obj.TransformMatrix;
        var measurement = obj.WithMatrixAndFont(
            new ModelMatrix(
                m.A * sizeScale, m.B * sizeScale,
                m.C * sizeScale, m.D * sizeScale,
                m.E, m.F),
            embedded is null
                ? obj.Font
                : new FontInfo { ResourceName = obj.ResourceName ?? "F0", BaseFont = embedded.Family });

        using var privateFont = embedded is null ? null : new SkiaFileGlyphMeasurer(embedded.FontFilePath);
        var result = LayoutEngine.Reflow(measurement, measurementText, obstacles,
            (IGlyphMeasurer?)privateFont ?? new SkiaGlyphMeasurer(measurement), available);

        if (!result.CanApply || result.Layout is null)
        {
            return Reject(
                TextEditLevel.Reflow, obj, newText, state, encoding, dropKerning,
                $"Com o estilo pedido o texto nao cabe: {result.Reason}",
                [], [], measured, available, confidence);
        }

        var layout = result.Layout;

        if (layout.FontScale < 1.0)
        {
            return Reject(
                TextEditLevel.Reflow, obj, newText, state, encoding, dropKerning,
                $"Com o estilo pedido o texto so cabe reduzindo a fonte a " +
                $"{layout.FontScale * 100:0.#}% do tamanho escolhido — e reduzir sozinho " +
                "contradiria o tamanho que voce pediu. Reduza o corpo ou aumente a caixa.",
                [], [], measured, available, confidence);
        }

        var lines = new List<ReflowLineBytes>(layout.Lines.Count);
        foreach (var line in layout.Lines)
        {
            var (bytes, missing) = Encode(line.Text, effectiveEncoding, embedded is null ? obj.Font : null);
            if (missing.Count > 0)
            {
                return Reject(
                    TextEditLevel.FontReconstruction, obj, newText, state, encoding, dropKerning,
                    $"Glifo(s) ausente(s) ao recompor o bloco: {DescribeMissing(missing)}",
                    missing, [], measured, available, confidence);
            }

            lines.Add(new ReflowLineBytes(bytes, line.Text, line.WidthPt));
        }

        var reflowWarning =
            $"reflow em {layout.Lines.Count} linha(s) para caber com o estilo pedido";

        return new TextEditPlan(
            embedded is null ? TextEditLevel.Reflow : TextEditLevel.FontReconstruction,
            true, measurementText, state, [], reflowWarning, confidence,
            [], effectiveEncoding.kind, layout.BlockWidthPt, available, dropKerning,
            new ReflowPlan(lines, layout.FontScale, layout.LineStepTextUnits, layout.BlockHeightPt),
            null, embedded, stylePlan);
    }

    /// <summary>
    /// Monta a instrucao de estilo: o que reemitir antes do trecho e o que
    /// devolver depois dele.
    /// </summary>
    private static TextStylePlan BuildStylePlan(
        TextObject obj,
        TextEditState state,
        TextStyleRequest style,
        double sizeScale,
        EmbeddedFontPlan? embedded)
    {
        var changesSize = Math.Abs(sizeScale - 1.0) > 1e-9;

        // Quando a familia muda, o recurso novo vem do EmbeddedFont; o "recurso
        // de origem" so e necessario para DEVOLVER o Tf ao estado anterior.
        var resource = embedded is not null || !changesSize ? null : obj.ResourceName;
        var restoreResource = embedded is not null || changesSize ? obj.ResourceName : null;

        double? rawSize = changesSize ? state.RawFontSize * sizeScale : null;

        string? colorOperator = null;
        string? restoreColor = null;

        if (style.FillColor is { } color)
        {
            colorOperator = color.FillOperator(style.ColorSpace);
            restoreColor = obj.FillColorOperator ?? obj.FillColor.FillOperator();
        }

        return new TextStylePlan(
            rawSize, resource, restoreResource, colorOperator, restoreColor);
    }

    /// <summary>
    /// Largura que o bloco pode ocupar no estilo novo.
    /// </summary>
    /// <remarks>
    /// O maior entre o avanco do <b>texto original</b> medido com a fonte e o
    /// corpo novos e a aresta do quadrilatero. A primeira parcela e o que faz
    /// "aumentei o corpo" nao quebrar a linha sozinho: a caixa cresce junto com o
    /// texto, que e o que reestilizar significa. A segunda cobre objeto sem texto
    /// original decodificavel.
    /// </remarks>
    private static double StyleAvailableWidth(
        TextObject obj, SKTypeface? typeface, double hScaleEff, double sizeScale)
    {
        var geometry = AvailableWidthAlongAdvance(obj);

        if (string.IsNullOrEmpty(obj.OriginalText))
        {
            return geometry;
        }

        var advance =
            (MeasureEmAdvance(typeface, obj.OriginalText) * hScaleEff) +
            (SpacingAdvance(obj, obj.OriginalText) * sizeScale);

        return Math.Max(advance, geometry);
    }

    /// <summary>
    /// Verdadeiro quando o bloco no estilo novo invade a caixa de um vizinho.
    /// </summary>
    /// <remarks>
    /// <b>Sem isso o DoD "sem sobrepor vizinhos" nao tem dente.</b> A checagem do
    /// <see cref="LayoutEngine"/> so roda quando o texto <i>nao cabe</i>; aumentar
    /// o corpo de um texto curto nao aciona reflow nenhum, mas a caixa cresce e
    /// pode entrar em cima do bloco ao lado. A caixa e construida a partir da
    /// direcao de avanco da matriz (mesma convencao de
    /// <c>LayoutEngine.BlockBounds</c>), com a tolerancia de area da S13.
    /// </remarks>
    private static bool CollidesWithNeighbour(
        TextObject obj,
        double width,
        double vScaleEff,
        IReadOnlyList<ModelBounds>? obstacles)
    {
        if (obstacles is null)
        {
            return false;
        }

        var block = LayoutEngine.BlockBounds(obj, width, 0, 1, vScaleEff);
        if (obstacles is PageEditObstacles pageSpace)
        {
            block = pageSpace.DisplayBounds(block, obj.MoveOffset);
            if (pageSpace.ExtendsBeyondPage(block)) return true;
        }

        foreach (var other in obstacles)
        {
            if (other.IsEmpty || !block.IntersectsWith(other))
            {
                continue;
            }

            if (SameBox(other, obj.BoundingBox))
            {
                continue;
            }

            var overlapX = Math.Min(block.Right, other.Right) - Math.Max(block.Left, other.Left);
            var overlapY = Math.Min(block.Top, other.Top) - Math.Max(block.Bottom, other.Bottom);
            if (overlapX > 0 && overlapY > 0 && overlapX * overlapY > LayoutEngine.CollisionTolerancePt2)
            {
                return true;
            }
        }

        return false;
    }

    private static bool SameBox(ModelBounds a, ModelBounds b) =>
        Math.Abs(a.Left - b.Left) < 0.01 &&
        Math.Abs(a.Bottom - b.Bottom) < 0.01 &&
        Math.Abs(a.Width - b.Width) < 0.01 &&
        Math.Abs(a.Height - b.Height) < 0.01;

    private static SKTypeface? LoadTypefaceFromFile(string path)
    {
        try
        {
            return SKTypeface.FromFile(path);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ============================================== S11b: insercao ----

    /// <summary>
    /// Plano de um bloco de texto <b>novo</b>, onde nao havia texto nenhum.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A fonte e resolvida pelo catalogo, nao pelo pedido.</b> O pedido traz
    /// so a familia; o arquivo vem do <see cref="IFontCatalog"/>, que e o mesmo
    /// que a interface mostrou ao usuario. Se o arquivo saisse de outro lugar, a
    /// previa e a gravacao poderiam usar fontes diferentes.
    /// </para>
    /// <para>
    /// <b>As tres checagens da S14 valem inteiras aqui:</b> licenca
    /// (<c>fsType</c>), byte em WinAnsi e cobertura de glifo. Um bloco novo com
    /// <c>fsType</c> restrito nao entra — recusa, nao aviso.
    /// </para>
    /// <para>
    /// <b>Nao escreve no PDF.</b> Devolve o plano; o content stream novo e a
    /// gravacao sao do <see cref="IPatchWriter"/>.
    /// </para>
    /// </remarks>
    public TextEditPlan PlanInsertion(TextInsertionRequest request, IGlyphMeasurer? measurer = null)
    {
        var plan = ComposeInsertion(request, measurer);
        if (plan.CanApply && request.AvailablePageHeightPt is double available && plan.Insertion is { } block &&
            block.BlockHeightPt > available + .00001)
            return plan with { CanApply = false, Insertion = null, Confidence = 0,
                Warning = $"O texto precisa de {block.BlockHeightPt:0.##} pt de altura e há {available:0.##} pt até a borda inferior da página. Alargue a caixa, reduza o texto ou posicione o bloco mais acima." };
        return plan;
    }

    private TextEditPlan ComposeInsertion(TextInsertionRequest request, IGlyphMeasurer? measurer)
    {
        ArgumentNullException.ThrowIfNull(request);

        var state = new TextEditState(
            ObjectId: $"p{request.PageIndex}/new",
            SourceStreamId: string.Empty,
            OperatorRange: OperatorRange.Empty,
            FontBaseFont: request.Family,
            FontWeight: 400,
            FontIsItalic: false,
            FontSize: request.FontSizePt,
            HorizScale: 100,
            Rise: 0,
            RotationDegrees: 0,
            BaselineX: request.BaselineX,
            BaselineY: request.BaselineY,
            FillColor: request.FillColor,
            FillColorUnresolved: false,
            RawFontSize: request.FontSizePt);


        TextEditPlan Refuse(string reason, IReadOnlyList<int>? missing = null) =>
            new(TextEditLevel.FontReconstruction, false, request.Text, state, missing ?? [], reason,
                0, [], TextEncodingKind.Literal, 0, request.BoxWidthPt, false,
                null, null, null, null, null);

        if (string.IsNullOrWhiteSpace(request.Text))
        {
            return Refuse("Texto vazio: nao ha o que inserir.");
        }

        if (string.IsNullOrWhiteSpace(request.Family))
        {
            return Refuse("Escolha uma fonte para o texto novo.");
        }

        if (InsertionLayout.GeometryProblem(request) is { } problem) return Refuse(problem);

        var path = request.FontFilePath;
        if (path is null && _fontCatalog.Find(request.Family) is { CanEmbed: true } choice)
            path = choice.GetEmbeddingPath();
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return Refuse(
                $"A familia '{request.Family}' nao esta instalada com arquivo localizavel: " +
                "sem o arquivo nao ha o que gravar como /FontFile2, e o texto nao apareceria " +
                "em outro computador.");
        }

        var verdict = FontEmbeddingPolicy.Evaluate(path);
        if (!verdict.Allowed)
        {
            return Refuse(
                $"A licenca de '{request.Family}' nao permite embutir: {verdict.Reason}. " +
                "Gravar violaria a licenca do fabricante.");
        }

        byte[] fontBytes;
        try
        {
            fontBytes = File.ReadAllBytes(path);
        }
        catch (Exception ex)
        {
            return Refuse($"O arquivo da fonte nao pode ser lido ({ex.GetType().Name}).");
        }

        var program = TrueTypeFontProgram.Load(fontBytes);
        if (program is null)
        {
            return Refuse(
                $"O arquivo de '{request.Family}' nao tem contornos TrueType (CFF ou colecao " +
                "nao viram /FontFile2).");
        }

        var normalized = request.Text.Normalize(NormalizationForm.FormC);

        // As quebras de linha nao chegam ao arquivo: o InsertionLayout as consome
        // ao dividir os paragrafos, e cada linha e codificada — e conferida — uma
        // a uma logo abaixo. Incluir '\n' aqui recusaria todo bloco de duas
        // linhas, que e justamente o caso que a tarefa 3 da S11b existe para
        // atender. Os demais caracteres de controle continuam recusados.
        var encoding = EmbeddedEncoding(normalized, program);
        if (UnsupportedCompositeCharacters(normalized, encoding) is { Length: > 0 } unsupported)
        {
            if (_complexLayout is not null && !normalized.Any(c => char.IsControl(c) && c is not ('\r' or '\n')))
            {
                try
                {
                    var shaped = _complexLayout.Shape(request with { Text = normalized }, path);
                    double step = request.LineSpacingPt > 0 ? request.LineSpacingPt :
                        request.FontSizePt * InsertionLayout.DefaultLineHeightFactor;
                    var block = new TextInsertionPlan(request.PageIndex, request.BaselineX, request.BaselineY,
                        request.FontSizePt, request.Family, path, request.FillColor, request.Alignment, step,
                        shaped, false) { UsesUnicodeFont = true, ColorSpace = request.ColorSpace };
                    return new TextEditPlan(TextEditLevel.FontReconstruction, true, normalized, state, [],
                        null, 1, [], TextEncodingKind.HexString, shaped.Max(l => l.WidthPt), request.BoxWidthPt,
                        false, null, null, null, null, block);
                }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IOException or InvalidOperationException)
                {
                    return Refuse($"Não foi possível compor o texto em '{request.Family}'. {ex.Message}");
                }
            }
            return Refuse($"O texto requer composição de glifos para {DescribeMissing(unsupported)}.", unsupported);
        }

        var uncovered = MissingGlyphs(program, normalized);
        if (uncovered.Length > 0)
        {
            return Refuse(
                $"A fonte '{request.Family}' nao tem glifo para {DescribeMissing(uncovered)}: " +
                "gravar produziria o quadrado vazio (.notdef).", uncovered);
        }

        using var owned = measurer is null ? new SkiaFileGlyphMeasurer(path) : null;
        var effectiveMeasurer = measurer ?? owned!;
        if (measurer is null && !owned!.IsUsable)
        {
            return Refuse("A fonte escolhida nao pode ser aberta para medir o texto.");
        }

        var normalizedRequest = request with { Text = normalized };
        var layout = InsertionLayout.Layout(normalizedRequest, effectiveMeasurer);
        if (!layout.CanApply)
        {
            return Refuse(layout.Reason ?? "Nao foi possivel compor o bloco.");
        }

        var lines = new List<TextInsertionLine>(layout.Lines.Count);
        foreach (var line in layout.Lines)
        {
            var (bytes, missing) = Encode(line.Text, encoding, null);
            if (missing.Count > 0)
            {
                return Refuse(
                    $"A codificacao do texto falhou para {DescribeMissing(missing)}.", missing);
            }

            lines.Add(new TextInsertionLine(
                line.Text, bytes, line.WidthPt, line.XOffsetPt, line.WordSpacingPt));
        }

        var insertion = new TextInsertionPlan(
            request.PageIndex,
            request.BaselineX,
            request.BaselineY,
            request.FontSizePt,
            request.Family,
            path,
            request.FillColor,
            request.Alignment,
            layout.LineStepPt,
            lines,
            layout.JustificationFellBack) { UsesUnicodeFont = encoding.kind == TextEncodingKind.HexString, ColorSpace = request.ColorSpace };

        var warnings = new List<string>
        {
            $"bloco novo em {lines.Count} linha(s) com '{request.Family}' " +
            $"({SimpleFontEmbedder.Policy})",
        };

        if (layout.JustificationFellBack)
        {
            warnings.Add(
                "justificacao pedida, mas nem toda linha pode ser justificada " +
                "(linha sem espaco, ou sobra grande demais) — as demais saem a esquerda");
        }

        return new TextEditPlan(
            TextEditLevel.FontReconstruction, true, normalized, state, [], string.Join("; ", warnings),
            1.0, [], encoding.kind, layout.BlockWidthPt, request.BoxWidthPt, false,
            null, null, null, null, insertion);
    }

    /// <summary>
    /// Caminho de <b>embutir fonte</b> (S14, tarefa 3): monta o plano que troca
    /// o operador para uma fonte nova, embutida pelo writer como recurso novo.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que trocar de fonte e a unica saida.</b> A armadilha nº 2 da S14 e
    /// literal: nao existe "acrescentar um glifo" a um subset embutido — ele tem
    /// <c>CIDToGIDMap</c>, array <c>W</c> e CMap proprios, e editar a fonte
    /// existente quebraria todos os outros usos dela no documento. O texto novo
    /// ganha uma fonte <b>nova</b>, e o resto do documento mantem a original.
    /// </para>
    /// <para>
    /// <b>As quatro recusas, cada uma com motivo proprio.</b> Licenca que proibe
    /// (<c>fsType</c>), arquivo ausente, metricas divergentes e <c>Tf</c> cru
    /// desconhecido. Nenhuma delas e "aviso": todas impedem gravar. O motivo sai
    /// no <c>Warning</c> do plano recusado, e nao num log — o usuario tem de
    /// saber <b>por que</b> o caractere nao entra.
    /// </para>
    /// <para>
    /// <b>Metrica divergente e recusa, nao "escolhe parecida".</b> Trocar por
    /// uma fonte de largura diferente muda o avanco do trecho e desloca todo o
    /// resto da linha (armadilha nº 1). Recalcular as posicoes seguintes e
    /// trabalho de layout (S13); aqui, divergiu, recusa.
    /// </para>
    /// </remarks>
    private static TextEditPlan? TryBuildEmbeddedPlan(
        TextObject obj,
        string newText,
        TextEditState state,
        EncodingInfo encoding,
        bool dropKerning,
        FontSubstitution substitution,
        string baseReason,
        double available,
        double confidence,
        IReadOnlyList<ModelBounds>? obstacles,
        out string blockReason)
    {
        blockReason = string.Empty;

        if (!substitution.EmbeddingAllowed)
        {
            blockReason = "Sem licenca para embutir a fonte, gravar violaria a licenca " +
                          "do fabricante — recusa, nao aviso (armadilha 3).";
            return null;
        }

        // A metrica vem ANTES do arquivo de proposito. Quando a candidata e
        // metricamente incompativel, o resolvedor devolve o caminho nulo — ele
        // nao escolheu a fonte, so a descartou. Checar o arquivo primeiro
        // relata "arquivo nao localizado", que e falso e manda o usuario
        // procurar um problema que nao existe. O motivo tem de ser o da recusa
        // real: a metrica.
        if (!substitution.IsMetricCompatible)
        {
            blockReason = $"A fonte escolhida tem metricas divergentes ({substitution.Reason}), " +
                          "e gravar mudaria o avanco do trecho, deslocando o resto da linha " +
                          "(armadilha 1).";
            return null;
        }

        var path = substitution.FontFilePath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            blockReason = "O arquivo da fonte nao foi localizado: sem ele nao ha o que " +
                          "embutir, e o caractere nao apareceria em outro computador.";
            return null;
        }

        if (obj.RawFontSize <= 0 || string.IsNullOrEmpty(obj.ResourceName))
        {
            blockReason = "Falta o Tf cru ou o nome do recurso de fonte do operador: sem " +
                          "eles nao ha como reemitir o trecho com a fonte nova.";
            return null;
        }

        byte[] fontBytes;
        try
        {
            fontBytes = File.ReadAllBytes(path);
        }
        catch (Exception ex)
        {
            blockReason = $"O arquivo da fonte nao pode ser lido ({ex.GetType().Name}).";
            return null;
        }

        var program = TrueTypeFontProgram.Load(fontBytes);
        if (program is null)
        {
            blockReason = "O arquivo da fonte nao tem contornos TrueType (CFF ou colecao " +
                          "nao viram /FontFile2).";
            return null;
        }

        // O texto vai para uma pagina de codigos WinAnsi: normalizar para NFC
        // resolve 'c' + cedilha composta no mesmo caractere do teclado, e cada
        // caractere tem de caber num byte.
        var normalized = newText.Normalize(NormalizationForm.FormC);

        var replacementEncoding = EmbeddedEncoding(normalized, program);
        if (UnsupportedCompositeCharacters(normalized, replacementEncoding) is { Length: > 0 } unsupported)
        {
            blockReason = $"O texto requer composição de glifos para {DescribeMissing(unsupported)}.";
            return null;
        }

        var uncovered = MissingGlyphs(program, normalized);
        if (uncovered.Length > 0)
        {
            blockReason = $"A fonte '{substitution.UsedFamily}' tambem nao tem glifo para " +
                          $"{DescribeMissing(uncovered)}.";
            return null;
        }

        // Daqui para baixo o texto esta garantidamente escrevivel e desenhavel.
        var (encoded, stillMissing) = Encode(normalized.ReplaceLineEndings(""), replacementEncoding, null);
        if (stillMissing.Count > 0)
        {
            // Nao deveria acontecer (as duas checagens acima cobrem); se
            // acontecer, recusar e melhor que gravar meio texto.
            blockReason = $"A codificacao do texto novo falhou para " +
                          $"{DescribeMissing(stillMissing)}.";
            return null;
        }

        var m = obj.TransformMatrix;
        var hScale = Math.Sqrt((m.A * m.A) + (m.B * m.B));
        var measured = MeasureWithFontFile(path, normalized, hScale) + SpacingAdvance(obj, normalized);
        var fontPlan = PlanEmbeddedFont(substitution.UsedFamily, path, obj, program, normalized);
        if (normalized.AsSpan().ContainsAny('\r', '\n'))
            return BuildStyledReflowPlan(obj, newText, state, encoding, dropKerning, obstacles,
                new TextStylePlan(null, null, null, null, null), fontPlan, normalized, replacementEncoding,
                1, measured, available, confidence) with { Substitution = substitution };

        var kb = fontBytes.Length / 1024.0;
        var warning =
            $"{baseReason}. Fonte '{substitution.UsedFamily}' embutida como recurso novo " +
            $"({SimpleFontEmbedder.Policy}; {kb:0} KB acrescentados ao arquivo). " +
            "O restante do documento mantem a fonte original.";

        return new TextEditPlan(
            TextEditLevel.FontReconstruction, true, normalized, state, [], warning, confidence,
            encoded, replacementEncoding.kind, measured, available, dropKerning,
            null, substitution,
            fontPlan);
    }

    /// <summary>
    /// Avanco do texto com o proprio arquivo da fonte a ser embutida, em
    /// unidades em. Zero quando o arquivo nao pode ser aberto pelo Skia.
    /// </summary>
    /// <remarks>
    /// Medir com a fonte que vai ser <b>gravada</b>, e nao com a que estava
    /// instalada, e o unico jeito de o numero do plano bater com o que o leitor
    /// vai desenhar — as duas podem divergir (versao diferente da mesma familia).
    /// </remarks>
    private static double MeasureWithFontFile(string path, string text, double hScale)
    {
        try
        {
            using var typeface = SKTypeface.FromFile(path);
            return MeasureEmAdvance(typeface, text) * hScale;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>
    /// Tenta o reflow (S13) quando a nova string nao cabe na linha original.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Sem efeito colateral (armadilha 5 da S13).</b> O
    /// <see cref="LayoutEngine"/> so calcula. Se ele nao achar solucao, o plano
    /// sai recusado e nada muda no documento — reflow parcial que falha no meio
    /// deixaria o PDF inconsistente, entao mede-se tudo antes de aplicar.
    /// </para>
    /// <para>
    /// <b>A reducao de fonte e registrada</b> no <see cref="ReflowPlan.FontScale"/>
    /// e no aviso, para a UI poder avisar e o revisor poder auditar.
    /// </para>
    /// </remarks>
    private static TextEditPlan BuildReflowPlan(
        TextObject obj,
        string newText,
        TextEditState state,
        EncodingInfo encoding,
        bool dropKerning,
        IReadOnlyList<ModelBounds>? obstacles,
        byte[] singleLineBytes,
        double overflow,
        double relative,
        double measured,
        double available,
        double confidence)
    {
        // The ink box omits side bearings. A line break after the existing word must still fit that word.
        var result = LayoutEngine.Reflow(obj, newText, obstacles, new SkiaGlyphMeasurer(obj), available);

        if (!result.CanApply || result.Layout is null)
        {
            return Reject(
                TextEditLevel.Reflow, obj, newText, state, encoding, dropKerning,
                $"A nova string excede a caixa em {overflow:0.##} pt " +
                $"({relative * 100:0.#}%) e nao ha reflow possivel: {result.Reason}",
                [], singleLineBytes, measured, available, confidence);
        }

        var layout = result.Layout;

        TextStylePlan? scaledFont = null;
        if (layout.FontScale < 1)
        {
            if (state.RawFontSize <= 0 || string.IsNullOrWhiteSpace(obj.ResourceName) ||
                obj.WordSpacing != 0 || obj.LetterSpacing != 0)
                return Reject(TextEditLevel.Reflow, obj, newText, state, encoding, dropKerning,
                    "Falta espaço no trecho. Aumente a caixa para preservar o corpo e o espaçamento da fonte.",
                    [], singleLineBytes, measured, available, confidence);
            scaledFont = new(state.RawFontSize * layout.FontScale, obj.ResourceName, obj.ResourceName, null, null);
        }

        var lines = new List<ReflowLineBytes>(layout.Lines.Count);

        foreach (var line in layout.Lines)
        {
            var (bytes, missing) = Encode(line.Text, encoding, obj.Font);
            if (missing.Count > 0)
            {
                // Armadilha 7: subglifo ausente torna o reflow impossivel.
                // Recusa antes de aplicar — nunca grava .notdef.
                return Reject(
                    TextEditLevel.FontReconstruction, obj, newText, state, encoding, dropKerning,
                    $"Glifo(s) ausente(s) ao recompor o bloco: {DescribeMissing(missing)}",
                    missing, [], measured, available, confidence);
            }

            lines.Add(new ReflowLineBytes(bytes, line.Text, line.WidthPt));
        }

        var warning = layout.FontScale < 1.0
            ? $"reflow em {layout.Lines.Count} linha(s); fonte reduzida a " +
              $"{layout.FontScale * 100:0.#}% do original"
            : $"reflow em {layout.Lines.Count} linha(s)";

        return new TextEditPlan(
            TextEditLevel.Reflow, true, newText, state, [], warning, confidence,
            [], encoding.kind, layout.BlockWidthPt, available, dropKerning,
            new ReflowPlan(lines, layout.FontScale, layout.LineStepTextUnits, layout.BlockHeightPt), Style: scaledFont);
    }

    /// <summary>
    /// Verdadeiro quando a familia esta instalada no sistema — sem isso a
    /// medida do Skia cai num fallback e a confianca diminui.
    /// </summary>
    public static bool IsFamilyInstalled(string family)
    {
        if (string.IsNullOrWhiteSpace(family))
        {
            return false;
        }

        return SKFontManager.Default.FontFamilies
            .Any(f => string.Equals(f, family, StringComparison.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------- estado --

    public static TextEditPlan ClearInvisibleScanText(TextObject obj)
    {
        if (obj.TextRenderMode != TextRenderMode.Invisible || !obj.OperatorRange.IsValid ||
            obj.ShowOperator is not ("Tj" or "TJ" or "'" or "\""))
            throw new InvalidOperationException("A camada pesquisável usa recorte ou um operador de texto não reconhecido.");
        return new(TextEditLevel.Native, true, "", CaptureState(obj), [], null, 1, [], TextEncodingKind.Literal,
            0, 0, true) { OriginalShowOperator = obj.ShowOperator, OriginalWordSpacing = obj.WordSpacing,
                OriginalLetterSpacing = obj.LetterSpacing };
    }

    private static TextEditState CaptureState(TextObject obj)
    {
        var m = obj.TransformMatrix;

        // Rotacao no espaco EXIBIDO, tirada do proprio quadrilatero — nao da
        // matriz, que esta no espaco da pagina e ignora o /Rotate. Em
        // sample-03 (pagina /Rotate 90) os dois divergem em exatamente 90°.
        var rotation = RotationDegrees(obj);

        return new TextEditState(
            ObjectId: obj.Id,
            SourceStreamId: obj.SourceStreamId,
            OperatorRange: obj.OperatorRange,
            FontBaseFont: obj.Font is null ? null : StripSubsetPrefix(obj.Font.BaseFont),
            FontWeight: obj.FontWeight,
            FontIsItalic: obj.FontStyle != FontStyle.Normal,
            FontSize: Math.Sqrt((m.C * m.C) + (m.D * m.D)),
            HorizScale: obj.HorizScale,
            Rise: obj.Rise,
            RotationDegrees: rotation,
            BaselineX: m.E,
            BaselineY: m.F,
            FillColor: obj.FillColor,
            FillColorUnresolved: obj.FillColorUnresolved,
            // O Tf cru, nao o efetivo: e este numero que volta ao arquivo quando
            // a edicao troca de fonte (S14) ou reduz o corpo (S13).
            RawFontSize: obj.RawFontSize) { FormPath = obj.FormPath, RecoveredFont = obj.Font?.RecoveredCidText is null ? null : obj.Font };
    }

    /// <summary>
    /// Largura que a nova string pode ocupar, em pontos.
    /// </summary>
    /// <remarks>
    /// <para>
    /// E o <b>maior</b> entre o avanco do texto original e a aresta do
    /// quadrilatero. Por que os dois:
    /// </para>
    /// <list type="bullet">
    /// <item><description>
    /// O <see cref="TextObject.Quad"/> e a extensao da <b>tinta</b>, nao do
    /// avanco: vem dos bounding boxes dos glifos e exclui as laterais
    /// (side bearings). Medido no corpus, isso subestima seriamente a caixa:
    /// em <c>real-01-chromium.pdf</c> o "l" tem 2,74 pt de tinta contra 5,55 pt
    /// de avanco (102% de erro) e o "." tem 1,30 contra 3,00 (130%). Comparar
    /// a medida da string nova com a tinta do original reprovaria a reescrita
    /// do proprio texto — 229 objetos do corpus caiam em Reflow sem motivo.
    /// </description></item>
    /// <item><description>
    /// Medir o avanco do original com a <b>mesma</b> typeface usada para a
    /// string nova faz o erro de substituicao de fonte se cancelar: se a fonte
    /// instalada for mais larga que a do PDF, os dois lados erram junto. Essa e
    /// a unica comparacao que sobrevive a fonte nao instalada.
    /// </description></item>
    /// </list>
    /// <para>
    /// Sem texto original decodificavel (objeto sem letras ou texto vazio)
    /// sobra a aresta do quadrilatero, que e o unico dado disponivel.
    /// </para>
    /// </remarks>
    internal static double? DeclaredWidth(TextObject text, string value, double scale)
    {
        if (text.RawFontSize <= 0 || text.Font?.HorizontalWidths is not { } widths) return null;
        var encoding = ResolveEncoding(text.Encoding, text.Font);
        if (encoding.kind == TextEncodingKind.Unsupported) return null;
        bool original = value == text.OriginalText && text.SourceOperandBytes.Length > 0;
        var (bytes, missing) = original ? (text.SourceOperandBytes, (IReadOnlyList<int>)Array.Empty<int>()) : Encode(value, encoding, text.Font);
        if (missing.Count != 0) return null;
        bool cid = encoding.kind == TextEncodingKind.HexString;
        var distance = PdfTextAdvances.Measure(text, bytes, !original && !cid, cid, text.RawFontSize, widths, text.Font.DefaultHorizontalWidth);
        if (original) distance -= text.SpacingAdjustments.Sum(a => a.Amount);
        return distance * scale / 1000;
    }

    private static double AvailableWidth(TextObject obj, SKTypeface? typeface, double hScale)
    {
        var pelaGeometria = AvailableWidthAlongAdvance(obj);

        if (string.IsNullOrEmpty(obj.OriginalText))
        {
            return pelaGeometria;
        }

        var emOriginal = MeasureEmAdvance(typeface, obj.OriginalText);
        var avancoOriginal = DeclaredWidth(obj, obj.OriginalText, hScale) ?? (emOriginal * hScale + SpacingAdvance(obj, obj.OriginalText));

        return Math.Max(avancoOriginal, pelaGeometria);
    }

    /// <summary>
    /// Extensao da tinta ao longo da direcao de leitura, em pontos.
    /// </summary>
    /// <remarks>
    /// <para>
    /// E o comprimento da aresta <c>P0 -&gt; P1</c> do
    /// <see cref="TextObject.Quad"/>: o <c>PdfAnalyzer.MeasureText</c> monta o
    /// quadrilatero no referencial do proprio texto, com <c>P0 = (uMin, vMin)</c>
    /// e <c>P1 = (uMax, vMin)</c>. Logo essa aresta <b>e</b> a extensao de
    /// leitura — nao a largura do AABB, que em texto girado mistura avanco e
    /// altura (<c>w*cos + h*sen</c>) e erra nos dois sentidos: superestima em
    /// angulo pequeno e subestima em angulo grande.
    /// </para>
    /// <para>
    /// <b>Por que nao usar a direcao da matriz.</b>
    /// <see cref="TextObject.TransformMatrix"/> esta no espaco da <b>pagina</b>
    /// (sem <c>/Rotate</c>), enquanto <see cref="TextObject.Quad"/> e
    /// <see cref="TextObject.BoundingBox"/> estao no espaco <b>exibido</b> (com
    /// <c>/Rotate</c> aplicado). Medido em <c>sample-03-rotacionado-90.pdf</c>:
    /// a matriz diz 0° e o quadrilatero diz -90°. Projetar o quadrilatero no
    /// eixo da matriz devolvia a <b>altura</b> do texto (24,46 pt) como se
    /// fosse a largura disponivel, contra 271 pt de avanco real — um erro de
    /// mais de 1000% que passaria por todo o corpus nao rotacionado.
    /// O comprimento da aresta e invariante por rotacao, entao e valido nos
    /// dois espacos.
    /// </para>
    /// <para>
    /// Sem quadrilatero (objeto sem letras associadas) cai na largura do AABB,
    /// o unico dado disponivel.
    /// </para>
    /// </remarks>
    /// <remarks>
    /// <c>internal</c> porque o <see cref="LayoutEngine"/> usa a mesma aresta
    /// como largura de linha: o bloco recomposto preenche a caixa do objeto, e
    /// a caixa e esta aresta (nao a largura do AABB, que em texto inclinado
    /// mistura avanco e altura).
    /// </remarks>
    internal static double AvailableWidthAlongAdvance(TextObject obj)
    {
        var quad = obj.Quad;
        if (!quad.IsDegenerate)
        {
            var dx = quad.P1.X - quad.P0.X;
            var dy = quad.P1.Y - quad.P0.Y;
            var length = Math.Sqrt((dx * dx) + (dy * dy));
            if (length > 0)
            {
                return length;
            }
        }

        return obj.BoundingBox.Width;
    }

    // ------------------------------------------------------------- medida --

    /// <summary>
    /// Avanco do texto em unidades em (1000 por em), com a typeface informada.
    /// </summary>
    /// <remarks>
    /// Publica porque o <see cref="LayoutEngine"/> (S13) precisa medir com a
    /// <b>mesma</b> typeface que o motor usou para decidir o nivel da edicao —
    /// medir com familias diferentes faz o texto caber na medida e nao caber
    /// na pagina.
    /// </remarks>
    public static double MeasureEmAdvance(SKTypeface? typeface, string text)
    {
        if (string.IsNullOrEmpty(text) || typeface is null)
        {
            return 0;
        }

        // SkiaSharp 3+ tirou Typeface/TextSize/MeasureText do SKPaint: metrica
        // de texto agora e SKFont.
        using var font = new SKFont(typeface, MeasureEm)
        {
            // Metrica pura: sem hinting e com metricas lineares a largura e a
            // do avanco da fonte, que e o que o PDF usa para posicionar o
            // proximo glifo — nao a largura rasterizada do glyph.
            Hinting = SKFontHinting.None,
            Subpixel = true,
            LinearMetrics = true,
        };

        return font.MeasureText(text) / MeasureEm;
    }

    /// <summary>
    /// Angulo da direcao de leitura no espaco exibido, em graus.
    /// </summary>
    /// <remarks>
    /// Vem da aresta <c>P0 -&gt; P1</c> do quadrilatero, que e o proprio eixo
    /// de avanco. A matriz daria o angulo no espaco da pagina (sem
    /// <c>/Rotate</c>) — numero diferente para a mesma linha de texto.
    /// </remarks>
    private static double RotationDegrees(TextObject obj)
    {
        var quad = obj.Quad;
        if (quad.IsDegenerate)
        {
            return 0;
        }

        return Math.Atan2(quad.P1.Y - quad.P0.Y, quad.P1.X - quad.P0.X) * (180.0 / Math.PI);
    }

    /// <summary>
    /// Contribuicao de <c>Tc</c> (espacamento entre caracteres) e <c>Tw</c>
    /// (entre palavras) ao avanco, em pontos.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>Tc</c> e <c>Tw</c> vivem em unidades de texto <b>nao</b> escaladas
    /// pela fonte — o <c>Tfs</c> nao entra. Verificado em
    /// <c>hard-06</c>: o content stream diz <c>2 Tc 4 Tw</c> com <c>12 Tf</c>
    /// para "Subtotal com Tc e Tw" (20 caracteres, 3 espacos), entao a
    /// contribuicao correta e <c>2*19 + 4*3 = 50 pt</c>, e nao 600.
    /// Multiplicar pelo tamanho da fonte (erro que este codigo ja cometeu)
    /// superestima em 12x e derruba para Reflow um texto que cabe.
    /// </para>
    /// <para>
    /// <b>Limitacao:</b> assume <c>|Tm x CTM| = 1</c>, isto e, que a unidade
    /// de texto ja e o ponto da pagina. Vale para todo produtor que nao
    /// escala a pagina por <c>cm</c>. Onde ha escala (o Chromium usa 0,75) o
    /// termo de espacamento fica superestimado nessa mesma proporcao — e como
    /// <c>Tc</c>/<c>Tw</c> sao zero na pratica totalidade dos PDFs reais, o
    /// efeito e desprezivel. O modelo nao carrega o <c>Tf</c> cru, entao a
    /// escala exata nao e recuperavel a partir da matriz.
    /// </para>
    /// </remarks>
    /// <remarks>
    /// <c>internal</c> porque o <see cref="LayoutEngine"/> (S13) soma o mesmo
    /// termo de espacamento ao medir cada linha candidata — duplicar a formula
    /// faria o reflow e o motor discordarem sobre a mesma string.
    /// </remarks>
    internal static double SpacingAdvance(TextObject obj, string text)
    {
        if (text.Length == 0)
        {
            return 0;
        }

        var advance = 0.0;

        // Tc vale entre glifos: n caracteres tem n-1 intervalos.
        if (obj.LetterSpacing != 0 && text.Length > 1)
        {
            advance += obj.LetterSpacing * (text.EnumerateRunes().Count() - 1);
        }

        // Tw vale para cada codigo 32 (espaco).
        if (obj.WordSpacing != 0)
        {
            var spaces = text.Count(c => c == ' ');
            advance += obj.WordSpacing * spaces;
        }

        return advance;
    }

    // ---------------------------------------------------------- typeface --

    /// <summary>
    /// Typeface usada para medir o objeto (a mesma regra de
    /// <see cref="FamilyOf"/>), informando se a familia esta instalada.
    /// </summary>
    /// <remarks>
    /// Publica pelo mesmo motivo de <see cref="MeasureEmAdvance"/>: o
    /// <see cref="LayoutEngine"/> mede com a typeface do motor, nao com a sua.
    /// </remarks>
    public static SKTypeface? ResolveTypeface(TextObject obj, out bool installed)
    {
        var family = FamilyOf(obj);
        installed = IsFamilyInstalled(family);

        var weight = Math.Clamp(obj.FontWeight, 100, 900);
        var slant = obj.FontStyle == FontStyle.Normal
            ? SKFontStyleSlant.Upright
            : SKFontStyleSlant.Italic;

        var style = new SKFontStyle(weight, (int)SKFontStyleWidth.Normal, slant);
        var typeface = SKTypeface.FromFamilyName(family, style);

        if (typeface is null && !string.IsNullOrEmpty(family))
        {
            typeface = SKTypeface.FromFamilyName(family);
        }

        return typeface ?? SKTypeface.Default;
    }

    /// <summary>
    /// Familia usada para medir: tira o prefixo de subset e reduz variantes
    /// PostScript (<c>Arial-BoldMT</c>) a uma familia instalada.
    /// </summary>
    /// <remarks>
    /// Publica porque a caixa de edicao da UI (S11) precisa desenhar com a
    /// <b>mesma</b> familia com que o motor mediu — se cada lado resolver o
    /// nome por conta propria, o texto digitado pode caber na medida e nao
    /// caber na tela.
    /// </remarks>
    public static string FamilyOf(TextObject obj)
    {
        var baseFont = obj.Font?.BaseFont;
        if (string.IsNullOrWhiteSpace(baseFont))
        {
            return string.Empty;
        }

        var name = StripSubsetPrefix(baseFont);
        return MapToInstalledFamily(name);
    }

    /// <summary>
    /// Familia instalada a partir do <c>/BaseFont</c>, sem precisar do
    /// <see cref="TextObject"/>.
    /// </summary>
    /// <remarks>
    /// O <see cref="FontResolver"/> (S14) recebe um <see cref="FontInfo"/> — a
    /// analise da fonte — e nao o objeto de texto. Essa e a mesma regra de
    /// <see cref="FamilyOf(TextObject)"/>, para os dois lados nao divergirem.
    /// </remarks>
    public static string FamilyFromBaseFont(string? baseFont)
    {
        if (string.IsNullOrWhiteSpace(baseFont))
        {
            return string.Empty;
        }

        return MapToInstalledFamily(StripSubsetPrefix(baseFont));
    }

    /// <summary>Tira o prefixo de subset: <c>BCDEEE+Arial-BoldMT</c> → <c>Arial-BoldMT</c>.</summary>
    private static string StripSubsetPrefix(string baseFont)
    {
        var plus = baseFont.IndexOf('+');
        return plus < 0 ? baseFont : baseFont[(plus + 1)..];
    }

    /// <summary>
    /// Reduz o nome PostScript a uma familia que exista no Windows.
    /// </summary>
    /// <remarks>
    /// O teste de cada apelido e por <c>Contains</c> porque os produtores
    /// variam: <c>ArialMT</c>, <c>Arial-BoldMT</c>, <c>ArialNarrow</c>. A
    /// ordem importa — <c>TimesNewRomanPSMT</c> cai em "TimesNewRoman" antes
    /// de qualquer outro.
    /// </remarks>
    private static string MapToInstalledFamily(string name)
    {
        if (WindowsFontCatalog.FamilyForName(name) is { } exact) return exact;
        foreach (var candidate in new[]
                 {
                     "Arial", "TimesNewRoman", "Times", "CourierNew", "Courier",
                     "Calibri", "Cambria", "Consolas", "Verdana", "Tahoma", "Georgia",
                     "Helvetica", "Symbol", "ZapfDingbats",
                 })
        {
            if (name.Contains(candidate, StringComparison.OrdinalIgnoreCase))
            {
                return candidate switch
                {
                    "TimesNewRoman" or "Times" => "Times New Roman",
                    "CourierNew" or "Courier" => "Courier New",
                    _ => candidate,
                };
            }
        }

        // Sem apelido conhecido: tenta o nome como veio (funciona para fontes
        // cujo nome PostScript e tambem o nome da familia instalada).
        return name;
    }

    // ---------------------------------------------------------- encoding --

    private readonly record struct EncodingInfo(
        TextEncodingKind kind,
        string name,
        bool isWinAnsi, TrueTypeFontProgram? Program = null);

    private static EncodingInfo ResolveEncoding(string encoding, FontInfo? font)
    {
        if (encoding.StartsWith("Identity-", StringComparison.OrdinalIgnoreCase))
        {
            return new EncodingInfo(TextEncodingKind.HexString, encoding, false);
        }

        if (encoding.Equals("WinAnsiEncoding", StringComparison.OrdinalIgnoreCase))
        {
            return new EncodingInfo(TextEncodingKind.Literal, encoding, true);
        }

        if (font?.SimpleCharacterCodes is not null || encoding.Equals("StandardEncoding", StringComparison.OrdinalIgnoreCase))
        {
            return new EncodingInfo(TextEncodingKind.Literal, encoding, false);
        }

        // MacRoman, /Differences, dicionario sem BaseEncoding, "(sem /Encoding)":
        // o byte que escreveriamos nao tem mapeamento verificavel.
        return new EncodingInfo(TextEncodingKind.Unsupported, encoding, false);
    }

    private static (byte[] encoded, IReadOnlyList<int> missing) Encode(
        string text, EncodingInfo encoding, FontInfo? font)
    {
        return encoding.kind switch
        {
            TextEncodingKind.HexString => EncodeIdentityH(text, font, encoding.Program),
            _ => EncodeLiteral(text, font),
        };
    }

    /// <summary>
    /// Codifica para string literal PDF: um byte por caractere na pagina de
    /// codigo Windows-1252, com escapes de <c>(</c>, <c>)</c> e <c>\</c>.
    /// </summary>
    /// <remarks>
    /// <b>O byte nao e o codepoint.</b> Na faixa 0x80-0x9F o Windows-1252
    /// diverge do Latin-1 e do Unicode: o euro (U+20AC) e 0x80, o apice
    /// curvo (U+2019) e 0x92. Escrever o codepoint direto produziria o
    /// caractere errado justamente nos sinais que mais aparecem em texto
    /// comercial. Daqui a tabela explicita — e nao
    /// <c>(byte)ch</c>, que e o erro classico.
    /// </remarks>
    /// <remarks>
    /// <b>Duas causas distintas de glifo ausente (S14).</b>
    /// <list type="number">
    /// <item><description>
    /// O caractere nao existe no Windows-1252: nao ha byte para escrever.
    /// </description></item>
    /// <item><description>
    /// O caractere tem byte, mas <b>cai fora de <c>/FirstChar..LastChar</c></b>
    /// declarados pela fonte. Em fonte simples o <c>/Widths</c> cobre so essa
    /// faixa; fora dela nao ha largura definida e o leitor desenha o glifo
    /// indefinido. Medido em <c>hard-09-fontes-std14-subset.pdf</c>: o
    /// <c>/F2</c> (<c>/ABCDEE+ArialMT</c>) declara <c>32..126</c>, entao 'ç'
    /// (<c>0xE7</c>) <b>nao existe</b> na fonte do PDF — escrever o byte daria
    /// um quadrado vazio, descoberto so depois de salvar.
    /// </description></item>
    /// </list>
    /// As duas caem no mesmo caminho: resolver uma fonte que cubra o glifo e
    /// troca-la no operador (S14).
    /// </remarks>
    private static (byte[], IReadOnlyList<int>) EncodeLiteral(string text, FontInfo? font)
    {
        var bytes = new List<byte>(text.Length + 4);
        var missing = new List<int>();

        foreach (var ch in text)
        {
            if (font?.SimpleCharacterCodes is null && ch is '\b' or '\t' or '\n' or '\f' or '\r')
            {
                AddEscape(bytes, ch switch { '\b' => 'b', '\t' => 't', '\n' => 'n', '\f' => 'f', _ => 'r' });
                continue;
            }
            byte b;
            var mapped = font?.SimpleCharacterCodes is { } codes ? codes.TryGetValue(ch, out b) : TryMapWinAnsi(ch, out b);
            if (!mapped || font?.IsGlyphAbsentFor(b) == true)
            {
                missing.Add(ch);
                continue;
            }
            // Escape the encoded byte: a /Differences font can put any glyph at a delimiter.
            switch (b)
            {
                case (byte)'(': case (byte)')': case (byte)'\\': bytes.Add((byte)'\\'); break;
                case 8: AddEscape(bytes, 'b'); continue;
                case 9: AddEscape(bytes, 't'); continue;
                case 10: AddEscape(bytes, 'n'); continue;
                case 12: AddEscape(bytes, 'f'); continue;
                case 13: AddEscape(bytes, 'r'); continue;
            }
            bytes.Add(b);
        }

        return (bytes.ToArray(), missing);
    }

    private static int[] MissingGlyphs(TrueTypeFontProgram program, string text) => text.EnumerateRunes()
        .Where(r => !Rune.IsWhiteSpace(r) && program.GetGlyphId(r.Value) == 0).Select(r => r.Value).Distinct().ToArray();

    private static EncodingInfo EmbeddedEncoding(string text, TrueTypeFontProgram program) =>
        text.Any(ch => ch is not ('\r' or '\n') && !WinAnsiEncoding.TryToByte(ch, out _))
            ? new(TextEncodingKind.HexString, "Identity-H", true, program)
            : new(TextEncodingKind.Literal, "WinAnsiEncoding", true);

    // These ranges use a horizontal nominal glyph per scalar. Scripts that require
    // bidi, contextual shaping or variation selection must go through a shaping engine.
    private static int[] UnsupportedCompositeCharacters(string text, EncodingInfo encoding) =>
        encoding.kind != TextEncodingKind.HexString ? [] : text.EnumerateRunes()
            .Where(r => r.Value is not (10 or 13 or >= 32 and <= 0x02ff or >= 0x0370 and <= 0x052f
                or >= 0x1e00 and <= 0x1fff or >= 0x2010 and <= 0x2064 or >= 0x2100 and <= 0x27ff
                or >= 0x3041 and <= 0x3096 or >= 0x30a1 and <= 0x30ff or >= 0x3400 and <= 0x9fff
                or >= 0xac00 and <= 0xd7a3 or >= 0xf900 and <= 0xfaff or >= 0x1d400 and <= 0x1d7ff
                or >= 0x1f600 and <= 0x1f64f or >= 0x20000 and <= 0x2fa1f))
            .Select(r => r.Value).Distinct().ToArray();

    private static EmbeddedFontPlan PlanEmbeddedFont(string family, string path, TextObject obj,
        TrueTypeFontProgram program, string text)
    {
        bool unicode = EmbeddedEncoding(text, program).kind == TextEncodingKind.HexString;
        var plan = new EmbeddedFontPlan(family, path, obj.ResourceName!) { UsesUnicodeFont = unicode };
        if (!obj.NextShowUsesAdvance) return plan;
        var widths = new Dictionary<int, double>();
        foreach (var rune in text.EnumerateRunes().Distinct())
            if (unicode && program.PdfCid(rune.Value) is ushort cid)
                widths[cid] = SimpleFontEmbedder.PdfWidth(program, program.GetGlyphId(rune.Value));
            else if (rune.IsBmp && WinAnsiEncoding.TryToByte((char)rune.Value, out var code))
                widths[code] = SimpleFontEmbedder.PdfWidth(program, program.GetGlyphId(rune.Value));
        return plan with { HorizontalWidths = widths };
    }

    private static void AddEscape(List<byte> bytes, char name)
    {
        bytes.Add((byte)'\\');
        bytes.Add((byte)name);
    }

    /// <summary>
    /// Mapa Windows-1252 (a pagina de codigos do WinAnsiEncoding).
    /// </summary>
    /// <remarks>
    /// A tabela vive em <see cref="WinAnsiEncoding"/> desde a S14: a montagem do
    /// <c>/Widths</c> de uma fonte nova precisa do sentido inverso (codigo →
    /// caractere), e duas copias da mesma tabela divergiriam com o tempo.
    /// </remarks>
    private static bool TryMapWinAnsi(char ch, out byte value) =>
        WinAnsiEncoding.TryToByte(ch, out value);

    /// <summary>
    /// <c>Identity-H</c>: dois bytes big-endian por CID; a S12 envolve em
    /// <c>&lt;...&gt;</c>. Quando o analisador extraiu o CMap <c>/ToUnicode</c>
    /// da fonte <c>Type0</c>, traduz cada escalar Unicode para o CID real do
    /// subset e acusa como ausente qualquer caractere fora do CMap (acionando o
    /// Nivel 3 em vez de gravar glifo trocado ou <c>.notdef</c>).
    /// </summary>
    private static (byte[], IReadOnlyList<int>) EncodeIdentityH(string text, FontInfo? font, TrueTypeFontProgram? program = null)
    {
        var bytes = new List<byte>(text.Length * 2);
        var missing = new List<int>();
        var map = font?.UnicodeToCid;

        foreach (var rune in text.EnumerateRunes())
        {
            if (map is not null)
            {
                if (!map.TryGetValue(rune.Value, out var cid))
                {
                    missing.Add(rune.Value);
                    continue;
                }

                bytes.Add((byte)((cid >> 8) & 0xFF));
                bytes.Add((byte)(cid & 0xFF));
                continue;
            }

            ushort? assigned = program is null ? (rune.IsBmp ? (ushort)rune.Value : null) : program.PdfCid(rune.Value);
            if (assigned is not ushort code)
            {
                missing.Add(rune.Value);
                continue;
            }

            bytes.Add((byte)(code >> 8));
            bytes.Add((byte)code);
        }

        return (bytes.ToArray(), missing);
    }

    private static bool StartsWithTjArray(byte[] operandBytes)
    {
        if (operandBytes.Length == 0)
        {
            return false;
        }

        var i = 0;
        while (i < operandBytes.Length && IsPdfWhitespace(operandBytes[i]))
        {
            i++;
        }

        return i < operandBytes.Length && operandBytes[i] == (byte)'[';
    }

    private static bool IsPdfWhitespace(byte b) =>
        b is 0x00 or 0x09 or 0x0A or 0x0C or 0x0D or 0x20;

    // ------------------------------------------------------------ recusa --

    private static TextEditPlan Reject(
        TextEditLevel level,
        TextObject obj,
        string newText,
        TextEditState state,
        EncodingInfo encoding,
        bool dropKerning,
        string reason,
        IReadOnlyList<int>? missing = null,
        byte[]? encoded = null,
        double measured = 0,
        double available = 0,
        double confidence = 0,
        FontSubstitution? substitution = null) =>
        new(
            level, false, newText, state, missing ?? [], reason, confidence,
            encoded ?? [], encoding.kind, measured, available, dropKerning,
            null, substitution);

    private static string DescribeMissing(IReadOnlyList<int> codepoints)
    {
        if (codepoints.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        var first = true;
        foreach (var cp in codepoints)
        {
            if (!first)
            {
                sb.Append(", ");
            }

            sb.Append("U+").Append(cp.ToString("X4", CultureInfo.InvariantCulture));
            first = false;
        }

        return sb.ToString();
    }
}

/// <summary>
/// Stub de escrita: a S12 grava no PDF o plano calculado pela S11.
/// </summary>
/// <remarks>
/// <b>S11 entrega apenas o calculo.</b> Este stub lanca
/// <see cref="NotImplementedException"/> explicita, com a mensagem apontando
/// para a S12 e incluindo o <see cref="TextEditPlan"/> recebido — assim os
/// testes verificam que o plano foi produzido (e nao silenciosamente
/// descartado) sem mentir que a escrita funciona.
/// </remarks>
public sealed class NotImplementedPatchWriter : IPatchWriter
{
    public void Apply(string sourcePath, string outputPath, IReadOnlyList<TextEditPlan> plans)
    {
        var plan = plans.Count > 0 ? plans[0] : null;
        throw new NotImplementedException(
            $"S11 produz o plano mas nao grava no PDF. Plano: level={plan?.Level}, " +
            $"canApply={plan?.CanApply}, encoding={plan?.EncodingKind}, " +
            $"bytes={plan?.EncodedBytes.Length}, objeto={plan?.State.ObjectId}. " +
            "Implementacao na S12 (IncrementalPatchWriter).");
    }
}
