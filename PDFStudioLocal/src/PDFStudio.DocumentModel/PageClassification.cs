namespace PDFStudio.DocumentModel;

/// <summary>
/// Como a pagina e tratada pelo editor. Decidido na S08 a partir dos objetos
/// que a S07 extraiu.
/// </summary>
/// <remarks>
/// A ordem dos valores nao importa para o arquivo PDF (nada aqui e serializado
/// para o formato): e um estado interno do editor. Mas <see cref="Unknown"/> e
/// <b>zero</b> de proposito, para que um valor nao atribuido nunca passe por
/// uma classe otimista como <see cref="Digital"/>.
/// </remarks>
public enum PageKind
{
    /// <summary>Nao foi possivel classificar (analise incompleta). Nunca tratar como DIGITAL.</summary>
    Unknown = 0,

    /// <summary>Texto vetorial de verdade: editavel sem OCR.</summary>
    Digital = 1,

    /// <summary>Imagem de pagina inteira, tipicamente sem texto visivel: precisa de OCR.</summary>
    Scanned = 2,

    /// <summary>Imagem grande com texto visivel por cima: digitalizacao + camada de texto.</summary>
    Mixed = 3,

    /// <summary>Quase so desenho (paths): nao ha texto para editar.</summary>
    Vector = 4,

    /// <summary>Tem campos de formulario (<c>/AcroForm</c> com widget).</summary>
    Form = 5,

    /// <summary>Muitos blocos alinhados em grade — <b>indicio</b> de tabela, nao diagnostico.</summary>
    TableHeavy = 6,

    /// <summary>Pagina em branco (capa, verso). Estado real, nao "digital sem texto".</summary>
    Blank = 7,
}

/// <summary>
/// Resultado da classificacao de uma pagina (S08).
/// </summary>
/// <remarks>
/// <para>
/// <b>Todo numero aqui e medido.</b> <see cref="Confidence"/> nao e um valor
/// escolhido no <c>switch</c>: e a razao entre a evidencia que sustenta a classe
/// e o total de evidencia disponivel. Quando nao ha medida, vale <c>0</c> e o
/// <see cref="Reason"/> diz por que. A barra de status mostra "confiança 91%" —
/// se o 91% fosse arbitrario, a UI estaria mentindo.
/// </para>
/// <para>
/// <b>Contagem de texto e so a visivel.</b> PDF escaneado com camada OCR tem
/// centenas de blocos <c>Tr 3</c>; contados ingenuamente, o scan passa por
/// DIGITAL e o OCR nunca e sugerido. O texto invisivel fica em
/// <see cref="InvisibleTextBlockCount"/>.
/// </para>
/// </remarks>
public sealed class PageClassification
{
    /// <summary>Pagina a que esta classificacao se refere (base zero).</summary>
    public required int PageIndex { get; init; }

    /// <summary>Classe decidida.</summary>
    public PageKind Kind { get; init; } = PageKind.Unknown;

    /// <summary>
    /// Confianca de 0 a 1 na classe, <b>medida</b> — nao arbitrada.
    /// Zero significa "nao houve medida", nunca "certeza baixa".
    /// </summary>
    public double Confidence { get; init; }

    /// <summary>Blocos de texto <b>visivel</b> (<c>Tr</c> diferente de 3 e 7).</summary>
    public int TextBlockCount { get; init; }

    /// <summary>Blocos de texto invisivel (<c>Tr 3</c>/<c>Tr 7</c>) — a camada OCR.</summary>
    public int InvisibleTextBlockCount { get; init; }

    /// <summary>Imagens na pagina (XObject e inline).</summary>
    public int ImageCount { get; init; }

    /// <summary>Paths vetoriais registrados.</summary>
    public int VectorCount { get; init; }

    /// <summary>Ha pelo menos uma imagem cobrindo uma fracao grande da pagina.</summary>
    public bool HasLargeImage { get; init; }

    /// <summary>
    /// Fracao da area da pagina coberta por imagens (0 a 1), medida sobre o
    /// <b>CropBox</b> e com as caixas ja no espaco exibido.
    /// </summary>
    public double ImageCoverageRatio { get; init; }

    /// <summary>Ha camada de texto invisivel por cima da imagem — o scan com OCR.</summary>
    public bool HasOcrLayer { get; init; }

    /// <summary>O editor deve sugerir OCR para esta pagina.</summary>
    public bool RequiresOcr { get; init; }

    /// <summary>Campos de formulario encontrados na pagina (widgets).</summary>
    public int FormWidgetCount { get; init; }

    /// <summary>
    /// Motivo legivel por humano. Ex.: "imagem cobre 94% da pagina e ha 0 blocos
    /// de texto visivel". Nunca um codigo de erro.
    /// </summary>
    public string Reason { get; init; } = string.Empty;

    public override string ToString() =>
        $"p{PageIndex} {Kind} ({Confidence:P0}) — {Reason}";
}
