using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.Core.Forms;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task TryingAFormUsesPendingFieldsAndDiscardsAnswersOnReturnToPreparation() => Sta(async () =>
    {
        await using var f = new Fixture();
        CopyFormFixture(f, "form-tab-order.pdf");
        var original = File.ReadAllBytes(f.Source);
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            main.Show();
            var spelling = new SpellingPreferences("en-US", false);
            SpellingReview.SetPreferences(main, spelling);
            f.Vm.OpenInspectorTabCommand.Execute("Formularios");
            var field = f.Vm.FormFields.Single(x => x.Name == "RA");
            Assert.True(f.Vm.Viewer!.UpdateFormField(field, "Antes de testar", false));
            f.Vm.NewFormFieldName = "Relato";
            f.Vm.AddRichFormFieldCommand.Execute(null);
            f.Vm.SelectedFormField = f.Vm.FormFields.Single(x => x.Name == "RC");
            main.UpdateLayout();
            Assert.True(main.TryForm.IsVisible);
            var open = main.Dispatcher.InvokeAsync(() => main.TryForm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            await WaitFor(() => main.OwnedWindows.OfType<FormPreviewWindow>().Any(w => w.IsVisible) || f.Dialogs.LastMessage != null);
            var dialog = Assert.Single(main.OwnedWindows.OfType<FormPreviewWindow>());
            string previewPath;
            try
            {
                var trial = Assert.IsType<PDFStudio.App.ViewModels.MainViewModel>(dialog.DataContext);
                previewPath = trial.Viewer!.FilePath;
                Assert.NotEqual(f.Source, previewPath);
                Assert.True(File.Exists(previewPath));
                Assert.True(trial.Viewer.HighlightFormFields);
                Assert.Null(trial.History);
                Assert.Null(trial.Thumbnails);
                Assert.Null(trial.Viewer.TextProvider);
                Assert.Equal("RC", trial.SelectedFormField!.Name);
                dialog.Fields.SelectedItem = trial.FormFields.Single(x => x.Name == "RD");
                Assert.False(dialog.Answer.IsEnabled);
                dialog.Fields.SelectedItem = trial.FormFields.Single(x => x.Name == "RA");
                Assert.True(dialog.Answer.IsEnabled);
                Assert.True(SpellingReview.GetEnabled(dialog.Answer));
                Assert.Equal(spelling, SpellingReview.GetPreferences(dialog.Answer));
                Assert.Equal("Antes de testar", dialog.Answer.Text);
                dialog.Answer.Text = "Apenas no teste";
                Assert.Equal("Apenas no teste", trial.SelectedFormField!.Value);
                Assert.True(trial.Viewer.NavigateFormFields(false, trial.SelectedFormField));
                Assert.NotEqual("RA", trial.SelectedFormField!.Name);
                dialog.Fields.SelectedItem = trial.FormFields.Single(x => x.Name == "CB");
                Assert.Equal(2, trial.Viewer.CurrentPage);
                Assert.Equal("CB", trial.SelectedFormField!.Name);
                trial.NextPageCommand.Execute(null);
                Assert.Equal(3, trial.Viewer.CurrentPage);
                Assert.Equal(2, trial.SelectedFormField!.PageIndex);
                Assert.Equal("Antes de testar", field.Value);
                dialog.Fields.SelectedItem = trial.FormFields.Single(x => x.Name == "Relato");
                dialog.UpdateLayout();
                Assert.True(dialog.FormatRichAnswer.IsVisible);
                var edit = dialog.Dispatcher.InvokeAsync(() => dialog.FormatRichAnswer.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                await WaitFor(() => dialog.OwnedWindows.OfType<RichFieldWindow>().Any(w => w.IsVisible));
                var richEditor = Assert.Single(dialog.OwnedWindows.OfType<RichFieldWindow>());
                Assert.True(SpellingReview.GetEnabled(richEditor.Editor));
                Assert.Equal(spelling, SpellingReview.GetPreferences(richEditor.Editor));
                try
                {
                    richEditor.Editor.AppendText("Somente na simulação");
                    Assert.True(richEditor.ReadResult());
                    richEditor.DialogResult = true;
                }
                finally { if (richEditor.IsVisible) richEditor.Close(); }
                await edit;
                Assert.Equal("Somente na simulação", trial.SelectedFormField!.Value);
                Assert.Empty(f.Vm.FormFields.Single(x => x.Name == "Relato").Value);
            }
            finally { dialog.Close(); }
            await open;
            await WaitFor(() => !f.Vm.IsBusy);
            Assert.False(File.Exists(previewPath));
            Assert.Equal("Antes de testar", f.Vm.FormFields.Single(x => x.Name == "RA").Value);
            var destination = Path.Combine(f.Folder, "preparado.pdf");
            f.Dialogs.Destination = destination;
            await f.Vm.SaveAsCommand.ExecuteAsync(null);
            Assert.Equal("Antes de testar", AcroFormEngine.ReadFields(destination).Single(x => x.Name == "RA").Value);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
        }
        finally { main.Close(); }
    });

    [Fact]
    public Task FillingAFieldGridKeepsIndependentValuesAndPositionsAfterUndoRedoAndSave() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-tab-order.pdf");
        var original = File.ReadAllBytes(f.Source);
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            main.Show();
            f.Vm.OpenInspectorTabCommand.Execute("Formularios");
            var field = f.Vm.FormFields.Single(x => x.Name == "RA");
            Assert.True(f.Vm.Viewer!.UpdateFormField(field, "Pendente", false));
            f.Vm.SelectedFormField = field;
            main.UpdateLayout();
            await main.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.True(main.CreateFieldGrid.IsVisible);
            var open = main.Dispatcher.InvokeAsync(() => main.CreateFieldGrid.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            await WaitFor(() => main.OwnedWindows.OfType<FormFieldGridWindow>().Any(w => w.IsVisible));
            var dialog = main.OwnedWindows.OfType<FormFieldGridWindow>().Single();
            try
            {
                Assert.Equal("RA", ((PdfFormField)dialog.Field.SelectedItem).Name);
                dialog.Rows.Text = "99";
                dialog.Columns.Text = "3";
                dialog.Create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Contains("ultrapassa", dialog.Feedback.Text);
                Assert.True(dialog.IsVisible);
                dialog.Rows.Text = "2";
                dialog.GapX.Text = "8";
                dialog.GapY.Text = "6";
                dialog.Create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
            await open;
            await WaitFor(() => !f.Vm.IsBusy && (f.Vm.FormFields.Any(x => x.Name == "RA_2_3") || f.Dialogs.LastMessage != null));
            await f.WaitForAnalysis();
            Assert.Contains(f.Vm.FormFields, x => x.Name == "RA_2_3");
            await f.Vm.UndoCommand.ExecuteAsync(null);
            await f.WaitForAnalysis();
            Assert.DoesNotContain(f.Vm.FormFields, x => x.Name.StartsWith("RA_"));
            Assert.Equal("Pendente", f.Vm.FormFields.Single(x => x.Name == "RA").Value);
            Assert.True(f.Vm.RedoCommand.CanExecute(null), f.Vm.StatusText + " " + f.Dialogs.LastMessage);
            await f.Vm.RedoCommand.ExecuteAsync(null);
            await f.WaitForAnalysis();
            Assert.Contains("RA_2_3", f.Vm.FormFields.Select(x => x.Name));
            var edited = f.Vm.FormFields.Single(x => x.Name == "RA_2_3");
            Assert.True(f.Vm.Viewer!.UpdateFormField(edited, "Independente", false));
            string dest = Path.Combine(f.Folder, "grade salva.pdf");
            f.Dialogs.Destination = dest;
            await f.Vm.SaveAsCommand.ExecuteAsync(null);
            var reopened = AcroFormEngine.ReadFields(dest);
            for (int row = 0; row < 2; row++)
                for (int col = 0; col < 3; col++)
                {
                    string name = (row, col) == (0, 0) ? "RA" : $"RA_{row + 1}_{col + 1}";
                    var copy = Assert.Single(reopened, x => x.Name == name);
                    Assert.Equal((row, col) == (1, 2) ? "Independente" : "Pendente", copy.Value);
                    Assert.Equal(field.Bounds.Left + col * (field.Bounds.Width + 8), copy.Bounds.Left, 4);
                    Assert.Equal(field.Bounds.Bottom - row * (field.Bounds.Height + 6), copy.Bounds.Bottom, 4);
                    Assert.Equal(field.Bounds.Width, copy.Bounds.Width, 4);
                    Assert.Equal(field.Bounds.Height, copy.Bounds.Height, 4);
                }
            Assert.Equal(original, File.ReadAllBytes(f.Source));
        }
        finally { main.Close(); }
    });

    [Fact]
    public Task PreviewOfATextOnlyDocumentReturnsToTheCurrentPageWithoutCreatingATab() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.GoToPage(2);
        bool shown = false;
        await f.Vm.PreviewFormAsync(_ => shown = true);
        Assert.False(shown);
        Assert.Contains("não tem campos", f.Vm.StatusText);
        Assert.Single(f.Vm.Tabs);
        Assert.Same(viewer, f.Vm.Viewer);
        Assert.Equal(2, viewer.CurrentPage);
        Assert.False(f.Vm.HasUnsavedEdits);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task FormAuthoringUsesTheSelectedPageAfterMovingItBeforeSaving(bool repeat) => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-tab-order.pdf");
        await f.Open();
        var thumbs = f.Vm.Thumbnails!;
        thumbs.SelectedIndex = 0;
        thumbs.MoveDownCommand.Execute(null);
        Assert.Equal(new[] { 1, 0, 2 }, thumbs.Items.Select(x => x.PageIndex).ToArray());
        thumbs.SelectedIndex = 1;
        Assert.Equal(1, f.Vm.Viewer!.CurrentPage);
        Assert.True(f.Vm.HasUnsavedEdits);
        if (repeat)
            await f.Vm.DuplicateFormFieldAsync((page, _, fields) =>
            {
                Assert.Equal(2, page);
                return (fields.Single(x => x.Name == "RA"), new[] { 3 });
            });
        else
            await f.Vm.ArrangeFormFieldsAsync((page, fields) =>
            {
                Assert.Equal(2, page);
                var anchor = fields.Single(x => x.Name == "RA");
                return new(anchor, [anchor, fields.Single(x => x.Name == "RB")], FieldArrangement.Left);
            });
        Assert.Null(f.Dialogs.LastMessage);
        Assert.Equal(2, f.Vm.Viewer!.CurrentPage);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var saved = AcroFormEngine.ReadFields(f.Source);
        Assert.Equal(0, saved.Single(x => x.Name == "CA").PageIndex);
        var first = saved.Single(x => x.Name == "RA" && x.PageIndex == 1);
        if (repeat) Assert.Contains(saved, x => x.Name == "RA" && x.PageIndex == 2);
        else Assert.Equal(first.Bounds.Left, saved.Single(x => x.Name == "RB").Bounds.Left, 4);
    });

    [Fact]
    public Task GridCopiesKeepTheFieldHierarchyAndCalculationOrderWhenASiblingNameAlreadyExists() => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string value) => System.Text.Encoding.ASCII.GetBytes(value);
        var source = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /AcroForm 4 0 R >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 200] /Resources << >> /Annots 9 0 R >>")),
            (4, B("<< /Fields 10 0 R /CO 11 0 R >>")),
            (5, B("<< /T (Cadastro) /FT /Tx /Kids 8 0 R >>")),
            (6, B("<< /Subtype /Widget /Parent 5 0 R /T (Nome) /V (Lia) /Rect [15 150 75 172] /P 3 0 R >>")),
            (7, B("<< /Subtype /Widget /Parent 5 0 R /T (Nome_1_2) /V (Outro) /Rect [15 80 75 102] /P 3 0 R >>")),
            (8, B("[6 0 R 7 0 R]")), (9, B("[6 0 R 7 0 R]")), (10, B("[5 0 R]")), (11, B("[6 0 R 7 0 R]"))]);
        File.WriteAllBytes(f.Source, source);
        await f.Open();
        await f.Vm.CreateFieldGridAsync((_, fields, _, _) => new(fields.Single(x => x.Name == "Cadastro.Nome"), 1, 2, 5, 0));
        var clone = Assert.Single(f.Vm.FormFields, x => x.Name == "Cadastro.Nome_1_2_2");
        Assert.True(f.Vm.Viewer!.UpdateFormField(clone, "Maria", false));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var fields = AcroFormEngine.ReadFields(f.Source).ToDictionary(x => x.Name);
        Assert.Equal("Lia", fields["Cadastro.Nome"].Value);
        Assert.Equal("Outro", fields["Cadastro.Nome_1_2"].Value);
        Assert.Equal("Maria", fields["Cadastro.Nome_1_2_2"].Value);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        IToken Resolve(IToken token) => token is IndirectReferenceToken reference ? pdf.Structure.GetObject(reference.Data)!.Data : token;
        var form = Assert.IsType<DictionaryToken>(Resolve(pdf.Structure.Catalog.CatalogDictionary.Data["AcroForm"]));
        var order = Assert.IsType<ArrayToken>(Resolve(form.Data["CO"]));
        Assert.Equal(new[] { fields["Cadastro.Nome"].WidgetObjectNumber, fields["Cadastro.Nome_1_2_2"].WidgetObjectNumber,
            fields["Cadastro.Nome_1_2"].WidgetObjectNumber }, order.Data.Cast<IndirectReferenceToken>()
                .Select(item => checked((int)item.Data.ObjectNumber)).ToArray());
    });

    [Fact]
    public Task TogglingAGridCopyPreservesTheOriginalCheckboxPixelsAfterSave() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-repeat-rotated.pdf");
        await f.Open();
        var original = f.Vm.FormFields.Single(x => x.Name == "Aceito");
        var area = original.Bounds;
        SkiaSharp.SKColor[] ReadFace(ModelBounds bounds)
        {
            using var pdf = new PdfiumDocumentService().Open(f.Source);
            using var image = pdf.RenderPage(0, 1);
            var pixels = new List<SkiaSharp.SKColor>();
            for (int y = image.Height - (int)bounds.Top + 1; y < image.Height - (int)bounds.Bottom - 1; y++)
                for (int x = (int)bounds.Left + 1; x < (int)bounds.Right - 1; x++)
                    pixels.Add(image.GetPixel(x, y));
            return pixels.ToArray();
        }
        var originalPixels = ReadFace(area);
        Assert.True(originalPixels.Distinct().Count() > 1);
        await f.Vm.CreateFieldGridAsync((_, fields, _, _) => new(fields.Single(x => x.Name == "Aceito"), 1, 2, 5, 0));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        await f.WaitForAnalysis();
        var copy = f.Vm.FormFields.Single(x => x.Name == "Aceito_1_2");
        Assert.Equal(originalPixels, ReadFace(copy.Bounds));
        Assert.True(f.Vm.Viewer!.UpdateFormField(copy, "", true));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        Assert.Equal(originalPixels, ReadFace(area));
        Assert.False(originalPixels.SequenceEqual(ReadFace(copy.Bounds)));
        var saved = AcroFormEngine.ReadFields(f.Source);
        Assert.False(saved.Single(x => x.Name == "Aceito").IsChecked);
        Assert.True(saved.Single(x => x.Name == "Aceito_1_2").IsChecked);
    });

    [Fact]
    public Task GridOfRadioButtonsOnARotatedPageKeepsTheOriginalGroupAndAppearanceStates() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-repeat-rotated.pdf");
        await f.Open();
        f.Vm.Viewer!.GoToPage(2);
        var before = f.Vm.FormFields.Where(x => x.Name == "Entrega").ToArray();
        var source = before.Single(x => x.PageIndex == 1);
        await f.Vm.CreateFieldGridAsync((page, fields, _, _) =>
        {
            Assert.Equal(2, page);
            return new(fields.Single(x => x.Name == "Entrega"), 2, 2, 6, 7);
        });
        Assert.Contains("Grade criada", f.Vm.StatusText + " " + f.Dialogs.LastMessage);
        var target = f.Vm.FormFields.Single(x => x.Name == "Entrega_2_2");
        using (var doc = new PdfiumDocumentService().Open(f.Source))
        {
            Assert.True(doc.DisplayToPage(1).TryInvert(out var toDisplay));
            var b = toDisplay.TransformBounds(source.Bounds);
            Assert.Equal(b with { Left = b.Left + b.Width + 6, Bottom = b.Bottom - b.Height - 7 }, toDisplay.TransformBounds(target.Bounds));
        }
        Assert.Equal(source.OnState, target.OnState);
        Assert.True(f.Vm.Viewer!.UpdateFormField(target, "", true));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText + " " + f.Dialogs.LastMessage);
        var saved = AcroFormEngine.ReadFields(f.Source);
        Assert.True(saved.Single(x => x.Name == target.Name).OriginalChecked);
        Assert.Equal(before.Select(x => x.OriginalChecked), saved.Where(x => x.Name == "Entrega").Select(x => x.OriginalChecked));
        Assert.True(saved.Where(x => x.Name.StartsWith("Entrega_")).Select(x => x.ParentFieldObjectNumber).Distinct().Count() == 3);
    });
}
