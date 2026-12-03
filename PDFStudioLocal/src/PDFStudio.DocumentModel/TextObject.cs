namespace PDFStudio.DocumentModel;

/// <summary>
/// Um bloco de texto de uma pagina: o resultado de <b>um</b> operador de
/// exibicao de texto (<c>Tj</c>, <c>TJ</c>, <c>'</c> ou <c>"</c>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Granularidade.</b> Um objeto por operador, e nao "um paragrafo" nem "uma
/// linha": e a unica fronteira que o content stream realmente define, e e
/// exatamente a unidade que a S12 consegue substituir no arquivo. Agrupar em
/// linhas/paragrafos e trabalho do LayoutEngine (S21).
/// </para>
/// <para>
/// <b>Espaco de coordenadas.</b> <see cref="BoundingBox"/> e <see cref="Quad"/>
/// estão no espaço exibido da página:
/// pontos PDF, origem no canto inferior-esquerdo, Y para cima, e ja com
/// <c>/Rotate</c> aplicado. E o mesmo espaco que o PDFium entrega no bitmap,
/// entao a caixa pode ser desenhada sobre o render sem nenhuma conversao extra
/// alem do zoom (basta <c>PageGeometry(largura, altura, rotacao: 0, escala)</c>).
/// A matriz de texto usa as coordenadas nativas do conteúdo, antes de aplicar
/// o recorte e a rotação da página.
/// </para>
/// <para>
/// <b>OriginalText x CurrentText.</b> <see cref="OriginalText"/> nunca muda:
/// e o que o arquivo diz. <see cref="CurrentText"/> comeca igual e e o campo
/// que a edicao altera. O journal da S12 grava a diferenca entre os dois.
/// </para>
/// </remarks>
public sealed class TextObject
{
    /// <summary>Identificador estavel dentro do documento (<c>p0/t3</c>).</summary>
    public required string Id { get; init; }

    /// <summary>Indice da pagina (base zero).</summary>
    public required int PageIndex { get; init; }

    /// <summary>Caixa que envolve o texto, no espaco exibido da pagina (pontos PDF).</summary>
    /// <remarks>
    /// E o <b>AABB</b> do texto: serve para desenhar, para calcular sobreposicao
    /// e para medir cobertura. Nao serve para decidir que objeto esta sob o
    /// cursor — para isso existe <see cref="Quad"/>.
    /// </remarks>
    private ModelBounds _bounds;
    private ModelQuad _quad;
    public ModelPoint MoveOffset { get; set; }
    // Extracted advance endpoints in display space before any pending move.
    public ModelPoint? OriginalBaselineStart { get; init; }
    public ModelPoint? OriginalBaselineEnd { get; init; }
    public TextObject PreviewAtOffset(ModelPoint offset)
    {
        var preview = (TextObject)MemberwiseClone();
        preview.MoveOffset = offset;
        return preview;
    }
    public string? ShowOperator { get; init; }
    public bool NextShowUsesAdvance { get; init; }
    public bool FollowsTextAdvance { get; init; }
    public bool HasExplicitClip { get; init; }
    public bool HasMoveOnlyGlyphGeometry { get; init; }
    public bool CanMove => !IsDeleted && (IsInserted || ((IsNativelyEditable && IsReliable ||
          HasMoveOnlyGlyphGeometry && FormPath.All(f => !f.HasStructureParent || f.IsOnlyInvocation)) &&
        (WritingMode == WritingMode.Horizontal || !string.IsNullOrEmpty(ResourceName)) && (int)TextRenderMode < 3 && RawFontSize > 0 &&
        ShowOperator is "Tj" or "TJ" or "'" or "\"" && (SourceStreamId.Count(c => c == '/') == 1 || FormPath.Count > 0) &&
        (FormPath.Count == 0 || (FormPath.All(f => f.CanSeparatePaint) && !FormPath.SkipLast(1).Any(f => f.HasStructureParent) &&
          (!FormPath[^1].HasStructureParent || FormPath[^1] is { TextShows: 1, HasOtherPaint: false, ChildCalls.Count: 0 }))) &&
        TransformMatrix.TryInvert(out _)));
    public ModelBounds BoundingBox
    {
        get => _bounds with { Left = _bounds.Left + MoveOffset.X, Bottom = _bounds.Bottom + MoveOffset.Y };
        set => _bounds = value with { Left = value.Left - MoveOffset.X, Bottom = value.Bottom - MoveOffset.Y };
    }

