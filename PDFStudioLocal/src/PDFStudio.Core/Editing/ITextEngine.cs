using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Nivel de edicao calculado para um objeto de texto.
/// </summary>
/// <remarks>
/// O nivel guia a UI e decide se a edicao e "in-place" (mantem fonte, cor,
/// posicao) ou se exige reconstrucao. A S11 so aplica
/// <see cref="Native"/>; os demais retornam <c>CanApply = false</c> e
/// sinalizam a S13/S14/S20 correspondente.
/// </remarks>
public enum TextEditLevel
{
    /// <summary>
    /// A nova string cabe na caixa original e todos os glifos existem na fonte
    /// do objeto: reescrita direta preservando fonte, cor, tamanho, posicao.
    /// </summary>
    Native = 1,

    /// <summary>
    /// A fonte e utilizavel mas a string <b>nao cabe</b> na caixa: exige reflow
    /// (quebra, redimensionamento). Implementado na S13.
    /// </summary>
    Reflow = 2,

    /// <summary>
    /// Algum glifo da nova string nao existe no subset/encoding. Exige
    /// reconstrucao da fonte (subset ampliado). Implementado na S14.
    /// </summary>
    FontReconstruction = 3,

    /// <summary>
    /// Nao ha fonte para reescrever: texto vetorial/curvas (Type3), modo de
    /// renderizacao que altera a pagina (<c>Tr</c> &gt;= 3), escrita vertical
    /// ou objeto nao editavel. Reconstrucao/OCR — S20.
    /// </summary>
    Reconstruction = 4,
}

/// <summary>
/// Estado do operador que a reescrita <b>preserva</b>.
/// </summary>
/// <remarks>
/// <para>
/// Existe para tornar testavel o item "fonte, tamanho, cor, posicao, rotacao e
/// baseline preservados" do DoD da S11. A S11 nao grava no arquivo, entao a
/// unica forma de provar a preservacao e carregar o estado no plano: a S12
/// reescreve <b>somente o operando</b> do operador de exibicao e deixa
/// <c>Tm</c>/<c>Td</c>, <c>Tf</c>, <c>Tz</c>, <c>Ts</c> e <c>Tr</c> intactos —
/// por isso estes valores nao aparecem como "novos", e sim como preservados.
/// </para>
/// <para>
/// <b>Rotacao e baseline saem da matriz, nao de um campo.</b> A direcao de
/// avanco e a primeira coluna de <see cref="TextObject.TransformMatrix"/>
/// (<c>A, C</c>) e a origem da linha de base e a translacao (<c>E, F</c>).
/// Armazenar a matriz inteira seria mais fiel, mas o plano precisa ser
/// comparavel campo a campo nos testes.
/// </para>
/// </remarks>
/// <param name="ObjectId">Identificador estavel do objeto (<c>p0/t3</c>).</param>
/// <param name="SourceStreamId">Content stream que contem o operador.</param>
/// <param name="OperatorRange">
/// Intervalo de bytes do operador dentro do stream decodificado — o alvo da S12.
/// </param>
/// <param name="FontBaseFont">Nome da fonte (sem o prefixo de subset).</param>
/// <param name="FontWeight">Peso (100..900).</param>
/// <param name="FontIsItalic">Italico/obliquo.</param>
/// <param name="FontSize">Tamanho efetivo em pontos (escala vertical da matriz).</param>
/// <param name="HorizScale">Escala horizontal <c>Tz</c>, em porcentagem.</param>
/// <param name="Rise">Deslocamento da linha de base <c>Ts</c> — sobrescrito/subscrito.</param>
/// <param name="RotationDegrees">Angulo da direcao de avanco, em graus.</param>
/// <param name="BaselineX">Origem da linha de base no espaco da pagina (eixo X).</param>
/// <param name="BaselineY">Origem da linha de base no espaco da pagina (eixo Y).</param>
/// <param name="FillColor">Cor de preenchimento preservada.</param>
/// <param name="FillColorUnresolved">
/// Cor nao expressavel em RGB (pattern): a S12 nao deve tocar nos operadores de cor.
/// </param>
/// <param name="RawFontSize">
/// Operando cru do <c>Tf</c>, em unidades de texto. Diferente de
/// <paramref name="FontSize"/>, que ja traz a matriz aplicada. Reemitir
/// <c>Tf</c> — o que a troca de fonte (S14) e a reducao de corpo (S13) exigem —
/// precisa deste numero, senao <c>Tm</c> e o CTM contam duas vezes. Zero quando
/// desconhecido, e nesse caso quem grava <b>recusa</b>.
/// </param>
public sealed record TextEditState(
    string ObjectId,
    string SourceStreamId,
    OperatorRange OperatorRange,
    string? FontBaseFont,
    int FontWeight,
    bool FontIsItalic,
    double FontSize,
    double HorizScale,
    double Rise,
    double RotationDegrees,
    double BaselineX,
    double BaselineY,
    ModelColor FillColor,
    bool FillColorUnresolved,
    double RawFontSize = 0)
{
    public IReadOnlyList<FormInvocation> FormPath { get; init; } = [];
    internal int PrivateFormObject { get; init; }
    internal FontInfo? RecoveredFont { get; init; }
}

