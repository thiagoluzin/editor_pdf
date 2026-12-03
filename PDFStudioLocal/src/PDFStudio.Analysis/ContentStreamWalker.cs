using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using PDFStudio.Core.Editing;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokenization;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Analysis;

/// <summary>
/// Um operador de exibicao de texto (<c>Tj</c>, <c>TJ</c>, <c>'</c>, <c>"</c>)
/// encontrado na varredura do content stream, com o estado de texto que valia
/// naquele ponto.
/// </summary>
/// <remarks>
/// <see cref="Ordinal"/> e 1-baseado e conta os operadores de texto <b>na ordem
/// de processamento</b> — a mesma ordem (e o mesmo numero) que o PdfPig publica
/// em <c>Letter.TextSequence</c>, incluindo o que esta dentro de Form XObjects.
/// Essa igualdade e o que permite juntar "estado do operador" (aqui) com
/// "texto e geometria" (letras do PdfPig). Ela e <b>verificada em tempo de
/// execucao</b>, nao presumida: ver <c>PdfAnalyzer.BuildTextObjects</c>.
/// </remarks>
internal sealed record TextOperatorSite
{
    public required int Ordinal { get; init; }

    public IReadOnlyList<FormInvocation> FormPath { get; init; } = [];
    public required string SourceStreamId { get; init; }

    /// <summary>Operador de origem: <c>Tj</c>, <c>TJ</c>, <c>'</c> ou <c>"</c>.</summary>
    public required string Operator { get; init; }
    public bool NextShowUsesAdvance { get; set; }
    public bool FollowsTextAdvance { get; init; }
    public bool HasExplicitClip { get; init; }

    public OperatorRange Range { get; init; } = OperatorRange.Empty;

    /// <summary>
    /// Recursos que valiam <b>no escopo deste operador</b>: os da pagina, ou os
    /// do Form XObject quando o texto esta dentro de um.
    /// </summary>
    /// <remarks>
    /// Guardar isto aqui e o que evita a armadilha nº 1 da S07. Um Form XObject
    /// pode trazer <c>/Resources</c> proprio, e nesse caso o <c>/F1</c> do texto
    /// interno <b>nao</b> existe nos recursos da pagina. Resolver a fonte pelos
    /// recursos da pagina daria "fonte nao resolvida" para todo conteudo gerado
    /// por Word/Excel/ERP — que e exatamente onde o texto mora dentro de
    /// XObjects.
    /// </remarks>
    public required PageResources Resources { get; init; }

    public string? ResourceName { get; init; }

    public double FontSize { get; init; }

    public double HorizScale { get; init; } = 100;

    public double LetterSpacing { get; init; }

    public double WordSpacing { get; init; }

    public double LineSpacing { get; init; }

    public double Rise { get; init; }

    public int RenderMode { get; init; }

    /// <summary>Matriz texto -&gt; pagina (tamanho da fonte, <c>Tm</c> e <c>CTM</c>).</summary>
    public ModelMatrix TransformMatrix { get; init; } = ModelMatrix.Identity;

    /// <summary>Bytes dos operandos de texto, como estao no stream.</summary>
    public byte[] OperandBytes { get; init; } = [];
    public IReadOnlyList<TextSpacingAdjustment> SpacingAdjustments { get; init; } = [];

    /// <summary>
    /// Operador de cor de preenchimento em vigor neste ponto, como esta no
    /// stream (ex.: <c>0.2 0.5 0.8 sc</c>, <c>/P1 scn</c>). Nulo quando nenhum
    /// operador de cor de preenchimento apareceu antes.
    /// </summary>
    /// <remarks>
    /// <b>Armadilha nº 10 da S09.</b> Quando o PdfPig nao consegue resolver a cor
    /// (padrao), o unico jeito de o painel dizer <i>de onde</i> ela veio e
    /// mostrando o operador original — que so a varredura do stream ve.
    /// </remarks>
    public string? FillColorOperator { get; init; }

    /// <summary>
    /// Ultimo <c>cs</c> (espaco de cor de preenchimento) visto antes deste
    /// operador, como esta no stream (ex.: <c>/Pattern cs</c>).
    /// </summary>
    /// <remarks>
    /// Guardado separado de <see cref="FillColorOperator"/> porque a dupla
    /// <c>cs</c> + <c>scn</c> e que explica a cor: o <c>scn</c> sozinho
    /// (<c>/P1 scn</c>) nao diz que <c>/P1</c> e um padrao.
    /// </remarks>
    public string? FillColorSpaceOperator { get; init; }
}

/// <summary>
/// Um ponto do content stream em que uma imagem e desenhada (<c>Do</c> para um
/// XObject <c>/Image</c>, ou <c>BI/ID/EI</c> para imagem inline).
/// </summary>
/// <remarks>
/// A caixa e as dimensoes das imagens vem do PdfPig (<c>Page.GetImages()</c>).
/// O que so a varredura sabe e <b>o nome do recurso</b> e o stream de origem —
/// e a S14b precisa do nome para substituir a imagem certa.
/// </remarks>
internal sealed record ImageOperatorSite(string? ResourceName, string SourceStreamId, bool IsInline)
{
    public IReadOnlyList<FormInvocation> FormPath { get; init; } = [];
    public bool IsolatedDrawMatrix { get; set; }
    /// <summary>
    /// Range do desenho no content stream <b>decodificado</b>: o operador
    /// <c>Do</c> para um XObject, ou o bloco <c>BI ... EI</c> inteiro para uma
    /// imagem inline.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Armadilha nº 1 da S14b.</b> <see cref="ResourceName"/> diz <i>qual</i>
    /// XObject; o range diz <i>onde</i> ele e desenhado. Sem o range, "apagar a
    /// imagem" viraria "procurar um <c>Do /Im1</c> no stream" — e com a mesma
    /// imagem desenhada duas vezes isso apaga a errada.
    /// </para>
    /// <para>
    /// <b>Inline:</b> medido com o tokenizador do PdfPig em <c>hard-08</c>, o
    /// <c>EI</c> <b>nao</b> sai como <c>OperatorToken</c> — o scanner o consome
    /// dentro do <c>InlineImageDataToken</c>. Por isso o range da inline vai do
    /// inicio do <c>BI</c> ate o <b>fim do token de dados</b>, que e onde o
    /// <c>EI</c> termina. Apagar so o dicionario deixaria um <c>BI</c> pendurado
    /// (erro de sintaxe).
    /// </para>
    /// </remarks>
    public OperatorRange Range { get; init; } = OperatorRange.Empty;