    /// <summary>
    /// Quadrilatero real do texto (os 4 cantos), no mesmo espaco de
    /// <see cref="BoundingBox"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>E a forma do texto, nao a caixa dele.</b> Em texto alinhado aos eixos
    /// (0/90/180/270) o quadrilatero coincide com o AABB — medido, razao 1,000 em
    /// todas as sequencias de <c>hard-10</c>. A diferenca aparece em angulo
    /// quebrado: em <c>hard-16</c> (30 graus) a area do AABB e 4,29x a do
    /// quadrilatero, entao um hit-test por AABB seleciona o objeto vizinho
    /// (armadilha nº 2 da S09).
    /// </para>
    /// <para>
    /// <b>Invariante:</b> <c>Quad.Bounds == BoundingBox</c> — os dois saem dos
    /// mesmos 4 cantos. Ha teste que confere isso no corpus inteiro.
    /// </para>
    /// <para>
    /// Vazio quando o objeto nao tem letras associadas (operador sem texto
    /// extraido, ou texto dentro de XObject nao resolvido).
    /// </para>
    /// </remarks>
    public ModelQuad Quad
    {
        get => MoveOffset == default ? _quad : new ModelQuad(
            _quad.P0.Offset(MoveOffset.X, MoveOffset.Y), _quad.P1.Offset(MoveOffset.X, MoveOffset.Y),
            _quad.P2.Offset(MoveOffset.X, MoveOffset.Y), _quad.P3.Offset(MoveOffset.X, MoveOffset.Y));
        init => _quad = value;
    }

    /// <summary>
    /// Matriz que leva do espaco de texto ao espaco da pagina, ja incluindo
    /// tamanho da fonte, escala horizontal, <c>Tm</c> e <c>CTM</c>
    /// (ISO 32000-1 §9.4.4). Guardar a matriz <b>efetiva</b> permite a S11
    /// comparar com a caixa sem refazer a conta.
    /// </summary>
    public ModelMatrix TransformMatrix { get; init; } = ModelMatrix.Identity;

    /// <summary>
    /// Verdadeiro para um bloco <b>criado pelo usuario</b> (S11b), que nao existe
    /// no arquivo.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que um sinalizador explicito.</b> Um bloco novo nao tem operador de
    /// origem: nao tem <see cref="OperatorRange"/>, nao tem
    /// <see cref="SourceStreamId"/> e o texto original e vazio. Deducao por
    /// "SourceStreamId vazio" funcionaria hoje e quebraria na primeira vez que
    /// um objeto viesse de uma varredura incompleta — que e exatamente o caso
    /// que o campo <see cref="Confidence"/> existe para marcar.
    /// </para>
    /// <para>
    /// <b>O que ele muda na gravacao.</b> Um objeto inserido nao substitui
    /// operador nenhum: ele ganha um content stream proprio, anexado ao
    /// <c>/Contents</c> da pagina, e a fonte escolhida e embutida como recurso
    /// novo. Sem o sinalizador, o writer tentaria substituir um
    /// <c>OperatorRange</c> vazio e reescreveria bytes no lugar errado.
    /// </para>
    /// </remarks>
    public bool IsInserted { get; init; }

    /// <summary>Verdadeiro quando o bloco foi removido ou incorporado em uma fusão de linhas.</summary>
    public bool IsDeleted { get; set; }

    /// <summary>Texto como esta no arquivo. Nunca e alterado pela edicao.</summary>
    public string OriginalText { get; init; } = string.Empty;