/// <summary>
/// Plano produzido por <see cref="ITextEngine.Edit"/> para um objeto de texto.
/// </summary>
/// <param name="Level">Nivel calculado (Native, Reflow, ...).</param>
/// <param name="CanApply">
/// <c>true</c> so para <see cref="TextEditLevel.Native"/> nesta sessao.
/// Demais niveis: <c>false</c> — quem aplica e a S13/S14/S20.
/// </param>
/// <param name="NewText">
/// Texto a aplicar (igual ao pedido: a S11 nao normaliza, para o usuario ver
/// exatamente o que vai para o arquivo).
/// </param>
/// <param name="State">Estado preservado do operador (fonte, cor, posicao, ...).</param>
/// <param name="MissingGlyphs">
/// Codepoints da nova string que nao existem no encoding. Vazio para Native.
/// </param>
/// <param name="Warning">
/// Aviso nao-bloqueante (ex.: "string apertada mas cabe", "kerning descartado").
/// Null quando nao ha.
/// </param>
/// <param name="Confidence">
/// Confianca de 0 a 1 no plano. 1.0 quando a medida foi feita com a propria
/// fonte do objeto instalada no sistema; menor quando a medida usou fallback.
/// </param>
/// <param name="EncodedBytes">
/// Bytes do operando ja no encoding do operador: literal com escapes para
/// <c>WinAnsi</c> e derivados, ou 2 bytes big-endian por glifo para
/// <c>Identity-H</c>. Pronto para a S12 gravar sem recomputar.
/// </param>
/// <param name="EncodingKind">Como serializar <c>EncodedBytes</c>.</param>
/// <param name="MeasuredWidthPt">
/// Largura medida da nova string, em pontos da pagina, ao longo da direcao de
/// avanco. Zero quando a medicao nao foi feita.
/// </param>
/// <param name="AvailableWidthPt">
/// Extensao disponivel ao longo da direcao de avanco, em pontos da pagina.
/// </param>
/// <param name="DropKerning">
/// Verdadeiro quando o operador original era <c>TJ</c> com ajustes: os numeros
/// do original nao valem para a nova string e sao descartados (armadilha 1 da S11).
/// </param>
/// <param name="Reflow">
/// Geometria do reflow (S13), preenchida somente quando
/// <see cref="TextEditLevel.Reflow"/> se aplica. Nulo no caminho
/// <see cref="TextEditLevel.Native"/>, que troca um unico operando.
/// </param>
/// <param name="Substitution">
/// Fonte substituta resolvida pela S14 quando faltam glifos no subset, com as
/// metricas medidas e o veredito de licenca. Nulo quando nao ha substituicao.
/// Registrada aqui para a escolha ser <b>reprodutivel</b> entre sessoes
/// (armadilha nº 12 da S14) e para a UI poder avisar.
/// </param>
/// <param name="EmbeddedFont">
/// Quando nao nulo, a gravacao <b>cria objetos novos</b>: o plano troca a fonte
/// do operador por uma fonte embutida como recurso novo (S14, tarefa 3).
/// </param>
/// <param name="Style">
/// Mudanca de estilo pedida pelo usuario (S11b): fonte, tamanho e/ou cor.
/// Nulo quando a edicao preserva o estilo do arquivo, como na S11/S13/S14.
/// </param>
/// <param name="Insertion">
/// Quando nao nulo, o plano <b>nao substitui operador nenhum</b>: ele descreve um
/// bloco de texto novo, gravado num content stream novo anexado a pagina (S11b).
/// Nesse caso <see cref="State"/> carrega apenas os campos de geometria e
/// estilo — nao ha operador de origem, e <see cref="TextEditState.SourceStreamId"/>
/// vem vazio de proposito.
/// </param>
public sealed record TextEditPlan(
    TextEditLevel Level,
    bool CanApply,
    string NewText,
    TextEditState State,
    IReadOnlyList<int> MissingGlyphs,
    string? Warning,
    double Confidence,
    byte[] EncodedBytes,
    TextEncodingKind EncodingKind,
    double MeasuredWidthPt,
    double AvailableWidthPt,
    bool DropKerning,
    ReflowPlan? Reflow = null,
    FontSubstitution? Substitution = null,
    EmbeddedFontPlan? EmbeddedFont = null,
    TextStylePlan? Style = null,
    TextInsertionPlan? Insertion = null,
    ImageEditPlan? Image = null)
{
    public TextMovePlan? Move { get; init; }
    internal byte[]? VectorPrefix { get; init; }
    public double ContinuationAdjustment { get; init; }
    public string? OriginalShowOperator { get; init; }
    public byte[]? OriginalQuoteOperand { get; init; }
    public double OriginalWordSpacing { get; init; }
    public double OriginalLetterSpacing { get; init; }
    public IReadOnlyList<TextSpacingAdjustment> EncodedSpacing { get; init; } = [];
    public TextInsertionLine? ShapedLine { get; init; }
    public bool PreservesShapedFace { get; init; }
    public bool MovesAdjacentColumn { get; init; }
}