    /// <summary>
    /// Range do operador <c>cm</c> que posiciona esta imagem, quando existe um
    /// no mesmo escopo de <c>q</c>/<c>Q</c>.
    /// </summary>
    public OperatorRange MatrixRange { get; init; } = OperatorRange.Empty;

    /// <summary>Matriz declarada pelo <c>cm</c> que precede a imagem (identidade quando nao ha).</summary>
    public ModelMatrix DrawMatrix { get; init; } = ModelMatrix.Identity;

    /// <summary>
    /// CTM <b>em vigor no momento do desenho</b> — ja com o <c>cm</c> desta
    /// imagem concatenado.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Armadilha nº 8 da S14b, na forma exata que ela tem neste codigo.</b> O
    /// operador <c>cm</c> concatena na propria CTM
    /// (<c>state.Ctm = cm x state.Ctm</c>), entao <see cref="Ctm"/> <b>ja contem
    /// <see cref="DrawMatrix"/></b>: a relacao e
    /// <c>Ctm = DrawMatrix x CTM_externa</c>. <see cref="Ctm"/> e a matriz
    /// efetiva do desenho; multiplica-la por <see cref="DrawMatrix"/> de novo
    /// contaria o <c>cm</c> duas vezes.
    /// </para>
    /// <para>
    /// Para reescrever o <c>cm</c> de modo que a CTM efetiva vire <c>destino</c>:
    /// <c>novo_cm = destino x inverso(Ctm) x DrawMatrix</c>. E a mesma classe de
    /// erro do <c>Tf</c> cru x efetivo da S14 — e a razao de os testes de
    /// transformacao montarem uma pagina com <b>CTM externa nao trivial</b>: com
    /// a CTM identidade, a formula errada e a certa dao o mesmo resultado.
    /// </para>
    /// </remarks>
    public ModelMatrix Ctm { get; init; } = ModelMatrix.Identity;

    /// <summary>
    /// Profundidade da pilha de <c>q</c>/<c>Q</c> no momento do desenho.
    /// </summary>
    /// <remarks>
    /// <b>Armadilha nº 9 da S14b.</b> Zero significa que o <c>cm</c> desta
    /// imagem <b>nao</b> esta dentro de um <c>q</c>: ele vaza para o resto da
    /// pagina, e reescreve-lo mudaria o desenho seguinte. Nesse caso mover e
    /// redimensionar sao recusados.
    /// </remarks>
    public int GraphicsStateDepth { get; init; }

    /// <summary>Numero do objeto indireto do XObject (0 para inline ou XObject direto).</summary>
    public long XObjectObjectNumber { get; init; }

    /// <summary>
    /// Verdadeiro quando o <c>Do</c> esta dentro de um Form XObject.
    /// </summary>
    /// <remarks>
    /// <b>Armadilha nº 11 da S14b.</b> O stream do Form e compartilhado por
    /// todas as paginas que o invocam: editar ali muda todas de uma vez.
    /// </remarks>
    public bool InsideFormXObject { get; init; }
}


/// <summary>Resultado da varredura de uma pagina.</summary>
internal sealed record ContentStreamWalkResult(
    IReadOnlyList<TextOperatorSite> TextOperators,
    IReadOnlyList<ImageOperatorSite> ImageOperators,
    IReadOnlyList<VectorPaintSource> VectorOperators,
    IReadOnlyList<FormInvocation> FormInvocations,
    IReadOnlyList<string> PageContentStreamIds,
    IReadOnlyDictionary<string, IReadOnlyList<ScannedLineAppearance>> ScannedTextStreams,
    IReadOnlyList<AnalysisDiagnostic> Diagnostics);

/// <summary>
/// Percorre os content streams de uma pagina aplicando os operadores que
/// importam para o modelo de edicao.
/// </summary>
/// <remarks>
/// <para>
/// <b>Divisao de trabalho com o PdfPig (deliberada).</b> O PdfPig ja resolve
/// muito bem o que e dificil: decodificar strings por CMap/encoding, aplicar
/// <c>CTM</c>, recursar em Form XObject e devolver a geometria de cada letra e
/// de cada path. Ele <b>nao</b> expoe, porem, o que a S12 vai precisar:
/// (a) o deslocamento em bytes do operador <c>Tj</c>/<c>TJ</c> dentro do stream,
/// e (b) o estado de texto no exato momento do operador (<c>Tc</c>, <c>Tw</c>,
/// <c>Tz</c>, <c>Ts</c>, <c>TL</c>, <c>Tr</c>) com atribuicao por operador.
/// </para>
/// <para>
/// Esta classe faz <b>so isso</b>: tokeniza o stream decodificado com o
/// <see cref="CoreTokenScanner"/> (o mesmo lexer do PdfPig, entao nao ha parser
/// de PDF escrito do zero — plano §2.1) e mantem o estado grafico/texto
/// enquanto caminha. A geometria continua vindo do PdfPig.
/// </para>
/// <para>
/// <b>Estado de texto x estado grafico:</b> <c>q</c>/<c>Q</c> salvam e
/// restauram o <i>estado grafico</i> (CTM, cor, clipping). Os parametros de
/// <i>estado de texto</i> (<c>Tc</c>, <c>Tw</c>, <c>Tz</c>, <c>Ts</c>, <c>TL</c>,
/// <c>Tf</c>, <c>Tr</c>, <c>Tm</c>) <b>nao</b> sao salvos por <c>q</c>/<c>Q</c>
/// (ISO 32000-1 §9.3). Aqui a CTM <b>e</b> a cor/espaco de cor de
/// preenchimento entram na pilha — que e exatamente o comportamento da
/// especificacao (Tabela 52).
/// </para>
/// </remarks>
internal sealed class ContentStreamWalker
{
    /// <summary>Limite de aninhamento de Form XObject (um PDF malicioso pode ciclar).</summary>
    private const int MaxFormDepth = 8;

