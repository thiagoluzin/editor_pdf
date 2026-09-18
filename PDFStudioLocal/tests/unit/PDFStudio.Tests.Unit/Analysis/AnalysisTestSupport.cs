using System.Collections.Concurrent;
using System.Globalization;
using PDFStudio.Analysis;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using SkiaSharp;

namespace PDFStudio.Tests.Unit.Analysis;

/// <summary>
/// Apoio comum dos testes da S07: localizacao do corpus, analise cacheada e
/// medicao de tinta dentro de uma caixa.
/// </summary>
/// <remarks>
/// A medicao de tinta e a mesma ideia do <c>HighlightAlignmentTests</c> da S06:
/// se a caixa calculada nao cair sobre pixels escuros, o alinhamento esta
/// errado. E um teste que <b>nao</b> se auto-confirma — caixa errada da
/// densidade baixa, mesmo que o texto extraido esteja certo.
/// </remarks>
internal static class AnalysisTestSupport
{
    /// <summary>
    /// Cache de analise, <b>concorrente de proposito</b>.
    /// </summary>
    /// <remarks>
    /// O xUnit roda classes de teste em paralelo, e varias delas chamam
    /// <see cref="Analyze"/> para os mesmos arquivos. Com um <c>Dictionary</c>
    /// comum a suite inteira cai de forma intermitente com
    /// <i>"A concurrent update was performed on this collection and corrupted its
    /// state"</i> — medido ao acrescentar <c>TextQuadTests</c>: de 12 a 23 falhas
    /// em 153, sem padrao. O <see cref="Lazy{T}"/> com
    /// <see cref="LazyThreadSafetyMode.ExecutionAndPublication"/> garante <b>uma</b>
    /// analise por arquivo mesmo com duas threads chegando juntas (o
    /// <c>GetOrAdd</c> sozinho poderia analisar duas vezes).
    /// </remarks>
    private static readonly ConcurrentDictionary<string, Lazy<PdfDocumentModel>> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    public static string RepoRoot { get; } = FindRepoRoot();

    public static string CorpusDirectory => Path.Combine(RepoRoot, "tests", "corpus", "pdf");

    public static string ArtifactsDirectory => Path.Combine(RepoRoot, "artifacts", "analysis");

    /// <summary>JSON golden versionado (o que o teste de golden compara).</summary>
    public static string GoldenDirectory => Path.Combine(RepoRoot, "tests", "golden", "analysis");

    /// <summary>Todos os PDFs do corpus, em ordem estavel.</summary>
    public static IReadOnlyList<string> CorpusFiles =>
        [.. Directory.GetFiles(CorpusDirectory, "*.pdf").OrderBy(Path.GetFileName, StringComparer.Ordinal)];

    public static string CorpusPath(string fileName) => Path.Combine(CorpusDirectory, fileName);

