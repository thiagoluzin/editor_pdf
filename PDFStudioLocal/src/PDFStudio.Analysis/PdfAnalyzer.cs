using PDFStudio.Core.Pdf;
using System.Diagnostics;
using System.Text;
using PDFStudio.DocumentModel;
using Serilog;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Exceptions;
using UglyToad.PdfPig.Graphics.Colors;

namespace PDFStudio.Analysis;

/// <summary>
/// Implementacao do <see cref="IPdfAnalyzer"/> sobre o PdfPig.
/// </summary>
/// <remarks>
/// <para>
/// <b>Fluxo:</b> abre o documento, resolve os recursos de cada pagina (com
/// heranca), varre os content streams atras dos operadores de texto
/// (<see cref="ContentStreamWalker"/>) e junta esse estado com o que o PdfPig
/// ja resolveu — texto, caixa, cor e paths — montando o
/// <see cref="PdfDocumentModel"/>.
/// </para>
/// <para>
/// <b>Regra de robustez (item 5 da S07):</b> nenhum objeto estranho pode
/// derrubar a analise. Todo ponto de falha isola, registra
/// <see cref="AnalysisDiagnostic"/>, marca <c>Confidence = 0</c> com motivo e
/// segue. O caso extremo conhecido e o PDF com senha
/// (<c>sample-04-protegido.pdf</c>), em que o proprio PdfPig lanca
/// <see cref="PdfDocumentEncryptedException"/> na abertura: o analyzer devolve
/// um modelo vazio com <see cref="PdfDocumentModel.IsEncrypted"/> ligado.
/// </para>
/// <para>
/// <b>Sem UI, sem edicao e sem classificacao de pagina</b> — os tres "nao fazer"
/// da sessao.
/// </para>
/// </remarks>
public sealed class PdfAnalyzer : IPdfAnalyzer
{
    /// <summary>Diferenca tolerada ao comparar tamanhos de fonte (pontos).</summary>
    private const double FontSizeTolerance = 0.05;

    /// <summary>
    /// Regra de editabilidade — a <b>mesma</b> instancia que a S09 mostra no
    /// inspetor e que a S11 vai consultar antes de editar.
    /// </summary>
    private static readonly IEditCapabilityEvaluator EditCapabilityEvaluator =
        NativeEditCapabilityEvaluator.Instance;

    public static IReadOnlyList<ImageObject> ReadPageImages(string path, int pageIndex)
    {
        using var reader = new PdfFileReader(path);
        return AnalyzePage(reader.Document, pageIndex, [], false, []).ImageObjects.ToArray();
    }

    /// <summary>Lê as caixas e a rotação da página na revisão materializada.</summary>
    public static PageModel ReadPageGeometry(string path, int pageIndex)
    {
        using var reader = new PdfFileReader(path);
        var frame = PdfPageDisplayFrame.Read(reader.Document, reader.Document.GetPage(pageIndex + 1));
        var (width, height) = DisplayedSize(frame.Crop, frame.Rotation);
        return new PageModel { PageIndex = pageIndex, MediaBox = frame.Media, CropBox = frame.Crop,
            Rotation = frame.Rotation, WidthPt = width, HeightPt = height };
    }

    /// <summary>Lê as páginas solicitadas (numeração do leitor) sem analisar o restante do documento.</summary>
    public static IEnumerable<PageModel> ReadSelectedPages(string path, IReadOnlyList<int> pageNumbers, CancellationToken token) =>
        ReadSelectedPages(path, pageNumbers, token, includePrintOutlines: false);

