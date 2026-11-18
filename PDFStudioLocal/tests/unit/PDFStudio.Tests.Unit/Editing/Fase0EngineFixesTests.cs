using System.Text;
using PDFStudio.Analysis;
using PDFStudio.Compression;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.Storage;
using PDFStudio.Tests.Unit.Analysis;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// Regressoes da Fase 0: CMap /ToUnicode em fontes CID Identity-H, busca de
/// frases multi-palavra no FTS5, compressao com reamostragem em PDF 1.5+
/// (/ObjStm), insercao em paginas rotacionadas (/Rotate 90) e gravacao de PDF
/// assinado mediante confirmacao explicita.
/// </summary>
public sealed class Fase0EngineFixesTests
{
    [Fact]
    public void ToUnicodeCMap_TraduzEscalarParaCidRealEAcionaNivel3QuandoFaltaGlifo()
    {
        const string cmapText = """
            /CIDInit /ProcSet findresource begin
            12 dict begin
            begincmap
            4 beginbfchar
            <0003> <0054>
            <0007> <004F>
            <0011> <0041>
            <0015> <004C>
            endbfchar
            2 beginbfrange
            <0020> <0029> <0030>
            <0030> <0031> [<0052> <0024>]
            endbfrange
            endcmap
            """;

        var reverseMap = ToUnicodeCMapParser.ParseReverseMap(Encoding.ASCII.GetBytes(cmapText));
        Assert.Equal((ushort)0x0003, reverseMap['T']);
        Assert.Equal((ushort)0x0029, reverseMap['9']);
        Assert.Equal((ushort)0x0031, reverseMap['$']);

        var font = new FontInfo
        {
            ResourceName = "F1",
            BaseFont = "ABCDEE+ArialMT",
            Subtype = "Type0",
            Encoding = "Identity-H",
            HasToUnicode = true,
            UnicodeToCid = reverseMap,
            IsSubset = true,
            IsEmbedded = true,
        };

        var obj = new TextObject
        {
            Id = "p0/t0",
            PageIndex = 0,
            SourceStreamId = "p0/c0",
            OperatorRange = new OperatorRange(10, 30),
            OriginalText = "TOTAL",
            CurrentText = "TOTAL",
            ResourceName = "F1",
            Encoding = "Identity-H",
            Font = font,
            FontSize = 12,
            RawFontSize = 12,
            BoundingBox = new ModelBounds(50, 700, 180, 14),
            Quad = ModelQuad.FromBounds(new ModelBounds(50, 700, 180, 14)),
            TransformMatrix = new ModelMatrix(12, 0, 0, 12, 50, 700),
            EditCapability = EditCapability.Native,
            Confidence = 1.0,
        };

        var engine = new TextEngine();

        // Todos os caracteres de "R$90" existem no CMap subsetado: deve gravar os CIDs reais!
        var planOk = engine.Edit(obj, "R$90");
        Assert.True(planOk.CanApply);
        Assert.Equal(TextEditLevel.Native, planOk.Level);
        Assert.Equal(
            new byte[] { 0x00, 0x30, 0x00, 0x31, 0x00, 0x29, 0x00, 0x20 },
            planOk.EncodedBytes);

        // 'Z' NAO existe no subset: nao pode gravar 0x005A corrompido; precisa acionar Nivel 3!
        var planMissing = engine.Edit(obj, "Z90");
        Assert.Equal(TextEditLevel.FontReconstruction, planMissing.Level);
    }