    /// <summary>Analisa (com cache) um arquivo do corpus pelo nome.</summary>
    public static PdfDocumentModel Analyze(string fileName) =>
        Cache.GetOrAdd(
            fileName,
            name => new Lazy<PdfDocumentModel>(
                () => new PdfAnalyzer().Analyze(CorpusPath(name)),
                LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    public static IReadOnlyList<TextObject> TextsOf(string fileName, int pageIndex = 0) =>
        Analyze(fileName).Pages[pageIndex].TextObjects;

    public static TextObject TextContaining(string fileName, string fragment, int pageIndex = 0)
    {
        var matches = TextsOf(fileName, pageIndex)
            .Where(t => t.OriginalText.Contains(fragment, StringComparison.Ordinal))
            .ToList();

        if (matches.Count == 0)
        {
            var found = string.Join(
                " | ",
                TextsOf(fileName, pageIndex).Select(t => string.Create(
                    CultureInfo.InvariantCulture,
                    $"[{t.Id} \"{t.OriginalText}\" conf={t.Confidence:0.##}]")));

            throw new InvalidOperationException(
                $"Nenhum bloco de texto contem \"{fragment}\" em {fileName}. Blocos: {found}");
        }

        return matches[0];
    }

    /// <summary>Fracao de pixels escuros (R, G e B abaixo de 128) dentro da caixa.</summary>
    public static double DarkRatio(SKBitmap bitmap, ModelBounds bounds)
    {
        var left = (int)Math.Floor(bounds.Left);
        var right = (int)Math.Ceiling(bounds.Right);
        var top = (int)Math.Floor(bitmap.Height - bounds.Top);
        var bottom = (int)Math.Ceiling(bitmap.Height - bounds.Bottom);

        left = Math.Max(left, 0);
        top = Math.Max(top, 0);
        right = Math.Min(right, bitmap.Width);
        bottom = Math.Min(bottom, bitmap.Height);

        if (right <= left || bottom <= top)
        {
            return 0;
        }

        var pixels = bitmap.GetPixels(out _);
        long dark = 0;
        long total = 0;

        for (var y = top; y < bottom; y++)
        {
            var rowStart = y * bitmap.RowBytes;
            for (var x = left; x < right; x++)
            {
                var offset = rowStart + (x * 4);
                var b = System.Runtime.InteropServices.Marshal.ReadByte(pixels, offset);
                var g = System.Runtime.InteropServices.Marshal.ReadByte(pixels, offset + 1);
                var r = System.Runtime.InteropServices.Marshal.ReadByte(pixels, offset + 2);

                total++;
                if (r < 128 && g < 128 && b < 128)
                {
                    dark++;
                }
            }
        }

        return total == 0 ? 0 : (double)dark / total;
    }

    /// <summary>Renderiza a pagina 1 em escala 1.0 (1 ponto = 1 pixel).</summary>
    public static SKBitmap RenderFirstPage(string fileName)
    {
        using var document = new PdfiumDocumentService().Open(CorpusPath(fileName));
        return document.RenderPage(0, 1.0);
    }

    /// <summary>
    /// Bytes decodificados do n-esimo content stream da pagina, lidos
    /// <b>independentemente</b> do analyzer.
    /// </summary>
    /// <remarks>
    /// Existe para conferir o <c>OperatorRange</c>: o teste fatia o stream real
    /// e verifica que o intervalo aponta para o operador. Se o teste usasse o
    /// mesmo codigo do analyzer, nao provaria nada.
    /// </remarks>
    public static byte[] DecodePageContentStream(string fileName, int pageIndex, int streamIndex = 0) =>
        DecodePageContentStreamFromPath(CorpusPath(fileName), pageIndex, streamIndex);

    /// <summary>
    /// Mesma decodificacao, a partir de um caminho absoluto — usado pelos testes
    /// que gravam em arquivo temporario e precisam conferir o que <b>saiu</b>.
    /// </summary>
    public static byte[] DecodePageContentStreamFromPath(string path, int pageIndex, int streamIndex = 0)
    {
        using var document = UglyToad.PdfPig.PdfDocument.Open(path);
        var page = document.GetPage(pageIndex + 1);

        var contents = Resolve(document, page.Dictionary.Data.TryGetValue("Contents", out var t) ? t : null);
        var streams = new List<UglyToad.PdfPig.Tokens.StreamToken>();

        switch (contents)
        {
            case UglyToad.PdfPig.Tokens.StreamToken single:
                streams.Add(single);
                break;
            case UglyToad.PdfPig.Tokens.ArrayToken array:
                streams.AddRange(array.Data
                    .Select(item => Resolve(document, item))
                    .OfType<UglyToad.PdfPig.Tokens.StreamToken>());
                break;
        }

        return Decode(document, streams[streamIndex]);
    }

    /// <summary>Bytes decodificados do stream de um objeto indireto (Form XObject).</summary>
    public static byte[] DecodeXObjectStream(string fileName, long objectNumber, int generation)
    {
        using var document = UglyToad.PdfPig.PdfDocument.Open(CorpusPath(fileName));
        var token = document.Structure
            .GetObject(new UglyToad.PdfPig.Core.IndirectReference(objectNumber, generation))?.Data;

        var stream = Resolve(document, token) as UglyToad.PdfPig.Tokens.StreamToken
            ?? throw new InvalidOperationException($"O objeto {objectNumber} {generation} R nao e um stream.");

        return Decode(document, stream);
    }

    private static UglyToad.PdfPig.Tokens.IToken? Resolve(
        UglyToad.PdfPig.PdfDocument document,
        UglyToad.PdfPig.Tokens.IToken? token)
    {
        var hops = 0;
        while (token is UglyToad.PdfPig.Tokens.IndirectReferenceToken reference && hops++ < 16)
        {
            token = document.Structure.GetObject(reference.Data)?.Data;
        }

        return token;
    }

    private static byte[] Decode(UglyToad.PdfPig.PdfDocument document, UglyToad.PdfPig.Tokens.StreamToken stream)
    {
        var dictionary = stream.StreamDictionary;
        if (!dictionary.TryGet(UglyToad.PdfPig.Tokens.NameToken.Create("Filter"), out var filterToken)
            || filterToken is null)
        {
            return stream.Data.ToArray();
        }

        var provider = document.Structure.FilterProvider;
        var filters = provider.GetFilters(dictionary);
        var data = stream.Data;

        for (var i = filters.Count - 1; i >= 0; i--)
        {
            data = filters[i].Decode(data, dictionary, provider, i);
        }

        return data.ToArray();
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "PDFStudioLocal.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Raiz do repositorio nao encontrada.");
    }
}
