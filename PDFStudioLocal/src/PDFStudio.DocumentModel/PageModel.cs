namespace PDFStudio.DocumentModel;

/// <summary>
/// Uma pagina do documento, com os objetos extraidos do content stream.
/// </summary>
public sealed class PageModel
{
    public required int PageIndex { get; init; }

    /// <summary>Largura da pagina exibida, em pontos (derivada do <c>/CropBox</c> com <c>/Rotate</c>).</summary>
    public double WidthPt { get; init; }

    /// <summary>Altura da pagina exibida, em pontos (derivada do <c>/CropBox</c> com <c>/Rotate</c>).</summary>
    public double HeightPt { get; init; }

    /// <summary>Rotacao declarada em <c>/Rotate</c>: 0, 90, 180 ou 270.</summary>
    public int Rotation { get; init; }

    /// <summary>
    /// <c>/MediaBox</c> em coordenadas nativas (sem rotacao), como esta no arquivo.
    /// </summary>
    /// <remarks>
    /// Guardado separado de <see cref="WidthPt"/>/<see cref="HeightPt"/> porque
    /// a escrita incremental da S12 precisa dos numeros originais do arquivo,
    /// enquanto a UI precisa do tamanho exibido.
    /// </remarks>
    public ModelBounds MediaBox { get; init; }

    /// <summary>
    /// <c>/CropBox</c> em coordenadas nativas (sem rotacao). Quando o arquivo nao
    /// declara um, vale o <see cref="MediaBox"/>.
    /// </summary>
    /// <remarks>
    /// <b>E o CropBox que define a area visivel da pagina</b>, nao o MediaBox: o
    /// MediaBox pode ser maior (sangria, marcas de corte) e medir a area pelo
    /// MediaBox subestima a cobertura de imagem. A S08 (armadilha nº 3) calcula
    /// <c>ImageCoverageRatio</c> por este retangulo.
    /// </remarks>
    public ModelBounds CropBox { get; init; }
    public ModelMatrix DisplayToPage => ModelMatrix.DisplayToPage(CropBox.IsEmpty ? MediaBox : CropBox, Rotation);

    /// <summary>Area da pagina em pontos quadrados, medida sobre o <see cref="CropBox"/>.</summary>
    public double AreaPt2 => CropBox.Width * CropBox.Height;

    /// <summary>Identificadores dos content streams da propria pagina, na ordem do <c>/Contents</c>.</summary>
    public IReadOnlyList<string> ContentStreamIds { get; init; } = [];
    public IReadOnlyDictionary<string, IReadOnlyList<ScannedLineAppearance>> ScannedTextStreams { get; init; }
        = new Dictionary<string, IReadOnlyList<ScannedLineAppearance>>();

    /// <summary>Recursos efetivos (ja com heranca de <c>/Pages</c> resolvida).</summary>
    public PageResources Resources { get; init; } = PageResources.Empty;

    public IReadOnlyList<TextObject> TextObjects { get; init; } = [];

    /// <summary>
    /// Blocos de texto <b>criados pelo usuario</b> nesta pagina (S11b), que ainda
    /// nao existem no arquivo.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que uma lista a parte.</b> <see cref="TextObjects"/> e o resultado
    /// da analise: ele descreve <b>o arquivo</b>. Um bloco inserido nao esta no
    /// arquivo — ele so passa a existir depois de Salvar, quando o documento e
    /// reaberto e a analise o encontra como texto comum. Misturar os dois faria
    /// a contagem de texto visivel, a classificacao de pagina e o overlay
    /// tratarem como "texto do PDF" algo que ainda nao foi gravado.
    /// </para>
    /// <para>
    /// <b>Mutavel de proposito.</b> A sessao de edicao acrescenta e remove
    /// blocos aqui enquanto o usuario trabalha; quem varre para gravar
    /// (<c>EditPlanBuilder</c>) le as duas colecoes.
    /// </para>
    /// </remarks>
    public List<TextObject> InsertedTextObjects { get; } = [];

    public IReadOnlyList<ImageObject> ImageObjects { get; init; } = [];

