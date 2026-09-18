using System.Text;
using System.Text.RegularExpressions;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Analysis;
using UglyToad.PdfPig;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S12b — coleta de planos para o Save/SaveAs.
/// </summary>
/// <remarks>
/// <para>
/// O <see cref="EditPlanBuilder"/> e o ponto unico onde a regra "so grava o que
/// o motor consegue aplicar" vive; a UI e o teste usam o mesmo codigo. Estes
/// testes rodam sem WPF: analisam um PDF do corpus (copia temporaria, fora do
/// cache), mudam <see cref="TextObject.CurrentText"/> e conferem a gravacao
/// incremental ponta a ponta (PdfPig + PDFium). O teste de save encadeado
/// simula o que o <c>MainViewModel</c> faz — reanalisar o arquivo gravado antes
/// do proximo Save — e prova que offsets velhos nao corrompem o arquivo.
/// </para>
/// </remarks>
public sealed class EditPlanBuilderTests
{
    private static readonly Encoding Latin1 = Encoding.Latin1;
    private static readonly Regex TopLevel = new(@"^p\d+/c\d+$", RegexOptions.Compiled);

    // ----------------------------------------------------------- apoio ----

    private static (string tempPath, PdfDocumentModel model) AnalyzeTempCopy(string corpusFileName)
    {
        var temp = Path.GetTempFileName();
        File.Copy(AnalysisTestSupport.CorpusPath(corpusFileName), temp, overwrite: true);
        var model = new PdfAnalyzer().Analyze(temp);
        return (temp, model);
    }

