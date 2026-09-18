using System.Text;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Analysis;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S12 — Incremental Patch Writer.
/// </summary>
/// <remarks>
/// <para>
/// Os testes constroem PDFs sinteticos minimos (xref tradicional, content
/// stream sem filtro) com offsets conhecidos, produzem um <see cref="TextEditPlan"/>
/// diretamente (sem depender do <see cref="TextEngine"/>) e verificam a gravacao
/// incremental: texto novo correto, prefixo original byte-identico, 3 saves
/// encadeados, combinacao de duas edicoes no mesmo content stream, e recusa de
/// features fora do MVP. O teste com documento real (real-02-word.pdf) fecha o
/// ciclo S11→S12 e confere leitura pelos dois motores (PdfPig e PDFium).
/// </para>
/// </remarks>
public sealed class IncrementalPatchWriterTests
{
    private static readonly Encoding Latin1 = Encoding.Latin1;

    // ----------------------------------------------------------- sintetico --

    private static byte[] BuildMinimalPdf(string contentData, string? extraCatalog = null)
    {
        var bodies = new List<(int num, string body)>
        {
            (1, $"<< /Type /Catalog /Pages 2 0 R {extraCatalog ?? ""} >>"),
            (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 150] /Contents 4 0 R " +
                "/Resources << /Font << /F1 5 0 R >> >> >>"),
            (4, $"<< /Length {contentData.Length} >>\nstream\n{contentData}\nendstream"),
            (5, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"),
        };

        using var ms = new MemoryStream();
        ms.Write(Latin1.GetBytes("%PDF-1.7\n"));
        var offsets = new List<(int num, long off)>();
        foreach (var (num, body) in bodies)
        {
            offsets.Add((num, ms.Position));
            ms.Write(Latin1.GetBytes($"{num} 0 obj\n{body}\nendobj\n"));
        }

        var xrefOffset = ms.Position;
        var xref = new StringBuilder();
        xref.Append("xref\n0 6\n");
        xref.Append("0000000000 65535 f \n");
        foreach (var (_, off) in offsets)
        {
            xref.Append($"{off:D10} 00000 n \n");
        }

        xref.Append("trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n").Append(xrefOffset).Append("\n%%EOF\n");
        ms.Write(Latin1.GetBytes(xref.ToString()));
        return ms.ToArray();
    }

    private static int IndexOfN(string s, string sub, int occurrence)
    {
        var count = 0;
        var p = 0;
        while (p < s.Length)
        {
            var i = s.IndexOf(sub, p, StringComparison.Ordinal);
            if (i < 0) break;
            count++;
            if (count == occurrence) return i;
            p = i + sub.Length;
        }

        return -1;
    }

    private static TextEditPlan MakeLiteralPlan(string sourceStreamId, long start, long end, string newLiteral)
    {
        var state = new TextEditState(
            ObjectId: "p0/t0",
            SourceStreamId: sourceStreamId,
            OperatorRange: new OperatorRange(start, end),
            FontBaseFont: "Helvetica",
            FontWeight: 400,
            FontIsItalic: false,
            FontSize: 12,
            HorizScale: 100,
            Rise: 0,
            RotationDegrees: 0,
            BaselineX: 0,
            BaselineY: 0,
            FillColor: ModelColor.Black,
            FillColorUnresolved: false);

        return new TextEditPlan(
            Level: TextEditLevel.Native,
            CanApply: true,
            NewText: newLiteral,
            State: state,
            MissingGlyphs: [],
            Warning: null,
            Confidence: 1.0,
            EncodedBytes: Latin1.GetBytes(newLiteral),
            EncodingKind: TextEncodingKind.Literal,
            MeasuredWidthPt: 0,
            AvailableWidthPt: 0,
            DropKerning: false);
    }