    /// <summary>O scanner nao usa "nomes obrigatorios" de dicionario; passamos vazio.</summary>
    private static readonly IReadOnlyDictionary<NameToken, IReadOnlyList<NameToken>> NoRequiredKeys =
        new Dictionary<NameToken, IReadOnlyList<NameToken>>();

    private readonly PdfDocument _document;
    private readonly int _pageIndex;
    private readonly ModelBounds _mediaBox;
    private readonly bool _inspectInks;
    private readonly List<TextOperatorSite> _sites = [];
    private readonly Dictionary<string, IReadOnlyList<ScannedLineAppearance>> _scannedStreams = [];
    private readonly List<ImageOperatorSite> _imageSites = [];
    private readonly List<VectorPaintSource> _vectorSites = [];
    private readonly VectorPathReader _pagePaths = new();
    private readonly List<AnalysisDiagnostic> _diagnostics = [];
    private readonly List<FormInvocation> _formPath = [];
    private readonly List<FormInvocation> _formInvocations = [];
    private readonly HashSet<string> _formStack = new(StringComparer.Ordinal);

    private int _ordinal;

    /// <summary>
    /// Inicio do <c>BI</c> pendente. O site da imagem inline so e fechado quando
    /// o <c>InlineImageDataToken</c> chega, porque so ali se sabe onde o bloco
    /// termina (o <c>EI</c> vem dentro do token de dados — ver
    /// <see cref="ImageOperatorSite.Range"/>).
    /// </summary>
    private long _pendingInlineImageStart = -1;

    /// <summary>
    /// Ultimo <c>cm</c> visto neste escopo de <c>q</c>/<c>Q</c>, com o range e a
    /// matriz declarada. E o <c>cm</c> que posiciona a proxima imagem — a S14b
    /// reescreve estes operandos para mover/redimensionar.
    /// </summary>
    private OperatorRange _lastCmRange = OperatorRange.Empty;

    private ModelMatrix _lastCmMatrix = ModelMatrix.Identity;

    private ContentStreamWalker(PdfDocument document, int pageIndex, ModelBounds mediaBox, bool inspectInks)
    {
        _document = document;
        _pageIndex = pageIndex;
        _mediaBox = mediaBox;
        _inspectInks = inspectInks;
    }

    public static ContentStreamWalkResult Walk(
        PdfDocument document,
        DictionaryToken pageDictionary,
        PageResources pageResources,
        int pageIndex, ModelBounds mediaBox, bool inspectInks = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(pageDictionary);
        ArgumentNullException.ThrowIfNull(pageResources);

        return new ContentStreamWalker(document, pageIndex, mediaBox, inspectInks).Run(pageDictionary, pageResources);
    }

    private ContentStreamWalkResult Run(DictionaryToken pageDictionary, PageResources pageResources)
    {
        var streams = CollectContentStreams(pageDictionary);
        var streamIds = new List<string>(streams.Count);
        var state = new GraphicsState();

        for (var i = 0; i < streams.Count; i++)
        {
            // Os streams de /Contents sao concatenados logicamente: o estado
            // grafico continua de um para o outro (medido em hard-02).
            var streamId = $"p{_pageIndex}/c{i}";
            streamIds.Add(streamId);
            WalkStream(streams[i], pageResources, state, streamId, depth: 0);
        }

        return new ContentStreamWalkResult(_sites, _imageSites, _vectorSites, _formInvocations, streamIds, _scannedStreams, _diagnostics);
    }

    private List<StreamToken> CollectContentStreams(DictionaryToken pageDictionary)
    {
        var streams = new List<StreamToken>();
        var contents = PdfTokenNavigator.Get(pageDictionary, "Contents");

        switch (PdfTokenNavigator.Resolve(_document, contents))
        {
            case StreamToken single:
                streams.Add(single);
                break;

            case ArrayToken array:
                // /Contents pode ser array: concatenar na ordem e obrigatorio
                // (armadilha nº 2 da S07).
                foreach (var item in array.Data)
                {
                    if (PdfTokenNavigator.ResolveStream(_document, item) is { } stream)
                    {
                        streams.Add(stream);
                    }
                }

                break;

            case null:
                break;

            default:
                _diagnostics.Add(new AnalysisDiagnostic(
                    DiagnosticSeverity.Warning,
                    AnalysisCodes.StreamNotDecodable,
                    "O /Contents da pagina nao e um stream nem um array de streams.",
                    _pageIndex,
                    contents?.GetType().Name));
                break;
        }

        return streams;
    }