    private static string ExtractText(string path)
    {
        using var doc = PdfDocument.Open(path);
        return string.Join(" ", doc.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text));
    }

    private static TextObject? FindNativeTopLevel(PdfDocumentModel model, TextEngine engine)
    {
        foreach (var page in model.Pages)
        {
            foreach (var obj in page.TextObjects)
            {
                if (obj.IsReliable
                    && obj.EditCapability == EditCapability.Native
                    && TopLevel.IsMatch(obj.SourceStreamId)
                    && engine.Edit(obj, "X").CanApply)
                {
                    return obj;
                }
            }
        }

        return null;
    }

    // ------------------------------------------------------------ casos ----

    [Fact]
    public void CollectDirtyPlans_DeObjetoModificado_RetornaPlanoAplicavel()
    {
        var (temp, model) = AnalyzeTempCopy("sample-01-texto-1pagina.pdf");
        try
        {
            var target = FindNativeTopLevel(model, new TextEngine())
                ?? throw new InvalidOperationException("sample-01.pdf sem objeto Native top-level");

            target.CurrentText = "X";
            var plans = EditPlanBuilder.CollectDirtyPlans(model.Pages, new TextEngine());

            var plan = Assert.Single(plans);
            Assert.True(plan.CanApply);
            Assert.Equal(target.Id, plan.State.ObjectId);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    [Fact]
    public void CollectDirtyPlans_IgnoraObjetoNaoAplicavel()
    {
        var found = false;
        foreach (var corpusFile in AnalysisTestSupport.CorpusFiles)
        {
            var (temp, model) = AnalyzeTempCopy(Path.GetFileName(corpusFile));
            try
            {
                TextObject? notNative = null;
                foreach (var page in model.Pages)
                {
                    foreach (var obj in page.TextObjects)
                    {
                        if (!obj.IsNativelyEditable && obj.OriginalText.Length > 0)
                        {
                            notNative = obj;
                            break;
                        }
                    }

                    if (notNative is not null) break;
                }

                if (notNative is null) continue;

                // O usuario editou, mas o motor nao consegue aplicar: o plano
                // nao deve ser produzido (senao o writer receberia zero planos
                // e lancaria). E exatamente o que o Save guarda.
                notNative.CurrentText = notNative.OriginalText + "!";
                var plans = EditPlanBuilder.CollectDirtyPlans(model.Pages, new TextEngine());
                Assert.Empty(plans);
                found = true;
                return;
            }
            finally
            {
                File.Delete(temp);
            }
        }

        Assert.True(found, "corpus sem objeto nao-Native para o teste de guarda");
    }

    [Fact]
    public void DocumentoReal_ColetaESalva_PdfPigEPdfiumLeem()
    {
        var engine = new TextEngine();
        var found = false;

        foreach (var corpusFile in AnalysisTestSupport.CorpusFiles)
        {
            var (temp, model) = AnalyzeTempCopy(Path.GetFileName(corpusFile));
            try
            {
                TextObject? chosen = null;
                foreach (var page in model.Pages)
                {
                    foreach (var obj in page.TextObjects)
                    {
                        if (obj.IsReliable
                            && obj.EditCapability == EditCapability.Native
                            && TopLevel.IsMatch(obj.SourceStreamId)
                            && engine.Edit(obj, "OK").CanApply)
                        {
                            chosen = obj;
                            break;
                        }
                    }

                    if (chosen is not null) break;
                }

                if (chosen is null) continue;

                chosen.CurrentText = "OK";
                var plans = EditPlanBuilder.CollectDirtyPlans(model.Pages, engine);
                if (plans.Count == 0) continue;

                var originalBytes = File.ReadAllBytes(AnalysisTestSupport.CorpusPath(Path.GetFileName(corpusFile)));

                try
                {
                    new IncrementalPatchWriter().Apply(temp, temp, plans);
                }
                catch (NotSupportedException)
                {
                    continue; // PDF fora do MVP (ObjStm, xref stream, ...): proximo.
                }

                var text = ExtractText(temp);
                Assert.Contains("OK", text);

                using var pdfium = new PdfiumDocumentService().Open(temp);
                Assert.True(pdfium.PageCount > 0);

                // Prefixo original permanece byte-identico.
                var saved = File.ReadAllBytes(temp);
                var prefix = new byte[originalBytes.Length];
                Array.Copy(saved, prefix, originalBytes.Length);
                Assert.Equal(originalBytes, prefix);
                found = true;
                return;
            }
            finally
            {
                File.Delete(temp);
            }
        }

        Assert.True(found, "nenhum PDF do corpus editavel pela S12b");
    }

    [Fact]
    public void SaveEncadeado_ComReanalise_NaoCorrompe()
    {
        var engine = new TextEngine();
        var found = false;

        foreach (var corpusFile in AnalysisTestSupport.CorpusFiles)
        {
            var (temp, model) = AnalyzeTempCopy(Path.GetFileName(corpusFile));
            try
            {
                var chosen = FindNativeTopLevel(model, engine);
                if (chosen is null) continue;

                var originalBytes = File.ReadAllBytes(AnalysisTestSupport.CorpusPath(Path.GetFileName(corpusFile)));

                // --- Save 1: usa os offsets do modelo original ---
                chosen.CurrentText = "EDIT1";
                var plans1 = EditPlanBuilder.CollectDirtyPlans(model.Pages, engine);
                if (plans1.Count == 0) continue;

                try
                {
                    new IncrementalPatchWriter().Apply(temp, temp, plans1);
                }
                catch (NotSupportedException)
                {
                    continue;
                }

                Assert.Contains("EDIT1", ExtractText(temp));

                // --- Save 2: reanalisa o arquivo ja gravado (como faz o
                // MainViewModel apos salvar) para obter offsets frescos ---
                var model2 = new PdfAnalyzer().Analyze(temp);
                TextObject? chosen2 = null;
                foreach (var page in model2.Pages)
                {
                    foreach (var obj in page.TextObjects)
                    {
                        if (obj.Id == chosen.Id
                            && obj.EditCapability == EditCapability.Native
                            && TopLevel.IsMatch(obj.SourceStreamId))
                        {
                            chosen2 = obj;
                            break;
                        }
                    }

                    if (chosen2 is not null) break;
                }

                if (chosen2 is null) continue;

                chosen2.CurrentText = "EDIT2";
                var plans2 = EditPlanBuilder.CollectDirtyPlans(model2.Pages, engine);
                if (plans2.Count == 0) continue;

                new IncrementalPatchWriter().Apply(temp, temp, plans2);

                // O texto final e o da ultima etapa; o anterior foi substituido.
                var finalText = ExtractText(temp);
                Assert.Contains("EDIT2", finalText);
                Assert.DoesNotContain("EDIT1", finalText);

                // PDFium continua abrindo e o prefixo original segue intacto.
                using var pdfium = new PdfiumDocumentService().Open(temp);
                Assert.True(pdfium.PageCount > 0);

                var saved = File.ReadAllBytes(temp);
                var prefix = new byte[originalBytes.Length];
                Array.Copy(saved, prefix, originalBytes.Length);
                Assert.Equal(originalBytes, prefix);
                found = true;
                return;
            }
            finally
            {
                File.Delete(temp);
            }
        }

        Assert.True(found, "nenhum PDF do corpus editavel para o save encadeado");
    }
}
