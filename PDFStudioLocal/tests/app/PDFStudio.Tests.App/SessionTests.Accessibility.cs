using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.App;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData(true,false)]
    [InlineData(false,false)]
    [InlineData(false,true)]
    public Task EditingTagRoleMappingsChangesAccessibleReadingAndPreservesPageInk(bool indirect, bool missing) => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string s) => System.Text.Encoding.ASCII.GetBytes(s);
        const string map = "<< /Etiqueta /Descricao /Descricao /P /TituloLocal /H1 >>";
        const string ink = "/Etiqueta << /MCID 0 >> BDC BT /F1 12 Tf 30 85 Td (Rotulo impresso) Tj ET EMC";
        var original = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 6 0 R /MarkInfo << /Marked true >> >>")),
            (2,B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 160] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> /StructParents 0 >>")),
            (4,B($"<< /Length {ink.Length} >>\nstream\n{ink}\nendstream")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6,B($"<< /Type /StructTreeRoot /K 7 0 R /ParentTree 8 0 R {(missing ? "" : "/RoleMap " + (indirect ? "9 0 R" : map))} >>")),
            (7,B("<< /Type /StructElem /S /Etiqueta /P 6 0 R /Pg 3 0 R /K 0 /Alt (Descricao da figura) >>")),
            (8,B("<< /Nums [0 [7 0 R]] >>")), (9,B(map))]);
        File.WriteAllBytes(f.Source, original);
        Assert.Equal("Rotulo impresso", PDFStudio.Analysis.AccessibleReadingPage.Read(f.Source,1,default).Text);
        var window = new TaggedPdfWindow(f.Source,f.Source,[],() => true) { Left=-16000,ShowInTaskbar=false };
        try
        {
            window.Show();
            await window.CurrentWork;
            void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            async Task Edit(Action<StructureRolesWindow> edit)
            {
                Click(window.RolesButton);
                await WaitFor(() => window.OwnedWindows.OfType<StructureRolesWindow>().Any(w => w.IsVisible) || window.CurrentWork.IsCompleted);
                var dialog = Assert.Single(window.OwnedWindows.OfType<StructureRolesWindow>());
                try { edit(dialog); }
                finally { if (dialog.IsVisible) dialog.Close(); }
                await window.CurrentWork;
            }
            await Edit(d =>
            {
                var rows = (System.Collections.ObjectModel.ObservableCollection<StructureRolesWindow.Row>)d.Mappings.ItemsSource;
                if (missing)
                {
                    Assert.Empty(rows);
                    rows.Add(new() { Alias="Descricao",Target="P" });
                    rows.Add(new() { Alias="Etiqueta",Target="Descricao" });
                    rows.Add(new() { Alias="TituloLocal",Target="H1" });
                }
                var role = rows.Single(r => r.Alias=="Descricao");
                role.Target="Etiqueta";
                Click(d.ApplyButton);
                Assert.Contains("ciclo",d.ErrorMessage.Text);
                role.Target="Figure";
                d.Mappings.SelectedItem=rows.Single(r=>r.Alias=="TituloLocal");
                Click(d.RemoveButton);
                Click(d.AddButton);
                d.UpdateLayout();
                var added = (StructureRolesWindow.Row)d.Mappings.SelectedItem;
                var nameBox = Assert.IsType<TextBox>(d.Mappings.Columns[0].GetCellContent(added));
                nameBox.Text = "Aviso local";
                d.Mappings.CommitEdit(DataGridEditingUnit.Cell,true);
                d.Mappings.CurrentCell = new DataGridCellInfo(added,d.Mappings.Columns[1]);
                Assert.True(d.Mappings.BeginEdit());
                d.UpdateLayout();
                var combo = Descendants<ComboBox>(d.Mappings).Single(c=>c.IsEditable);
                combo.Text = "Note";
                Click(d.ApplyButton);
            });
            Assert.True(window.UndoButton.IsEnabled,window.Status.Text);
            Click(window.UndoButton); await window.CurrentWork;
            await Edit(d =>
            {
                if (missing) Assert.Empty(d.Mappings.Items);
                else Assert.Equal("P",d.Mappings.Items.OfType<StructureRolesWindow.Row>().Single(r=>r.Alias=="Descricao").Target);
            });
            Click(window.RedoButton); await window.CurrentWork;
            await window.SaveCopyToAsync(f.Other);
        }
        finally { window.Close(); }
        using var reopened = new TaggedPdfSession(f.Other);
        var result = await reopened.ReadRoleMapAsync(default);
        Assert.Equal("Figure",result["Descricao"]); Assert.Equal("Descricao",result["Etiqueta"]);
        Assert.Equal("Note",result["Aviso local"]); Assert.False(result.ContainsKey("TituloLocal"));
        Assert.Equal("Descricao da figura",PDFStudio.Analysis.AccessibleReadingPage.Read(f.Other,1,default).Text);
        using var before = PDFStudio.Rendering.PdfiumDocumentService.RenderThumbnail(f.Source,0,480,false,default);
        using var after = PDFStudio.Rendering.PdfiumDocumentService.RenderThumbnail(f.Other,0,480,false,default);
        Assert.True(before.Pixels.AsSpan().SequenceEqual(after.Pixels));
        Assert.Equal(original,File.ReadAllBytes(f.Source));
    });

    private static byte[] PartiallyTaggedForm()
    {
        byte[] B(string value) => System.Text.Encoding.ASCII.GetBytes(value);
        byte[] Stream(string value) => B($"<< /Length {value.Length} >>\nstream\n{value}\nendstream");
        return PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /AcroForm 8 0 R /StructTreeRoot 12 0 R /MarkInfo << /Marked true >> >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 300 200] /Resources << /Font << /F1 5 0 R >> >> >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Contents 6 0 R /Annots [10 0 R] /StructParents 4 >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /Contents 7 0 R /Annots [11 0 R 19 0 R 20 0 R] /StructParents 5 >>")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6,Stream("/H1 << /MCID 0 >> BDC BT /F1 18 Tf 20 145 Td (Cadastro) Tj ET EMC\n/P << /MCID 1 >> BDC BT /F1 12 Tf 20 15 Td (RODAPE) Tj ET EMC\n/Span << /MCID 2 >> BDC BT /F1 10 Tf 20 50 Td (Inicio do trecho) Tj ET EMC")),
            (7,Stream("BT /F1 12 Tf 20 145 Td (Segunda via) Tj ET\n/Span << /MCID 0 >> BDC BT /F1 10 Tf 20 50 Td (Continua na segunda) Tj ET EMC")),
            (8,B("<< /Fields [9 0 R] /DR << /Font << /F1 5 0 R >> >> /DA (/F1 12 Tf 0 g) >>")),
            (9,B("<< /FT /Tx /T (nome) /TU (Nome completo) /V (Maria Silva) /Kids [10 0 R 11 0 R] >>")),
            (10,B("<< /Type /Annot /Subtype /Widget /Rect [16 80 185 108] /Parent 9 0 R /P 3 0 R /StructParent 7 >>")),
            (11,B("<< /Type /Annot /Subtype /Widget /Rect [16 80 185 108] /Parent 9 0 R /P 4 0 R >>")),
            (12,B("<< /Type /StructTreeRoot /K 13 0 R /ParentTree 16 0 R /ParentTreeNextKey 12 /RoleMap << /Assunto /H1 >> >>")),
            (13,B("<< /Type /StructElem /S /Document /P 12 0 R /K [14 0 R 15 0 R 18 0 R 21 0 R] >>")),
            (14,B("<< /Type /StructElem /S /H1 /Pg 3 0 R /P 13 0 R /K 0 /T (Original) >>")),
            (15,B("<< /Type /StructElem /S /Form /Pg 3 0 R /P 13 0 R /Alt (Primeira via) /K << /Type /OBJR /Obj 10 0 R /Pg 3 0 R >> >>")),
            (16,B("<< /Kids [17 0 R] >>")), (17,B("<< /Limits [4 7] /Nums [4 [14 0 R 18 0 R 21 0 R] 5 [21 0 R] 7 15 0 R] >>")),
            (18,B("<< /Type /StructElem /S /P /Pg 3 0 R /P 13 0 R /K 1 >>")),
            (19,B("<< /Type /Annot /Subtype /Link /Rect [15 20 80 35] /P 4 0 R /Dest [3 0 R /Fit] >>")),
            (20,B("<< /Type /Annot /Subtype /Text /Rect [90 20 110 35] /P 4 0 R /Contents (Revisar) >>")),
            (21,B("<< /Type /StructElem /S /Span /P 13 0 R /K [<< /Type /MCR /Pg 3 0 R /MCID 2 >> << /Type /MCR /Pg 4 0 R /MCID 0 >>] >>"))]);
    }

    [Fact]
    public Task InspectingTagContentAndLocatingUntaggedItemsUsesTheCurrentRevision() => Sta(async () =>
    {
        using var f = new Fixture();
        var original = PartiallyTaggedForm();
        File.WriteAllBytes(f.Source, original);
        var window = new TaggedPdfWindow(f.Source, f.Source, [], () => true) { Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            await window.CurrentWork;
            async Task Click(Button button) { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await window.CurrentWork; }
            void Select(string type)
            {
                window.Tabs.SelectedIndex = 0;
                window.Tags.SelectedItem = window.Tags.Items.Cast<TaggedPdfSession.Tag>().Single(t => t.Type == type);
            }
            Select("H1");
            await Click(window.ContentButton);
            Assert.Equal(window.ContentTab, window.Tabs.SelectedItem);
            Assert.Contains("Página 1 · MCID 0", window.ContentItems.SelectedItem.ToString());
            Assert.NotNull(window.ContentPreview.Source);
            Assert.Contains("Cadastro", window.TagContent.Text);
            Assert.DoesNotContain("RODAPE", window.TagContent.Text);
            Select("P");
            await Click(window.ContentButton);
            Assert.Contains("Página 1 · MCID 1", window.ContentItems.SelectedItem.ToString());
            Assert.Contains("RODAPE", window.TagContent.Text);
            Select("Span");
            await Click(window.ContentButton);
            Assert.Equal(2, window.ContentItems.Items.Count);
            Assert.Contains("Inicio do trecho", window.TagContent.Text);
            window.ContentItems.SelectedIndex = 1;
            await window.CurrentWork;
            Assert.Contains("Continua na segunda", window.TagContent.Text);
            using var expected = PDFStudio.Rendering.PdfiumDocumentService.RenderThumbnail(f.Source, 1, 1152, false, default);
            var frame = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(window.ContentPreview.Source);
            var pixels = new byte[expected.RowBytes * expected.Height];
            frame.CopyPixels(pixels, expected.RowBytes, 0);
            Assert.True(expected.GetPixelSpan().SequenceEqual(pixels));
            window.Tabs.SelectedItem = window.CheckTab;
            await Click(window.FindButton);
            Assert.Contains("Falhou · Conteúdo das páginas", window.Report.Text);
            Assert.Contains("Falhou · Anotações e links", window.Report.Text);
            Assert.Contains("Falhou · Campos de formulário", window.Report.Text);
            Assert.Contains("Página 2", window.Report.Text);
            Assert.DoesNotContain("Página 1", window.Report.Text);
            Assert.False(window.UndoButton.IsEnabled);
            window.CheckPages.Text = "1";
            await Click(window.FindButton);
            Assert.DoesNotContain("Falhou", window.Report.Text);
            Assert.Contains("Aprovado · Conteúdo das páginas", window.Report.Text);
            window.CheckPages.Text = "3";
            await Click(window.FindButton);
            Assert.Empty(window.Report.Text);
            Assert.Contains("3", window.Status.Text);
            window.CheckPages.Text = "2";
            await Click(window.FieldsButton);
            await Click(window.FindButton);
            Assert.Contains("Aprovado · Campos de formulário", window.Report.Text);
            Assert.Contains("Falhou · Conteúdo das páginas", window.Report.Text);
            await Click(window.UndoButton);
            await Click(window.FindButton);
            Assert.Contains("Falhou · Campos de formulário", window.Report.Text);
        }
        finally { window.Close(); }
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task InvalidTagDraftPreservesOtherEditsAndBothFilesUntilTheGroupIsSaved() => Sta(async () =>
    {
        using var f = new Fixture();
        var original = PartiallyTaggedForm();
        File.WriteAllBytes(f.Source, original);
        File.WriteAllText(f.Other, "Destino anterior");
        var window = new TaggedPdfWindow(f.Source, f.Source, [], () => true) { Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            await window.CurrentWork;
            async Task Click(Button button)
            {
                Assert.True(button.IsEnabled);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await window.CurrentWork;
            }
            window.Tags.SelectedItem = window.Tags.Items.Cast<TaggedPdfSession.Tag>().Single(t => t.Type == "H1");
            window.Property.SelectedValue = "title";
            window.Value.Text = "Título revisado";
            window.Property.SelectedValue = "scope";
            window.Value.Text = "Inválido";
            await Assert.ThrowsAsync<InvalidDataException>(() => window.SaveCopyToAsync(f.Other));
            Assert.Equal("Destino anterior", File.ReadAllText(f.Other));
            Assert.Null(window.SavedPath);
            await Click(window.UndoButton);
            Assert.False(window.UndoButton.IsEnabled); // No property reached the PDF during the failed save.
            window.Property.SelectedValue = "title";
            Assert.Equal("Original", window.Value.Text);
            await Click(window.RedoButton);
            Assert.Equal("Título revisado", window.Value.Text);
            window.Property.SelectedValue = "scope";
            Assert.Equal("Inválido", window.Value.Text);
            window.Value.Text = "";
            window.Property.SelectedValue = "language";
            window.Value.Text = "pt-BR";
            await window.SaveCopyToAsync(f.Other);
            await Click(window.UndoButton);
            Assert.False(window.UndoButton.IsEnabled);
            Assert.Equal("", window.Value.Text);
            window.Property.SelectedValue = "title";
            Assert.Equal("Original", window.Value.Text);
            await Click(window.RedoButton);
            Assert.Equal("Título revisado", window.Value.Text);
        }
        finally { window.Close(); }
        using var reopened = new TaggedPdfSession(f.Other);
        var heading = (await reopened.ReadAsync(default)).Single(t => t.Type == "H1");
        Assert.Equal("pt-BR", (string?)heading.Properties["language"]);
        Assert.Equal("Título revisado", (string?)heading.Properties["title"]);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task MarkingFormFieldsPreservesPriorTagsAndLinksEachWidgetToItsOwnPage() => Sta(async () =>
    {
        using var f = new Fixture();
        var original = PartiallyTaggedForm();
        File.WriteAllBytes(f.Source, original);
        var window = new TaggedPdfWindow(f.Source, f.Source, [], () => true) { Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            await window.CurrentWork;
            TaggedPdfSession.Tag[] Tags() => window.Tags.Items.Cast<TaggedPdfSession.Tag>().ToArray();
            async Task Click(Button button) { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await window.CurrentWork; }
            window.Tags.SelectedItem = Tags().Single(t => t.Type == "H1");
            window.Property.SelectedValue = "title";
            window.Value.Text = "Cadastro revisado";
            await Click(window.FieldsButton);
            Assert.Equal(2, Tags().Count(t => t.Type == "Form"));
            await Click(window.UndoButton);
            Assert.Single(Tags(), t => t.Type == "Form");
            await Click(window.RedoButton);
            await Click(window.FieldsButton);
            await Click(window.UndoButton); // An idempotent pass adds no history entry.
            Assert.Single(Tags(), t => t.Type == "Form");
            await Click(window.RedoButton);
            await window.SaveCopyToAsync(f.Other);
        }
        finally { window.Close(); }

        using var copy = new TaggedPdfSession(f.Other);
        var tags = await copy.ReadAsync(default);
        Assert.Equal("Cadastro revisado", (string?)tags.Single(t => t.Type == "H1").Properties["title"]);
        Assert.Equal("Nome completo", (string?)tags.Single(t => t.Type == "Form" && t.Page == 2).Properties["alternate_text"]);
        var json = JsonNode.Parse(await ReadQpdfAsync("--json", "--json-key=pages", "--json-key=qpdf", f.Other))!;
        var objects = json["qpdf"]![1]!;
        JsonNode Dict(string id) => objects["obj:" + id]!["value"]!;
        var catalog = Dict((string)objects["trailer"]!["value"]!["/Root"]!);
        var root = Dict((string)catalog["/StructTreeRoot"]!);
        Assert.Equal("/H1", (string?)root["/RoleMap"]!["/Assunto"]);
        var nums = Dict((string)root["/ParentTree"]!)["/Nums"]!.AsArray();
        JsonNode Parent(int key) => Enumerable.Range(0, nums.Count / 2).Where(i => (int)nums[2*i]! == key).Select(i => nums[2*i+1]!).Single();
        Assert.Equal("/H1", (string?)Dict((string)Parent(4)[0]!)["/S"]);
        var keys = new List<int>();
        foreach (var page in json["pages"]!.AsArray())
        {
            string pg = (string)page!["object"]!;
            string widget = (string)Dict(pg)["/Annots"]![0]!;
            var annotation = Dict(widget);
            keys.Add((int)annotation["/StructParent"]!);
            var tag = Dict(Parent(keys[^1]).GetValue<string>());
            Assert.Equal(widget, (string?)tag["/K"]!["/Obj"]);
            Assert.Equal(pg, (string?)tag["/K"]!["/Pg"]);
            Assert.Equal("u:Maria Silva", (string?)Dict((string)annotation["/Parent"]!)["/V"]);
        }
        Assert.Equal(7, keys[0]);
        Assert.True(keys[1] >= 12);
        Assert.True((int)root["/ParentTreeNextKey"]! > keys[1]);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task MarkingAFooterDecorativeRemovesItFromReadingOrderAndKeepsThePrintedInk() => Sta(async () =>
    {
        using var f = new Fixture();
        var original = PartiallyTaggedForm();
        File.WriteAllBytes(f.Source, original);
        var window = new TaggedPdfWindow(f.Source, f.Source, [], () => true) { Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            await window.CurrentWork;
            async Task Click(Button button) { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await window.CurrentWork; }
            window.Tags.SelectedItem = window.Tags.Items.Cast<TaggedPdfSession.Tag>().Single(t => t.Type == "Document");
            Assert.False(window.ArtifactButton.IsEnabled);
            window.Tags.SelectedItem = window.Tags.Items.Cast<TaggedPdfSession.Tag>().Single(t => t.Type == "P");
            Assert.True(window.ArtifactButton.IsEnabled);
            await Click(window.ArtifactButton);
            Assert.DoesNotContain(window.Tags.Items.Cast<TaggedPdfSession.Tag>(), t => t.Type == "P");
            await Click(window.UndoButton);
            Assert.Contains(window.Tags.Items.Cast<TaggedPdfSession.Tag>(), t => t.Type == "P");
            await Click(window.RedoButton);
            await window.SaveCopyToAsync(f.Other);
        }
        finally { window.Close(); }
        var reading = PDFStudio.Analysis.AccessibleReadingPage.Read(f.Other, 1, default);
        Assert.Contains("Cadastro", reading.Text);
        Assert.DoesNotContain("RODAPE", reading.Text);
        using var before = new PDFStudio.Rendering.PdfiumDocumentService().Open(f.Source);
        using var after = new PDFStudio.Rendering.PdfiumDocumentService().Open(f.Other);
        using var a = before.RenderPage(0, 2);
        using var b = after.RenderPage(0, 2);
        Assert.True(a.GetPixelSpan().SequenceEqual(b.GetPixelSpan()));
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task TaggingTextPicturesAndRepeatedFormsKeepsEveryRenderedPixelAndAllowsAltText() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "arrange-text-image.pdf");
        var original = File.ReadAllBytes(f.Source);
        using var session = new TaggedPdfSession(f.Source);
        await session.AutoTagAsync(default);
        var tags = await session.ReadAsync(default);
        Assert.Equal(2, tags.Count(t => t.Type == "P" && t.Page == 1));
        Assert.Contains(tags, t => t.Type == "Figure" && t.Page == 1);
        var repeated = tags.Where(t => t.Type == "Figure" && t.Page == 2).ToList();
        Assert.True(repeated.Count >= 2);
        await session.SetAsync(repeated[0], "alternate_text", "Ilustração da primeira ocorrência", default);
        await session.SaveCopyAsync(f.Other, default);
        using var saved = new TaggedPdfSession(f.Other);
        var after = await saved.ReadAsync(default);
        Assert.Single(after, t => (string?)t.Properties["alternate_text"] == "Ilustração da primeira ocorrência");
        using var source = new PDFStudio.Rendering.PdfiumDocumentService().Open(f.Source);
        using var copy = new PDFStudio.Rendering.PdfiumDocumentService().Open(f.Other);
        Assert.Equal(source.PageCount, copy.PageCount);
        for (int page = 0; page < source.PageCount; page++)
        {
            using var a = source.RenderPage(page, 2);
            using var b = copy.RenderPage(page, 2);
            Assert.True(a.GetPixelSpan().SequenceEqual(b.GetPixelSpan()), $"Página {page + 1}");
        }
        var read = PDFStudio.Analysis.AccessibleReadingPage.Read(f.Other, 1, default);
        Assert.Contains("ALFA", read.Text);
        Assert.Contains("BETA", read.Text);
        Assert.Equal("Ordem das tags", read.Order);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task TagsPreserveAppearanceAndStoreReadingOrderLanguageAndAlternativeText() => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var single = Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/mixed-font-line.pdf");
        Assert.True(new QpdfTool().Merge([single, single], f.Source).Success);
        var original = File.ReadAllBytes(f.Source);
        using var session = new TaggedPdfSession(f.Source);
        Assert.Empty(await session.ReadAsync(default));
        await session.AutoTagAsync(default);
        var tags = await session.ReadAsync(default);
        var paragraphs = tags.Where(t => t.Type == "P").ToArray();
        Assert.Equal(2, paragraphs.Length);
        await session.SetAsync(paragraphs[0], "type", "H1", default);
        await session.SetAsync(paragraphs[0], "language", "pt-BR", default);
        await session.SetAsync(paragraphs[0], "alternate_text", "Título da introdução", default);
        await session.MoveAsync(paragraphs[1], paragraphs[0], before: true, default);
        Assert.Equal(2, (await session.ReadAsync(default))[1].Page);
        session.Undo();
        Assert.Equal(1, (await session.ReadAsync(default))[1].Page);
        session.Redo();
        await session.SaveCopyAsync(f.Other, default);
        using var reopened = new TaggedPdfSession(f.Other);
        var saved = await reopened.ReadAsync(default);
        Assert.Equal(new int?[] { null, 2, 1 }, saved.Select(t => t.Page));
        Assert.Equal("H1", saved[2].Type);
        Assert.Equal("pt-BR", (string?)saved[2].Properties["language"]);
        Assert.Equal("Título da introdução", (string?)saved[2].Properties["alternate_text"]);
        var report = await reopened.CheckAsync(default);
        Assert.Contains(report["results"]!.AsArray(), item => (string?)item!["rule"] == "tagged-pdf" && (string?)item["status"] == "passed");
        using var before = PdfDocument.Open(f.Source);
        using var after = PdfDocument.Open(f.Other);
        for (var page = 1; page <= 2; page++)
            Assert.Equal(before.GetPage(page).Letters.Select(l => (l.Value, l.StartBaseLine, l.FontName)),
                after.GetPage(page).Letters.Select(l => (l.Value, l.StartBaseLine, l.FontName)));
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });
}
