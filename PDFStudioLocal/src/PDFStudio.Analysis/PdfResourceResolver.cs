using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Analysis;

/// <summary>
/// Resolve os recursos efetivos de uma pagina: <c>/Resources</c> (com heranca de
/// <c>/Pages</c>), fontes e XObjects.
/// </summary>
/// <remarks>
/// <para>
/// A heranca nao e detalhe: em <c>hard-07</c> a pagina <b>nao tem</b>
/// <c>/Resources</c> nenhum e a fonte vive no dicionario <c>/Pages</c> pai.
/// Quem so olha o dicionario da pagina conclui "a fonte nao existe" e marca o
/// texto como nao editavel.
/// </para>
/// <para>
/// O <see cref="FontInfo"/> e montado a partir do <b>dicionario do PDF</b>
/// (<c>/Subtype</c>, <c>/BaseFont</c>, <c>/Encoding</c>, <c>/ToUnicode</c>,
/// <c>/FontDescriptor</c>), nunca do nome que o extrator de texto informa.
/// </para>
/// </remarks>
internal static class PdfResourceResolver
{
    private const int MaxParentDepth = 32;

    /// <summary>Recursos efetivos da pagina, seguindo a cadeia de <c>/Parent</c>.</summary>
    public static PageResources Resolve(
        PdfDocument document,
        DictionaryToken pageDictionary,
        List<AnalysisDiagnostic> diagnostics,
        int pageIndex)
    {
        var (resources, inherited, depth) = FindResources(document, pageDictionary);

        if (resources is null)
        {
            return PageResources.Empty;
        }

        return Build(document, resources, diagnostics, pageIndex, inherited, depth);
    }

    /// <summary>
    /// Monta os recursos a partir de um dicionario <c>/Resources</c> ja
    /// localizado (usado tambem pelos Form XObjects, que trazem o seu proprio).
    /// </summary>
    public static PageResources Build(
        PdfDocument document,
        DictionaryToken resourcesDictionary,
        List<AnalysisDiagnostic> diagnostics,
        int pageIndex,
        bool inherited = false,
        int depth = 0)
    {
        var fonts = new Dictionary<string, FontInfo>(StringComparer.Ordinal);
        var fontDictionary = PdfTokenNavigator.GetDictionary(document, resourcesDictionary, "Font");

        if (fontDictionary is not null)
        {
            foreach (var (name, value) in fontDictionary.Data)
            {
                try
                {
                    fonts[name] = PdfFontResourceReader.Read(document, name, value);
                }
                catch (Exception ex)
                {
                    // Fonte estranha nao pode derrubar a pagina: registra e segue.
                    diagnostics.Add(new AnalysisDiagnostic(
                        DiagnosticSeverity.Warning,
                        AnalysisCodes.FontNotResolved,
                        $"Nao foi possivel ler a fonte /{name}; o texto que a usa ficara sem fonte.",
                        pageIndex,
                        ex.Message));
                }
            }
        }

        var xobjects = new Dictionary<string, XObjectInfo>(StringComparer.Ordinal);
        var xobjectDictionary = PdfTokenNavigator.GetDictionary(document, resourcesDictionary, "XObject");

        if (xobjectDictionary is not null)
        {
            foreach (var (name, value) in xobjectDictionary.Data)
            {
                var stream = PdfTokenNavigator.ResolveStream(document, value);
                var subtype = PdfTokenNavigator.GetName(stream?.StreamDictionary, "Subtype") ?? "(desconhecido)";
                var (objectNumber, generation) = PdfTokenNavigator.ObjectIdOf(value);
                xobjects[name] = new XObjectInfo(name, subtype, objectNumber, generation);
            }
        }

        return new PageResources
        {
            Fonts = fonts,
            XObjects = xobjects,
            InheritedFromParent = inherited,
            InheritanceDepth = depth,
        };
    }

    /// <summary>
    /// Sobe a cadeia de <c>/Parent</c> ate achar <c>/Resources</c>. Devolve
    /// tambem se veio de ancestral e quantos niveis foram percorridos.
    /// </summary>
    private static (DictionaryToken? Resources, bool Inherited, int Depth) FindResources(
        PdfDocument document,
        DictionaryToken pageDictionary)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var current = pageDictionary;
        var depth = 0;

        while (current is not null && depth <= MaxParentDepth)
        {
            var own = PdfTokenNavigator.Get(current, "Resources");
            if (own is not null)
            {
                var resolved = PdfTokenNavigator.ResolveDictionary(document, own);
                if (resolved is not null)
                {
                    return (resolved, depth > 0, depth);
                }
            }

            var parentToken = PdfTokenNavigator.Get(current, "Parent");
            var reference = PdfTokenNavigator.ReferenceOf(parentToken);
            if (reference is not null && !visited.Add(reference))
            {
                // Cadeia ciclica: para em vez de girar para sempre.
                break;
            }

            current = PdfTokenNavigator.ResolveDictionary(document, parentToken);
            depth++;
        }

        return (null, false, 0);
    }
}