public sealed record TextMovePlan(double HorizontalAdjustment, double Rise, double OriginalRise, bool UseOriginalOperator,
    string? VerticalFont = null, double VerticalAdjustment = 0)
{
    public ModelPoint PageTranslation { get; init; }
}

/// <summary>
/// Mudanca de estilo pedida pelo usuario para um bloco existente (S11b).
/// </summary>
/// <remarks>
/// <para>
/// <b>Campo nulo significa "nao mexer".</b> A S11b troca fonte, tamanho e cor de
/// forma independente: pedir so a cor nao pode reemitir um <c>Tf</c> — reemitir
/// com o mesmo valor e inofensivo, mas reemitir com o valor <b>errado</b>
/// (o efetivo em vez do cru) mudaria o corpo do texto pela escala da matriz.
/// </para>
/// <para>
/// <b>O tamanho e o efetivo, nao o cru.</b> E o numero que a interface mostra
/// ("14 pt"). A conversao para o operando de <c>Tf</c> sai da razao com
/// <see cref="TextObject.FontSize"/>, que ja carrega <c>Tm</c> e o CTM — ver
/// <see cref="TextObject.RawFontSize"/>.
/// </para>
/// </remarks>
/// <param name="FontFamily">Familia nova, ou <c>null</c> para manter.</param>
/// <param name="FontFilePath">
/// Arquivo da familia nova. Obrigatorio quando <paramref name="FontFamily"/>
/// muda: sem arquivo nao ha <c>/FontFile2</c> para gravar.
/// </param>
/// <param name="FontSizePt">Tamanho efetivo novo em pontos, ou <c>null</c> para manter.</param>
/// <param name="FillColor">Cor de preenchimento nova, ou <c>null</c> para manter.</param>
public sealed record TextStyleRequest(
    string? FontFamily = null,
    string? FontFilePath = null,
    double? FontSizePt = null,
    ModelColor? FillColor = null, PdfDeviceColorSpace? ColorSpace = null)
{
    /// <summary>Verdadeiro quando nao ha nada a mudar.</summary>
    public bool IsEmpty =>
        string.IsNullOrEmpty(FontFamily) && FontSizePt is null && FillColor is null;

    /// <summary>
    /// Le do modelo o estilo pedido (S11b), ou <c>null</c> quando o objeto nao
    /// tem estilo alterado.
    /// </summary>
    /// <remarks>
    /// <b>Por que o estilo sai do modelo e nao do comando.</b> O plano de
    /// gravacao e recomputado a partir do modelo em cada "Salvar" — o
    /// <c>OperatorRange</c> muda de um save para o outro. Se o estilo vivesse no
    /// comando, salvar depois de reabrir o arquivo perderia a troca de fonte.
    /// </remarks>
    public static TextStyleRequest? FromModel(TextObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        if (!obj.IsStyleModified)
        {
            return null;
        }

        return new TextStyleRequest(
            obj.CurrentFontFamily,
            obj.CurrentFontFilePath,
            obj.CurrentFontSize,
            obj.CurrentFillColor, obj.CurrentColorSpace);
    }
}