    [Fact]
    public void SearchIndex_EncontraFrasesMultiPalavraIgnorandoAcentosEPontuacao()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-phrase-search-").FullName;
        try
        {
            using var index = SearchIndex.OpenOrCreate("phrase-test", dir);
            index.InsertPage(0, ["Nota", "de", "Empenho", "2026"]);
            index.InsertPage(1, ["Emitida", "a", "Nota", "Fiscal,", "para", "João", "Aparecido", "da", "Silva."]);

            var nfHits = index.Query("nota fiscal");
            Assert.Single(nfHits);
            Assert.Equal(1, nfHits[0].PageIndex);
            Assert.Equal(2, nfHits[0].WordIndex);
            Assert.Equal(2, nfHits[0].WordCount);

            // Palavras presentes porem nao adjacentes nao formam a frase.
            Assert.Empty(index.Query("nota empenho"));

            // Frase de 4 palavras sem acentos e com prefixo no ultimo token.
            var nomeHits = index.Query("joao aparecido da silv");
            Assert.Single(nomeHits);
            Assert.Equal(1, nomeHits[0].PageIndex);
            Assert.Equal(5, nomeHits[0].WordIndex);
            Assert.Equal(4, nomeHits[0].WordCount);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void CompressionWriter_ComprimePdfComObjStmEReamostragemSemLancar()
    {
        var qpdf = new QpdfTool();
        Assert.True(qpdf.IsAvailable);

        var dir = Directory.CreateTempSubdirectory("pdfstudio-compress-objstm-").FullName;
        try
        {
            var rawPdf = Path.Combine(dir, "raw.pdf");
            var objStmPdf = Path.Combine(dir, "modern-objstm.pdf");
            var compressedPdf = Path.Combine(dir, "compressed.pdf");

            // Cria um PDF de 1 pagina com imagem grande (600x600 px em 100x100 pt => ~432 DPI).
            using (var doc = SKDocument.CreatePdf(rawPdf))
            using (var canvas = doc.BeginPage(595, 842))
            using (var bmp = new SKBitmap(600, 600, SKColorType.Bgra8888, SKAlphaType.Opaque))
            {
                for (var y = 0; y < 600; y++)
                {
                    for (var x = 0; x < 600; x++)
                    {
                        bmp.SetPixel(x, y, new SKColor((byte)((x * 3) & 0xFF), (byte)((y * 5) & 0xFF), 180));
                    }
                }

                using var img = SKImage.FromBitmap(bmp);
                canvas.DrawImage(img, new SKRect(50, 50, 150, 150), SKSamplingOptions.Default);
                doc.EndPage();
                doc.Close();
            }

            // Converte para PDF 1.5+ com /ObjStm e /Type /XRef via qpdf.
            using var gen = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = qpdf.ExecutablePath!,
                ArgumentList = { "--object-streams=generate", rawPdf, objStmPdf },
                UseShellExecute = false,
                CreateNoWindow = true,
            })!;
            gen.WaitForExit();
            Assert.Equal(0, gen.ExitCode);
            Assert.False(SuporteDeGravacao.AvaliarArquivo(objStmPdf).PodeGravar);

            var analyzed = new PdfAnalyzer().Analyze(objStmPdf);
            var resultado = new CompressionWriter().Write(
                objStmPdf, compressedPdf, analyzed.Pages, CompressionProfile.Compact, compact: true);

            Assert.True(resultado.ImagesResampled >= 1);
            Assert.True(File.Exists(compressedPdf));
            Assert.Equal(1, qpdf.PageCount(compressedPdf));
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch
            {
                // Melhor esforço de limpeza em diretório temporário de teste no Windows.
            }
        }
    }

    [Fact]
    public void InserirTextoEmPaginaRotacionada90_PosicionaNoEspacoExibido()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-rot90-insert-").FullName;
        try
        {
            var source = AnalysisTestSupport.CorpusPath("sample-03-rotacionado-90.pdf");
            var output = Path.Combine(dir, "rot90-inserido.pdf");

            var analyzer = new PdfAnalyzer();
            var modelBefore = analyzer.Analyze(source);
            var pageBefore = modelBefore.Pages[0];
            Assert.Equal(90, pageBefore.Rotation);

            var box = new ModelBounds(60, 380, 240, 40);
            var draft = new TextInsertionDraft(
                "TEXTO ROTACIONADO OK",
                "Arial",
                14,
                new ModelColor(255, 200, 20, 20));
            var block = TextInsertionPlanner.BuildBlock(pageBefore, box, draft);
            pageBefore.InsertedTextObjects.Add(block);

            var plans = EditPlanBuilder.CollectDirtyPlans(modelBefore.Pages, new TextEngine());
            Assert.Single(plans);

            new IncrementalPatchWriter().Apply(source, output, plans);

            var modelAfter = analyzer.Analyze(output);
            var inserted = modelAfter.Pages[0].TextObjects
                .FirstOrDefault(t => t.OriginalText.Contains("TEXTO ROTACIONADO OK", StringComparison.Ordinal));

            Assert.NotNull(inserted);
            Assert.InRange(inserted!.BoundingBox.Left, 50, 80);
            Assert.InRange(inserted.BoundingBox.Top, 400, 435);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SalvarPdfAssinado_ExigeConfirmacaoEGravaQuandoConfirmado()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-signed-save-").FullName;
        try
        {
            var signedPdf = Path.Combine(dir, "signed.pdf");
            var outRejected = Path.Combine(dir, "rejected.pdf");
            var outAccepted = Path.Combine(dir, "accepted.pdf");

            File.WriteAllBytes(signedPdf, SyntheticPdf.BuildSignedPage(400, 600));

            var analyzer = new PdfAnalyzer();
            var model = analyzer.Analyze(signedPdf);
            var page = model.Pages[0];
            var draft = new TextInsertionDraft(
                "REVISAO CONFIRMADA",
                "Arial",
                12,
                ModelColor.Black);
            page.InsertedTextObjects.Add(
                TextInsertionPlanner.BuildBlock(page, new ModelBounds(40, 500, 240, 30), draft));

            var plans = EditPlanBuilder.CollectDirtyPlans(model.Pages, new TextEngine());
            Assert.Single(plans);

            var tx = new DocumentSaveTransaction(Path.Combine(dir, "journal"));

            // Sem confirmacao: continua proibido.
            Assert.Throws<NotSupportedException>(() =>
                tx.Save(signedPdf, outRejected, plans, null, [], permitirPerdaDeAssinatura: false));

            // Com confirmacao explicita do usuario: publica com sucesso!
            tx.Save(signedPdf, outAccepted, plans, null, [], permitirPerdaDeAssinatura: true);

            using var savedDoc = PdfDocument.Open(outAccepted);
            Assert.Contains("REVISAO CONFIRMADA", savedDoc.GetPage(1).Text);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