    public static IEnumerable<PageModel> ReadSelectedPages(string path, IReadOnlyList<int> pageNumbers, CancellationToken token,
        bool includePrintOutlines)
    {
        using var reader = new PdfFileReader(path);
        bool hasAcroForm = DocumentHasAcroForm(reader.Document);
        foreach (int number in pageNumbers)
        {
            token.ThrowIfCancellationRequested();
            if (number < 1 || number > reader.Document.NumberOfPages) throw new ArgumentOutOfRangeException(nameof(pageNumbers));
            var page = AnalyzePage(reader.Document, number - 1, [], hasAcroForm, [], includePrintOutlines);
            if (page.AnalysisFailed || page.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                throw new InvalidDataException($"Análise incompleta na página {number} de {Path.GetFileName(path)}.");
            yield return page;
        }
    }

    /// <inheritdoc />
    public PdfDocumentModel Analyze(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var stopwatch = Stopwatch.StartNew();
        var diagnostics = new List<AnalysisDiagnostic>();

        PdfFileReader reader;
        try
        {
            reader = new PdfFileReader(filePath);
        }
        catch (PdfDocumentEncryptedException ex)
        {
            // Nao e falha: e um documento que exige senha. A leitura com senha
            // e escopo da S25 — aqui so nao pode derrubar nem mentir.
            Log.Information("Documento criptografado: {Arquivo}", filePath);
            diagnostics.Add(new AnalysisDiagnostic(
                DiagnosticSeverity.Warning,
                AnalysisCodes.EncryptedDocument,
                "O PDF esta protegido por senha; abra com a senha para analisar o conteudo.",
                Context: ex.Message));

            return new PdfDocumentModel
            {
                FilePath = filePath,
                IsEncrypted = true,
                Diagnostics = diagnostics,
                ElapsedMilliseconds = stopwatch.Elapsed.TotalMilliseconds,
            };
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Nao foi possivel abrir {Arquivo} para analise.", filePath);
            diagnostics.Add(new AnalysisDiagnostic(
                DiagnosticSeverity.Error,
                AnalysisCodes.DocumentOpenFailed,
                "Nao foi possivel abrir o arquivo como PDF.",
                Context: ex.Message));

            return new PdfDocumentModel
            {
                FilePath = filePath,
                Diagnostics = diagnostics,
                ElapsedMilliseconds = stopwatch.Elapsed.TotalMilliseconds,
            };
        }

        try
        {
            var document = reader.Document;
            var pages = new List<PageModel>(document.NumberOfPages);
            var formCalls = new List<FormInvocation>();

            // Uma vez por documento: /AcroForm e propriedade do Catalog, nao da
            // pagina, e resolver o formulario inteiro por pagina seria O(n^2).
            var hasAcroForm = DocumentHasAcroForm(document);

            for (var pageIndex = 0; pageIndex < document.NumberOfPages; pageIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                pages.Add(AnalyzePage(document, pageIndex, diagnostics, hasAcroForm, formCalls));
            }

            if (pages.All(p => !p.AnalysisFailed && !p.Diagnostics.Any(d =>
                d.Code is AnalysisCodes.StreamNotDecodable or AnalysisCodes.FormRecursionStopped or AnalysisCodes.ObjectFailed)))
                foreach (var group in formCalls.Where(f => f.HasStructureParent).GroupBy(f => f.ObjectNumber))
                    if (group.Count() == 1) group.First().IsOnlyInvocation = true;

            var model = new PdfDocumentModel
            {
                FilePath = filePath,
                PageCount = document.NumberOfPages,
                Pages = pages,
                PdfVersion = document.Version,
                Diagnostics = diagnostics,
                ElapsedMilliseconds = stopwatch.Elapsed.TotalMilliseconds,
            };

            Log.Information(
                "Analise concluida: {Arquivo} — {Paginas} pagina(s), {Textos} bloco(s) de texto, " +
                "{Imagens} imagem(ns), {Paths} path(s) em {Tempo:0} ms.",
                Path.GetFileName(filePath),
                model.PageCount,
                model.Pages.Sum(p => p.TextObjects.Count),
                model.Pages.Sum(p => p.ImageObjects.Count),
                model.Pages.Sum(p => p.VectorPaths.Count),
                model.ElapsedMilliseconds);

            return model;
        }
        finally
        {
            reader.Dispose();
        }
    }

    private static PageModel AnalyzePage(
        PdfDocument document,
        int pageIndex,
        List<AnalysisDiagnostic> documentDiagnostics,
        bool hasAcroForm, List<FormInvocation> formCalls, bool includePrintOutlines = false)
    {
        var diagnostics = new List<AnalysisDiagnostic>();

        try
        {
            var page = document.GetPage(pageIndex + 1);
            var pageDictionary = page.Dictionary;

            var resources = PdfResourceResolver.Resolve(document, pageDictionary, diagnostics, pageIndex);
            var frame = PdfPageDisplayFrame.Read(document, page);
            var walk = ContentStreamWalker.Walk(document, pageDictionary, resources, pageIndex, frame.Media, includePrintOutlines);
            formCalls.AddRange(walk.FormInvocations);
            diagnostics.AddRange(walk.Diagnostics);

            var rotation = frame.Rotation;
            var mediaBox = frame.Media;
            var cropBox = frame.Crop;
            var (displayedWidth, displayedHeight) = DisplayedSize(cropBox, rotation);

            // -1 = a contagem falhou. Nao pode virar "zero widget": zero e a
            // resposta de "nao e formulario", e o default otimista e proibido.
            var widgetCount = CountFormWidgets(page, diagnostics, pageIndex);

            return new PageModel
            {
                PageIndex = pageIndex,
                WidthPt = displayedWidth,
                HeightPt = displayedHeight,
                Rotation = rotation,
                MediaBox = mediaBox,
                CropBox = cropBox,
                ContentStreamIds = walk.PageContentStreamIds,
                ScannedTextStreams = walk.ScannedTextStreams,
                Resources = resources,
                TextObjects = BuildTextObjects(page, walk, pageIndex, diagnostics, frame),
                ImageObjects = BuildImageObjects(page, walk, pageIndex, diagnostics, ModelMatrix.DisplayToPage(cropBox, rotation), frame),
                ExistingComments = PdfCommentReader.Read(document, pageDictionary, pageIndex, cropBox, rotation),
                VectorPaths = BuildVectorPaths(page, pageIndex, walk.VectorOperators, ModelMatrix.DisplayToPage(cropBox, rotation), frame, includePrintOutlines),
                FormWidgetCount = Math.Max(widgetCount, 0),
                // Vem do parametro (calculado uma vez por documento), nao de uma
                // nova chamada aqui: TryGetForm resolve o formulario inteiro e
                // chamar isso por pagina seria O(n^2) na abertura.
                HasAcroForm = hasAcroForm,
                AnalysisFailed = widgetCount < 0,
                Diagnostics = diagnostics,
            };
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Falha ao analisar a pagina {Pagina} ({Arquivo}).", pageIndex + 1, document.NumberOfPages);

            // O diagnostico vai para as DUAS listas: a do documento (log/relatorio)
            // e a da propria pagina. A da pagina e o que permite a S08 saber que
            // uma pagina "vazia" na verdade falhou (armadilha nº 8) — antes desta
            // correcao a pagina falhada chegava indistinguivel de uma em branco.
            var failure = new AnalysisDiagnostic(
                DiagnosticSeverity.Error,
                AnalysisCodes.ObjectFailed,
                $"A pagina {pageIndex + 1} falhou na analise e foi devolvida sem objetos.",
                pageIndex,
                ex.Message);

            documentDiagnostics.Add(failure);
            diagnostics.Add(failure);

            return new PageModel
            {
                PageIndex = pageIndex,
                AnalysisFailed = true,
                Diagnostics = diagnostics,
            };
        }
    }

    /// <summary>
    /// Tamanho exibido da pagina: o do <see cref="ModelBounds"/> com
    /// <c>/Rotate</c> aplicado (90/270 trocam largura e altura).
    /// </summary>
    private static (double Width, double Height) DisplayedSize(ModelBounds cropBox, int rotation) =>
        rotation is 90 or 270
            ? (cropBox.Height, cropBox.Width)
            : (cropBox.Width, cropBox.Height);

    /// <summary>
    /// Conta as anotacoes <c>/Widget</c> da pagina — o que decide se ela e um
    /// formulario.
    /// </summary>
    /// <remarks>
    /// Falha aqui <b>nao</b> pode virar "zero widget" silenciosamente: zero e a
    /// resposta de "nao e formulario", e o default otimista e justamente o que a
    /// armadilha nº 8 proibe. Por isso a excecao vira diagnostico de erro na
    /// pagina, e a S08 devolve <see cref="PageKind.Unknown"/>.
    /// </remarks>
    private static int CountFormWidgets(Page page, List<AnalysisDiagnostic> diagnostics, int pageIndex)
    {
        try
        {
            var count = 0;
            foreach (var annotation in page.GetAnnotations())
            {
                if (annotation.Type == UglyToad.PdfPig.Annotations.AnnotationType.Widget)
                {
                    count++;
                }
            }

            return count;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Nao foi possivel ler as anotacoes da pagina {Pagina}.", pageIndex + 1);

            diagnostics.Add(new AnalysisDiagnostic(
                DiagnosticSeverity.Warning,
                AnalysisCodes.ObjectFailed,
                $"Nao foi possivel contar os campos de formulario da pagina {pageIndex + 1}.",
                pageIndex,
                ex.Message));

            return -1;
        }
    }

    /// <summary>O documento declara <c>/AcroForm</c>?</summary>
    /// <remarks>
    /// <para>
    /// Presenca do dicionario <b>nao</b> faz a pagina ser formulario: varias
    /// bibliotecas deixam <c>/AcroForm</c> com <c>/Fields</c> vazio. Quem decide
    /// se a pagina e FORM e a contagem de widgets.
    /// </para>
    /// <para>
    /// Calculado <b>uma vez por documento</b> (nao por pagina): <c>TryGetForm</c>
    /// resolve o formulario inteiro, e chamar isso 500 vezes na abertura seria
    /// pagar o mesmo custo 500 vezes.
    /// </para>
    /// </remarks>
    private static bool DocumentHasAcroForm(PdfDocument document)
    {
        try
        {
            return document.TryGetForm(out _);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Nao foi possivel verificar /AcroForm no documento.");
            return false;
        }
    }

    // -----------------------------------------------------------------------
    // Texto
    // -----------------------------------------------------------------------

    /// <summary>
    /// Junta cada operador de texto encontrado na varredura com as letras que o
    /// PdfPig extraiu para aquele mesmo operador.
    /// </summary>
    /// <remarks>
    /// A ligacao e por <see cref="TextOperatorSite.Ordinal"/> ==
    /// <c>Letter.TextSequence</c>. Os dois contam o mesmo evento (um operador de
    /// exibicao de texto) na mesma ordem de processamento, <b>inclusive dentro
    /// de Form XObjects</b> — medido em <c>hard-01</c>: o XObject e desenhado
    /// antes do <c>BT</c> da pagina, entao o texto dele ocupa as posicoes 1 e 2,
    /// e o texto da pagina a posicao 3.
    /// </remarks>
    private static List<TextObject> BuildTextObjects(
        Page page,
        ContentStreamWalkResult walk,
        int pageIndex,
        List<AnalysisDiagnostic> diagnostics, PdfPageDisplayFrame frame)
    {
        var lettersBySequence = new Dictionary<int, List<Letter>>();
        foreach (var letter in page.Letters)
        {
            if (!lettersBySequence.TryGetValue(letter.TextSequence, out var list))
            {
                list = [];
                lettersBySequence[letter.TextSequence] = list;
            }

            list.Add(letter);
        }

        var objects = new List<TextObject>(walk.TextOperators.Count);
        var usedSequences = new HashSet<int>();

        foreach (var site in walk.TextOperators)
        {
            var hasLetters = lettersBySequence.TryGetValue(site.Ordinal, out var letters);
            if (hasLetters)
            {
                usedSequences.Add(site.Ordinal);
            }

            if (!hasLetters && site.Operator == "TJ" && site.OperandBytes.Length == 0 && site.SpacingAdjustments.Count > 0)
                continue;
            var text = BuildTextObject(pageIndex, site, hasLetters ? letters : null, diagnostics, frame);
            if (site.FormPath.Count > 0)
                site.FormPath[^1].RecordText(site.Range, SilentTextShow(text));
            objects.Add(text);
        }

        // Letras que existem sem operador correspondente: sinal de que a ordem
        // de processamento divergiu. Melhor saber disso agora do que na S11.
        foreach (var sequence in lettersBySequence.Keys.Where(s => !usedSequences.Contains(s)).Order())
        {
            diagnostics.Add(new AnalysisDiagnostic(
                DiagnosticSeverity.Warning,
                AnalysisCodes.TextStateMismatch,
                $"As letras da sequencia {sequence} nao tem operador de texto correspondente na varredura.",
                pageIndex,
                $"{lettersBySequence[sequence].Count} letra(s)"));
        }

        return objects;
    }

    // Remove the glyph marks while retaining the cursor, word spacing and line changes
    // that later operators inherit. Clipping text must keep its original outlines.
    private static string? SilentTextShow(TextObject text)
    {
        if ((int)text.TextRenderMode >= 4) return null;
        string prefix = text.ShowOperator switch
        {
            "'" => "T*\n",
            "\"" => FormattableString.Invariant($"{text.WordSpacing:0.#########} Tw {text.LetterSpacing:0.#########} Tc T*\n"),
            _ => ""
        };
        if (!text.NextShowUsesAdvance) return prefix;
        if (text.WritingMode != WritingMode.Horizontal || text.RawFontSize <= 0 ||
            text.Font?.HorizontalWidths is not { } widths) return null;
        var bytes = text.SourceOperandBytes;
        bool composite = text.Font.Subtype == "Type0";
        if (composite && text.Font.Encoding != "Identity-H") return null;
        var adjustment = text.SpacingAdjustments.Sum(s => s.Amount);
        for (int i = 0; i < bytes.Length; i++)
        {
            int code = bytes[i];
            if (composite)
            {
                if (++i >= bytes.Length) return null;
                code = (code << 8) | bytes[i];
            }
            double? width = widths.TryGetValue(code, out var known) ? known : text.Font.DefaultHorizontalWidth;
            if (width is null) return null;
            adjustment -= width.Value + 1000 * (text.LetterSpacing +
                (!composite && code == 32 ? text.WordSpacing : 0)) / text.RawFontSize;
        }
        return prefix + FormattableString.Invariant($"[{adjustment:0.#########}] TJ\n");
    }

    private static TextObject BuildTextObject(
        int pageIndex,
        TextOperatorSite site,
        List<Letter>? letters,
        List<AnalysisDiagnostic> diagnostics, PdfPageDisplayFrame frame)
    {
        // A fonte vem dos recursos do escopo do operador: os da pagina, ou os
        // do proprio Form XObject quando o texto esta dentro de um
        // (armadilha nº 1 da S07).
        var font = site.Resources.FindFont(site.ResourceName);

        var rawText = letters is null ? string.Empty : string.Concat(letters.Select(l => l.Value));
        var recoveredText = DecodeEmbeddedCids(site.OperandBytes, font);
        if (recoveredText is not null) rawText = recoveredText;
        var (text, hadUndecodableCharacters) = Sanitize(rawText);

        var bounds = ModelBounds.Empty;
        var quad = ModelQuad.Empty;
        var fill = ModelColor.Black;
        var stroke = ModelColor.Black;
        var fillUnresolved = false;
        var fontSize = site.FontSize;

        if (letters is { Count: > 0 })
        {
            (bounds, quad) = MeasureText(letters);
            if (!bounds.IsEmpty && !frame.FromExtractor.IsIdentity)
            {
                var dx = frame.FromExtractor.E;
                var dy = frame.FromExtractor.F;
                quad = new(quad.P0.Offset(dx,dy), quad.P1.Offset(dx,dy), quad.P2.Offset(dx,dy), quad.P3.Offset(dx,dy));
                bounds = quad.Bounds;
            }

            fill = TryToModelColor(letters[0].FillColor, out fillUnresolved);
            stroke = ToModelColor(letters[0].StrokeColor);
            fontSize = letters[0].FontSize > 0 ? letters[0].FontSize : site.FontSize;

            if (fillUnresolved)
            {
                // Um aviso por objeto com cor nao resolvida: e o unico jeito de o
                // relatorio explicar por que o painel mostra "cor nao resolvida"
                // em vez de um hexadecimal.
                diagnostics.Add(new AnalysisDiagnostic(
                    DiagnosticSeverity.Warning,
                    AnalysisCodes.UnresolvedColor,
                    "A cor de preenchimento nao pode ser expressa em RGB; o painel mostra o operador original.",
                    pageIndex,
                    $"{DescribeFillColorOrigin(site)} ({DescribeFillColorValue(letters[0].FillColor)})"));
            }

            CheckStateAlignment(site, letters, pageIndex, diagnostics);
        }

        var (confidence, reasonCode, reasonText, capability) = Classify(
            site, font, text, hadUndecodableCharacters, letters is { Count: > 0 }, pageIndex, diagnostics, recoveredText is not null);

        return new TextObject
        {
            Id = $"p{pageIndex}/t{site.Ordinal}",
            PageIndex = pageIndex,
            BoundingBox = bounds,
            Quad = quad,
            OriginalBaselineStart = letters is { Count: > 0 } ? new ModelPoint(letters[0].StartBaseLine.X + frame.FromExtractor.E,
                letters[0].StartBaseLine.Y + frame.FromExtractor.F) : null,
            OriginalBaselineEnd = letters is { Count: > 0 } ? new ModelPoint(letters[^1].EndBaseLine.X + frame.FromExtractor.E,
                letters[^1].EndBaseLine.Y + frame.FromExtractor.F) : null,
            TransformMatrix = site.TransformMatrix,
            OriginalText = text,
            CurrentText = text,
            Font = font,
            FontSize = fontSize,
            // O Tf cru (unidades de texto) vem do site, nao das letras: o
            // PdfPig entrega o tamanho efetivo, e reemitir esse valor aplicaria
            // Tm e CTM uma segunda vez (S14).
            RawFontSize = site.FontSize,
            FontWeight = font?.Weight ?? 400,
            FontStyle = font is null ? FontStyle.Normal : font.IsItalic ? FontStyle.Italic : FontStyle.Normal,
            FillColor = fill,
            OriginalColorSpace = site.FillColorSpaceOperator is { } selection && selection.EndsWith("cs", StringComparison.Ordinal)
                ? selection[..^2].Trim().TrimStart('/')
                : letters?.FirstOrDefault()?.FillColor?.ColorSpace.ToString(),
            StrokeColor = stroke,
            FillColorUnresolved = fillUnresolved,
            FillColorOperator = DescribeFillColorOrigin(site),
            LetterSpacing = site.LetterSpacing,
            WordSpacing = site.WordSpacing,
            LineSpacing = site.LineSpacing,
            TextLineUnitScale = site.FontSize == 0 ? 1 :
                double.Hypot(site.TransformMatrix.C, site.TransformMatrix.D) / Math.Abs(site.FontSize),
            TextAlignment = TextAlignment.Unknown,
            FormPath = site.FormPath,
            SourceStreamId = site.SourceStreamId,
            OperatorRange = site.Range,
            ShowOperator = site.Operator,
            NextShowUsesAdvance = site.NextShowUsesAdvance,
            FollowsTextAdvance = site.FollowsTextAdvance,
            HasExplicitClip = site.HasExplicitClip,
            HasMoveOnlyGlyphGeometry = (reasonCode is AnalysisCodes.Type3Font or AnalysisCodes.CidWithoutToUnicode) &&
                letters is { Count: > 0 } && !bounds.IsEmpty && site.Range is { IsValid: true, Length: > 0 } &&
                site.OperandBytes.Length > 0 && letters.All(l => (int)l.RenderingMode == site.RenderMode),
            ResourceName = site.ResourceName,
            Encoding = font?.Encoding ?? string.Empty,
            TextRenderMode = (TextRenderMode)Math.Clamp(site.RenderMode, 0, 7),
            HorizScale = site.HorizScale,
            Rise = site.Rise,
            WritingMode = font?.WritingMode ?? WritingMode.Horizontal,
            Confidence = confidence,
            ConfidenceReason = reasonCode,
            EditCapabilityReason = reasonText,
            EditCapability = capability,
            SourceOperandBytes = site.OperandBytes,
            SpacingAdjustments = site.SpacingAdjustments,
            LetterCount = letters?.Count ?? 0,
        };
    }

    /// <summary>
    /// Mede um bloco de texto: a caixa (AABB) e o quadrilatero real, os dois no
    /// espaco exibido da pagina.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que nao usar <c>(Left, Bottom) -&gt; (Right, Top)</c>.</b> A
    /// <c>PdfRectangle</c> do PdfPig e um retangulo <b>orientado</b> (ponto de
    /// ancoragem + largura + altura + rotacao), e os acessores <c>Left</c>,
    /// <c>Right</c>, <c>Top</c> e <c>Bottom</c> devolvem <b>cantos</b>, nao
    /// minimos e maximos. Em texto rotacionado os dois nao formam o AABB. Medido
    /// em <c>hard-16</c> (30 graus), letra <c>D</c> de 20 pt: a dupla da
    /// <c>y</c> entre 406,74 e 413,25, mas o glifo ocupa de 400,81 a 419,18 — o
    /// texto em diagonal sairia <b>recortado</b>. Os quatro cantos
    /// (<c>TopLeft</c>, <c>TopRight</c>, <c>BottomRight</c>, <c>BottomLeft</c>)
    /// sao exatos.
    /// </para>
    /// <para>
    /// <b>Orientacao.</b> Os cantos sao projetados na base (u, v) da direcao de
    /// leitura — tirada da baseline, que e exata (S06/S07) — e o quadrilatero e o
    /// menor retangulo orientado que contem todos eles. Em 0/90/180/270 isso
    /// coincide com o AABB (medido: razao 1,000 no <c>hard-10</c>); em angulo
    /// quebrado, nao.
    /// </para>
    /// </remarks>
    private static (ModelBounds Bounds, ModelQuad Quad) MeasureText(List<Letter> letters)
    {
        var left = double.MaxValue;
        var right = double.MinValue;
        var bottom = double.MaxValue;
        var top = double.MinValue;

        var uMin = double.MaxValue;
        var uMax = double.MinValue;
        var vMin = double.MaxValue;
        var vMax = double.MinValue;

        var first = letters[0];
        var ux = first.EndBaseLine.X - first.StartBaseLine.X;
        var uy = first.EndBaseLine.Y - first.StartBaseLine.Y;
        var uLength = Math.Sqrt((ux * ux) + (uy * uy));

        // Baseline degenerada (letra de largura zero): sem direcao de leitura nao
        // ha como orientar. Cai para o AABB, que continua correto.
        var oriented = uLength > 1e-9;
        if (oriented)
        {
            ux /= uLength;
            uy /= uLength;
        }

        var vx = -uy;
        var vy = ux;

        foreach (var letter in letters)
        {
            var box = letter.BoundingBox;

            foreach (var corner in Corners(box))
            {
                left = Math.Min(left, corner.X);
                right = Math.Max(right, corner.X);
                bottom = Math.Min(bottom, corner.Y);
                top = Math.Max(top, corner.Y);

                if (!oriented)
                {
                    continue;
                }

                var u = (corner.X * ux) + (corner.Y * uy);
                var v = (corner.X * vx) + (corner.Y * vy);
                uMin = Math.Min(uMin, u);
                uMax = Math.Max(uMax, u);
                vMin = Math.Min(vMin, v);
                vMax = Math.Max(vMax, v);
            }
        }

        if (left > right || bottom > top)
        {
            return (ModelBounds.Empty, ModelQuad.Empty);
        }

        if (!oriented)
        {
            var plain = ModelBounds.FromEdges(left, bottom, right, top);
            return (plain, ModelQuad.FromBounds(plain));
        }

        // Volta do referencial (u, v) para o da pagina. Como (u, v) e uma base
        // ortonormal, a volta e exata — sem matriz inversa e sem erro acumulado.
        var quad = new ModelQuad(
            ToPage(uMin, vMin, ux, uy, vx, vy),
            ToPage(uMax, vMin, ux, uy, vx, vy),
            ToPage(uMax, vMax, ux, uy, vx, vy),
            ToPage(uMin, vMax, ux, uy, vx, vy));

        // A caixa sai do proprio quadrilatero: assim o invariante
        // Quad.Bounds == BoundingBox vale por construcao. Em texto alinhado aos
        // eixos o resultado e identico ao calculo antigo.
        return (quad.Bounds, quad);
    }

    private static string? DecodeEmbeddedCids(byte[] codes, FontInfo? font)
    {
        if (font?.RecoveredCidText is not { } mapping || codes.Length == 0 || codes.Length % 2 != 0) return null;
        var text = new StringBuilder(codes.Length / 2);
        for (var i = 0; i < codes.Length; i += 2)
        {
            var cid = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(codes.AsSpan(i, 2));
            if (!mapping.TryGetValue(cid, out var scalar)) return null;
            text.Append(new Rune(scalar));
        }
        return text.ToString();
    }

    private static ModelPoint ToPage(
        double u, double v, double ux, double uy, double vx, double vy) =>
        new((u * ux) + (v * vx), (u * uy) + (v * vy));

    private static IEnumerable<ModelPoint> Corners(PdfRectangle box)
    {
        yield return new ModelPoint(box.TopLeft.X, box.TopLeft.Y);
        yield return new ModelPoint(box.TopRight.X, box.TopRight.Y);
        yield return new ModelPoint(box.BottomRight.X, box.BottomRight.Y);
        yield return new ModelPoint(box.BottomLeft.X, box.BottomLeft.Y);
    }

    /// <summary>
    /// Confere se o estado de texto da varredura corresponde as letras do
    /// extrator. Se nao corresponder, a atribuicao por ordinal esta errada e o
    /// objeto <b>nao</b> pode ser tratado como confiavel.
    /// </summary>
    private static void CheckStateAlignment(
        TextOperatorSite site,
        List<Letter> letters,
        int pageIndex,
        List<AnalysisDiagnostic> diagnostics)
    {
        var first = letters[0];

        if ((int)first.RenderingMode != site.RenderMode)
        {
            diagnostics.Add(new AnalysisDiagnostic(
                DiagnosticSeverity.Warning,
                AnalysisCodes.TextStateMismatch,
                $"O modo de renderizacao do operador (Tr {site.RenderMode}) difere do das letras (Tr {(int)first.RenderingMode}).",
                pageIndex,
                $"{site.SourceStreamId}@{site.Range}"));
        }

        // O tamanho que o PdfPig reporta (Letter.PointSize) esta no espaco da
        // pagina. O operando cru do Tf esta no espaco de texto local: comparar
        // os dois compara grandezas de espacos diferentes.
        //
        // Produtor real escala a pagina por CTM — o Chromium/Skia emite
        // "0,24 cm" em volta de "3,125 cm", total 0,75 — entao um Tf 26,66
        // renderiza 19,99 pt. Esse 19,99 e exatamente a escala vertical da
        // matriz texto->pagina (Tf x Tm x CTM), que e o numero comparavel.
        // No corpus sintetico nenhum PDF tinha "cm" com escala, e por isso o
        // defeito sobreviveu da S07 a S09: so um PDF real o expoe.
        var matrix = site.TransformMatrix;
        var effectiveSize = Math.Sqrt((matrix.B * matrix.B) + (matrix.D * matrix.D));

        if (site.FontSize > 0 && effectiveSize > 0 &&
            Math.Abs(first.PointSize - effectiveSize) > FontSizeTolerance)
        {
            diagnostics.Add(new AnalysisDiagnostic(
                DiagnosticSeverity.Info,
                AnalysisCodes.TextStateMismatch,
                $"O tamanho efetivo da matriz de texto ({effectiveSize:0.##}) difere do tamanho das letras ({first.PointSize:0.##}).",
                pageIndex,
                $"{site.SourceStreamId}@{site.Range}"));
        }
    }

    /// <summary>
    /// Regras de confianca na editabilidade de um bloco de texto.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Nao ha regra aqui.</b> Este metodo so traduz o que o analisador sabe
    /// para <see cref="EditCapabilityInput"/> e publica o diagnostico que
    /// <see cref="IEditCapabilityEvaluator"/> devolveu. A regra em si mora numa
    /// unica implementacao, para a S09 (inspetor) e a S11 (edicao nativa)
    /// consultarem a mesma resposta — armadilha nº 8 da S09.
    /// </para>
    /// <para>
    /// A ordem das regras importa: o primeiro problema encontrado e o que explica
    /// o objeto. Uma fonte Type3 explica melhor do que "bytes nao decodificaveis",
    /// e CID sem <c>/ToUnicode</c> explica melhor do que "texto vazio".
    /// </para>
    /// </remarks>
    private static (double Confidence, string? ReasonCode, string Reason, EditCapability Capability) Classify(
        TextOperatorSite site,
        FontInfo? font,
        string text,
        bool hadUndecodableCharacters,
        bool hasLetters,
        int pageIndex,
        List<AnalysisDiagnostic> diagnostics,
        bool recoveredText)
    {
        var input = new EditCapabilityInput(
            FontResolved: font is not null,
            IsType3: font?.IsType3 ?? false,
            IsCid: font?.IsCid ?? false,
            HasToUnicode: font?.HasToUnicode ?? false,
            HasLetters: hasLetters,
            HasText: text.Length > 0,
            HadUndecodableCharacters: hadUndecodableCharacters,
            RenderMode: site.RenderMode,
            FontResourceName: site.ResourceName ?? string.Empty,
            BaseFont: font?.BaseFont,
            Encoding: font?.Encoding ?? string.Empty,
            Location: $"{site.SourceStreamId}@{site.Range}",
            PageIndex: pageIndex) { HasRecoveredText = recoveredText };

        var verdict = EditCapabilityEvaluator.Evaluate(input);

        if (verdict.Diagnostic is not null)
        {
            diagnostics.Add(verdict.Diagnostic);
        }

        return (verdict.Confidence, verdict.ReasonCode, verdict.Reason, verdict.Capability);
    }

    /// <summary>
    /// Remove caracteres de controle e de substituicao, que nunca fazem parte
    /// do texto visivel e costumam indicar encoding mal resolvido.
    /// </summary>
    private static (string Text, bool HadUndecodableCharacters) Sanitize(string raw)
    {
        if (raw.Length == 0)
        {
            return (string.Empty, false);
        }

        var builder = new StringBuilder(raw.Length);
        var hadUndecodable = false;

        foreach (var character in raw)
        {
            switch (character)
            {
                case '\t':
                    builder.Append(' ');
                    break;

                case '\uFFFD':
                    hadUndecodable = true;
                    break;

                default:
                    if (char.IsControl(character))
                    {
                        hadUndecodable = true;
                    }
                    else
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        return (builder.ToString(), hadUndecodable);
    }

    // -----------------------------------------------------------------------
    // Imagens
    // -----------------------------------------------------------------------

    /// <summary>
    /// Monta os objetos de imagem a partir do que o PdfPig ja resolveu.
    /// </summary>
    /// <remarks>
    /// O PdfPig entrega caixa (ja com CTM), dimensoes em amostras, bits por
    /// componente, se e mascara e se e inline — inclusive para <c>BI/ID/EI</c>
    /// (medido em <c>hard-08</c>: 2 imagens, uma XObject e uma inline). O nome
    /// do recurso nao vem: ele e correlacionado com os operadores <c>Do</c> e
    /// <c>BI</c> encontrados na varredura, <b>por ordem</b>, e so quando as duas
    /// listas tem o mesmo tamanho. Se nao bater, a imagem fica sem nome — que e
    /// melhor do que apontar o nome errado.
    /// </remarks>
    private static List<ImageObject> BuildImageObjects(
        Page page,
        ContentStreamWalkResult walk,
        int pageIndex,
        List<AnalysisDiagnostic> diagnostics, ModelMatrix displayToPage, PdfPageDisplayFrame frame)
    {
        var images = page.GetImages().ToList();
        var objects = new List<ImageObject>(images.Count);
        var correlate = images.Count == walk.ImageOperators.Count;
        displayToPage.TryInvert(out var pageToDisplay);

        // Sem correlacao, as imagens aparecem na lista mas sem NOME de recurso e
        // sem ONDE sao desenhadas. Isso as torna nao editaveis pela S14b (nao ha
        // XObject a redefinir nem operador a apagar), e o usuario precisa saber
        // por que: silencio aqui viraria "o botao de trocar imagem nao faz nada".
        if (!correlate && images.Count > 0)
        {
            diagnostics.Add(new AnalysisDiagnostic(
                DiagnosticSeverity.Warning,
                AnalysisCodes.ObjectFailed,
                $"{images.Count} imagem(ns) no PdfPig contra {walk.ImageOperators.Count} " +
                "operador(es) na varredura: as imagens desta pagina nao puderam ser " +
                "localizadas no content stream e nao serao editaveis.",
                pageIndex,
                $"images={images.Count} sites={walk.ImageOperators.Count}"));
        }

        for (var i = 0; i < images.Count; i++)
        {
            var image = images[i];
            var bounds = image.BoundingBox;
            var site = correlate ? walk.ImageOperators[i] : null;

            objects.Add(new ImageObject
            {
                Id = $"p{pageIndex}/i{i}",
                PageIndex = pageIndex,
                ImageIndex = i,
                BoundingBox = site is null ? frame.Correct(ModelBounds.FromEdges(bounds.Left, bounds.Bottom, bounds.Right, bounds.Top)) :
                    site.Ctm.Multiply(pageToDisplay).TransformBounds(new ModelBounds(0, 0, 1, 1)),
                DisplayToPage = displayToPage,
                IsolatedDrawMatrix = site?.IsolatedDrawMatrix == true,
                FormPath = site?.FormPath ?? [],
                ResourceName = site?.ResourceName,
                IsInline = image.IsInlineImage,
                WidthInSamples = image.WidthInSamples,
                HeightInSamples = image.HeightInSamples,
                BitsPerComponent = image.BitsPerComponent,
                IsImageMask = image.IsImageMask,
                HasTransparencyMask = image.ImageDictionary.Data.ContainsKey("Mask") ||
                    image.ImageDictionary.Data.ContainsKey("SMask") || image.ImageDictionary.Data.ContainsKey("SMaskInData"),
                Filters = PdfStreamDecoder.FilterNames(image.ImageDictionary),
                ColorSpace = DescribeColorSpace(image.ImageDictionary),
                SourceStreamId = site?.SourceStreamId ?? string.Empty,
                Range = site?.Range ?? OperatorRange.Empty,
                MatrixRange = site?.MatrixRange ?? OperatorRange.Empty,
                DrawMatrix = site?.DrawMatrix ?? ModelMatrix.Identity,
                Ctm = site?.Ctm ?? ModelMatrix.Identity,
                GraphicsStateDepth = site?.GraphicsStateDepth ?? 0,
                XObjectObjectNumber = site?.XObjectObjectNumber ?? 0,
                InsideFormXObject = site?.InsideFormXObject ?? false,
            });
        }

        return objects;
    }

    private static string? DescribeColorSpace(UglyToad.PdfPig.Tokens.DictionaryToken? dictionary)
    {
        var token = PdfTokenNavigator.Get(dictionary, "ColorSpace");
        return token switch
        {
            null => null,
            UglyToad.PdfPig.Tokens.NameToken name => name.Data,
            UglyToad.PdfPig.Tokens.ArrayToken array when array.Data.Count > 0 =>
                array.Data[0].ToString(),
            _ => token.ToString(),
        };
    }

    // -----------------------------------------------------------------------
    // Vetores
    // -----------------------------------------------------------------------

    private static List<VectorPath> BuildVectorPaths(Page page, int pageIndex, IReadOnlyList<VectorPaintSource> sites,
        ModelMatrix displayToPage, PdfPageDisplayFrame frame, bool includePrintOutlines)
    {
        var paths = new List<VectorPath>(page.Paths.Count);

        for (var i = 0; i < page.Paths.Count; i++)
        {
            var path = page.Paths[i];
            var rectangle = path.GetBoundingRectangle();

            paths.Add(new VectorPath
            {
                Id = $"p{pageIndex}/v{i}",
                PageIndex = pageIndex,
                BoundingBox = rectangle is null
                    ? ModelBounds.Empty
                    : frame.Correct(ModelBounds.FromEdges(
                        rectangle.Value.Left,
                        rectangle.Value.Bottom,
                        rectangle.Value.Right,
                        rectangle.Value.Top)),
                IsFilled = path.IsFilled,
                IsStroked = path.IsStroked,
                IsClipping = path.IsClipping,
                FillColor = ToModelColor(path.FillColor),
                StrokeColor = ToModelColor(path.StrokeColor),
                LineWidth = path.LineWidth,
                SegmentCount = path.Sum(subpath => subpath.Commands.Count),
            });
        }

        VectorOutline ReadOutline(int index)
        {
            var path = page.Paths[index];
            var svg = new StringBuilder();
            foreach (var part in path)
                foreach (var command in part.Commands)
                    command.WriteSvg(svg, 0);
            return new(svg.ToString(), new(frame.FromExtractor.E, frame.FromExtractor.F),
                path.FillingRule == FillingRule.EvenOdd, path.LineDashPattern?.Array?.ToArray() ?? [],
                path.LineDashPattern?.Phase ?? 0, (int?)path.LineCapStyle ?? 0, (int?)path.LineJoinStyle ?? 0);
        }
        if (includePrintOutlines)
            for (int i = 0; i < paths.Count; i++)
                if (paths[i].IsFilled || paths[i].IsStroked) paths[i].Outline = ReadOutline(i);
        if (sites.Count == 0 || !displayToPage.TryInvert(out var toDisplay)) return paths;
        static (double, double, double, double, bool, bool) Key(ModelBounds b, bool fill, bool stroke) =>
            (Math.Round(b.Left, 2), Math.Round(b.Bottom, 2), Math.Round(b.Right, 2), Math.Round(b.Top, 2), fill, stroke);
        ModelBounds DisplayBounds(ModelBounds b)
        {
            var a = toDisplay.Transform(b.Left, b.Bottom);
            var c = toDisplay.Transform(b.Right, b.Top);
            return ModelBounds.FromEdges(a.X, a.Y, c.X, c.Y);
        }
        var byGeometry = sites.ToLookup(s => Key(DisplayBounds(s.NativeBounds), s.Filled, s.Stroked));
        foreach (var group in Enumerable.Range(0, paths.Count).GroupBy(i =>
                     Key(paths[i].BoundingBox, paths[i].IsFilled, paths[i].IsStroked)))
        {
            var candidates = byGeometry[group.Key];
            if (group.Count() != 1 || candidates.Count() != 1) continue;
            int index = group.First();
            var editable = paths[index];
            if (editable.IsClipping) continue;
            editable.Source = candidates.First();
            editable.Outline ??= ReadOutline(index);
        }
        return paths;
    }

    // -----------------------------------------------------------------------
    // Auxiliares
    // -----------------------------------------------------------------------

    /// <summary>
    /// Converte a cor do PdfPig para o modelo <b>sem inventar RGB</b> quando a
    /// conversao nao existe.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Armadilha nº 10 da S09.</b> Medido no corpus: para <c>/Pattern</c> no
    /// <c>cs</c> e <c>scn</c> no <c>sc</c>, o PdfPig devolve
    /// <c>TilingPatternColor</c> ou <c>ShadingPatternColor</c>, e nesses
    /// <c>ToRGBValues()</c> <b>lanca</b> <c>InvalidOperationException</c>
    /// ("Cannot call ToRGBValues in a Pattern color") — nao devolve um valor
    /// errado. <c>/Separation</c> e <c>/ICCBased</c> <b>sao</b> resolvidos pelo
    /// PdfPig e chegam aqui como <c>RGBColor</c>.
    /// </para>
    /// <para>
    /// Antes desta correcao a excecao subia ate o <c>try</c> do
    /// <c>BuildPage</c> e a <b>pagina inteira</b> era descartada com
    /// <c>AnalysisFailed</c>: um titulo com preenchimento de padrao apagava todo
    /// o texto, as imagens e os paths da pagina.
    /// </para>
    /// </remarks>
    /// <param name="color">Cor do PdfPig (pode ser nula).</param>
    /// <param name="unresolved">
    /// Verdadeiro quando a cor <b>nao</b> tem representacao RGB. O valor
    /// devolvido e entao apenas um preenchimento de seguranca.
    /// </param>
    internal static ModelColor TryToModelColor(IColor? color, out bool unresolved)
    {
        unresolved = false;

        if (color is null)
        {
            return ModelColor.Black;
        }

        // O espaco de cor e o sinal barato e direto: um padrao nunca tem RGB unico.
        if (color.ColorSpace == ColorSpace.Pattern)
        {
            unresolved = true;
            return ModelColor.Black;
        }

        try
        {
            var (r, g, b) = color.ToRGBValues();
            return ModelColor.FromRgb(r, g, b);
        }
        catch (Exception ex)
        {
            // Rede de seguranca: se o PdfPig ganhar um tipo novo que nao
            // converte, a pagina nao pode morrer por causa da cor de um objeto.
            Log.Debug(ex, "Cor sem representacao RGB; marcada como nao resolvida.");
            unresolved = true;
            return ModelColor.Black;
        }
    }

    /// <summary>
    /// Cor do modelo para quem nao distingue "nao resolvida" (paths). O
    /// preenchimento de seguranca e o mesmo; so o sinalizador e descartado.
    /// </summary>
    private static ModelColor ToModelColor(IColor? color) => TryToModelColor(color, out _);

    /// <summary>
    /// Reconstroi a sequencia de operadores de cor que valia no ponto do
    /// operador de texto, como esta no stream (ex.: <c>/Pattern cs /P1 scn</c>).
    /// </summary>
    /// <remarks>
    /// Devolve nulo quando o objeto tem cor, mas nenhum operador foi atribuido —
    /// nao inventamos um texto. O painel trata nulo como "origem desconhecida".
    /// </remarks>
    private static string? DescribeFillColorOrigin(TextOperatorSite site)
    {
        var space = site.FillColorSpaceOperator;
        var color = site.FillColorOperator;

        if (space is null)
        {
            return color;
        }

        // O espaco de cor so aparece na sequencia se ele veio antes da cor
        // (que e a ordem obrigatoria da spec: cs antes de sc/scn).
        return color is null ? space : $"{space} {color}";
    }

    /// <summary>
    /// Nome legivel do tipo de cor do PdfPig, para o relatorio. So o nome do
    /// tipo e o espaco — nao tentamos um valor numerico, porque e exatamente
    /// esse valor que nao existe.
    /// </summary>
    private static string DescribeFillColorValue(IColor? color) =>
        color is null ? "cor nula" : $"{color.GetType().Name}, espaco {color.ColorSpace}";

}