/// <summary>
/// Instrucao de estilo para o <see cref="IPatchWriter"/> reemitir o trecho
/// editado com outra fonte, outro corpo e outra cor (S11b).
/// </summary>
/// <remarks>
/// <para>
/// <b>Tudo aqui e "reemitir e voltar".</b> Trocar a cor de um bloco nao pode
/// pintar o resto da pagina: o operador de cor entra antes do texto e o
/// <b>operador original volta</b> depois. E a mesma regra que a S14 ja aplica ao
/// <c>Tf</c> — o texto seguinte do mesmo <c>BT</c>/<c>ET</c> continua com a fonte
/// e a cor de antes.
/// </para>
/// <para>
/// <b>O <c>Tf</c> e sempre o cru.</b> <see cref="RawFontSize"/> substitui
/// <see cref="TextEditState.RawFontSize"/> quando a sessao muda o corpo; reemitir
/// o tamanho efetivo aplicaria <c>Tm</c> e o CTM uma segunda vez.
/// </para>
/// </remarks>
/// <param name="RawFontSize">Operando cru do <c>Tf</c> novo, ou <c>null</c> para manter.</param>
/// <param name="FontResourceName">
/// Recurso de fonte para o <c>Tf</c> novo quando a familia <b>nao</b> muda (troca
/// de corpo apenas). Nulo quando a fonte nova vem de
/// <see cref="TextEditPlan.EmbeddedFont"/>.
/// </param>
/// <param name="RestoreFontResourceName">
/// Recurso original, para devolver o <c>Tf</c> ao estado anterior depois do
/// trecho. Nulo quando nada mudou de fonte/corpo.
/// </param>
/// <param name="FillColorOperator">
/// Operador de cor novo, ja montado (<c>0.2 0.5 0.8 rg</c>), ou <c>null</c>.
/// </param>
/// <param name="RestoreFillColorOperator">
/// Operador que devolve a cor de preenchimento anterior (<c>0 g</c>), ou
/// <c>null</c> quando a cor nao mudou.
/// </param>
public sealed record TextStylePlan(
    double? RawFontSize,
    string? FontResourceName,
    string? RestoreFontResourceName,
    string? FillColorOperator,
    string? RestoreFillColorOperator);

