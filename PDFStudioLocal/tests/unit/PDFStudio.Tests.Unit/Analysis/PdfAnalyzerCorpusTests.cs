using System.Globalization;
using System.Text;
using PDFStudio.Analysis;
using PDFStudio.DocumentModel;
using SkiaSharp;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Analysis;

/// <summary>
/// Varredura do corpus inteiro com o <see cref="PdfAnalyzer"/>.
/// </summary>
/// <remarks>
/// <para>
/// Estes testes sao a "Definicao de pronto" da S07: nenhum PDF do corpus
/// derruba o analyzer, os textos tem caixa <b>sobre tinta de verdade</b> e o
/// estado de texto da varredura bate com as letras extraidas.
/// </para>
/// <para>
/// O teste de tinta e deliberadamente nao auto-indulgente: ele renderiza a
/// pagina com o PDFium e mede o contraste dentro da caixa calculada. Caixa
/// deslocada cai em area uniforme e o contraste despenca — mesmo que o texto
/// extraido esteja perfeito.
/// </para>
/// </remarks>
public sealed class PdfAnalyzerCorpusTests
{
    /// <summary>
    /// Contraste minimo (max - min de luminancia) dentro de uma caixa de texto
    /// visivel. Uma caixa sobre fundo uniforme da 0; texto sobre fundo claro da
    /// algumas centenas. O piso existe para pegar caixa fora do lugar.
    /// </summary>
    private const double MinLuminanceRange = 60;

    private readonly ITestOutputHelper _output;

    public PdfAnalyzerCorpusTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Corpus_Inteiro_NaoDerruba_Analise()
    {
        var files = AnalysisTestSupport.CorpusFiles;
        Assert.NotEmpty(files);

        foreach (var path in files)
        {
            var fileName = Path.GetFileName(path);
            PdfDocumentModel model;

            try
            {
                model = AnalysisTestSupport.Analyze(fileName);
            }
            catch (Exception ex)
            {
                throw new Xunit.Sdk.XunitException($"O analyzer derrubou em {fileName}: {ex}");
            }

            var texts = model.Pages.Sum(p => p.TextObjects.Count);
            var images = model.Pages.Sum(p => p.ImageObjects.Count);
            var paths = model.Pages.Sum(p => p.VectorPaths.Count);

            _output.WriteLine(
                $"{fileName,-44} paginas={model.PageCount} textos={texts} imagens={images} " +
                $"paths={paths} cifrado={model.IsEncrypted} {model.ElapsedMilliseconds:0} ms");

            foreach (var diagnostic in model.AllDiagnostics)
            {
                _output.WriteLine($"    {diagnostic}");
            }

            if (fileName.StartsWith("sample-04", StringComparison.Ordinal))
            {
                // Unico do corpus que exige senha: nao pode derrubar e tem que
                // se declarar criptografado.
                Assert.True(model.IsEncrypted);
                Assert.Empty(model.Pages);
                Assert.Contains(
                    model.Diagnostics,
                    d => d.Code == AnalysisCodes.EncryptedDocument);
                continue;
            }

            Assert.False(model.IsEncrypted);
            Assert.True(model.PageCount >= 1, $"{fileName} deveria ter ao menos uma pagina.");
            Assert.Equal(model.PageCount, model.Pages.Count);
        }
    }

    /// <summary>
    /// O estado de texto da varredura (Tr, tamanho do Tf) tem que bater com o
    /// das letras do extrator. Se nao bater, a atribuicao por ordinal esta
    /// errada e a S12 vai reescrever o operador errado.
    /// </summary>
    [Fact]
    public void Corpus_Inteiro_SemDivergenciaDeEstadoDeTexto()
    {
        var divergences = new List<string>();

        foreach (var path in AnalysisTestSupport.CorpusFiles)
        {
            var model = AnalysisTestSupport.Analyze(Path.GetFileName(path));
            foreach (var diagnostic in model.AllDiagnostics.Where(d => d.Code == AnalysisCodes.TextStateMismatch))
            {
                divergences.Add($"{Path.GetFileName(path)}: {diagnostic}");
            }
        }

        foreach (var divergence in divergences)
        {
            _output.WriteLine(divergence);
        }

        Assert.Empty(divergences);
    }