    private static string ExtractText(string path)
    {
        using var doc = PdfDocument.Open(path);
        return string.Join(" ", doc.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text));
    }

    // ------------------------------------------------------------- casos ----

    [Fact]
    public void EdicaoSimples_TrocaTextoEDeixaPrefixoOriginalByteIdentico()
    {
        const string content = "BT /F1 12 Tf 1 0 0 1 50 50 Tm (Hello) Tj ET";
        var pdf = BuildMinimalPdf(content);
        var source = Path.GetTempFileName();
        var output = Path.GetTempFileName();
        File.WriteAllBytes(source, pdf);

        // Sanidade: o PDF sintetico e valido e o PdfPig le o texto original.
        var originalText = ExtractText(source);
        Assert.Contains("Hello", originalText);

        var start = IndexOfN(content, "(", 1);
        var end = IndexOfN(content, "Tj", 1) + 2;
        var plan = MakeLiteralPlan("p0/c0", start, end, "Hi");

        new IncrementalPatchWriter().Apply(source, output, new[] { plan });

        var saved = File.ReadAllBytes(output);
        Assert.True(saved.Length > pdf.Length, "o arquivo deve ter crescido com a secao anexada");

        // Prefixo original inteiro permanece byte-identico.
        var prefix = new byte[pdf.Length];
        Array.Copy(saved, prefix, pdf.Length);
        Assert.Equal(pdf, prefix);

        // O texto novo aparece; o antigo sumiu do operador editado.
        var newText = ExtractText(output);
        Assert.Contains("Hi", newText);
        Assert.DoesNotContain("Hello", newText);
    }

    [Fact]
    public void TresSavesEncadeados_Funcionam_EGuardamPrefixoOriginal()
    {
        const string content = "BT /F1 12 Tf (Hello) Tj ET";
        var pdf = BuildMinimalPdf(content);
        var path = Path.GetTempFileName();
        File.WriteAllBytes(path, pdf);

        var stages = new[] { "AAA", "BBB", "CCC" };
        foreach (var stage in stages)
        {
            var start = IndexOfN(content, "(", 1);
            var end = IndexOfN(content, "Tj", 1) + 2;
            var plan = MakeLiteralPlan("p0/c0", start, end, stage);
            new IncrementalPatchWriter().Apply(path, path, new[] { plan });
        }

        // O prefixo original continua intacto apos 3 incrementais.
        var saved = File.ReadAllBytes(path);
        var prefix = new byte[pdf.Length];
        Array.Copy(saved, prefix, pdf.Length);
        Assert.Equal(pdf, prefix);

        // O texto final e o da ultima etapa.
        var text = ExtractText(path);
        Assert.Contains("CCC", text);
        Assert.DoesNotContain("Hello", text);
    }

    [Fact]
    public void DuasEdicoes_MesmoContentStream_CombinadasEmUmStream()
    {
        const string content = "BT /F1 12 Tf (Hello) Tj (World) Tj ET";
        var pdf = BuildMinimalPdf(content);
        var source = Path.GetTempFileName();
        var output = Path.GetTempFileName();
        File.WriteAllBytes(source, pdf);

        var open1 = IndexOfN(content, "(", 1);
        var close1 = IndexOfN(content, "Tj", 1) + 2;
        var open2 = IndexOfN(content, "(", 2);
        var close2 = IndexOfN(content, "Tj", 2) + 2;

        var planA = MakeLiteralPlan("p0/c0", open1, close1, "Hi");
        var planB = MakeLiteralPlan("p0/c0", open2, close2, "There");

        new IncrementalPatchWriter().Apply(source, output, new[] { planA, planB });

        var text = ExtractText(output);
        Assert.Contains("Hi", text);
        Assert.Contains("There", text);
        Assert.DoesNotContain("Hello", text);
        Assert.DoesNotContain("World", text);

        // O prefixo original permanece byte-identico (uma unica secao anexada).
        var saved = File.ReadAllBytes(output);
        var prefix = new byte[pdf.Length];
        Array.Copy(saved, prefix, pdf.Length);
        Assert.Equal(pdf, prefix);
    }

    // --------------------------------------------------------- recusas -----

    [Theory]
    [InlineData("/Encrypt 6 0 R", "criptografado")]
    [InlineData("/Type /Sig", "assinado")]
    [InlineData("/Linearized", "lineariz")]
    [InlineData("/Type /ObjStm", "ObjStm")]
    [InlineData("/Type /XRef", "xref stream")]
    public void FeaturesForaDoMVP_SaoRecusadasComErroClaro(string marker, string esperado)
    {
        const string content = "BT /F1 12 Tf (Hello) Tj ET";
        var pdf = BuildMinimalPdf(content, extraCatalog: marker);
        var source = Path.GetTempFileName();
        var output = Path.GetTempFileName();
        File.WriteAllBytes(source, pdf);

        var start = IndexOfN(content, "(", 1);
        var end = IndexOfN(content, "Tj", 1) + 2;
        var plan = MakeLiteralPlan("p0/c0", start, end, "Hi");

        var ex = Assert.Throws<NotSupportedException>(() => new IncrementalPatchWriter().Apply(source, output, new[] { plan }));
        Assert.Contains(esperado, ex.Message, StringComparison.OrdinalIgnoreCase);

        // Nada foi gravado (nao corrompe).
        Assert.False(File.Exists(output) && new FileInfo(output).Length > 0 || File.Exists(output + ".tmp"),
            "nenhum arquivo de saida deve existir");
    }

    // ----------------------------------------------------- documento real --

    [Fact]
    public void Break_PaginaInexistente_RecusaSemGravar()
    {
        const string content = "BT /F1 12 Tf (Hello) Tj ET";
        var pdf = BuildMinimalPdf(content);
        var source = Path.GetTempFileName();
        var output = Path.GetTempFileName();
        File.WriteAllBytes(source, pdf);

        // SourceStreamId aponta para pagina 5, que nao existe (so ha 1).
        var plan = MakeLiteralPlan("p5/c0", 0, 5, "X");

        var ex = Assert.Throws<InvalidDataException>(() => new IncrementalPatchWriter().Apply(source, output, new[] { plan }));
        Assert.Contains("content stream", ex.Message, StringComparison.OrdinalIgnoreCase);

        Assert.False(File.Exists(output) && new FileInfo(output).Length > 0, "nenhum arquivo de saida deve existir");
    }

    [Fact]
    public void Break_OperatorRangeForaDoStream_RecusaSemGravar()
    {
        const string content = "BT /F1 12 Tf (Hello) Tj ET";
        var pdf = BuildMinimalPdf(content);
        var source = Path.GetTempFileName();
        var output = Path.GetTempFileName();
        File.WriteAllBytes(source, pdf);

        // Intervalo muito alem do tamanho do stream decodificado.
        var plan = MakeLiteralPlan("p0/c0", 1000, 2000, "X");

        var ex = Assert.Throws<InvalidDataException>(() => new IncrementalPatchWriter().Apply(source, output, new[] { plan }));
        Assert.Contains("OperatorRange", ex.Message, StringComparison.OrdinalIgnoreCase);

        Assert.False(File.Exists(output) && new FileInfo(output).Length > 0, "nenhum arquivo de saida deve existir");
    }

    [Fact]
    public void DocumentoReal_EdicaoNativaTopLevel_PdfPigEPdfiumLeem()
    {
        // A S12 rejeita PDFs com /ObjStm, xref stream, criptografia, etc.
        // Entao varremos o corpus e editamos o primeiro arquivo compativel
        // (xref tradicional, objeto Native top-level) de ponta a ponta.
        var engine = new TextEngine();
        var topLevel = new System.Text.RegularExpressions.Regex(@"^p\d+/c\d+$");
        var skipped = new List<string>();

        foreach (var corpusFile in AnalysisTestSupport.CorpusFiles)
        {
            var model = AnalysisTestSupport.Analyze(Path.GetFileName(corpusFile));
            var candidates = model.Pages
                .SelectMany(p => p.TextObjects)
                .Where(t => t.IsReliable
                            && t.EditCapability == EditCapability.Native
                            && topLevel.IsMatch(t.SourceStreamId))
                .ToList();

            TextObject? chosen = null;
            string? newText = null;
            foreach (var obj in candidates)
            {
                foreach (var candidate in new[] { "X", "OK", "A", "Z" })
                {
                    if (engine.Edit(obj, candidate).CanApply)
                    {
                        chosen = obj;
                        newText = candidate;
                        break;
                    }
                }

                if (chosen is not null) break;
            }

            if (chosen is null) continue;

            var finalPlan = engine.Edit(chosen, newText!);
            var output = Path.GetTempFileName();
            File.Copy(corpusFile, output, overwrite: true);
            var originalBytes = File.ReadAllBytes(corpusFile);

            try
            {
                new IncrementalPatchWriter().Apply(output, output, new[] { finalPlan });
            }
            catch (NotSupportedException)
            {
                // PDF fora do MVP (ObjStm, xref stream, ...): tenta o proximo.
                skipped.Add(Path.GetFileName(corpusFile));
                continue;
            }

            // PdfPig le o novo texto.
            var text = ExtractText(output);
            Assert.Contains(newText!, text);

            // PDFium (motor de render) le o arquivo sem corromper.
            using var pdfium = new PdfiumDocumentService().Open(output);
            Assert.True(pdfium.PageCount > 0);

            // Prefixo original permanece byte-identico nas partes nao tocadas.
            var saved = File.ReadAllBytes(output);
            var prefix = new byte[originalBytes.Length];
            Array.Copy(saved, prefix, originalBytes.Length);
            Assert.Equal(originalBytes, prefix);
            return;
        }

        Assert.Fail(
            $"Nenhum PDF do corpus foi editavel pela S12 (todos rejeitados ou sem objeto Native top-level). " +
            $"Pulados: [{string.Join(", ", skipped)}]");
    }
}