    private void WalkStream(
        StreamToken stream,
        PageResources resources,
        GraphicsState state,
        string streamId,
        int depth)
    {
        if (!PdfStreamDecoder.TryDecode(_document, stream, out var bytes, out var error))
        {
            _diagnostics.Add(new AnalysisDiagnostic(
                DiagnosticSeverity.Warning,
                AnalysisCodes.StreamNotDecodable,
                "Content stream nao pode ser decodificado; o conteudo dele fica de fora.",
                _pageIndex,
                $"{streamId}: {error}"));
            return;
        }

        if (depth == 0 && SearchableTextLayerBuilder.IsOcrLayer(bytes))
            _scannedStreams[streamId] = SearchableTextLayerBuilder.ReadAppearances(bytes);

        var scanner = new CoreTokenScanner(
            new MemoryInputBytes(bytes),
            usePdfDocEncoding: true,
            StackDepthGuard.Infinite,
            ScannerScope.None,
            NoRequiredKeys,
            useLenientParsing: true,
            isStream: false,
            isCMapParser: false);

        var operands = new List<IToken>(8);
        var operandStart = -1L;
        var vectorPaths = depth == 0 ? _pagePaths : new VectorPathReader();
        vectorPaths.BreakSequence();

        while (true)
        {
            bool moved;
            try
            {
                moved = scanner.MoveNext();
            }
            catch (Exception ex)
            {
                // Tokenizador travou no meio do stream: o que ja foi lido vale.
                _diagnostics.Add(new AnalysisDiagnostic(
                    DiagnosticSeverity.Warning,
                    AnalysisCodes.StreamNotDecodable,
                    "A leitura do content stream parou no meio; o restante dele foi ignorado.",
                    _pageIndex,
                    $"{streamId}: {ex.Message}"));
                return;
            }

            if (!moved)
            {
                return;
            }

            var token = scanner.CurrentToken;

            if (token is OperatorToken operatorToken)
            {
                var range = new OperatorRange(
                    operandStart >= 0 ? operandStart : scanner.CurrentTokenStart,
                    scanner.CurrentPosition);

                try
                {
                    if (operatorToken.Data == "Q" && _imageSites.Count > 0 &&
                        _imageSites[^1] is { IsInline: false, GraphicsStateDepth: > 0 } draw &&
                        draw.SourceStreamId == streamId && draw.MatrixRange.IsValid &&
                        OnlyWhitespace(bytes, draw.MatrixRange.End, draw.Range.Start) && OnlyWhitespace(bytes, draw.Range.End, range.Start))
                        draw.IsolatedDrawMatrix = true;
                    if (_formPath.Count > 0) _formPath[^1].RecordOperator(operatorToken.Data, range);
                    if (operatorToken.Data is "W" or "W*")
                        state.HasExplicitClip |= !vectorPaths.CoversPage(_mediaBox);
                    int previousPaths = _vectorSites.Count;
                    vectorPaths.Read(operatorToken.Data, operands, range, state.Ctm, state.HasExplicitClip, streamId, _formPath, _vectorSites);
                    if (_inspectInks && _vectorSites.Count > previousPaths)
                        _vectorSites[^1] = _vectorSites[^1] with
                        {
                            FillInk = InkOperators(state.FillColorSpaceOperator, state.FillColorOperator),
                            StrokeInk = InkOperators(state.StrokeColorSpaceOperator, state.StrokeColorOperator)
                        };
                    Dispatch(operatorToken.Data, operands, range, bytes, state, resources, streamId, depth);
                }
                catch (Exception ex)
                {
                    // Um operador estranho nunca derruba a pagina: isola e segue.
                    _diagnostics.Add(new AnalysisDiagnostic(
                        DiagnosticSeverity.Warning,
                        AnalysisCodes.ObjectFailed,
                        $"O operador '{operatorToken.Data}' falhou e foi ignorado.",
                        _pageIndex,
                        $"{streamId}@{range}: {ex.Message}"));
                }

                operands.Clear();
                operandStart = -1;
                continue;
            }

            if (token is InlineImageDataToken)
            {
                // Os dados binarios da imagem inline ja foram consumidos pelo
                // scanner (BI/ID/EI). Limpar os operandos evita que o
                // dicionario da imagem contamine o proximo operador.
                //
                // O site da inline fecha AQUI: scanner.CurrentPosition e o fim
                // do EI. Medido em hard-08 — o EI NAO sai como OperatorToken, o
                // scanner o consome dentro deste token. Registrar so o BI
                // deixaria o range curto e apagar a imagem produziria um BI
                // pendurado (erro de sintaxe).
                if (_pendingInlineImageStart >= 0)
                {
                    if (_formPath.Count > 0)
                        _formPath[^1].SilentOperators[new OperatorRange(_pendingInlineImageStart, scanner.CurrentPosition)] = "";
                    _imageSites.Add(new ImageOperatorSite(null, streamId, IsInline: true)
                    {
                        Range = new OperatorRange(_pendingInlineImageStart, scanner.CurrentPosition),
                        MatrixRange = _lastCmRange,
                        DrawMatrix = _lastCmMatrix,
                        FormPath = _formPath.ToArray(),
                        Ctm = state.Ctm,
                        GraphicsStateDepth = state.Depth,
                        InsideFormXObject = depth > 0,
                    });
                    _pendingInlineImageStart = -1;
                    _lastCmRange = OperatorRange.Empty;
                    _lastCmMatrix = ModelMatrix.Identity;
                }

                operands.Clear();
                operandStart = -1;
                continue;
            }

            if (operandStart < 0)
            {
                operandStart = scanner.CurrentTokenStart;
            }

            operands.Add(token);
        }
    }

