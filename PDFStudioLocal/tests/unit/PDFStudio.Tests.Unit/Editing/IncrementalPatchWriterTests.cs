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

    [Fact]
    public void ResourceLookupIgnoresValuesAndReadsEscapedNames()
    {
        const string dict = "<< /Type /XObject /Labels [/Pic (a)] /Custom << /Pic 19 0 R >> /P#69c\f8 2 R >>";
        int keyEnd = PdfDictionaryText.FindTopLevelKey(dict, "Pic");
        Assert.Equal((8, 2), PdfDictionaryText.ReadReference(dict, keyEnd));
        Assert.Equal(-1, PdfDictionaryText.FindTopLevelKey(dict, "XObject"));
        Assert.Equal("<< /Type /XObject /Labels [/Pic (a)] /Custom << /Pic 19 0 R >>  >>", PdfDictionaryText.RemoveEntry(dict, "Pic"));
    }

    [Fact]
    public void BulkTextReplacementsInOneStreamPreserveEveryUntouchedRun()
    {
        const int count = 1800;
        var content = new StringBuilder("BT /F1 10 Tf\n");
        var expected = new StringBuilder();
        var changes = new List<TextEditPlan>();
        for (int index = 0; index < count; index++)
        {
            content.Append("1 0 0 1 40 60 Tm ");
            var start = content.Length;
            content.Append("(a) Tj\n");
            var value = index % 2 == 0 ? "ab" : "c";
            changes.Add(MakeLiteralPlan("p0/c0", start, content.Length, value));
            content.Append("(x) Tj\n");
            expected.Append(value).Append('x');
        }
        content.Append("ET");
        var folder = Directory.CreateTempSubdirectory("pdfstudio-textos-");
        try
        {
            var file = Path.Combine(folder.FullName, "pagina.pdf");
            File.WriteAllBytes(file, BuildMinimalPdf(content.ToString()));
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            new IncrementalPatchWriter().Apply(file, file, changes);
            var delta = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Assert.True(delta < 64L * 1024 * 1024, $"Foram alocados {delta} bytes para um stream de {content.Length} bytes.");
            using var pdf = PdfDocument.Open(file);
            Assert.Equal(expected.ToString(), pdf.GetPage(1).Text);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void SharedContentStreamsKeepEachEditedOccurrenceIndependent(bool editBothPages)
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-conteudo-compartilhado-");
        try
        {
            const string content = "BT /F1 12 Tf 32 70 Td (Origem) Tj ET";
            var source = Support.SyntheticPdf.Write([
                (1, Latin1.GetBytes("<< /Type /Catalog /Pages 2 0 R >>")),
                (2, Latin1.GetBytes("<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 200 120] /Resources << /Font << /F1 6 0 R >> >> >>")),
                (3, Latin1.GetBytes("<< /Type /Page /Parent 2 0 R /Contents 5 0 R >>")),
                (4, Latin1.GetBytes("<< /Type /Page /Parent 2 0 R /Contents 7 0 R >>")),
                (5, Latin1.GetBytes($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
                (6, Latin1.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
                (7, Latin1.GetBytes("% Conteúdos da página\n[5 0 R % ] 99 0 R\n5 0 R]"))]);
            var path = Path.Combine(folder.FullName, "duas-paginas.pdf");
            File.WriteAllBytes(path, source);
            TextEditPlan Edit(string id, string text) => MakeLiteralPlan(id, content.IndexOf('('),
                content.IndexOf("Tj", StringComparison.Ordinal) + 2, text);
            var plans = new List<TextEditPlan> { Edit("p1/c1", "Segundo") };
            if (editBothPages) plans.Add(Edit("p0/c0", "Primeiro"));
            new IncrementalPatchWriter().Apply(path, path, plans);
            var result = File.ReadAllBytes(path);
            Assert.True(result.AsSpan(0, source.Length).SequenceEqual(source));
            using var doc = PdfDocument.Open(result);
            Assert.Equal(editBothPages ? "Primeiro" : "Origem", doc.GetPage(1).Text);
            Assert.Equal("OrigemSegundo", doc.GetPage(2).Text);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void MarkersInsideAnAttachmentDoNotPreventEditingTheOuterDocument()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-anexo-");
        try
        {
            string original = Path.Combine(folder.FullName, "original.pdf");
            string output = Path.Combine(folder.FullName, "editado.pdf");
            const string embedded = "%PDF-1.7 /Encrypt /Type /XRef /ByteRange /Linearized /Type /ObjStm";
            Support.SyntheticPdf.WriteWithAttachment(original, embedded.Length);
            byte[] input = File.ReadAllBytes(original);
            int start = Array.IndexOf(input, (byte)0);
            Assert.True(start > 0);
            Latin1.GetBytes(embedded).CopyTo(input, start);
            File.WriteAllBytes(original, input);
            Assert.True(SuporteDeGravacao.AvaliarArquivo(original).PodeGravar);
            const string content = "BT /F1 12 Tf 40 70 Td (Contrato) Tj ET";
            var plan = MakeLiteralPlan("p0/c0", content.IndexOf('('), content.IndexOf("Tj", StringComparison.Ordinal) + 2, "Contato");
            new IncrementalPatchWriter().Apply(original, output, [plan]);
            Assert.Contains("Contato", ExtractText(output));
            Assert.Equal(input, File.ReadAllBytes(output)[..input.Length]);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void SavingAnEditedPageKeepsObjectsFreedByAnEarlierRevisionFree()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-xref-");
        try
        {
            const string content = "BT /F1 12 Tf (Hello) Tj ET";
            string source = Path.Combine(dir.FullName, "origem.pdf");
            string output = Path.Combine(dir.FullName, "salvo.pdf");
            var document = new StringBuilder(Latin1.GetString(BuildMinimalPdf(content)));
            long previous = long.Parse(document.ToString().Split("startxref")[1].Trim().Split('\n')[0].Trim());
            int objectAt = document.Length;
            document.Append("6 0 obj\n(estado anterior)\nendobj\n");
            int xref = document.Length;
            document.Append($"xref\n6 1\n{objectAt:D10} 00000 n \ntrailer\n<< /Size 7 /Root 1 0 R /Prev {previous} >>\nstartxref\n{xref}\n%%EOF\n");
            int free = document.Length;
            document.Append($"xref\n6 1\n0000000000 00001 f \ntrailer\n<< /Size 7 /Root 1 0 R % /Prev 0\r/Prev {xref} >>\nstartxref\n{free}\n%%EOF\n");
            File.WriteAllBytes(source, Latin1.GetBytes(document.ToString()));
            var plan = MakeLiteralPlan("p0/c0", content.IndexOf('('), content.IndexOf("Tj", StringComparison.Ordinal) + 2, "Novo");
            new IncrementalPatchWriter().Apply(source, output, [plan]);
            Assert.Contains("Novo", ExtractText(output));
            string result = File.ReadAllText(output, Latin1);
            var lastTable = result[(result.LastIndexOf("\nxref\n", StringComparison.Ordinal) + 1)..].Split('\n');
            Assert.Equal("0 7", lastTable[1]);
            Assert.EndsWith(" f", lastTable[8].TrimEnd());
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void NestedHexStringsAndLineCommentsPreserveTheWholeObjectDictionary()
    {
        const string dictionary = "<< /Metadata << /ID <FEFF0041>>> % >> /Contents 99 0 R\r/Contents [5 0 R % ]\r 6 0 R] >>";
        Assert.Equal(dictionary, PdfDictionaryText.ReadBalancedDictionary(dictionary + "\nendobj", 0));
        int contents = PdfDictionaryText.FindTopLevelKey(dictionary, "Contents");
        int value = PdfDictionaryText.SkipWhitespace(dictionary, contents);
        Assert.Equal("[5 0 R % ]\r 6 0 R]", dictionary[value..PdfDictionaryText.SkipValue(dictionary, value)]);
    }

    [Fact]
    public void SavingKeepsAnUnrelatedFileWithTheSameNameAndTmpExtension()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-publicar-");
        try
        {
            string pdf = Path.Combine(folder.FullName, "contrato.pdf");
            string other = pdf + ".tmp";
            const string content = "BT /F1 12 Tf (Hello) Tj ET";
            File.WriteAllBytes(pdf, BuildMinimalPdf(content));
            File.WriteAllText(other, "rascunho independente");
            var plan = MakeLiteralPlan("p0/c0", content.IndexOf('('), content.IndexOf("Tj", StringComparison.Ordinal) + 2, "Novo");
            new IncrementalPatchWriter().Apply(pdf, pdf, [plan]);
            Assert.Contains("Novo", ExtractText(pdf));
            Assert.Equal("rascunho independente", File.ReadAllText(other));
            Assert.Equal(2, folder.GetFiles().Length);
        }
        finally { folder.Delete(recursive: true); }
    }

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
    [InlineData("/Perms << /DocMDP << /Type /Sig /ByteRange [0 1 2 3] /Contents <00> >> >>", "assinado")]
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
