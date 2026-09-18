namespace PDFStudio.DocumentModel;

/// <summary>
/// Modo de renderizacao de texto (operador <c>Tr</c>, ISO 32000-1 §9.3.6).
/// </summary>
/// <remarks>
/// Os valores sao os do PDF de proposito: a S12 reescreve o operador e nao pode
/// ter que traduzir de um enum proprio para o do formato.
/// </remarks>
public enum TextRenderMode
{
    /// <summary>0 — preenche o glifo (padrao).</summary>
    Fill = 0,

    /// <summary>1 — so contorna.</summary>
    Stroke = 1,

    /// <summary>2 — preenche e contorna.</summary>
    FillThenStroke = 2,

    /// <summary>
    /// 3 — <b>invisivel</b>. E texto de verdade: e assim que a camada OCR
    /// (S19) e o texto "fantasma" de formularios aparecem no PDF. Nao pode ser
    /// descartado nem tratado como visivel na UI.
    /// </summary>
    Invisible = 3,

    /// <summary>4 — preenche e adiciona ao caminho de recorte.</summary>
    FillAndClip = 4,

    /// <summary>5 — contorna e adiciona ao caminho de recorte.</summary>
    StrokeAndClip = 5,

    /// <summary>6 — preenche, contorna e adiciona ao recorte.</summary>
    FillThenStrokeAndClip = 6,

    /// <summary>7 — <b>invisivel</b> e adiciona ao recorte.</summary>
    InvisibleAndClip = 7,
}

/// <summary>Sentido de escrita do texto (horizontal ou vertical).</summary>
public enum WritingMode
{
    /// <summary>Escrita horizontal (a esmagadora maioria dos PDFs).</summary>
    Horizontal = 0,

    /// <summary>
    /// Escrita vertical — tipicamente CJK com <c>/Encoding /Identity-V</c> ou
    /// CMap vertical. O texto continua extraivel, mas o eixo de avanco e outro.
    /// </summary>
    Vertical = 1,
}

/// <summary>Estilo da fonte alem do peso.</summary>
public enum FontStyle
{
    Normal = 0,
    Italic = 1,

    /// <summary>Inclinacao mecanica (sem desenho italico real).</summary>
    Oblique = 2,
}

/// <summary>
/// Alinhamento do bloco de texto.
/// </summary>
/// <remarks>
/// <b>Reservado nesta sessao.</b> Alinhamento nao existe no content stream: e
/// uma propriedade de layout, derivada da posicao do bloco em relacao a coluna
/// e a margem. Quem calcula e o LayoutEngine na S21. Aqui o campo existe
/// (o plano §5.1 o exige no modelo) e fica <see cref="Unknown"/>.
/// </remarks>
public enum TextAlignment
{
    Unknown = 0,
    Left = 1,
    Center = 2,
    Right = 3,
    Justified = 4,
}

/// <summary>
/// Nivel de edicao que o editor podera usar neste objeto (plano §5.1 e §5.2).
/// </summary>
/// <remarks>
/// A S07 so consegue decidir tres casos com honestidade:
/// <see cref="Native"/> (texto confiavel + fonte utilizavel),
/// <see cref="Vector"/> (fonte Type3) e <see cref="Unknown"/> (o resto).
/// <see cref="Reflow"/>, <see cref="Rebuilt"/> e <see cref="Ocr"/> dependem de
/// medicao de largura (S11/S13/S20) e nao sao atribuidos aqui.
/// </remarks>
public enum EditCapability
{
    Unknown = 0,

    /// <summary>Nivel 1: o texto cabe na caixa e os glifos existem.</summary>
    Native = 1,

    /// <summary>Nivel 2: precisa recompor o bloco (S13).</summary>
    Reflow = 2,

    /// <summary>Nivel 3: precisa substituir/gerar subset de fonte (S14).</summary>
    Rebuilt = 3,

    /// <summary>Nivel 4: so ha imagem; o texto vem de OCR (S20).</summary>
    Ocr = 4,

    /// <summary>Glifos sao desenho (Type3 ou curvas): nao ha texto editavel.</summary>
    Vector = 5,
}