    /// <summary>
    /// Toda caixa de texto <b>visivel</b> tem que cair sobre conteudo com
    /// contraste. E a conferencia de "bounding box correto" feita por medicao,
    /// nao por inspecao.
    /// </summary>
    [Fact]
    public void Corpus_Inteiro_CaixasDeTextoVisivelSobreTinta()
    {
        var failures = new List<string>();
        var measured = 0;

        foreach (var path in AnalysisTestSupport.CorpusFiles)
        {
            var fileName = Path.GetFileName(path);
            var model = AnalysisTestSupport.Analyze(fileName);

            if (model.IsEncrypted || model.PageCount == 0)
            {
                continue;
            }

            using var bitmap = AnalysisTestSupport.RenderFirstPage(fileName);
            var page = model.Pages[0];

            foreach (var text in page.TextObjects)
            {
                if (text.IsInvisible || text.OriginalText.Length == 0 || text.BoundingBox.IsEmpty)
                {
                    continue;
                }

                measured++;
                var range = LuminanceRange(bitmap, text.BoundingBox);
                _output.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{fileName,-44} {text.Id,-8} \"{Short(text.OriginalText),-32}\" contraste={range,6:0.0}"));

                if (range < MinLuminanceRange)
                {
                    failures.Add(string.Create(
                        CultureInfo.InvariantCulture,
                        $"{fileName} {text.Id} \"{Short(text.OriginalText)}\" contraste={range:0.0} " +
                        $"caixa={text.BoundingBox}"));
                }
            }
        }

        _output.WriteLine($"caixas medidas: {measured}");
        Assert.NotEqual(0, measured);
        Assert.Empty(failures);
    }

    /// <summary>
    /// Os bytes dos operandos guardados no modelo tem que ser exatamente o
    /// texto do arquivo — e o que a S12 vai reaproveitar para reescrever.
    /// </summary>
    [Fact]
    public void Hard01_BytesDoOperando_SaoOTextoDoArquivo()
    {
        var direct = AnalysisTestSupport.TextContaining("hard-01-form-xobject.pdf", "Texto direto na pagina");
        var fromXObject = AnalysisTestSupport.TextContaining("hard-01-form-xobject.pdf", "Dentro do Form XObject");

        Assert.Equal("Texto direto na pagina", Encoding.ASCII.GetString(direct.SourceOperandBytes));
        Assert.Equal("Dentro do Form XObject", Encoding.ASCII.GetString(fromXObject.SourceOperandBytes));
    }

    /// <summary>
    /// O <c>OperatorRange</c> tem que apontar para o operador <b>dentro do
    /// stream decodificado</b>: o teste fatia o stream real e confere.
    /// </summary>
    [Fact]
    public void Hard01_OperatorRange_ApontaParaOOperador()
    {
        var model = AnalysisTestSupport.Analyze("hard-01-form-xobject.pdf");
        var page = model.Pages[0];

        // O texto da pagina mora no stream proprio da pagina.
        var direct = AnalysisTestSupport.TextContaining("hard-01-form-xobject.pdf", "Texto direto na pagina");
        Assert.Equal("p0/c0", direct.SourceStreamId);

        var pageSlice = Slice(
            AnalysisTestSupport.DecodePageContentStream("hard-01-form-xobject.pdf", 0),
            direct.OperatorRange);

        _output.WriteLine($"p0/c0 {direct.OperatorRange} -> \"{pageSlice}\"");
        Assert.Contains("Texto direto na pagina", pageSlice, StringComparison.Ordinal);
        Assert.EndsWith("Tj", pageSlice.TrimEnd(), StringComparison.Ordinal);

        // O texto dentro do Form XObject mora no stream do XObject — com o
        // deslocamento medido no stream dele, nao no da pagina.
        var fromXObject = AnalysisTestSupport.TextContaining("hard-01-form-xobject.pdf", "Dentro do Form XObject");
        Assert.Equal("p0/c0/Fm1", fromXObject.SourceStreamId);

        var xobject = page.Resources.XObjects["Fm1"];
        var formSlice = Slice(
            AnalysisTestSupport.DecodeXObjectStream("hard-01-form-xobject.pdf", xobject.ObjectNumber, xobject.Generation),
            fromXObject.OperatorRange);

        _output.WriteLine($"p0/c0/Fm1 {fromXObject.OperatorRange} -> \"{formSlice}\"");
        Assert.Contains("Dentro do Form XObject", formSlice, StringComparison.Ordinal);
        Assert.EndsWith("Tj", formSlice.TrimEnd(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Nenhum texto do corpus pode ficar sem fonte resolvida.
    /// </summary>
    /// <remarks>
    /// Este teste existe por causa da armadilha nº 1 da S07. Um Form XObject
    /// pode ter <c>/Resources</c> proprio, e o <c>/F1</c> do texto interno nao
    /// existe nos recursos da pagina. Enquanto a resolucao olhava so a pagina,
    /// todo texto dentro de XObject vinha com <c>Font = null</c> e confianca 0 —
    /// ou seja, o conteudo de Word/Excel/ERP (que e onde os XObjects moram)
    /// chegava como nao editavel. A caixa e o texto continuavam certos, entao
    /// so um teste explicito de fonte pega essa regressao.
    /// </remarks>
    [Fact]
    public void Corpus_Inteiro_SemFonteNaoResolvida()
    {
        var failures = new List<string>();

        foreach (var path in AnalysisTestSupport.CorpusFiles)
        {
            var model = AnalysisTestSupport.Analyze(Path.GetFileName(path));
            foreach (var diagnostic in model.AllDiagnostics.Where(d => d.Code == AnalysisCodes.FontNotResolved))
            {
                failures.Add($"{Path.GetFileName(path)}: {diagnostic}");
            }
        }

        foreach (var failure in failures)
        {
            _output.WriteLine(failure);
        }

        Assert.Empty(failures);
    }

    /// <summary>
    /// O texto dentro do Form XObject de <c>hard-01</c> tem que resolver a fonte
    /// pelos recursos do <b>proprio XObject</b>, e sair como editavel nativo.
    /// </summary>
    [Fact]
    public void Hard01_TextoEmXObject_ResolveFonteDoProprioXObject()
    {
        var model = AnalysisTestSupport.Analyze("hard-01-form-xobject.pdf");
        var page = model.Pages[0];

        // Confere a premissa: o XObject tem /Resources proprio, e o /FX dele
        // nao esta nos recursos da pagina.
        Assert.True(page.Resources.XObjects.ContainsKey("Fm1"));
        Assert.DoesNotContain("FX", page.Resources.Fonts.Keys);

        var fromXObject = AnalysisTestSupport.TextContaining("hard-01-form-xobject.pdf", "Dentro do Form XObject");
        Assert.Equal("p0/c0/Fm1", fromXObject.SourceStreamId);
        Assert.NotNull(fromXObject.Font);
        Assert.False(string.IsNullOrEmpty(fromXObject.Font.BaseFont));
        Assert.Equal(1.0, fromXObject.Confidence);
        Assert.Null(fromXObject.ConfidenceReason);
        Assert.Equal(EditCapability.Native, fromXObject.EditCapability);

        _output.WriteLine(
            $"XObject: fonte={fromXObject.Font.BaseFont} " +
            $"recurso=/{fromXObject.Font.ResourceName} confianca={fromXObject.Confidence}");

        // O texto da propria pagina continua resolvendo pelos recursos dela.
        var direct = AnalysisTestSupport.TextContaining("hard-01-form-xobject.pdf", "Texto direto na pagina");
        Assert.Equal("p0/c0", direct.SourceStreamId);
        Assert.NotNull(direct.Font);
        Assert.Equal(EditCapability.Native, direct.EditCapability);
    }

    private static string Slice(byte[] bytes, OperatorRange range)
    {
        Assert.True(range.IsValid, $"Intervalo invalido: {range}");

        var start = (int)range.Start;
        var end = (int)Math.Min(range.End, bytes.Length);
        Assert.InRange(start, 0, bytes.Length - 1);
        Assert.True(end > start, $"Intervalo vazio: {range} (stream com {bytes.Length} bytes)");

        return Encoding.Latin1.GetString(bytes, start, end - start);
    }

    private static string Short(string text) =>
        text.Length <= 30 ? text : text[..30] + "...";

    /// <summary>
    /// Amplitude de luminancia dentro da caixa (max - min). Fundo uniforme da
    /// 0; texto sobre fundo claro da algumas centenas.
    /// </summary>
    private static double LuminanceRange(SKBitmap bitmap, ModelBounds bounds)
    {
        var left = Math.Max((int)Math.Floor(bounds.Left), 0);
        var right = Math.Min((int)Math.Ceiling(bounds.Right), bitmap.Width);
        var top = Math.Max((int)Math.Floor(bitmap.Height - bounds.Top), 0);
        var bottom = Math.Min((int)Math.Ceiling(bitmap.Height - bounds.Bottom), bitmap.Height);

        if (right <= left || bottom <= top)
        {
            return 0;
        }

        var pixels = bitmap.GetPixels(out _);
        var minimum = double.MaxValue;
        var maximum = double.MinValue;

        for (var y = top; y < bottom; y++)
        {
            var rowStart = y * bitmap.RowBytes;
            for (var x = left; x < right; x++)
            {
                var offset = rowStart + (x * 4);
                var b = System.Runtime.InteropServices.Marshal.ReadByte(pixels, offset);
                var g = System.Runtime.InteropServices.Marshal.ReadByte(pixels, offset + 1);
                var r = System.Runtime.InteropServices.Marshal.ReadByte(pixels, offset + 2);

                var luminance = (0.299 * r) + (0.587 * g) + (0.114 * b);
                minimum = Math.Min(minimum, luminance);
                maximum = Math.Max(maximum, luminance);
            }
        }

        return maximum - minimum;
    }
}