/// <summary>
/// Pedido de bloco de texto <b>novo</b> (S11b), onde nao havia texto nenhum.
/// </summary>
/// <remarks>
/// <b>Onde o texto novo entra.</b> Num content stream <b>novo</b>, anexado ao
/// <c>/Contents</c> da pagina — os streams existentes ficam byte-identicos e
/// nenhum operador da pagina e tocado. Os streams de uma pagina sao concatenados
/// pelo leitor, entao o estado grafico herdado do ultimo deles importa: por isso
/// a gravacao exige que o estado no fim seja o inicial (ver
/// <c>IncrementalPatchWriter</c>) e o trecho se protege com <c>q</c>/<c>Q</c>.
/// </remarks>
/// <param name="PageIndex">Pagina onde o texto entra.</param>
/// <param name="BaselineX">Origem da primeira linha, em pontos da pagina (sem rotacao).</param>
/// <param name="BaselineY">Linha de base da primeira linha, em pontos da pagina.</param>
/// <param name="BoxWidthPt">Largura da caixa desenhada pelo usuario, em pontos.</param>
/// <param name="Text">Texto a inserir (pode conter quebras de linha).</param>
/// <param name="Family">Familia escolhida.</param>
/// <param name="FontSizePt">Corpo em pontos.</param>
/// <param name="FillColor">Cor de preenchimento.</param>
/// <param name="Alignment">Alinhamento dentro da caixa.</param>
/// <param name="LineSpacingPt">Entrelinha em pontos; zero usa 1,2 em.</param>
public sealed record TextInsertionRequest(
    int PageIndex,
    double BaselineX,
    double BaselineY,
    double BoxWidthPt,
    string Text,
    string Family,
    double FontSizePt,
    ModelColor FillColor,
    TextAlignment Alignment = TextAlignment.Left,
    double LineSpacingPt = 0,
    PdfDeviceColorSpace? ColorSpace = null,
    string? FontFilePath = null)
{
    public double? AvailablePageHeightPt { get; init; }
}

/// <summary>Uma linha do bloco novo, ja posicionada e codificada.</summary>
/// <param name="Text">Texto da linha (para diagnostico e leitura no teste).</param>
/// <param name="Encoded">Bytes do operando, com escapes PDF, prontos para o <c>Tj</c>.</param>
/// <param name="WidthPt">Largura natural medida da linha, em pontos.</param>
/// <param name="XOffsetPt">
/// Deslocamento horizontal da linha dentro da caixa, em pontos — vem do
/// alinhamento (0 a esquerda, centrado, encostado a direita).
/// </param>
/// <param name="WordSpacingPt">
/// Valor de <c>Tw</c> aplicado a linha, em pontos. Diferente de zero somente em
/// linha justificada.
/// </param>
public sealed record TextInsertionLine(
    string Text,
    byte[] Encoded,
    double WidthPt,
    double XOffsetPt,
    double WordSpacingPt)
{
    public IReadOnlyList<PositionedGlyph>? Glyphs { get; init; }
}

/// <summary>Origin relative to the box left edge and line baseline, in PDF points.</summary>
public sealed record PositionedGlyph(ushort GlyphId, string ClusterText, double X, double Y);

public interface IComplexTextLayout
{
    IReadOnlyList<TextInsertionLine> Shape(TextInsertionRequest request, string fontPath);
}