    /// <summary>Texto corrente; comeca igual a <see cref="OriginalText"/>.</summary>
    public string CurrentText { get; set; } = string.Empty;

    // ------------------------------------------------- estilo corrente (S11b) --

    /// <summary>
    /// Tamanho corrente da fonte, em pontos <b>efetivos</b> (espaco da pagina).
    /// <c>null</c> significa "igual ao original" (<see cref="FontSize"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que o estilo vive no modelo e nao so no comando.</b> O plano de
    /// gravacao e <b>recomputado</b> a partir do modelo no momento de salvar
    /// (<c>EditPlanBuilder</c>), exatamente como o texto: o
    /// <c>OperatorRange</c> muda a cada save. Se o estilo morasse apenas no
    /// comando, um "Salvar" depois de reabrir o arquivo perderia a troca de
    /// fonte e o usuario so descobriria com o PDF ja gravado.
    /// </para>
    /// <para>
    /// <b>Efetivo, nao cru.</b> Este e o numero que a UI mostra e o usuario
    /// digita ("14 pt"). O operando cru do <c>Tf</c> que tem de voltar ao
    /// arquivo e derivado dele pela razao com <see cref="FontSize"/>, que ja
    /// carrega a escala da matriz — ver <see cref="RawFontSize"/>.
    /// </para>
    /// </remarks>
    public double? CurrentFontSize { get; set; }

    /// <summary>
    /// Cor de preenchimento corrente. <c>null</c> significa "igual a original"
    /// (<see cref="FillColor"/>).
    /// </summary>
    public ModelColor? CurrentFillColor { get; set; }
    public PdfDeviceColorSpace? CurrentColorSpace { get; set; }
    public string? OriginalColorSpace { get; init; }
    public string? EffectiveColorSpace => CurrentFillColor is { } color
        ? (CurrentColorSpace ?? color.DefaultSpace).ToString() : OriginalColorSpace;

    /// <summary>
    /// Familia de fonte corrente escolhida pelo usuario. <c>null</c> significa
    /// "manter a do arquivo".
    /// </summary>
    public string? CurrentFontFamily { get; set; }

    /// <summary>
    /// Arquivo da fonte corrente a embutir. Obrigatorio junto com
    /// <see cref="CurrentFontFamily"/>: sem o arquivo nao ha o que gravar como
    /// <c>/FontFile2</c>, e a troca de fonte nao apareceria em outro computador.
    /// </summary>
    public string? CurrentFontFilePath { get; set; }

    /// <summary>Verdadeiro quando o estilo corrente difere do original (S11b).</summary>
    public bool IsStyleModified =>
        CurrentFontSize.HasValue ||
        CurrentFillColor.HasValue ||
        !string.IsNullOrEmpty(CurrentFontFamily);

    /// <summary>Fonte resolvida pelo dicionario de recursos; nulo quando nao foi possivel resolver.</summary>
    public FontInfo? Font { get; init; }

    /// <summary>Tamanho efetivo da fonte, em pontos (ja com a matriz aplicada).</summary>
    public double FontSize { get; init; }

    /// <summary>
    /// Operando cru do <c>Tf</c>, em unidades de texto — o <b>mesmo</b> numero
    /// que esta no content stream.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que nao basta <see cref="FontSize"/>.</b> <see cref="FontSize"/> e
    /// o tamanho <i>efetivo</i> (a escala vertical de
    /// <see cref="TransformMatrix"/>, que ja multiplica <c>Tfs</c> por
    /// <c>Tm</c> e pelo CTM). Para <b>reemitir</b> um <c>Tf</c> no content
    /// stream — necessario quando a edicao troca de fonte (S14) ou reduz o
    /// corpo (S13) — o valor que tem de voltar ao arquivo e o cru: reemitir
    /// <see cref="FontSize"/> aplicaria <c>Tm</c> e CTM uma segunda vez.
    /// </para>
    /// <para>
    /// Medido em <c>real-01-chromium.pdf</c>: o Chromium monta a pagina em
    /// 96 dpi e escala por <c>cm</c> (0,24 dentro de 3,125 = 0,75), entao
    /// <c>Tf 26,66</c> renderiza 19,99 pt. Os dois numeros sao diferentes, e
    /// escrever o errado da 33% de erro de corpo.
    /// </para>
    /// <para>
    /// Zero quando o operador nao teve <c>Tf</c> associado (objeto sem letras
    /// ou varredura incompleta) — quem consome tem de tratar o zero como
    /// "desconhecido" e <b>recusar</b> em vez de gravar.
    /// </para>
    /// </remarks>
    public double RawFontSize { get; init; }

