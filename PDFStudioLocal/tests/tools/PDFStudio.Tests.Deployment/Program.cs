using System.IO;
using System.Reflection;
using System.Security.Cryptography.Pkcs;
using PDFStudio.Analysis;
using PDFStudio.Batch;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.Core.Forms;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Redaction;
using PDFStudio.Core.Signatures;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;
using UglyToad.PdfPig;

if (args is ["--print-proof", var printSource, var queue, var grouped])
{
    if (!queue.StartsWith("PDFStudio-QA-", StringComparison.Ordinal) || !bool.TryParse(grouped, out var collate)) return 2;
    await PDFStudio.Core.Compliance.PrintLayoutWriter.SendToPrinterAsync(printSource,
        new(Pages: "2-3", Copies: 2, Collate: collate), queue, default);
    return 0;
}
if (args is ["--windows-print-proof", var printFolder, var proofQueue])
{
    if (!proofQueue.StartsWith("PDFStudio-QA-", StringComparison.Ordinal) || Environment.UserName != "WDAGUtilityAccount") return 2;
    await DesktopProof.CheckWindowsPrinter(printFolder, proofQueue);
    return 0;
}
if (args is ["--printer-options-proof", var optionsFolder])
{
    await DesktopProof.CheckWindowsPrinter(optionsFolder, "Microsoft Print to PDF", submit: false);
    return 0;
}