/// <summary>
/// Instrucao para o <see cref="IPatchWriter"/> criar um bloco de texto novo.
/// </summary>
/// <remarks>
/// <b>A fonte e sempre nova e embutida.</b> Um bloco novo nao tem fonte no
/// documento, e reusar um <c>/Font</c> existente escreveria com um subset que
/// muito provavelmente nao cobre o texto digitado. A fonte inteira e embutida
/// como recurso novo da pagina — mesma politica da S14
/// (<see cref="SimpleFontEmbedder.Policy"/>).
/// </remarks>
/// <param name="PageIndex">Pagina do bloco.</param>
/// <param name="BaselineX">Origem da primeira linha, em pontos da pagina.</param>
/// <param name="BaselineY">Linha de base da primeira linha, em pontos da pagina.</param>
/// <param name="RawFontSize">Operando cru do <c>Tf</c> (igual ao corpo: nao ha matriz a aplicar).</param>
/// <param name="Family">Familia a embutir.</param>
/// <param name="FontFilePath">Arquivo TrueType a embutir.</param>
/// <param name="FillColor">Cor de preenchimento do bloco.</param>
/// <param name="Alignment">Alinhamento efetivamente aplicado.</param>
/// <param name="LineStepPt">Distancia entre baselines, em pontos.</param>
/// <param name="Lines">Linhas na ordem de leitura.</param>
/// <param name="JustificationFellBack">
/// Verdadeiro quando o usuario pediu justificado e alguma linha <b>nao</b> pode
/// ser justificada (sem espacos, ou espaco extra exagerado) e saiu alinhada a
/// esquerda. A interface avisa em vez de prometer justificacao que nao existe.
/// </param>
public sealed record TextInsertionPlan(
    int PageIndex,
    double BaselineX,
    double BaselineY,
    double RawFontSize,
    string Family,
    string FontFilePath,
    ModelColor FillColor,
    TextAlignment Alignment,
    double LineStepPt,
    IReadOnlyList<TextInsertionLine> Lines,
    bool JustificationFellBack)
{
    public ModelMatrix? LocalToPage { get; init; }
    public double BlockHeightPt => RawFontSize + Math.Max(0, Lines.Count - 1) * LineStepPt;
    public bool UsesUnicodeFont { get; init; }
    public PdfDeviceColorSpace? ColorSpace { get; init; }
}


/// <summary>
/// Instrucao para o <see cref="IPatchWriter"/> embutir uma fonte nova.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que a fonte vai inteira.</b> Nao existe "acrescentar um glifo" a um
/// subset: ele tem <c>CIDToGIDMap</c>, array <c>W</c> e CMap proprios. A saida
/// correta e sempre uma fonte <b>nova</b>, e uma fonte nova completa dispensa
/// subsetter em runtime (que a especificacao proibe). Ver
/// <see cref="SimpleFontEmbedder.Policy"/>.
/// </para>
/// <para>
/// <b>O arquivo e um caminho, nao os bytes.</b> Guardar 700 KB dentro do plano
/// tornaria o journal da S10 ilegivel; o caminho e curto, e o writer revalida
/// licenca e formato ao gravar — se a fonte sair do sistema entre planejar e
/// salvar, a gravacao falha com mensagem clara em vez de gravar lixo.
/// </para>
/// </remarks>
/// <param name="Family">Familia escolhida pelo resolvedor.</param>
/// <param name="FontFilePath">Arquivo TTF a embutir como <c>/FontFile2</c>.</param>
/// <param name="OriginalResourceName">
/// Nome do recurso de fonte do operador original (<c>F1</c>). Depois do trecho
/// reescrito o writer <b>volta</b> para ele: sem a volta, os operadores
/// seguintes do mesmo <c>BT</c>/<c>ET</c> desenhariam com a fonte nova.
/// </param>
public sealed record EmbeddedFontPlan(
    string Family,
    string FontFilePath,
    string OriginalResourceName)
{
    internal IReadOnlyDictionary<int, double>? HorizontalWidths { get; init; }
    public bool UsesUnicodeFont { get; init; }
}

/// <summary>
/// Uma linha do bloco recomposto, ja codificada no encoding do operador.
/// </summary>
/// <param name="Encoded">Bytes do operando desta linha (escapes ou 2 bytes/glifo).</param>
/// <param name="Text">Texto da linha, para diagnostico e leitura no teste.</param>
/// <param name="WidthPt">Largura medida da linha, em pontos da pagina.</param>
public sealed record ReflowLineBytes(byte[] Encoded, string Text, double WidthPt);

/// <summary>
/// Plano de reflow (S13): como o bloco vira varias linhas.
/// </summary>
/// <param name="Lines">Linhas na ordem de leitura.</param>
/// <param name="FontScale">
/// Escala da fonte em relacao ao original (1.0 = original). Menor que 1 somente
/// quando foi necessario reduzir para caber, ate o piso de 80%.
/// </param>
/// <param name="LineStepTextUnits">
/// Distancia entre baselines em <b>unidades de texto</b> — e o que o <c>Td</c>
/// recebe, porque 1 unidade de texto na vertical vale <c>vScale</c> pontos.
/// </param>
/// <param name="BlockHeightPt">Altura total do bloco, em pontos da pagina.</param>
public sealed record ReflowPlan(
    IReadOnlyList<ReflowLineBytes> Lines,
    double FontScale,
    double LineStepTextUnits,
    double BlockHeightPt);