    /// <summary>
    /// Imagens <b>criadas pelo usuario</b> nesta pagina (S14b), que ainda nao
    /// existem no arquivo.
    /// </summary>
    /// <remarks>
    /// Mesma razao de <see cref="InsertedTextObjects"/>: <see cref="ImageObjects"/>
    /// descreve <b>o arquivo</b>, e a cobertura de imagem da S08, a classificacao
    /// de pagina e o overlay nao podem contar como "imagem do PDF" algo que so
    /// passa a existir depois de Salvar. Mutavel de proposito: a sessao de
    /// edicao acrescenta e remove enquanto o usuario trabalha, e quem varre para
    /// gravar le as duas colecoes.
    /// </remarks>
    public List<ImageObject> InsertedImageObjects { get; } = [];

    /// <summary>
    /// Anotações e marcações visuais da Fase 4 adicionadas na sessão (destaques, notas, carimbos, tinta, marca d'água).
    /// </summary>
    public List<PdfAnnotationItem> Annotations { get; } = [];
    public IReadOnlyList<PdfAnnotationItem> ExistingComments { get; init; } = [];
    public bool HasOverlayChanges => Annotations.Count > 0 || ExistingComments.Any(a => a.Removed || a.TextChanged || a.MetadataChanged || a.PopupMoved || a.EditedInk != null) || FormFields.Any(f => f.IsModified);

    /// <summary>
    /// Campos interativos AcroForm (lidos, detectados por Prepare Form ou preenchidos na Fase 5).
    /// </summary>
    public List<PdfFormField> FormFields { get; } = [];

    public IReadOnlyList<VectorPath> VectorPaths { get; init; } = [];

    /// <summary>Diagnosticos gerados ao analisar esta pagina.</summary>
    public IReadOnlyList<AnalysisDiagnostic> Diagnostics { get; init; } = [];

    /// <summary>
    /// Quantos campos de formulario (anotacoes <c>/Widget</c>) a pagina tem.
    /// </summary>
    /// <remarks>
    /// <b>Minimo para a S08.</b> A extracao completa de anotacoes (link, texto
    /// flutuante, destaque) e trabalho da S09/S07 e nao esta feita: aqui so
    /// interessa "a pagina e um formulario?", e a resposta e "tem pelo menos um
    /// widget". <c>/AcroForm</c> com <c>/Fields</c> vazio <b>nao</b> conta —
    /// varias bibliotecas deixam o dicionario la sem nenhum campo.
    /// </remarks>
    public int FormWidgetCount { get; init; }

    /// <summary>O Catalog do documento declara <c>/AcroForm</c>.</summary>
    public bool HasAcroForm { get; init; }

    /// <summary>
    /// A analise desta pagina falhou (ou uma contagem parcial falhou): o que
    /// esta aqui e <b>incompleto</b>.
    /// </summary>
    /// <remarks>
    /// <b>Armadilha nº 8 da S08.</b> Uma pagina que falhou na analise chega com
    /// zero texto, zero imagem e zero path — exatamente a assinatura de uma
    /// pagina em branco. Sem esta marca, a classificacao devolveria
    /// <see cref="PageKind.Blank"/> (ou, pior, <see cref="PageKind.Digital"/>) para
    /// uma pagina que na verdade nao foi lida. Com ela, a classe e
    /// <see cref="PageKind.Unknown"/>.
    /// </remarks>
    public bool AnalysisFailed { get; init; }

    public bool HasText => TextObjects.Count > 0;

    public bool HasImages => ImageObjects.Count > 0;

    /// <summary>Blocos de texto visivel (<c>Tr</c> diferente de 3 e 7).</summary>
    public int VisibleTextCount => TextObjects.Count(t => !t.IsInvisible);

    /// <summary>Blocos de texto invisivel (<c>Tr 3</c>/<c>Tr 7</c>): a camada OCR.</summary>
    public int InvisibleTextCount => TextObjects.Count(t => t.IsInvisible);

    /// <summary>Texto da pagina em ordem de leitura, juntando os blocos.</summary>
    public string Text => string.Join(
        Environment.NewLine,
        TextObjects.Select(t => t.CurrentText).Where(t => t.Length > 0));

    /// <summary>Quantos blocos de texto tem confianca maxima.</summary>
    public int ReliableTextCount => TextObjects.Count(t => t.IsReliable);

    public override string ToString() =>
        $"pagina {PageIndex}: {WidthPt:0.#}x{HeightPt:0.#} rot={Rotation} " +
        $"{TextObjects.Count} texto(s), {ImageObjects.Count} imagem(ns), {VectorPaths.Count} path(s)";
}