    /// <summary>Peso da fonte (100..900); 400 quando desconhecido.</summary>
    public int FontWeight { get; init; } = 400;

    /// <summary>Estilo alem do peso.</summary>
    public FontStyle FontStyle { get; init; } = FontStyle.Normal;

    /// <summary>Cor de preenchimento do texto.</summary>
    /// <remarks>
    /// <b>Nao use este valor quando <see cref="FillColorUnresolved"/> for
    /// verdadeiro.</b> Nesse caso ele carrega apenas um preenchimento de
    /// seguranca para a UI nao ficar sem nada — nao e a cor do texto.
    /// </remarks>
    public ModelColor FillColor { get; init; } = ModelColor.Black;

    /// <summary>
    /// Verdadeiro quando a cor de preenchimento <b>nao</b> pode ser expressa em
    /// RGB, e sim deve ser mostrada como "cor nao resolvida".
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Armadilha nº 10 da S09.</b> Medido no corpus: o unico caso que o PdfPig
    /// nao resolve e o <c>PatternColor</c> (<c>/Pattern</c> no <c>cs</c> e
    /// <c>scn</c> no <c>sc</c>) — <c>TilingPatternColor</c> e
    /// <c>ShadingPatternColor</c>. Nesses dois, <c>ToRGBValues()</c> <b>lanca
    /// <c>InvalidOperationException</c></b> ("Cannot call ToRGBValues in a
    /// Pattern color"), nao devolve um valor errado.
    /// </para>
    /// <para>
    /// <c>/Separation</c> e <c>/ICCBased</c> <b>sao</b> resolvidos pelo PdfPig
    /// (tint transform e espaco alternativo) e chegam aqui como
    /// <c>RGBColor</c> — por isso <b>nao</b> sao marcados como nao resolvidos.
    /// </para>
    /// </remarks>
    public bool FillColorUnresolved { get; init; }

    /// <summary>
    /// Operador de cor do preenchimento como esta no content stream, para o
    /// painel poder mostrar a origem quando a cor nao foi resolvida
    /// (ex.: <c>/Pattern cs /P1 scn</c>, <c>0.2 0.5 0.8 sc</c>).
    /// </summary>
    /// <remarks>
    /// Vem da varredura do content stream (<c>ContentStreamWalker</c>), nao do
    /// PdfPig: o PdfPig so entrega o valor ja interpretado, e e justamente a
    /// interpretacao que falhou. Nulo quando nao foi possivel atribuir.
    /// </remarks>
    public string? FillColorOperator { get; init; }

    /// <summary>Cor de contorno do texto.</summary>
    public ModelColor StrokeColor { get; init; } = ModelColor.Black;

    /// <summary>Espacamento entre caracteres (<c>Tc</c>), em pontos.</summary>
    public double LetterSpacing { get; init; }

    /// <summary>Espacamento entre palavras (<c>Tw</c>), em pontos.</summary>
    public double WordSpacing { get; init; }

    /// <summary>Entrelinha declarada (<c>TL</c>), em pontos.</summary>
    public double LineSpacing { get; init; }

    /// <summary>Page points per vertical unit of Td or TL, before font size is applied.</summary>
    public double TextLineUnitScale { get; init; } = 1;