/// <summary>Forma do payload dentro do operador <c>Tj</c>/<c>TJ</c>.</summary>
public enum TextEncodingKind
{
    /// <summary>
    /// String literal com escapes PDF (<c>\(</c>, <c>\)</c>, <c>\\</c>).
    /// Encoding de um byte (<c>WinAnsiEncoding</c>, <c>MacRomanEncoding</c>,
    /// <c>StandardEncoding</c>, ...).
    /// </summary>
    Literal = 1,

    /// <summary>
    /// Hexstring <c>&lt;....&gt;</c> com 2 bytes por glifo (big-endian). Encoding
    /// CID (<c>Identity-H</c>, <c>Identity-V</c>).
    /// </summary>
    HexString = 2,

    /// <summary>
    /// Encoding de um byte cujo mapa nao pode ser verificado nesta sessao
    /// (<c>MacRomanEncoding</c>, <c>/Differences</c>, dicionario sem
    /// <c>/BaseEncoding</c>, fonte sem <c>/Encoding</c>). Escrever um byte
    /// aqui seria chutar o glyph — a S11 recusa e a S14 assume.
    /// </summary>
    Unsupported = 3,
}

/// <summary>
/// Motor de edicao de texto: dado um objeto e uma nova string, calcula um
/// <see cref="TextEditPlan"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Sessao S11.</b> Produz <see cref="TextEditPlan"/> com
/// <see cref="TextEditLevel.Native"/> quando a nova string cabe na caixa
/// original e todos os glifos existem no encoding do objeto. Nos demais casos
/// devolve <c>CanApply = false</c> com o nivel apropriado, para a UI sinalizar
/// e a sessao responsavel assumir.
/// </para>
/// <para>
/// <b>Quem grava no PDF e a S12.</b> Esta interface NAO escreve no arquivo: a
/// S11 so calcula o plano. Quem quiser aplicar passa o plano para um
/// <see cref="IPatchWriter"/>.
/// </para>
/// </remarks>
public interface ITextEngine
{
    /// <summary>
    /// Mede a nova string com a fonte do objeto e devolve o plano de edicao.
    /// </summary>
    /// <remarks>
    /// <b>Armadilha 3 da S11: a matriz manda, nao o <c>Tf</c>.</b> A medida e
    /// feita a partir de <see cref="TextObject.TransformMatrix"/>, que ja
    /// carrega <c>Tm</c> (rotacao, escala, skew), o CTM da pagina, o tamanho da
    /// fonte e a escala horizontal — ver
    /// <c>ContentStreamWalker.Emit</c>:
    /// <c>[Tfs*Th/100 0 0 Tfs 0 Ts] x Tm x CTM</c>. Medir com
    /// <see cref="TextObject.FontSize"/> e aplicar <c>Tz</c> por cima
    /// contaria a escala duas vezes.
    /// </remarks>
    TextEditPlan Edit(TextObject obj, string newText);

    /// <summary>
    /// Mesma decisao, recebendo as caixas dos <b>outros</b> objetos da pagina
    /// para o reflow (S13) poder <b>recusar</b> solucoes que invadam vizinhos.
    /// </summary>
    /// <remarks>
    /// <b>Por que um metodo a parte.</b> A assinatura original
    /// (<see cref="Edit(TextObject, string)"]) nao tem a pagina, e portanto nao
    /// tem como saber o que existe em volta. Sem as caixas, o reflow ate poderia
    /// recompor, mas perderia a unica garantia que o diferencia de uma edicao
    /// comum: nao invadir o vizinho. A implementacao padrao delegada mantem
    /// quem ja chamava a versao de dois argumentos compilando — e quem quer a
    /// garantia passa as caixas.
    /// </remarks>
    /// <param name="obj">Objeto de texto.</param>
    /// <param name="newText">Texto novo.</param>
    /// <param name="obstacles">
    /// Caixas dos outros objetos da pagina (texto, imagem, vetor). <c>null</c>
    /// desliga a checagem de colisao — util em teste unitario, **nao** em producao.
    /// </param>
    TextEditPlan Edit(TextObject obj, string newText, IReadOnlyList<ModelBounds>? obstacles)
        => Edit(obj, newText);