    private void Dispatch(
        string op,
        List<IToken> operands,
        OperatorRange range,
        byte[] streamBytes,
        GraphicsState state,
        PageResources resources,
        string streamId,
        int depth)
    {
        switch (op)
        {
            case "q":
                state.PushGraphicsState();
                // Escopo novo: o cm de dentro nao vale mais para fora daqui.
                _lastCmRange = OperatorRange.Empty;
                _lastCmMatrix = ModelMatrix.Identity;
                break;

            case "Q":
                state.PopGraphicsState();
                break;

            case "cm":
                // Guardado com o range: e este cm que a S14b reescreve para
                // mover/redimensionar a imagem que ele posiciona.
                _lastCmRange = range;
                _lastCmMatrix = MatrixAt(operands, 0);
                state.Ctm = _lastCmMatrix.Multiply(state.Ctm);
                break;

            case "gs":
                // ExtGState: alpha, soft mask, blend. Nao muda o modelo de
                // objetos desta sessao (a S09 pode querer o alpha para desenhar
                // o overlay; ai o ExtGState entra na lista de recursos).
                break;

            // Cor de preenchimento. Sao operadores de estado grafico (ISO 32000-1
            // §8.6), portanto entram na pilha de q/Q. Guardamos o texto do
            // operador porque o PdfPig nao expoe o original — so o valor ja
            // interpretado, e e a interpretacao que pode falhar (armadilha nº 10).
            case "cs":
                state.FillColorSpaceOperator = RawOperatorText(streamBytes, range);
                state.FillColorOperator = null; // Selecting a space also selects its initial color.
                break;

            case "g":
            case "rg":
            case "k":
                state.FillColorSpaceOperator = null;
                state.FillColorOperator = RawOperatorText(streamBytes, range);
                break;
            case "sc":
            case "scn":
                state.FillColorOperator = RawOperatorText(streamBytes, range);
                break;

            case "G" or "RG" or "K" when _inspectInks:
                state.StrokeColorSpaceOperator = null;
                state.StrokeColorOperator = RawOperatorText(streamBytes, range);
                break;
            case "CS" when _inspectInks:
                state.StrokeColorSpaceOperator = RawOperatorText(streamBytes, range);
                state.StrokeColorOperator = null;
                break;
            case "SC" or "SCN" when _inspectInks:
                state.StrokeColorOperator = RawOperatorText(streamBytes, range);
                break;

            case "BT":
                state.PreviousShow = null;
                state.TextMatrix = ModelMatrix.Identity;
                state.TextLineMatrix = ModelMatrix.Identity;
                break;

            case "ET":
                state.PreviousShow = null;
                break;

            case "Tf":
                state.FontName = PdfTokenNavigator.NameAt(operands, 0) ?? state.FontName;
                state.FontSize = PdfTokenNavigator.NumberAt(operands, 1, state.FontSize);
                break;

            case "TL":
                state.Leading = PdfTokenNavigator.NumberAt(operands, 0, state.Leading);
                break;

            case "Tc":
                state.CharSpacing = PdfTokenNavigator.NumberAt(operands, 0, 0);
                break;

            case "Tw":
                state.WordSpacing = PdfTokenNavigator.NumberAt(operands, 0, 0);
                break;

            case "Tz":
                state.HorizScale = PdfTokenNavigator.NumberAt(operands, 0, 100);
                break;

            case "Ts":
                state.Rise = PdfTokenNavigator.NumberAt(operands, 0, 0);
                break;

            case "Tr":
                state.RenderMode = (int)Math.Round(PdfTokenNavigator.NumberAt(operands, 0, 0));
                break;

            case "Td":
                MoveToNextLine(
                    PdfTokenNavigator.NumberAt(operands, 0, 0),
                    PdfTokenNavigator.NumberAt(operands, 1, 0),
                    state);
                break;

            case "TD":
                // TD faz o mesmo que Td e ainda define TL = -ty.
                state.Leading = -PdfTokenNavigator.NumberAt(operands, 1, 0);
                MoveToNextLine(
                    PdfTokenNavigator.NumberAt(operands, 0, 0),
                    PdfTokenNavigator.NumberAt(operands, 1, 0),
                    state);
                break;

            case "Tm":
                state.PreviousShow = null;
                state.TextMatrix = MatrixAt(operands, 0);
                state.TextLineMatrix = state.TextMatrix;
                break;

            case "T*":
                NextTextLine(state);
                break;

            case "Tj":
                Emit("Tj", PdfTokenNavigator.BytesOf(At(operands, 0)), range, state, resources, streamId);
                break;

            case "TJ":
                var array = At(operands, 0);
                Emit("TJ", BytesOfArray(array), range, state, resources, streamId, SpacingOf(array));
                break;

            case "'":
                NextTextLine(state);
                Emit("'", PdfTokenNavigator.BytesOf(At(operands, 0)), range, state, resources, streamId);
                break;

            case "\"":
                // aw ac string "
                state.WordSpacing = PdfTokenNavigator.NumberAt(operands, 0, state.WordSpacing);
                state.CharSpacing = PdfTokenNavigator.NumberAt(operands, 1, state.CharSpacing);
                NextTextLine(state);
                Emit("\"", PdfTokenNavigator.BytesOf(At(operands, 2)), range, state, resources, streamId);
                break;

            case "Do":
            {
                // O cm pertence ao Do que vem logo depois dele: consumido uma
                // vez, nao pode ser reivindicado por uma segunda imagem (num
                // "q cm Do Do Q" as duas usariam a mesma matriz, e mover uma
                // moveria as duas).
                var cmRange = _lastCmRange;
                var cmMatrix = _lastCmMatrix;
                _lastCmRange = OperatorRange.Empty;
                _lastCmMatrix = ModelMatrix.Identity;
                InvokeXObject(
                    PdfTokenNavigator.NameAt(operands, 0),
                    state,
                    resources,
                    streamId,
                    depth,
                    range,
                    cmRange,
                    cmMatrix);
                break;
            }

            case "BI":
                // O dicionario da imagem inline vem em tokens soltos logo depois
                // de BI; os dados vem como InlineImageDataToken. O site so e
                // fechado quando os dados chegam — so ali se sabe onde o bloco
                // termina (ver ImageOperatorSite.Range).
                _pendingInlineImageStart = range.Start;
                operands.Clear();
                break;

            default:
                // Caminhos, clipping, marcadores de conteudo: o PdfPig ja
                // entrega tudo isso em Page.Paths. Nao ha o que fazer aqui, e
                // ignorar e melhor que duplicar.
                break;
        }
    }