    /// <summary>Alinhamento — reservado para o LayoutEngine (S21); aqui fica <c>Unknown</c>.</summary>
    public TextAlignment TextAlignment { get; init; } = TextAlignment.Unknown;

    /// <summary>
    /// Identificador do content stream que contem o operador. Gramatica:
    /// <c>p{indice}/c{n}</c> para os streams da propria pagina e
    /// <c>.../{NomeDoXObject}</c> para Form XObjects aninhados
    /// (ex.: <c>p0/c0/Fm1</c>).
    /// </summary>
    public IReadOnlyList<FormInvocation> FormPath { get; init; } = [];
    public string SourceStreamId { get; init; } = string.Empty;

    /// <summary>Intervalo de bytes do operador dentro do stream decodificado.</summary>
    public OperatorRange OperatorRange { get; init; } = OperatorRange.Empty;

    /// <summary>Nome do recurso de fonte usado pelo operador (<c>F1</c>), sem a barra.</summary>
    public string? ResourceName { get; init; }

    /// <summary>Encoding efetivo (<c>WinAnsiEncoding</c>, <c>Identity-H</c>, <c>Differences</c>, ...).</summary>
    public string Encoding { get; init; } = string.Empty;

    /// <summary>Modo de renderizacao (<c>Tr</c>).</summary>
    public TextRenderMode TextRenderMode { get; init; } = TextRenderMode.Fill;

    /// <summary>Escala horizontal em porcentagem (<c>Tz</c>); 100 e o padrao.</summary>
    public double HorizScale { get; init; } = 100;

    /// <summary>Deslocamento vertical da linha de base (<c>Ts</c>), em pontos.</summary>
    public double Rise { get; init; }

    /// <summary>Sentido de escrita.</summary>
    public WritingMode WritingMode { get; init; } = WritingMode.Horizontal;

    /// <summary>
    /// Confianca na <b>editabilidade</b> deste objeto, de 0 a 1.
    /// </summary>
    /// <remarks>
    /// Nao e "confianca de OCR" (essa vem na S19). Aqui significa: o texto foi
    /// decodificado corretamente, a fonte foi resolvida e o objeto pode ser
    /// editado sem reconstrucao. Regras em <c>PdfAnalyzer.Classify</c>.
    /// Zero sempre vem acompanhado de <see cref="ConfidenceReason"/>.
    /// </remarks>
    public double Confidence { get; init; } = 1.0;

    /// <summary>Motivo da confianca reduzida (codigo estavel, ex.: <c>fonte-type3</c>).</summary>
    public string? ConfidenceReason { get; init; }

    /// <summary>
    /// O mesmo motivo de <see cref="ConfidenceReason"/>, porem em <b>texto
    /// legivel</b>, pronto para o painel de propriedades e o tooltip.
    /// </summary>
    /// <remarks>
    /// <b>Armadilha nº 13 da S09.</b> O DoD pede motivo legivel para o objeto
    /// nao-editavel. Mapear codigo para texto na UI duplicaria a regra e sairia
    /// do ar quando a regra mudasse; o texto vem da propria avaliacao.
    /// </remarks>
    public string? EditCapabilityReason { get; init; }

    /// <summary>Nivel de edicao que este objeto provavelmente vai usar.</summary>
    public EditCapability EditCapability { get; init; } = EditCapability.Unknown;

    /// <summary>
    /// Bytes crus dos operandos de texto do operador, como estao no stream.
    /// </summary>
    /// <remarks>
    /// Guardados porque em CID sem <c>/ToUnicode</c> o texto <b>nao</b> pode ser
    /// devolvido como string (seria lixo), mas a S12 ainda precisa dos bytes
    /// originais para reescrever o operador sem corromper o arquivo.
    /// </remarks>
    public byte[] SourceOperandBytes { get; init; } = [];
    public IReadOnlyList<TextSpacingAdjustment> SpacingAdjustments { get; init; } = [];

    /// <summary>Quantas letras o PdfPig associou a este operador.</summary>
    public int LetterCount { get; init; }