    /// <summary>
    /// Mesma decisao, com <b>troca de estilo</b> (S11b): fonte, corpo e/ou cor.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que um metodo proprio em vez de parametro opcional.</b> Trocar o
    /// corpo ou a familia muda a <b>largura</b> do texto, e portanto o veredito
    /// de "cabe ou nao cabe". A decisao precisa ser tomada com a fonte e o corpo
    /// <i>novos</i>, nao com os do arquivo — medir com a fonte antiga e gravar com
    /// a nova e exatamente o defeito que deixa o texto vazar da caixa.
    /// </para>
    /// <para>
    /// <b>O que a interface promete.</b> Familia nova exige arquivo embutivel
    /// (<c>fsType</c>), cobertura de glifo e byte em WinAnsi — as tres checagens
    /// da S14 — e o motivo da recusa sai em <see cref="TextEditPlan.Warning"/>,
    /// nunca so num log: o usuario tem de saber por que a fonte nao entra.
    /// </para>
    /// </remarks>
    /// <param name="obj">Objeto de texto.</param>
    /// <param name="newText">Texto novo (normalmente <see cref="TextObject.CurrentText"/>).</param>
    /// <param name="style">Estilo pedido; <c>null</c> equivale a <see cref="Edit(TextObject, string, IReadOnlyList{ModelBounds})"/>.</param>
    /// <param name="obstacles">Caixas dos vizinhos para a checagem de colisao do reflow.</param>
    TextEditPlan EditWithStyle(
        TextObject obj,
        string newText,
        TextStyleRequest? style,
        IReadOnlyList<ModelBounds>? obstacles)
        => Edit(obj, newText, obstacles);

    /// <summary>
    /// Monta o plano de um bloco de texto <b>novo</b> (S11b), onde nao havia
    /// texto nenhum.
    /// </summary>
    /// <remarks>
    /// <b>Nao escreve no PDF.</b> Como todo o resto do motor, devolve o plano; a
    /// gravacao e do <see cref="IPatchWriter"/>, que cria um content stream novo
    /// e nao toca nos operadores existentes da pagina.
    /// </remarks>
    TextEditPlan PlanInsertion(TextInsertionRequest request, IGlyphMeasurer? measurer = null)
        => throw new NotSupportedException("Este motor nao planeja insercao de texto.");
}

/// <summary>
/// Interface de escrita de patch: a S12 grava no arquivo o plano produzido
/// pela S11.
/// </summary>
/// <remarks>
/// <b>S12.</b> Implementado por <c>IncrementalPatchWriter</c>: copia o PDF
/// original byte a byte, anexa os objetos novos (content stream editado +
/// dicionario da pagina atualizado), escreve um novo <c>xref</c> + trailer
/// com <c>/Prev</c> apontando para o <c>startxref</c> anterior, e grava
/// atomicamente (<c>.tmp</c> + rename). Nao reescreve objetos nao tocados.
/// </remarks>
public interface IPatchWriter
{
    /// <summary>
    /// Aplica a lista de <see cref="TextEditPlan"/>s no PDF por incremental
    /// update, gravando em <paramref name="outputPath"/>.
    /// </summary>
    /// <param name="sourcePath">Caminho do PDF original (ou copia do workspace).</param>
    /// <param name="outputPath">Caminho do PDF resultante (mesmo do source para Save).</param>
    /// <param name="plans">Planos a aplicar. Devem ser do mesmo arquivo.</param>
    void Apply(string sourcePath, string outputPath, IReadOnlyList<TextEditPlan> plans);
}