    private void Emit(
        string op,
        byte[] operandBytes,
        OperatorRange range,
        GraphicsState state,
        PageResources resources,
        string streamId, IReadOnlyList<TextSpacingAdjustment>? spacing = null)
    {
        _ordinal++;

        if (state.PreviousShow is { } previous) previous.NextShowUsesAdvance = true;

        // Matriz de renderizacao de texto (ISO 32000-1 §9.4.4):
        // [Tfs*Th 0 0 Tfs 0 Ts] x Tm x CTM.
        var size = ModelMatrix.FromValues(
            state.FontSize * state.HorizScale / 100.0,
            0,
            0,
            state.FontSize,
            0,
            state.Rise);

        _sites.Add(new TextOperatorSite
        {
            Ordinal = _ordinal,
            FormPath = _formPath.ToArray(),
            SourceStreamId = streamId,
            Operator = op,
            Range = range,
            Resources = resources,
            FollowsTextAdvance = state.PreviousShow is not null,
            HasExplicitClip = state.HasExplicitClip,
            ResourceName = state.FontName,
            FontSize = state.FontSize,
            HorizScale = state.HorizScale,
            LetterSpacing = state.CharSpacing,
            WordSpacing = state.WordSpacing,
            LineSpacing = state.Leading,
            Rise = state.Rise,
            RenderMode = state.RenderMode,
            TransformMatrix = size.Multiply(state.TextMatrix).Multiply(state.Ctm),
            OperandBytes = operandBytes,
            SpacingAdjustments = spacing ?? [],
            FillColorOperator = state.FillColorOperator,
            FillColorSpaceOperator = state.FillColorSpaceOperator,
        });
        state.PreviousShow = _sites[^1];
        if (state.RenderMode >= 4) state.HasExplicitClip = true;
    }

    private static bool OnlyWhitespace(byte[] bytes, long from, long to)
    {
        if (from < 0 || to < from || to > bytes.Length) return false;
        foreach (var b in bytes.AsSpan((int)from, (int)(to - from)))
            if (b is not (0 or 9 or 10 or 12 or 13 or 32)) return false;
        return true;
    }

    private void InvokeXObject(
        string? name,
        GraphicsState state,
        PageResources resources,
        string streamId,
        int depth,
        OperatorRange doRange,
        OperatorRange cmRange,
        ModelMatrix cmMatrix)
    {
        if (name is null)
        {
            return;
        }

        var info = resources.FindXObject(name);
        if (info is null)
        {
            return;
        }

        // Imagem: caixa, dimensoes e filtro ja vem do PdfPig em
        // Page.GetImages() — inclusive as inline. Aqui registramos o nome do
        // recurso (para correlacionar depois) e, para a S14b, ONDE ela e
        // desenhada: o range do Do, o cm que a posiciona, a CTM em vigor, a
        // profundidade de q/Q e o numero do objeto do XObject.
        if (!info.IsForm)
        {
            if (info.IsImage)
            {
                _imageSites.Add(new ImageOperatorSite(name, streamId, IsInline: false)
                {
                    Range = doRange,
                    MatrixRange = cmRange,
                    DrawMatrix = cmMatrix,
                    FormPath = _formPath.ToArray(),
                    Ctm = state.Ctm,
                    GraphicsStateDepth = state.Depth,
                    XObjectObjectNumber = info.ObjectNumber,
                    InsideFormXObject = depth > 0,
                });
            }

            return;
        }

        if (depth >= MaxFormDepth)
        {
            _diagnostics.Add(new AnalysisDiagnostic(
                DiagnosticSeverity.Warning,
                AnalysisCodes.FormRecursionStopped,
                $"Form XObject /{name} nao foi percorrido: profundidade maxima ({MaxFormDepth}) atingida.",
                _pageIndex,
                streamId));
            return;
        }

        if (info.ObjectNumber <= 0)
        {
            _diagnostics.Add(new AnalysisDiagnostic(
                DiagnosticSeverity.Warning,
                AnalysisCodes.FormRecursionStopped,
                $"Form XObject /{name} e um objeto direto; nao foi possivel entrar no stream dele.",
                _pageIndex,
                streamId));
            return;
        }

        var cycleKey = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{info.ObjectNumber} {info.Generation}");

        if (!_formStack.Add(cycleKey))
        {
            _diagnostics.Add(new AnalysisDiagnostic(
                DiagnosticSeverity.Warning,
                AnalysisCodes.FormRecursionStopped,
                $"Form XObject /{name} referencia a si mesmo; a recursao foi interrompida.",
                _pageIndex,
                streamId));
            return;
        }

        var invocation = new FormInvocation(checked((int)info.ObjectNumber), doRange, state.Ctm);
        _formPath.Add(invocation);
        _formInvocations.Add(invocation);
        try
        {
            var formStream = PdfTokenNavigator.ResolveById(_document, info.ObjectNumber, info.Generation)
                as StreamToken;

            if (formStream is null)
            {
                return;
            }

            var formDictionary = formStream.StreamDictionary;
            invocation.HasStructureParent = PdfTokenNavigator.Get(formDictionary, "StructParent") is not null ||
                PdfTokenNavigator.Get(formDictionary, "StructParents") is not null;
            var childResources = ResolveFormResources(formDictionary, resources);
            var formMatrix = MatrixAtArray(PdfTokenNavigator.Resolve(_document, PdfTokenNavigator.Get(formDictionary, "Matrix")));

            // Um Form XObject e desenhado dentro de um q/Q implicito: as
            // mudancas de CTM dele nao voltam para a pagina.
            var childState = state.Clone();
            childState.Ctm = formMatrix.Multiply(state.Ctm);
            invocation.FormToPage = childState.Ctm;
            var box = PdfTokenNavigator.GetArray(_document, formDictionary, "BBox");
            if (box.Count == 4 && box.All(x => x is NumericToken))
                invocation.LocalBounds = ModelBounds.FromEdges(PdfTokenNavigator.NumberAt(box, 0),
                    PdfTokenNavigator.NumberAt(box, 1), PdfTokenNavigator.NumberAt(box, 2), PdfTokenNavigator.NumberAt(box, 3));

            WalkStream(formStream, childResources, childState, $"{streamId}/{name}", depth + 1);
        }
        finally
        {
            _formPath.RemoveAt(_formPath.Count - 1);
            _formStack.Remove(cycleKey);
        }
    }