if (args.Length < 2 || args.Length > 3) return 2;
Console.OutputEncoding = new System.Text.UTF8Encoding(false);
var input = Path.GetFullPath(args[0]);
var output = Path.GetFullPath(args[1]);
Environment.SetEnvironmentVariable("PDFSTUDIO_DATA_ROOT", Path.Combine(output, "perfil-qa"));
try
{
    if (args.Length == 3 && args[2] == "--type-drafts")
    {
        await DesktopProof.OnDispatcher(() => RecoveryProof.TypeInTwoTabs(input, output));
        return 0;
    }
    if (args.Length == 3 && args[2] == "--recover-only")
    {
        await RecoveryProof.VerifyAsync(input, output);
        return 0;
    }
    if (args.Length == 3 && args[2] == "--desktop-only")
    {
        await DesktopProof.VerifyAsync(Sample("reflow-scaled-form.pdf"), output);
        Console.WriteLine("O editor desktop integrado girou e salvou o PDF.");
        return 0;
    }
    var crypto = typeof(SignedCms).Assembly;
    if (Environment.GetEnvironmentVariable("PDFSTUDIO_QA_GUEST_ONLY") == "1")
    {
        WindowsIdentityProof.Verify(Sample("reflow-scaled-form.pdf"), output);
        Console.WriteLine("Identidade local criada, certificado público exportado e assinatura validada usando o repositório pessoal do Windows convidado");
        await DesktopProof.OnDispatcher(() => ScreenCaptureProof.VerifyAsync(output));
        Console.WriteLine("Captura de tela do Windows convidado recortada com as cores e os limites da janela de ensaio");
        await DesktopProof.CheckDocumentClipboard(Sample("texto.pdf"));
        Console.WriteLine("Seleção de texto copiada como Unicode e HTML formatado e imagem copiada como bitmap e PNG transparente na área de transferência do Windows");
        string markdown = Path.Combine(output, "folha.md");
        File.WriteAllText(markdown, "# Título\n\n**Concluído** com o selo abaixo.\n\n![selo](selo.png)\n");
        using (var stamp = new SkiaSharp.SKBitmap(18, 10))
        using (var image = File.Create(Path.Combine(output, "selo.png")))
        {
            stamp.Erase(SkiaSharp.SKColors.DarkGreen);
            stamp.Encode(image, SkiaSharp.SKEncodedImageFormat.Png, 100);
        }
        string markupPdf = Path.Combine(output, "folha.pdf");
        var converted = new PDFStudio.Office.LibreOfficeConverter().ConvertToPdf(markdown, markupPdf);
        Require(File.Exists(markupPdf), converted.ToString()!);
        string markupXml = Path.Combine(output, "folha.xml");
        AccessibleReadingPage.ExportXml(markupPdf, markupXml, true, default);
        var xml = System.Xml.Linq.XDocument.Load(markupXml);
        using var extracted = SkiaSharp.SKBitmap.Decode(Convert.FromBase64String(xml.Descendants("image").Single().Value));
        Require(xml.Descendants("content").Single().Value.Contains("Concluído", StringComparison.Ordinal) &&
            extracted.Width == 18 && extracted.Height == 10 && extracted.GetPixel(8, 4) == SkiaSharp.SKColors.DarkGreen,
            "A conversão de Markdown em PDF e XML perdeu o texto ou a imagem.");
        Console.WriteLine("Markdown convertido em PDF e XML com texto e pixels da imagem local preservados");
    }
    var version = crypto.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
    Require(Version.TryParse(version?.Split('+', '-')[0], out var library) && library >= new Version(10, 0, 15) &&
        Path.GetFullPath(crypto.Location).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase),
        "A biblioteca criptográfica atualizada não veio do instalador.");
    var timestamp = PdfDigitalSigner.VerifyPdfSignatures(Sample("rfc3161-document.pdf")).Single();
    Require(timestamp.IsValid && timestamp.Timestamp.HasValue && timestamp.CoversCurrentRevision && timestamp.TrustedByWindows == false,
        "Falha ao verificar carimbo do tempo no Windows limpo.");
    Console.WriteLine("Carimbo RFC 3161 externo validado com a biblioteca criptográfica do instalador");

    var pt = SpellingLanguage.Available().Single(l => l.Code == "pt-BR");
    var error = SpellingDictionary.Next(pt, "O projetoo foi aprovado.", 0, default);
    Require(error?.Word == "projetoo" && error.Suggestions.Contains("projeto"), "O dicionário instalado não corrigiu a palavra em português.");
    SpellingDictionary.Add(pt, "Zulpramerix");
    Require(SpellingDictionary.Next(pt, "Zulpramerix", 0, default) is null, "O dicionário pessoal não guardou a palavra.");
    Console.WriteLine("Ortografia brasileira e dicionário pessoal testados sem pacote de idioma externo");

    var drawingSource = Sample("inherited-crop-shared-paths.pdf");
    var drawingModel = new PdfAnalyzer().Analyze(drawingSource);
    var sheet = drawingModel.Pages[1];
    var clipSource = Sample("arrange-text-image.pdf");
    var clipPage = new PdfAnalyzer().Analyze(clipSource).Pages[0];
    var chosen = (await PdfObjectClipboard.ReadPageAsync(clipSource, clipPage, default))
        .Where(item => item.Label == "ALFA" || item.Kind == "image").ToArray();
    Require(chosen.Length == 2, "A seleção mista não aparece na página.");
    using (var clip = await PdfObjectClipboard.CopyAsync(clipSource, clipPage, chosen, null, default))
    {
        var clipboardOutput = Path.Combine(output, "colagem-com-fonte.pdf");
        var pasteCentre = new ModelPoint(sheet.WidthPt / 2, sheet.HeightPt / 2);
        await clip.PasteAsync(drawingSource, sheet, pasteCentre, true, clipboardOutput, default);
        var pasted = new PdfAnalyzer().Analyze(clipboardOutput).Pages;
        var word = pasted[1].TextObjects.Single(t => t.OriginalText == "ALFA");
        Require(pasted[1].ImageObjects.Count == 1 && pasted[0].ImageObjects.Count == 0 &&
            pasted.All(page => page.TextObjects.All(t => t.OriginalText != "BETA")) &&
            word.Font?.BaseFont == clipPage.TextObjects.Single(t => t.OriginalText == "ALFA").Font?.BaseFont &&
            word.BoundingBox.Left >= -.01 && word.BoundingBox.Right <= sheet.WidthPt + .01,
            "A colagem na página girada alterou os objetos, a fonte ou o destino.");
    }
    Console.WriteLine("Texto e imagem copiados entre PDFs e conferidos como objetos independentes na página girada");
    var vector = sheet.VectorPaths.Single(v => v.IsStroked);
    Require(sheet.WidthPt == 190 && sheet.HeightPt == 220 && sheet.CropBox == new ModelBounds(5,6,220,190),
        "A edição não respeitou o recorte herdado na página girada.");
    new VectorPathEdit(sheet, vector, new VectorAppearance(LeftOffset: 17, BottomOffset: -11, ScaleX: 1.2,
        Fill: ModelColor.FromRgb(0,1,0))).Execute();
    var drawingOutput = Path.Combine(output, "desenho-vetorial.pdf");
    new IncrementalPatchWriter().Apply(drawingSource, drawingOutput, EditPlanBuilder.CollectDirtyPlans(drawingModel.Pages, new TextEngine(), true));
    using (var beforeDrawing = new PdfiumDocumentService().Open(drawingSource))
    using (var afterDrawing = new PdfiumDocumentService().Open(drawingOutput))
    using (var untouchedBefore = beforeDrawing.RenderPage(0, 1))
    using (var untouchedAfter = afterDrawing.RenderPage(0, 1))
    using (var painted = afterDrawing.RenderPage(1, 1))
    {
        var b = vector.EditedBounds;
        Require(untouchedBefore.GetPixelSpan().SequenceEqual(untouchedAfter.GetPixelSpan()) &&
            painted.GetPixel((int)b.CenterX, (int)(sheet.HeightPt - b.CenterY)) == new SkiaSharp.SKColor(0,255,0),
            "O desenho editado ou o conteúdo que as duas páginas compartilhavam foi deslocado.");
    }
    Console.WriteLine("Desenho vetorial movido, redimensionado e recolorido na página girada com recorte herdado e pixels da outra página preservados");

    var layoutPath = Path.Combine(output, "layout.pdf");
    File.Copy(Sample("arrange-text-image.pdf"), layoutPath, true);
    var layoutModel = new PdfAnalyzer().Analyze(layoutPath);
    new ArrangePageObjectsCommand(PageLayoutItem.Read(layoutModel.Pages[0]), ObjectArrangement.HorizontalSpacing).Execute();
    new IncrementalPatchWriter().Apply(layoutPath, layoutPath, EditPlanBuilder.CollectDirtyPlans(layoutModel.Pages, new TextEngine()));
    var arranged = PageLayoutItem.Read(new PdfAnalyzer().Analyze(layoutPath).Pages[0]).OrderBy(i => i.Bounds.Left).ToArray();
    Require(arranged.Length == 3 && Math.Abs((arranged[2].Bounds.Left - arranged[1].Bounds.Right) -
        (arranged[1].Bounds.Left - arranged[0].Bounds.Right)) < .02, "Os espaços entre textos e imagem não foram preservados.");
    Console.WriteLine("Distribuição de textos e imagem com espaços iguais preservada no PDF reaberto");

    var source = Sample("repeated-nested-forms.pdf");
    var edited = Path.Combine(output, "edicao-nativa.pdf");
    var model = new PdfAnalyzer().Analyze(source);
    var text = model.Pages[0].TextObjects.Where(t => t.OriginalText == "ORIGINAL").ElementAt(1);
    text.CurrentText = "EDITADO";
    text.MoveOffset = new ModelPoint(20, -60);
    var plans = EditPlanBuilder.CollectDirtyPlans(model.Pages, new TextEngine());
    new IncrementalPatchWriter().Apply(source, edited, plans);
    using (var actual = new PdfiumDocumentService().Open(edited))
    using (var reference = new PdfiumDocumentService().Open(Sample("repeated-nested-forms-expected.pdf")))
    {
        for (int i = 0; i < 2; i++)
        {
            using var page = actual.RenderPage(i, 2);
            using var equivalent = reference.RenderPage(i, 2);
            Require(page.GetPixelSpan().SequenceEqual(equivalent.GetPixelSpan()), $"Edição alterou pixels inesperados na página {i + 1}.");
        }
    }
    Console.WriteLine("Edição e movimentação nativas de texto repetido verificadas pixel a pixel em duas páginas");

    var formSource = Sample("form-button-states.pdf");
    var formCopy = Path.Combine(output, "formulario-achatado.pdf");
    var formPages = new PdfAnalyzer().Analyze(formSource).Pages;
    var widgets = AcroFormEngine.ReadFields(formSource);
    foreach (var widget in widgets) formPages[widget.PageIndex].FormFields.Add(widget);
    var radio = widgets.Single(w => w.OnState == "Correio");
    new UpdateFormFieldCommand(radio, "", true, widgets.Where(w => w.Name == radio.Name).ToArray()).Execute();
    new FlattenFormFieldsCommand(widgets).Execute();
    new IncrementalPatchWriter().ApplyPageOverlaysAndOutlines(formSource, formCopy, formPages);
    Require(AcroFormEngine.ReadFields(formCopy).Count == 0, "O formulário ainda contém widgets depois de achatar.");
    using (var flat = new PdfiumDocumentService().Open(formCopy))
    using (var first = flat.RenderPage(0, 1))
    using (var second = flat.RenderPage(1, 1))
        Require(first.GetPixel(40, 110).Red is >= 224 and <= 234 &&
            second.GetPixel(40, 110) == SkiaSharp.SKColors.Red, "A aparência personalizada perdeu a seleção.");
    Console.WriteLine("Grupo de botões de duas páginas mantém a aparência original após a seleção e o achatamento");

    var fontSource = Sample("form-private-font.pdf");
    var fontCopy = Path.Combine(output, "campo-com-fonte-incorporada.pdf");
    var fontPages = new PdfAnalyzer().Analyze(fontSource).Pages;
    var name = AcroFormEngine.ReadFields(fontSource).Single();
    fontPages[0].FormFields.Add(name);
    new UpdateFormFieldCommand(name, "ΩÁ", false).Execute();
    new FlattenFormFieldsCommand([name]).Execute();
    new IncrementalPatchWriter().ApplyPageOverlaysAndOutlines(fontSource, fontCopy, fontPages);
    using (var document = PdfDocument.Open(fontCopy))
    {
        var letters = document.GetPage(1).Letters;
        Require(string.Concat(letters.Select(l => l.Value)) == "ΩÁΩÁ" && letters.All(l => l.FontName == "StudioQATriangles"),
            "O formulário perdeu o texto Unicode ou a fonte privada do documento.");
    }
    Console.WriteLine("Preenchimento Unicode com a fonte privada incorporada sem instalação no Windows");

    var redacted = Path.Combine(output, "tarja-nativa.pdf");
    RedactedPdfPublication.PublishAreas(edited, redacted, [new(0, 0.0, 0.0, 0.9, 0.9)], default);
    using (var extracted = PdfDocument.Open(redacted))
    using (var visible = new PdfiumDocumentService().Open(redacted))
    using (var page = visible.RenderPage(0, 1))
    {
        Require(extracted.GetPage(1).Letters.Count == 0 && extracted.Structure.Trailer.PreviousCrossReferenceOffset is null &&
            page.GetPixel(page.Width / 2, page.Height / 2) == SkiaSharp.SKColors.Black, "A tarja nativa não foi incorporada à cópia.");
    }
    Console.WriteLine("Tarja gravada na imagem sem texto anterior nem revisão anterior na cópia publicada");

    using (var ocr = new PDFStudio.OCR.RapidOcrEngine(
        PDFStudio.OCR.OcrModelSet.FromDirectory(Path.Combine(AppContext.BaseDirectory, "models", "ocr")),
        new PDFStudio.OCR.OcrEngineOptions { IntraOpThreads = 1, InterOpThreads = 1 }))
    {
        var searchable = Path.Combine(output, "publicacao-pesquisavel.pdf");
        RedactedPdfPublication.PublishAreas(Sample("redaction-searchable.pdf"), searchable, [new(0, .01, .6, .99, .98)], default,
            (bitmap, page, token) => ocr.Recognize(bitmap, page, ct: token));
        using var reopened = PdfDocument.Open(searchable);
        string visible = string.Concat(reopened.GetPage(1).Letters.Select(l => l.Value));
        Require(visible.Contains("PUBLIC") && !visible.Contains("SEGREDO") && !visible.Contains("4827") &&
            reopened.Structure.Trailer.PreviousCrossReferenceOffset is null, "A publicação pesquisável contém dados indevidos.");
    }
    Console.WriteLine("OCR local pesquisa o texto visível da publicação com tarjas no Windows limpo");

    var original = Sample("redaction-searchable.pdf");
    var matches = PdfTextRegionSearch.Find(original, "SEGREDO 4827", 4, false, default);
    Require(matches.Count == 1, "A marca parcial não foi localizada.");
    var partial = Path.Combine(output, "tarja-parcial.pdf");
    RedactedPdfPublication.PublishAreas(original, partial, matches.SelectMany(RedactedPdfPublication.Area.FromMatch).ToArray(), default);
    var combined = BatchPlanner.Plan([partial, original], BatchOperation.Mesclar, output).Items.Single();
    Require((await BatchRunner.RunAsync([combined], BatchOperations.Mesclar)).Ok, "A mesclagem em lote falhou.");
    var ocrItem = BatchPlanner.Plan([combined.OutputPath], BatchOperation.Ocr, Path.Combine(output, "ocr")).Items.Single();
    var report = await BatchRunner.RunAsync([ocrItem], BatchOcr.Create(PDFStudio.OCR.OcrRecognitionProfile.Default));
    Require(report.Ok, report.ToDisplayText());
    using (var recognized = PdfDocument.Open(ocrItem.OutputPath))
    {
        var first = recognized.GetPage(1).Text;
        Require(recognized.NumberOfPages == 2 && first.Contains("PUBLIC") && first.Contains("4827") &&
            !first.Contains("SEGREDO") && recognized.GetPage(2).Text.Contains("SEGREDO 4827"),
            "A tarja parcial, a ordem das páginas ou o OCR no documento misto divergiram.");
    }
    Console.WriteLine("Tarja com quatro caracteres visíveis, mesclagem em ordem e OCR em lote das páginas digitalizadas");

    using (var reader = new PdfiumDocumentService().Open(original))
    using (var render = reader.RenderRegion(0, 32, new SkiaSharp.SKRectI(770, 800, 1538, 1568), default))
        Require(render.Width == 768 && render.Height == 768 && render.Bytes.Any(value => value < 128),
            "A região ampliada não contém os glifos da página.");
    Console.WriteLine("Renderização de uma região a 3200% com os componentes do instalador");

    var control = Sample("rotated-preflight-image.pdf");
    var issues = new PrintInspectionProfile { MinimumImagePpi = 150, MinimumTextPt = 12 }.Inspect(control);
    Require(issues.Count == 3 && issues.Any(s => s.Contains("100 ppi")) && issues.Any(s => s.Contains("Helvetica")),
        "Inspeção de fontes e resolução de imagem divergente.");
    var members = PdfPortfolio.ReadContents(Sample("portfolio-schema.pdf"), default);
    Require(members.Members.Count == 2 && members.Members[0].Name == "b.txt" && members.Members[0].Folder == "Dados" &&
        members.Members[0].Details.Contains("Nota 12"), "Os metadados do portfólio divergiram.");
    Console.WriteLine("Perfil de impressão e portfólio com hierarquia e ordenação numérica conferidos");

    var sourceForm = Sample("reflow-scaled-form.pdf");
    var forms = new PdfAnalyzer().Analyze(sourceForm);
    forms.Pages[0].TextObjects.First().CurrentText = "UM DIA TRES";
    var spaced = Path.Combine(output, "texto-recomposto.pdf");
    new IncrementalPatchWriter().Apply(sourceForm, spaced, EditPlanBuilder.CollectDirtyPlans(forms.Pages, new TextEngine()));
    var lines = new PdfAnalyzer().Analyze(spaced).Pages[0].TextObjects;
    Require(lines.Count == 3 && lines[0].OriginalText == "UM DIA" && lines[1].OriginalText == "TRES" &&
        lines[2].OriginalText == "EXEMPLO" && Math.Abs(lines[0].TransformMatrix.F - lines[1].TransformMatrix.F - 19.5) < .001,
        "A recomposição alterou a entrelinha ou a segunda ocorrência do bloco.");
    Console.WriteLine("Entrelinha de 19,5 pt preservada após editar um bloco de texto compartilhado");
    await RecoveryProof.VerifyAsync(input, output);
    Console.WriteLine("Dois textos ainda em digitação recuperados após encerrar o processo e salvos em cópias independentes");

    var geographic = Path.Combine(output, "mapa-offline.pdf");
    await GeospatialMap.ImportAsync(Sample("utm-sirgas23s.jp2"), geographic, default);
    var map = await GeospatialMap.OpenAsync(geographic, 1, default);
    var centre = await map.ReadAsync(50, 50, default);
    var distance = await GeospatialMap.MeasureAsync([new(0, 0, 0, 0), new(0, 0, 1, 0)], default);
    Require(Math.Abs(centre.Latitude + 23.5058631) < .000001 && Math.Abs(centre.Longitude + 46.6600482) < .000001 &&
        Math.Abs(distance.LengthMetres - 111319.491) < .001, "Falha na importação do mapa ou na medição geodésica local.");
    Console.WriteLine("JPEG 2000 convertido em PDF geográfico com coordenadas e distância conferidas sem rede");
    await DesktopProof.VerifyAsync(Sample("reflow-scaled-form.pdf"), output);
    Console.WriteLine("PdfCraft desktop incorporado à janela do PDF Studio girou e salvou uma página pelo editor instalado");
    return 0;
}
catch (Exception ex)
{
    File.WriteAllText(Path.Combine(output, "deployment-error.txt"), ex.ToString());
    Console.Error.WriteLine(ex);
    return 1;
}

string Sample(string file) => Path.Combine(input, file);
static void Require(bool value, string message) { if (!value) throw new InvalidDataException(message); }
