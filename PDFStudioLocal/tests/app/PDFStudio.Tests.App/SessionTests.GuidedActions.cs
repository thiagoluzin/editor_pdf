using System.IO;
using System.Text;
using PDFStudio.App;
using PDFStudio.Core.Pdf;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task ActionEditorButtonsSaveTheChosenStepOrderAndKeepAnInvalidDraftOpen() => Sta(async () =>
    {
        using var f = new Fixture();
        var window = new GuidedActionsWindow(f.Folder) { Left = -16000, Top = -16000, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        try
        {
            static void Click(System.Windows.Window host, string name) =>
                Descendants<System.Windows.Controls.Button>(host).Single(b => Equals(b.Content, name))
                    .RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            async Task Fill()
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                GuidedActionEditor? editor;
                while ((editor = window.OwnedWindows.OfType<GuidedActionEditor>().FirstOrDefault()) == null) await Task.Delay(15, deadline.Token);
                try
                {
                    editor.ActionName.Text = "Numerar páginas";
                    Click(editor, "Salvar ação");
                    Assert.Contains("etapa", editor.Status.Text);
                    Click(editor, "Adicionar etapa");
                    editor.UpdateLayout();
                    Descendants<System.Windows.Controls.ComboBox>(editor.Steps).Single().SelectedValue = "set_title";
                    Descendants<System.Windows.Controls.TextBox>(editor.Steps).Single().Text = "Dossiê";
                    Click(editor, "Salvar ação");
                    Assert.Contains("nome", editor.Status.Text);
                    Assert.True(editor.IsVisible);
                    editor.ActionName.Text = "Meu dossiê";
                    Click(editor, "Adicionar etapa");
                    Click(editor, "Subir");
                    Click(editor, "Salvar ação");
                }
                finally { if (editor.IsVisible) editor.Close(); }
            }
            var fill = Fill();
            Click(window, "Nova");
            await fill;
            var saved = (GuidedActionsWindow.Entry)window.Actions.SelectedItem;
            Assert.Equal("Meu dossiê", saved.Name);
            Assert.Equal(new[] { new GuidedStep("reduce_file_size"), new GuidedStep("set_title","Dossiê") }, GuidedAction.Read(saved.Path!).Steps);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task GuidedPromptsAskForEachFileAndSkippingOrCancelingDoesNotPublishPartialStages() => Sta(async () =>
    {
        using var f = new Fixture();
        string third = Path.Combine(f.Folder,"terceiro.pdf"), output = Directory.CreateDirectory(Path.Combine(f.Folder,"saída")).FullName;
        File.Copy(f.Source, third);
        var window = new GuidedActionsWindow(Path.Combine(f.Folder,"ações")) { Left = -16000, Top = -16000, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        try
        {
            window.Store(new("Conferência", [new("set_title","Rascunho"), new("instruction","Conferir o nome do cliente"),
                new("set_title", null, true)]));
            window.Destination.Text = output;
            window.AddInputs([f.Source, f.Other, third]);
            async Task Respond()
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                foreach (var (source, button, answer) in new[] { (f.Source,"Continuar",""), (f.Source,"Continuar","Arquivo final"),
                    (f.Other,"Pular este PDF",""), (third,"Cancelar lote","") })
                {
                    GuidedStepPrompt? prompt;
                    while ((prompt = window.OwnedWindows.OfType<GuidedStepPrompt>().FirstOrDefault(p => p.IsVisible)) == null)
                        await Task.Delay(20, timeout.Token);
                    try
                    {
                        Assert.Equal(source, prompt.SourceFile.Text);
                        if (answer.Length == 0) Assert.Equal("Conferir o nome do cliente",prompt.Message.Text);
                        else
                        {
                            Assert.False(prompt.Continue.IsEnabled);
                            prompt.Answer.Text = answer;
                            Assert.True(prompt.Continue.IsEnabled);
                        }
                        var selected = Descendants<System.Windows.Controls.Button>(prompt).Single(b => Equals(b.Content, button));
                        if (selected.IsCancel) prompt.DialogResult = false;
                        else selected.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    }
                    catch
                    {
                        window.Stop.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                        throw;
                    }
                    finally { if (prompt.IsVisible) prompt.Close(); }
                    await Task.Delay(10, timeout.Token);
                }
            }
            var responses = Respond();
            await window.RunAsync();
            await responses;
            var jobs = window.Files.Items.Cast<GuidedActionsWindow.Job>().ToArray();
            Assert.Equal("Pulado", jobs[1].Result);
            Assert.Equal("Cancelado", jobs[2].Result);
            Assert.Equal(jobs[0].Result, Assert.Single(Directory.GetFiles(output)));
            Assert.Empty(Directory.GetDirectories(output));
            using var rendered = PdfDocument.Open(jobs[0].Result);
            Assert.Equal("Arquivo final", rendered.Information.Title);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task GuidedJavaScriptStepUpdatesTheNamedFieldInTheCopy() => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        var original = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] /DR << /Font << /Helv 5 0 R >> >> /DA (/Helv 12 Tf 0 g) >> >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 180 100] /Resources <<>> /Annots [4 0 R] >>")),
            (4,B("<< /Type /Annot /Subtype /Widget /FT /Tx /T (Revisor) /V (Inicial) /Rect [10 10 100 30] /P 3 0 R /F 4 >>")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"))
        ]);
        File.WriteAllBytes(f.Source, original);
        var action = new GuidedAction("Preencher revisor", [new("run_javascript","this.getField('Revisor').value = 'Conferido';")]);
        var output = await action.ApplyToCopyAsync(f.Source, f.Folder, default);
        var fields = System.Text.Json.Nodes.JsonNode.Parse(await ReadQpdfAsync("--json","--json-key=acroform",output))!["acroform"]!["fields"]!.AsArray();
        Assert.Equal("u:Conferido", (string?)Assert.Single(fields)!["value"]);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Theory]
    [InlineData("Arquivar documentos em PDF/A-2b")]
    [InlineData("Preparar para publicação na web")]
    public Task ArchiveAndWebActionsProduceValidatedCopiesWithOriginalTextInPageOrder(string name) => Sta(async () =>
    {
        using var f = new Fixture();
        var original = File.ReadAllBytes(f.Source);
        var action = GuidedAction.BuiltIns.Single(a => a.Name == name);
        string output = await action.ApplyToCopyAsync(f.Source, f.Folder, default);
        if (name.StartsWith("Arquivar"))
            Assert.True(PDFStudio.Core.Compliance.PdfAEngine.Validate(output, "PDF/A-2b").IsCompliant);
        else
        {
            Assert.Contains("/Linearized", Encoding.ASCII.GetString(File.ReadAllBytes(output).Take(1024).ToArray()));
            Assert.DoesNotContain("not linearized", await ReadQpdfAsync("--check-linearization", output));
        }
        using var input = PdfDocument.Open(f.Source);
        using var result = PdfDocument.Open(output);
        Assert.Equal(input.NumberOfPages, result.NumberOfPages);
        for (int page = 1; page <= input.NumberOfPages; page++)
            Assert.Equal(input.GetPage(page).Text.Trim(), result.GetPage(page).Text.Trim());
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task SavedGuidedActionsCanBeEditedExchangedAndRunOnSeveralFilesWithoutOverwritingInputs() => Sta(async () =>
    {
        using var f = new Fixture();
        string library = Path.Combine(f.Folder, "ações"), otherLibrary = Path.Combine(f.Folder, "outras ações");
        string copy = Directory.CreateDirectory(Path.Combine(f.Folder, "originais")).FullName;
        string sameName = Path.Combine(copy, Path.GetFileName(f.Source));
        File.Copy(f.Other, sameName);
        string broken = Path.Combine(f.Folder,"danificado.pdf");
        File.WriteAllText(broken, "PDF incompleto");
        var originals = new[] { f.Source, sameName, broken }.ToDictionary(p => p, File.ReadAllBytes);
        var window = new GuidedActionsWindow(library);
        var initial = new GuidedAction("Para o arquivo", [new("set_title","Primeiro")]);
        var editor = new GuidedActionEditor(initial, action => window.Store(action));
        editor.Append(new("set_title", "Último"));
        editor.MoveSelected(-1);
        window.Store(editor.ReadAction());
        editor.Close();
        var old = (GuidedActionsWindow.Entry)window.Actions.SelectedItem;
        window.Store(old.Action with { Name = "Processo jurídico" }, old);
        Assert.Throws<IOException>(() => window.Store(initial, old));
        var edited = (GuidedActionsWindow.Entry)window.Actions.SelectedItem;
        string exchange = Path.Combine(f.Folder, "arquivo.pdfacao");
        edited.Action.Write(exchange, false);
        Assert.Throws<IOException>(() => edited.Action.Write(f.Source, true));
        window.Close();
        window = new GuidedActionsWindow(library);
        Assert.Contains(window.Actions.Items.Cast<GuidedActionsWindow.Entry>(), e => e.Name == "Processo jurídico");
        var imported = new GuidedActionsWindow(otherLibrary);
        try
        {
            imported.Store(GuidedAction.Read(exchange));
            var entry = (GuidedActionsWindow.Entry)imported.Actions.SelectedItem;
            Assert.Equal(new[] { "Último", "Primeiro" }, entry.Action.Steps.Select(s => s.Arg));
            imported.Store(entry.Action with { Name = "Outra cópia" });
            imported.Delete((GuidedActionsWindow.Entry)imported.Actions.SelectedItem);
            imported.Actions.SelectedItem = imported.Actions.Items.Cast<GuidedActionsWindow.Entry>().Single(e => e.Name == entry.Name);
            imported.AddInputs([f.Source, broken, sameName, f.Source]);
            imported.Destination.Text = f.Folder;
            await imported.RunAsync();
            var jobs = imported.Files.Items.Cast<GuidedActionsWindow.Job>().ToArray();
            Assert.Equal(3, jobs.Length);
            Assert.StartsWith("Falha", jobs[1].Result);
            Assert.NotEqual(jobs[0].Result, jobs[2].Result);
            foreach (var job in new[] { jobs[0], jobs[2] })
            {
                using var pdf = PdfDocument.Open(job.Result);
                using var input = PdfDocument.Open(job.Source);
                Assert.Equal("Primeiro", pdf.Information.Title);
                Assert.Equal(input.NumberOfPages, pdf.NumberOfPages);
                Assert.Equal(input.GetPage(1).Text, pdf.GetPage(1).Text);
            }
            Assert.Contains("2 cópia", imported.Status.Text);
            Assert.Contains("1 falha", imported.Status.Text);
            foreach (var original in originals) Assert.Equal(original.Value, File.ReadAllBytes(original.Key));
        }
        finally { window.Close(); imported.Close(); }
    });

    [Fact]
    public Task DistributionActionKeepsVisibleCommentAndFieldPaintAndRemovesPrivateData() => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        static byte[] Stream(string s, string extra = "") => B($"<< {extra} /Length {s.Length} >>\nstream\n{s}\nendstream");
        const string form = "/Type /XObject /Subtype /Form /BBox [0 0 20 20] /Resources <<>>";
        var original = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R] >> /Metadata 9 0 R >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 120 100] /Resources <<>> /Contents 4 0 R /Annots [5 0 R 6 0 R] >>")),
            (4,Stream("1 0 0 rg 10 40 20 20 re f")),
            (5,B("<< /Type /Annot /Subtype /Square /Rect [45 40 65 60] /F 4 /Contents (NOTA_INTERNA) /AP << /N 7 0 R >> >>")),
            (6,B("<< /Type /Annot /Subtype /Widget /FT /Btn /Ff 65536 /Rect [80 40 100 60] /P 3 0 R /T (Botao) /F 4 /AP << /N 8 0 R >> >>")),
            (7,Stream("0 1 0 rg 0 0 20 20 re f",form)), (8,Stream("0 0 1 rg 0 0 20 20 re f",form)),
            (9,Stream("<x:xmpmeta xmlns:x='adobe:ns:meta/'><segredo>INTERNO_732</segredo></x:xmpmeta>","/Type /Metadata /Subtype /XML"))
        ]);
        File.WriteAllBytes(f.Source, original);
        var window = new GuidedActionsWindow(f.Folder);
        try
        {
            window.AddInputs([f.Source]);
            window.Destination.Text = f.Folder;
            await window.RunAsync();
            var result = ((GuidedActionsWindow.Job)window.Files.Items[0]).Result;
            Assert.True(File.Exists(result), result);
            var json = await ReadQpdfAsync("--json", "--json-key=qpdf", result);
            Assert.DoesNotContain("\"/Subtype\": \"/Widget\"",json);
            Assert.DoesNotContain("\"/Subtype\": \"/Square\"",json);
            Assert.DoesNotContain("/Metadata",json);
            string bytes = Encoding.Latin1.GetString(File.ReadAllBytes(result));
            Assert.DoesNotContain("INTERNO_732", bytes);
            Assert.DoesNotContain("NOTA_INTERNA", bytes);
            using var render = new PDFStudio.Rendering.PdfiumDocumentService().Open(result);
            using var bitmap = render.RenderPage(0, 1);
            Assert.Equal(SKColors.Red, bitmap.GetPixel(20,50));
            Assert.Equal(SKColors.Lime, bitmap.GetPixel(55,50));
            Assert.Equal(SKColors.Blue, bitmap.GetPixel(90,50));
            Assert.Equal(original, File.ReadAllBytes(f.Source));
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task OptimizeScansActionMakesAnImageOnlyPageSearchableBeforeReducingIt() => Sta(async () =>
    {
        using var f = new Fixture();
        using var image = new SKBitmap(1000, 220);
        using var canvas = new SKCanvas(image);
        canvas.Clear(SKColors.White);
        using var face = SKTypeface.FromFamilyName("Arial");
        using var font = new SKFont(face, 70);
        using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        canvas.DrawText("CONTRATO LOCAL", 70,140, SKTextAlign.Left, font, ink);
        using var png = image.Encode(SKEncodedImageFormat.Png,100);
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        builder.AddPage(500,110).AddPng(png.ToArray(), new UglyToad.PdfPig.Core.PdfRectangle(0,0,500,110));
        var original = builder.Build();
        File.WriteAllBytes(f.Source, original);
        using (var input = PdfDocument.Open(f.Source)) Assert.Empty(input.GetPage(1).Text);
        var action = GuidedAction.BuiltIns.Single(a => a.Name == "Otimizar documentos digitalizados");
        string output = await action.ApplyToCopyAsync(f.Source, f.Folder, default);
        using var pdf = PdfDocument.Open(output);
        Assert.Contains("CONTRATO", pdf.GetPage(1).Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("LOCAL", pdf.GetPage(1).Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(500d, pdf.GetPage(1).Width, 1);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task MakeAccessibleActionTagsSetsLanguageTitleAndTabOrderWithoutChangingSource() => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        static byte[] Stream(string s, string extra = "") => B($"<< {extra} /Length {s.Length} >>\nstream\n{s}\nendstream");
        var original = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R] /NeedAppearances true >> >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 200] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R /Annots [6 0 R] >>")),
            (4, Stream("BT /F1 12 Tf 40 150 Td (Relatorio local) Tj ET")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6, B("<< /Type /Annot /Subtype /Widget /FT /Tx /Rect [40 90 180 112] /P 3 0 R /T (CampoNome) /F 4 >>"))
        ]);
        var input = Path.Combine(f.Folder, "RelatorioAnual.pdf");
        var outputDir = Directory.CreateDirectory(Path.Combine(f.Folder, "acessivel")).FullName;
        File.WriteAllBytes(input, original);

        var window = new GuidedActionsWindow(Path.Combine(f.Folder, "acoes"), initialActionName: "Tornar acessível")
            { Left = -16000, Top = -16000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            var selected = Assert.IsType<GuidedActionsWindow.Entry>(window.Actions.SelectedItem);
            Assert.Equal("Tornar acessível", selected.Name);
            window.AddInputs([input]);
            window.Destination.Text = outputDir;
            await window.RunAsync();

            var job = Assert.Single(window.Files.Items.Cast<GuidedActionsWindow.Job>());
            Assert.True(File.Exists(job.Result), job.Result);
            Assert.Equal(original, File.ReadAllBytes(input));

            using var session = new PDFStudio.Core.Compliance.TaggedPdfSession(job.Result);
            var report = await session.CheckAsync(default);
            var results = report["results"]!.AsArray().ToDictionary(r => (string)r!["rule"]!, r => (string)r!["status"]!);
            Assert.Equal("passed", results["tagged-pdf"]);
            Assert.Equal("passed", results["primary-language"]);
            Assert.Equal("passed", results["title"]);
            Assert.Equal("passed", results["tab-order"]);
        }
        finally { window.Close(); }
    });
}