    /// <summary>
    /// Um Form XObject pode trazer <c>/Resources</c> proprio; quando nao traz,
    /// herda o do contexto que o invocou (ISO 32000-1 Tabela 95). Em
    /// <c>hard-01</c> o XObject usa <c>/FX</c>, que so existe nos recursos dele.
    /// </summary>
    private PageResources ResolveFormResources(DictionaryToken formDictionary, PageResources parent)
    {
        var own = PdfTokenNavigator.GetDictionary(_document, formDictionary, "Resources");
        return own is null
            ? parent
            : PdfResourceResolver.Build(_document, own, _diagnostics, _pageIndex);
    }

    private static IToken? At(IReadOnlyList<IToken> operands, int position) =>
        position >= 0 && position < operands.Count ? operands[position] : null;

    /// <summary>
    /// Texto <b>exato</b> de um operador (operandos + nome), cortado do stream
    /// decodificado.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Nao reconstruimos o operador a partir dos tokens: o <c>NumericToken</c> do
    /// PdfPig normaliza a grafia (<c>0.20</c> vira <c>0.2</c>, medido), e o texto
    /// mostrado no painel deixaria de ser a evidencia do arquivo. Como o
    /// <see cref="OperatorRange"/> ja cobre operandos + operador, cortar os bytes
    /// da o original sem nenhuma perda.
    /// </para>
    /// <para>
    /// Latin-1 (<see cref="Encoding.Latin1"/>) mapeia 1 byte -&gt; 1 char para
    /// 0x00..0xFF, entao o corte nunca falha nem perde bytes; nomes e numeros de
    /// PDF sao ASCII de qualquer forma.
    /// </para>
    /// <para>
    /// O <c>Trim</c> existe porque <c>scanner.CurrentPosition</c> avanca sobre o
    /// separador depois do operador: o corte cru vem com o <c>\n</c> junto
    /// (medido). O contrato de <see cref="OperatorRange"/> ja tolera isso — o
    /// teste da S07 compara com <c>TrimEnd()</c> — mas o texto mostrado no painel
    /// nao deve carregar quebra de linha.
    /// </para>
    /// </remarks>
    private static string? RawOperatorText(byte[] streamBytes, OperatorRange range)
    {
        if (!range.IsValid || range.End > streamBytes.Length)
        {
            return null;
        }

        var start = (int)range.Start;
        var length = (int)range.Length;
        if (length <= 0)
        {
            return null;
        }

        var text = Encoding.Latin1.GetString(streamBytes, start, length).Trim();
        return text.Length == 0 ? null : text;
    }

    private static byte[] BytesOfArray(IToken? token)
    {
        if (token is not ArrayToken array)
        {
            return [];
        }

        var total = 0;
        foreach (var item in array.Data)
        {
            total += PdfTokenNavigator.BytesOf(item).Length;
        }

        if (total == 0)
        {
            return [];
        }

        var bytes = new byte[total];
        var offset = 0;
        foreach (var item in array.Data)
        {
            var part = PdfTokenNavigator.BytesOf(item);
            part.CopyTo(bytes, offset);
            offset += part.Length;
        }

        return bytes;
    }

    private static List<TextSpacingAdjustment> SpacingOf(IToken? token)
    {
        var adjustments = new List<TextSpacingAdjustment>();
        var offset = 0;
        if (token is ArrayToken array)
            foreach (var item in array.Data)
                if (item is NumericToken number)
                {
                    if (number.Data != 0) adjustments.Add(new(offset, number.Data));
                }
                else offset += PdfTokenNavigator.BytesOf(item).Length;
        return adjustments;
    }

    private static ModelMatrix MatrixAt(IReadOnlyList<IToken> operands, int position)
    {
        if (operands.Count < position + 6)
        {
            return ModelMatrix.Identity;
        }

        return ModelMatrix.FromValues(
            PdfTokenNavigator.NumberAt(operands, position),
            PdfTokenNavigator.NumberAt(operands, position + 1),
            PdfTokenNavigator.NumberAt(operands, position + 2),
            PdfTokenNavigator.NumberAt(operands, position + 3),
            PdfTokenNavigator.NumberAt(operands, position + 4),
            PdfTokenNavigator.NumberAt(operands, position + 5));
    }

    private static ModelMatrix MatrixAtArray(IToken? token) =>
        token is ArrayToken array && array.Data.Count >= 6
            ? ModelMatrix.FromValues(
                PdfTokenNavigator.NumberAt(array.Data, 0),
                PdfTokenNavigator.NumberAt(array.Data, 1),
                PdfTokenNavigator.NumberAt(array.Data, 2),
                PdfTokenNavigator.NumberAt(array.Data, 3),
                PdfTokenNavigator.NumberAt(array.Data, 4),
                PdfTokenNavigator.NumberAt(array.Data, 5))
            : ModelMatrix.Identity;