    /// <summary>
    /// Verdadeiro para <c>Tr 3</c> e <c>Tr 7</c>: texto real, porem invisivel.
    /// A UI nao deve desenhar a caixa como se fosse texto visivel (S09).
    /// </summary>
    public bool IsInvisible =>
        TextRenderMode is TextRenderMode.Invisible or TextRenderMode.InvisibleAndClip;

    /// <summary>
    /// Verdadeiro quando o texto <b>ou o estilo</b> corrente difere do original.
    /// </summary>
    /// <remarks>
    /// <b>S11b.</b> Antes desta sessao "modificado" era so o texto. Trocar
    /// apenas a fonte ou a cor de um bloco tambem precisa ser gravado no save —
    /// sem incluir o estilo aqui, a troca de cor ficaria so na tela (exatamente
    /// o que o DoD da sessao proibe).
    /// </remarks>
    public bool HasEditedAppearance => !string.Equals(OriginalText, CurrentText, StringComparison.Ordinal) || IsStyleModified;
    public bool IsModified => MoveOffset != default || HasEditedAppearance;

    /// <summary>Verdadeiro quando o texto pode ser mostrado e editado com seguranca.</summary>
    public bool IsReliable => Confidence >= 0.999 && OriginalText.Length > 0;

    /// <summary>
    /// Copia rasa do objeto para snapshot/memento (S10).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Shallow copy via <c>MemberwiseClone</c>: os campos sao value-type
    /// (ints, doubles, enums) ou referencias imutaveis (<c>string</c>,
    /// <c>byte[]</c> do snapshot, <c>FontInfo</c>, <c>ModelBounds</c>,
    /// <c>ModelQuad</c>, <c>ModelMatrix</c>, <c>ModelColor</c> — todos structs
    /// ou imutaveis apos a analise. Atribuir <c>CurrentText</c> no clone NAO
    /// afeta o original (a string e substituida, nao mutada).
    /// </para>
    /// <para>
    /// <b>Risco de manutencao.</b> Se a S07 acrescentar um campo mutavel
    /// compartilhado, esta copia passa a vazar. A guarda de vacuidade do
    /// EditableDocumentTests verifica que mutar CurrentText no clone NAO
    /// afeta o original.
    /// </para>
    /// </remarks>
    public TextObject Clone() => (TextObject)MemberwiseClone();

    /// <summary>
    /// Verdadeiro quando a edicao <b>nativa</b> tem chance de funcionar.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Armadilhas nº 8 e nº 13 da S09.</b> O enum <see cref="EditCapability"/>
    /// <b>nao</b> tem valor <c>NONE</c>: "nao editavel" e
    /// <see cref="EditCapability.Unknown"/> (fonte nao resolvida, CID sem
    /// <c>/ToUnicode</c>) ou <see cref="EditCapability.Vector"/> (<c>Type3</c>,
    /// onde os glifos sao desenho e nao ha texto).
    /// </para>
    /// <para>
    /// A regra mora aqui, e nao no inspetor nem no overlay, para existir
    /// <b>uma</b> definicao: o inspetor mostra o selo, o overlay desenha a
    /// hachura e a S11 recusa a edicao — todos pelo mesmo criterio. Como o
    /// <see cref="EditCapability"/> vem do <c>IEditCapabilityEvaluator</c> unico,
    /// nao ha segunda avaliacao em lugar nenhum.
    /// </para>
    /// </remarks>
    public bool IsNativelyEditable =>
        EditCapability is not (EditCapability.Unknown or EditCapability.Vector) &&
        FormPath.All(f => !f.HasStructureParent || f.IsOnlyInvocation);

    public override string ToString() =>
        $"{Id} \"{(OriginalText.Length <= 32 ? OriginalText : OriginalText[..32] + "...")}\" " +
        $"{(Font is null ? "(fonte?)" : "/" + Font.ResourceName)} {FontSize:0.##}pt {Confidence:0.00}";
}