    private static void MoveToNextLine(double tx, double ty, GraphicsState state)
    {
        state.PreviousShow = null;
        state.TextLineMatrix = ModelMatrix.Translation(tx, ty).Multiply(state.TextLineMatrix);
        state.TextMatrix = state.TextLineMatrix;
    }

    private static void NextTextLine(GraphicsState state)
    {
        state.PreviousShow = null;
        state.TextLineMatrix = ModelMatrix.Translation(0, -state.Leading).Multiply(state.TextLineMatrix);
        state.TextMatrix = state.TextLineMatrix;
    }

    /// <summary>
    /// Estado corrente da caminhada.
    /// </summary>
    /// <remarks>
    /// <c>q</c>/<c>Q</c> salvam e restauram o <b>estado grafico</b> — a CTM
    /// <b>e</b> a cor/espaco de cor de preenchimento (ISO 32000-1 Tabela 52).
    /// O estado de <i>texto</i> (<c>Tc</c>, <c>Tw</c>, <c>Tz</c>, <c>Ts</c>,
    /// <c>TL</c>, <c>Tf</c>, <c>Tr</c>, <c>Tm</c>) e que <b>nao</b> e salvo por
    /// <c>q</c>/<c>Q</c> (§9.3).
    /// </remarks>
    private static string? InkOperators(string? space, string? ink) =>
        space == null ? ink : ink == null ? space : space + " " + ink;

    private sealed class GraphicsState
    {
        private readonly Stack<SavedState> _saved = new();

        public ModelMatrix Ctm { get; set; } = ModelMatrix.Identity;

        public ModelMatrix TextMatrix { get; set; } = ModelMatrix.Identity;
        public TextOperatorSite? PreviousShow { get; set; }

        public ModelMatrix TextLineMatrix { get; set; } = ModelMatrix.Identity;

        public string? FontName { get; set; }

        public double FontSize { get; set; }

        public double Leading { get; set; }

        public double CharSpacing { get; set; }

        public double WordSpacing { get; set; }

        public double HorizScale { get; set; } = 100;

        public double Rise { get; set; }

        public int RenderMode { get; set; }
        public bool HasExplicitClip { get; set; }

        /// <summary>Operador de cor de preenchimento em vigor (ex.: <c>0.2 0.5 0.8 sc</c>).</summary>
        public string? FillColorOperator { get; set; }

        /// <summary>Operador <c>cs</c> em vigor (ex.: <c>/Pattern cs</c>).</summary>
        public string? FillColorSpaceOperator { get; set; }
        public string? StrokeColorOperator { get; set; }
        public string? StrokeColorSpaceOperator { get; set; }

        /// <summary>
        /// Profundidade atual da pilha de <c>q</c>/<c>Q</c>.
        /// </summary>
        /// <remarks>
        /// A S14b usa isto para saber se o <c>cm</c> de uma imagem esta
        /// <b>dentro</b> de um <c>q</c> (escopado, seguro de reescrever) ou
        /// solto na pagina (vaza para o que vem depois). Ver armadilha nº 9.
        /// </remarks>
        public int Depth => _saved.Count;

        public void PushGraphicsState() =>
            _saved.Push(new SavedState(Ctm, FillColorOperator, FillColorSpaceOperator, FontName, FontSize,
                Leading, CharSpacing, WordSpacing, HorizScale, Rise, RenderMode, HasExplicitClip, StrokeColorOperator, StrokeColorSpaceOperator));

        public void PopGraphicsState()
        {
            if (_saved.Count > 0)
            {
                var saved = _saved.Pop();
                Ctm = saved.Ctm;
                FillColorOperator = saved.FillColorOperator;
                FillColorSpaceOperator = saved.FillColorSpaceOperator;
                StrokeColorOperator = saved.StrokeColorOperator;
                StrokeColorSpaceOperator = saved.StrokeColorSpaceOperator;
                FontName = saved.FontName;
                FontSize = saved.FontSize;
                Leading = saved.Leading;
                CharSpacing = saved.CharSpacing;
                WordSpacing = saved.WordSpacing;
                HorizScale = saved.HorizScale;
                Rise = saved.Rise;
                RenderMode = saved.RenderMode;
                HasExplicitClip = saved.HasExplicitClip;
            }
        }

        public GraphicsState Clone() => new()
        {
            Ctm = Ctm,
            TextMatrix = TextMatrix,
            TextLineMatrix = TextLineMatrix,
            FontName = FontName,
            FontSize = FontSize,
            Leading = Leading,
            CharSpacing = CharSpacing,
            WordSpacing = WordSpacing,
            HorizScale = HorizScale,
            Rise = Rise,
            RenderMode = RenderMode,
            HasExplicitClip = HasExplicitClip,
            FillColorOperator = FillColorOperator,
            FillColorSpaceOperator = FillColorSpaceOperator,
            StrokeColorOperator = StrokeColorOperator,
            StrokeColorSpaceOperator = StrokeColorSpaceOperator,
        };

        /// <summary>
        /// O que <c>q</c>/<c>Q</c> salva: a parte do estado grafico que esta
        /// caminhada acompanha, inclusive os parâmetros de texto. Tm e a matriz
        /// de início de linha pertencem ao objeto de texto e continuam independentes.
        /// </summary>
        private readonly record struct SavedState(
            ModelMatrix Ctm,
            string? FillColorOperator,
            string? FillColorSpaceOperator, string? FontName, double FontSize, double Leading,
            double CharSpacing, double WordSpacing, double HorizScale, double Rise, int RenderMode, bool HasExplicitClip,
            string? StrokeColorOperator, string? StrokeColorSpaceOperator);
    }
}
