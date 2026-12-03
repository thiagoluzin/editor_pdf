using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using PDFStudio.App;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.Core.Forms;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task KeyboardFollowsIndirectRowOrderInARightToLeftDocument() => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string text) => System.Text.Encoding.ASCII.GetBytes(text);
        File.WriteAllBytes(f.Source, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /ViewerPreferences << /Direction /R2L >> /AcroForm << /Fields [4 0 R 5 0 R] >> >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Resources << >> /Annots [4 0 R 5 0 R] /Tabs 6 0 R >>")),
            (4,B("<< /FT /Tx /Subtype /Widget /T (Esquerda) /Rect [10 25 65 50] >>")),
            (5,B("<< /FT /Tx /Subtype /Widget /T (Direita) /Rect [120 25 185 50] >>")),
            (6,B("/R"))]));
        await f.Open();
        var viewer = f.Vm.Viewer!;
        Assert.True(viewer.NavigateFormFields(false));
        Assert.Equal("Direita", f.Vm.SelectedFormField?.Name);
        Assert.True(viewer.NavigateFormFields(false));
        Assert.Equal("Esquerda", f.Vm.SelectedFormField?.Name);
        Assert.False(f.Vm.HasUnsavedEdits);
    });

    [Fact]
    public Task ChangingTabOrderOnSelectedPagesPreservesTheOthersAndUndoesTogether() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-tab-order.pdf");
        await f.Open();
        string path = f.Vm.Viewer!.FilePath;
        byte[] before = File.ReadAllBytes(path);
        int[] selected = [1, 3];
        string? Choose(string? current)
        {
            Assert.Null(current);
            var dialog = new PageTabOrderWindow(selected, current);
            try
            {
                Assert.Null(dialog.Order);
                Assert.Contains("diferentes", dialog.Scope.Text);
                dialog.Orders.SelectedValue = "column";
                return dialog.Order;
            }
            finally { dialog.Close(); }
        }
        await f.Vm.SetPageTabOrderAsync(selected, Choose);
        Assert.True(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.Equal(before, File.ReadAllBytes(path));
        var viewer = f.Vm.Viewer!;
        var first = AcroFormEngine.NavigationOrder(viewer.GetPageModel(0)!).Select(w => w.Name).ToArray();
        Assert.Equal(new[] { "RA", "RC", "RB" }, first);
        viewer.GoToFirstPage();
        foreach (string name in first)
        {
            Assert.True(viewer.NavigateFormFields(false));
            Assert.Equal(name, f.Vm.SelectedFormField?.Name);
        }
        await f.Vm.UndoCommand.ExecuteAsync(null);
        await f.WaitForAnalysis();
        Assert.Equal(new[] { "row", "column", "structure" }, await AcroFormEngine.PageTabOrdersAsync(f.Vm.Viewer!.SourcePath, [1,2,3]));
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.WaitForAnalysis();
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        Assert.Equal(new[] { "column", "column", "column" }, await AcroFormEngine.PageTabOrdersAsync(path, [1,2,3]));
        await f.Vm.SetPageTabOrderAsync(selected, current => { Assert.Equal("column", current); return current; });
        Assert.False(f.Vm.HasUnsavedEdits);
        await f.Vm.SetPageTabOrderAsync([3], _ => "annotations");
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "column", "column", "annotations" }, await AcroFormEngine.PageTabOrdersAsync(path, [1,2,3]));
    });

    [Fact]
    public Task CreatingAVisibilityButtonInTheFormsPaneKeepsItsSelectedTargetsAfterSaving() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-button-states.pdf");
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            main.Show();
            f.Vm.OpenInspectorTabCommand.Execute("Formularios");
            main.NewButtonAction.SelectedItem = main.NewButtonAction.Items.Cast<ComboBoxItem>().Single(i => Equals(i.Tag, "HideFields"));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(main.VisibilityFields.IsVisible);
            f.Vm.NewFormFieldName = "Ocultar opções";
            main.CreateFormActionButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(f.Vm.HasUnsavedEdits);
            Assert.Contains("Selecione os campos", f.Vm.StatusText);
            var chosen = f.Vm.FormFields.Where(w => w.Name is "Entrega" or "Aceito").ToArray();
            foreach (var widget in chosen) main.VisibilityFields.SelectedItems.Add(widget);
            main.CreateFormActionButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(f.Vm.HasUnsavedEdits);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            await f.WaitForAnalysis();
            var field = Assert.Single(f.Vm.FormFields, w => w.Name == "Ocultar opções");
            Assert.Equal(new[] { "Aceito", "Entrega" }, field.VisibilityTargets.Order());
            await f.Vm.ActivateFormButtonAsync(field);
            await f.WaitForAnalysis();
            var hidden = f.Vm.FormFields.Where(w => !w.IsVisibleOnPage).ToArray();
            Assert.Equal(chosen.Length, hidden.Length);
            Assert.All(hidden, w => Assert.Contains(w.Name, new[] { "Entrega", "Aceito" }));
            await f.Vm.SaveCommand.ExecuteAsync(null);
            await f.WaitForAnalysis();
            await f.Vm.ActivateFormButtonAsync(f.Vm.FormFields.Single(w => w.Name == "Ocultar opções"));
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        }
        finally { main.Close(); }
    });

    [Fact]
    public Task ShowAndHideButtonsUpdateEveryWidgetAndPreserveValuesInkAndOtherAnnotations() => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string text) => System.Text.Encoding.ASCII.GetBytes(text);
        const string paint = "1 0 0 rg 0 0 60 20 re f";
        var bytes = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R 8 0 R 9 0 R 10 0 R] >> >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 250 180] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Resources << >> /Annots [8 0 R 9 0 R 6 0 R 10 0 R 11 0 R] >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /Resources << >> /Annots [7 0 R] >>")),
            (5,B("<< /FT /Tx /T (Cliente) /V (Lia) /Kids [6 0 R 7 0 R] >>")),
            (6,B("<< /Subtype /Widget /Parent 5 0 R /Rect [20 60 80 80] /F 68 /AP << /N 12 0 R >> >>")),
            (7,B("<< /Subtype /Widget /Parent 5 0 R /Rect [20 60 80 80] /F 4 /AP << /N 12 0 R >> >>")),
            (8,B("<< /FT /Btn /Ff 65536 /Subtype /Widget /T (Ocultar) /Rect [10 120 60 145] /A << /S /Hide /T [7 0 R 11 0 R] >> >>")),
            (9,B("<< /FT /Btn /Ff 65536 /Subtype /Widget /T (Mostrar) /Rect [80 120 130 145] /AA << /U << /S /Hide /T (Cliente) /H false >> >> >>")),
            (10,B("<< /FT /Tx /Subtype /Widget /T (Outro) /Rect [130 60 190 80] /F 4 /AP << /N 12 0 R >> >>")),
            (11,B("<< /Type /Annot /Subtype /Text /T (Outro) /Contents (Nota preservada) /Rect [200 90 215 105] /F 4 >>")),
            (12,B($"<< /Type /XObject /Subtype /Form /BBox [0 0 60 20] /Length {paint.Length} >>\nstream\n{paint}\nendstream"))]);
        File.WriteAllBytes(f.Source, bytes);
        await f.Open();
        void Check(bool visible)
        {
            var viewer = f.Vm.Viewer!;
            var widgets = f.Vm.FormFields.Where(w => w.Name == "Cliente").ToArray();
            Assert.Equal(2, widgets.Length);
            using var pdf = new PDFStudio.Rendering.PdfiumDocumentService().Open(viewer.SourcePath);
            foreach (var w in widgets)
            {
                Assert.Equal(visible, w.IsVisibleOnPage);
                Assert.Equal("Lia", w.Value);
                var page = viewer.GetPageModel(w.PageIndex)!;
                Assert.Equal(visible, AcroFormEngine.NavigationOrder(page).Any(field => field.Name == "Cliente"));
                using var image = pdf.RenderPage(w.PageIndex, 1);
                Assert.Equal(visible ? SkiaSharp.SKColors.Red : SkiaSharp.SKColors.White, image.GetPixel(50, 110));
                if (w.PageIndex == 0) Assert.Equal(SkiaSharp.SKColors.Red, image.GetPixel(160, 110));
            }
            Assert.True(f.Vm.FormFields.Single(w => w.Name == "Outro").IsVisibleOnPage);
            Assert.Contains(viewer.GetPageModel(0)!.ExistingComments, c => c.Text == "Nota preservada" && !c.HiddenInViewer);
        }
        Check(true);
        var initial = f.Vm.Viewer!;
        Assert.True(initial.InvokeFormFieldAt(0, 30 * initial.Zoom, 45 * initial.Zoom));
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (f.Vm.IsBusy && DateTime.UtcNow < deadline) await Task.Delay(15);
        await f.WaitForAnalysis();
        Check(false);
        Assert.Equal(bytes, File.ReadAllBytes(f.Source));
        Assert.False(f.Vm.Viewer!.InvokeFormFieldAt(1, 50 * f.Vm.Viewer.Zoom, 110 * f.Vm.Viewer.Zoom));
        await f.Vm.UndoCommand.ExecuteAsync(null);
        await f.WaitForAnalysis();
        Check(true);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.WaitForAnalysis();
        Check(false);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        await f.WaitForAnalysis();
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var flags = System.Text.Json.Nodes.JsonNode.Parse(await ReadQpdfAsync("--json", f.Source))!["acroform"]!["fields"]!.AsArray()
            .Where(w => (string?)w!["fullname"] == "Cliente").Select(w => (int)w!["annotation"]!["annotationflags"]!).Order();
        Assert.Equal(new[] { 6, 70 }, flags);
        await f.Vm.ActivateFormButtonAsync(f.Vm.FormFields.Single(w => w.Name == "Mostrar"));
        await f.WaitForAnalysis();
        Check(true);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        using var reopened = new Fixture();
        File.Copy(f.Source, reopened.Source, true);
        await reopened.Open();
        Assert.All(reopened.Vm.FormFields.Where(w => w.Name == "Cliente"), w => Assert.True(w.IsVisibleOnPage));
        Assert.False(reopened.Vm.HasUnsavedEdits);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task SavingAnEditableCopyIdentifiesItsDestinationAndKeepsChangesWhenThePickerIsCancelled(bool temporary) => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-dates.pdf");
        var original = File.ReadAllBytes(f.Source);
        if (temporary)
            for (int i = 1; i <= 50; i++)
                File.WriteAllText(Path.Combine(f.Folder, i == 1 ? "source-editavel.pdf" : $"source-editavel-{i}.pdf"), "ocupado");
        await f.Open();
        string copy = f.Vm.Viewer!.FilePath;
        try
        {
            Assert.NotEqual(f.Source, copy);
            Assert.Equal(temporary, PDFStudio.Core.Editing.EditableCopyPreparer.EhCopiaTemporaria(copy));
            Assert.NotNull(f.Vm.EditableCopyNotice);
            var field = f.Vm.FormFields.Single(w => w.Name == "DataEntrega");
            Assert.True(f.Vm.Viewer.UpdateFormField(field, "27/04/2030", false));
            var expected = copy;
            if (temporary)
            {
                string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                await f.Vm.SaveOptimizedCopyAsync(new(false, false, false));
                Assert.Equal(Path.Combine(documents, "source-editavel-otimizado.pdf"), f.Dialogs.SuggestedPdfPath);
                await f.Vm.ReduceFileSizeCommand.ExecuteAsync(null);
                Assert.Equal(Path.Combine(documents, "source-editavel-comprimido.pdf"), f.Dialogs.SuggestedPdfPath);
                await f.Vm.SaveSanitizedCopyAsync();
                Assert.Equal(Path.Combine(documents, "source-editavel-higienizado.pdf"), f.Dialogs.SuggestedPdfPath);
                await f.Vm.SaveCommand.ExecuteAsync(null);
                Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "source-editavel.pdf"), f.Dialogs.SuggestedPdfPath);
                Assert.True(f.Vm.HasUnsavedEdits);
                Assert.Equal(copy, f.Vm.Viewer.FilePath);
                Assert.Equal("27/04/2030", field.Value);
                f.Dialogs.Destination = expected = Path.Combine(f.Folder, "ficha para entrega.pdf");
            }
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage ?? f.Vm.StatusText);
            Assert.Equal(expected, f.Vm.Viewer.FilePath);
            if (temporary) Assert.Null(f.Vm.EditableCopyNotice);
            else Assert.Contains(expected, f.Vm.EditableCopyNotice);
            Assert.Contains(AcroFormEngine.ReadFields(expected), w => w.Name == "DataEntrega" && w.Value == "27/04/2030");
            Assert.Equal(original, File.ReadAllBytes(f.Source));
        }
        finally { if (temporary && copy != f.Source) File.Delete(copy); }
    });

    [Fact]
    public Task DuplicatingARadioOptionKeepsTheChoiceInSyncAcrossPages() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-button-states.pdf");
        await f.Open();
        await f.Vm.DuplicateFormFieldAsync((_, _, fields) => (fields.Single(w => w.OnState == "Retirada"), new[] { 2 }));
        var group = f.Vm.FormFields.Where(w => w.Name == "Entrega").ToArray();
        Assert.Equal(3, group.Length);
        var mail = group.Single(w => w.OnState == "Correio");
        var copies = group.Where(w => w.OnState == "Retirada").ToArray();
        Assert.All(copies, w => Assert.True(w.IsChecked));
        Assert.True(f.Vm.Viewer!.UpdateFormField(mail, "", true));
        Assert.All(copies, w => Assert.False(w.IsChecked));
        Assert.True(f.Vm.Viewer.UpdateFormField(copies[1], "", true));
        Assert.False(mail.IsChecked);
        Assert.All(copies, w => Assert.True(w.IsChecked));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var saved = AcroFormEngine.ReadFields(f.Source).Where(w => w.Name == "Entrega").ToArray();
        Assert.Equal(3, saved.Length);
        Assert.All(saved, w => { Assert.True(w.RadiosInUnison); Assert.Equal(w.OnState == "Retirada", w.IsChecked); });
    });

    [Fact]
    public Task RepeatedCheckboxKeepsBothAsymmetricAppearancesOnARotatedPage() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-repeat-rotated.pdf");
        await f.Open();
        await f.Vm.DuplicateFormFieldAsync((page, count, fields) => (fields.Single(w => w.Name == "Aceito"), new[] { 2 }));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        void CompareFaces(bool active)
        {
            var widgets = AcroFormEngine.ReadFields(f.Source).Where(w => w.Name == "Aceito").ToArray();
            Assert.Equal(2, widgets.Length);
            Assert.All(widgets, w => Assert.Equal(active, w.IsChecked));
            using var doc = new PDFStudio.Rendering.PdfiumDocumentService().Open(f.Source);
            using var left = doc.RenderPage(0, 1);
            using var right = doc.RenderPage(1, 1);
            Assert.Equal(widgets[0].Bounds.Width, widgets[1].Bounds.Height, 3);
            Assert.Equal(widgets[0].Bounds.Height, widgets[1].Bounds.Width, 3);
            var area = widgets[0].Bounds;
            int top = left.Height - (int)Math.Round(area.Top);
            var colors = new HashSet<SkiaSharp.SKColor>();
            for (int y = top + 2; y < top + area.Height - 2; y += 2)
                for (int x = (int)area.Left + 2; x < area.Right - 2; x += 2)
                {
                    colors.Add(left.GetPixel(x, y));
                    Assert.Equal(left.GetPixel(x, y), right.GetPixel(x, y));
                }
            Assert.True(colors.Count >= 2);
        }
        CompareFaces(false);
        await f.WaitForAnalysis();
        var duplicate = f.Vm.FormFields.Single(w => w.Name == "Aceito" && w.PageIndex == 1);
        Assert.True(f.Vm.Viewer!.UpdateFormField(duplicate, "", true));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        CompareFaces(true);
    });

    [Fact]
    public Task RepeatingAnExistingFormFieldAcrossPageRangesSharesOneValueAndKeepsOtherWidgets() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-tab-order.pdf");
        await f.Open();
        var original = f.Vm.FormFields.Single(x => x.Name == "RA");
        Assert.True(f.Vm.Viewer!.UpdateFormField(original, "Entrega inicial", false));
        Task Repeat(string spec) => f.Vm.DuplicateFormFieldAsync((page, count, fields) =>
        {
            var dialog = new DuplicateFieldWindow(page, count, fields, "RA");
            dialog.Pages.Text = spec;
            dialog.Loaded += (_, _) => Descendants<Button>(dialog).Single(b => b.IsDefault)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(dialog.ShowDialog());
            return dialog.Result;
        });
        await Repeat("3");
        Assert.Equal(new[] { 0, 2 }, f.Vm.FormFields.Where(x => x.Name == "RA").Select(x => x.PageIndex));
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.Single(f.Vm.FormFields, x => x.Name == "RA");
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await Repeat("1-3");
        await Repeat("1-3");
        Assert.Contains("já aparece", f.Vm.StatusText);
        var copies = f.Vm.FormFields.Where(x => x.Name == "RA").ToArray();
        Assert.Equal(3, copies.Length);
        Assert.All(copies, field => {
            Assert.Equal("Entrega inicial", field.Value);
            Assert.Equal(original.Bounds.Left, field.Bounds.Left, 3);
            Assert.Equal(original.Bounds.Top, field.Bounds.Top, 3);
            Assert.True(field.IsRequired);
        });
        Assert.True(f.Vm.Viewer!.UpdateFormField(copies[2], "Copiado", false));
        Assert.All(copies, field => Assert.Equal("Copiado", field.Value));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var widgets = AcroFormEngine.ReadFields(f.Vm.Viewer.FilePath);
        Assert.Equal(14, widgets.Count);
        var linked = widgets.Where(x => x.Name == "RA").ToArray();
        Assert.Equal(3, linked.Length);
        Assert.True(Assert.Single(linked.Select(w => w.ParentFieldObjectNumber).Distinct()) > 0);
        Assert.All(linked, field => Assert.Equal("Copiado", field.Value));
        Assert.Contains(widgets, w => w.Name == "RB" && w.IsPassword);
    });

    [Fact]
    public Task CalendarFollowsTypedDatesAndWritesTheAuthorsFormatAndExistingTime() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-dates.pdf");
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            main.Show();
            f.Vm.OpenInspectorTabCommand.Execute("Formularios");
            f.Vm.SelectedFormField = f.Vm.FormFields.Single(w => w.Name == "DataEntrega");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var editor = Assert.Single(Descendants<FormDateEditor>(main));
            Assert.True(editor.IsVisible);
            var picker = (Expander)editor.FindName("Picker");
            var month = (Calendar)editor.FindName("Month");
            picker.IsExpanded = true;
            Assert.Equal(new DateTime(2024, 2, 29), month.SelectedDate);
            f.Vm.FormFieldEditValue = "03/12/2032";
            Assert.Equal(new DateTime(2032, 12, 3), month.DisplayDate);
            month.DisplayDate = new DateTime(2033, 7, 1);
            f.Vm.FormFieldEditValue = "07/";
            Assert.Equal(7, month.DisplayDate.Month);
            month.SelectedDate = new DateTime(2033, 7, 8);
            Assert.Equal("08/07/2033", f.Vm.FormFieldEditValue);
            month.DisplayDate = new DateTime(2011, 4, 1);
            ((Button)editor.FindName("TodayButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(DateTime.Today, month.SelectedDate);
            Assert.Equal(DateTime.Today.ToString("dd'/'MM'/'yyyy"), f.Vm.FormFieldEditValue);
            f.Vm.SelectedFormField = f.Vm.FormFields.Single(w => w.Name == "DataHora");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            picker.IsExpanded = true;
            month.SelectedDate = new DateTime(2028, 2, 29);
            Assert.Equal("2028-02-29 13:45", f.Vm.FormFieldEditValue);
            Assert.Equal("2028-02-29 13:45", f.Vm.SelectedFormField.Value);
            Assert.True(f.Vm.HasUnsavedEdits);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            var saved = AcroFormEngine.ReadFields(f.Vm.Viewer!.FilePath).Single(w => w.Name == "DataHora");
            Assert.Equal("2028-02-29 13:45", saved.Value);
            Assert.True(saved.IsDate);
        }
        finally { main.Close(); }
    });

    [Fact]
    public Task ArrangingWidgetsUsesTheSelectedAnchorAndKeepsPendingValuesAfterReopening() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-tab-order.pdf");
        await f.Open();
        var first = f.Vm.FormFields.Single(x => x.Name == "RA");
        Assert.True(f.Vm.Viewer!.UpdateFormField(first, "Limeira", false));
        Task Arrange(FieldArrangement op) => f.Vm.ArrangeFormFieldsAsync((page, fields) =>
        {
            Assert.Equal(1, page);
            var dialog = new FormFieldLayoutWindow(page, fields);
            dialog.Operation.SelectedValue = op;
            var selected = fields.Where(x => x.Name is "RA" or "RB" or "RC").ToArray();
            foreach (var field in selected) dialog.Fields.SelectedItems.Add(field);
            dialog.Anchor.SelectedItem = selected.Single(x => x.Name == "RC");
            dialog.Loaded += (_, _) => Descendants<Button>(dialog).Single(b => b.IsDefault)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(dialog.ShowDialog());
            return dialog.Result;
        });
        await Arrange(FieldArrangement.Left);
        Assert.Equal(20, f.Vm.FormFields.Single(x => x.Name == "RB").Bounds.Left);
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.Equal(130, f.Vm.FormFields.Single(x => x.Name == "RB").Bounds.Left);
        await Arrange(FieldArrangement.VerticalGaps);
        var row = f.Vm.FormFields.ToDictionary(x => x.Name);
        Assert.Equal(row["RB"].Bounds.Bottom - row["RA"].Bounds.Top,
            row["RA"].Bounds.Bottom - row["RC"].Bounds.Top, 5);
        await Arrange(FieldArrangement.Size);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var saved = AcroFormEngine.ReadFields(f.Source).ToDictionary(x => x.Name);
        Assert.Equal(12, saved.Count);
        Assert.Equal("Limeira", saved["RA"].Value);
        Assert.All(new[] { "RA", "RB" }, key => Assert.Equal(saved["RC"].Bounds.Height, saved[key].Bounds.Height));
        Assert.Equal(70, saved["RD"].Bounds.Bottom);
    });

    [Fact]
    public Task RequiredFieldBadgeFollowsFocusAndSurvivesSavingTheFilledForm() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-tab-order.pdf");
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var panel = new PdfViewerControl { DataContext = viewer };
        var window = new Window { Content = panel, Left = -20000, ShowInTaskbar = false, ShowActivated = false, Width = 600, Height = 440 };
        window.Show();
        try
        {
            viewer.HighlightFormFields = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            TextBlock[] VisibleBadges() => Descendants<TextBlock>(panel)
                .Where(b => b.Name == "RequiredBadge" && b.IsVisible).ToArray();
            var badge = Assert.Single(VisibleBadges());
            Assert.Equal("*", badge.Text);
            var border = Assert.Single(Descendants<Border>(panel), b => b.Name == "RequiredOutline" && b.IsVisible);
            Assert.Equal("#FFB42335", border.BorderBrush.ToString());
            var box = Assert.IsType<HighlightBox>(badge.DataContext);
            Assert.Equal(HighlightKind.FormField, box.Kind);
            viewer.ShowFormTabNumbers = true;
            Assert.True(viewer.NavigateFormFields(false));
            Assert.Equal("RA", viewer.FocusedFormField!.Name);
            Assert.Equal(HighlightKind.FocusedFormField, box.Kind);
            Assert.Equal("1", box.TabNumber);
            Assert.True(viewer.UpdateFormField(viewer.FocusedFormField, "Rua das Flores", false));
            Assert.True(viewer.NavigateFormFields(false));
            viewer.ShowFormTabNumbers = false;
            viewer.HighlightFormFields = false;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Empty(VisibleBadges());
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            var saved = Assert.Single(AcroFormEngine.ReadFields(f.Source), field => field.IsRequired);
            Assert.Equal("RA", saved.Name);
            Assert.Equal("Rua das Flores", saved.Value);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task FormScreenReaderAnnouncesAccessibleLabelsRolesAndRequiredFieldsWithoutPasswordValues() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-tab-order.pdf");
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var panel = new PdfViewerControl { DataContext = viewer };
        var window = new Window { Content = panel, Left = -20000, ShowInTaskbar = false, ShowActivated = false, Width = 600, Height = 440 };
        window.Show();
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var list = Assert.IsType<ListBox>(panel.FindName("PageList"));
            var peer = UIElementAutomationPeer.CreatePeerForElement(list)!;
            Assert.True(viewer.NavigateFormFields(false));
            Assert.Equal("RA", viewer.FocusedFormField!.Name);
            Assert.Equal("Página 1. Campo de texto. Endereço de entrega. Obrigatório.", peer.GetItemStatus());
            Assert.True(viewer.NavigateFormFields(false));
            var password = new FormPasswordEditor { DataContext = viewer.FocusedFormField };
            var input = Assert.IsType<PasswordBox>(password.Content);
            input.Password = "privado-849";
            Assert.True(UIElementAutomationPeer.CreatePeerForElement(input)!.IsPassword());
            Assert.Equal("Página 1. Campo de senha. RB.", peer.GetItemStatus());
            panel.DataContext = null;
            Assert.True(string.IsNullOrEmpty(peer.GetItemStatus()));
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task TabNumbersAndKeyboardFollowRowColumnAndTaggedStructureOrder() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-tab-order.pdf");
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.ShowFormTabNumbers = true;
        var expected = new[] { "RA", "RB", "RC", "CA", "CC", "CB", "SB", "SC", "SA" };
        foreach (var name in expected)
        {
            Assert.True(viewer.NavigateFormFields(false));
            Assert.Equal(name, f.Vm.SelectedFormField?.Name);
            var field = f.Vm.SelectedFormField!;
            Assert.Equal(field.PageIndex + 1, viewer.CurrentPage);
            var focused = Assert.Single(viewer.Pages[field.PageIndex].Overlays,
                b => b.Kind == PDFStudio.UI.Viewing.HighlightKind.FocusedFormField);
            Assert.Equal((Array.IndexOf(expected, name) % 3 + 1).ToString(), focused.TabNumber);
        }
        Assert.False(viewer.NavigateFormFields(false));
        foreach (var name in expected.Reverse())
        {
            Assert.True(viewer.NavigateFormFields(true));
            Assert.Equal(name, f.Vm.SelectedFormField?.Name);
        }
        viewer.ShowFormTabNumbers = false;
        Assert.All(viewer.Pages.SelectMany(p => p.Overlays), o => Assert.Null(o.TabNumber));
    });

    [Fact]
    public Task FormButtonsNavigateToNamedDestinationsAndResetSelectedFieldsWithUndo() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-actions.pdf");
        await f.Open();
        var viewer = f.Vm.Viewer!;
        bool Press(int page) => viewer.InvokeFormFieldAt(page, 50 * viewer.Zoom, 225 * viewer.Zoom);
        Assert.True(Press(0));
        Assert.Equal(2, viewer.CurrentPage);
        Assert.Equal("Avancar", f.Vm.SelectedFormField!.ButtonLabel);
        Assert.True(Press(1));
        Assert.Equal(3, viewer.CurrentPage);
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.True(Press(2));
        var origin = f.Vm.FormFields.Single(w => w.Name == "Reserva.Origem");
        var city = f.Vm.FormFields.Single(w => w.Name == "Destino");
        var days = f.Vm.FormFields.Single(w => w.Name == "Dias");
        Assert.Equal("Recife", origin.Value);
        Assert.Equal("Porto", city.Value);
        Assert.Equal([1, 2], days.ChoiceIndices);
        f.Vm.UndoCommand.Execute(null);
        Assert.Equal("Natal", city.Value);
        Assert.Equal([0], days.ChoiceIndices);
        Assert.False(f.Vm.HasUnsavedEdits);
        f.Vm.ResetFormsCommand.Execute(null);
        Assert.Equal("Manter", origin.Value);
        Assert.Equal("Porto", city.Value);
        Assert.Equal([1, 2], days.ChoiceIndices);
        viewer.GoToFirstPage();
        f.Vm.NewFormFieldName = "Ver conclusão";
        f.Vm.AddFormButtonCommand.Execute("LastPage");
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var fields = AcroFormEngine.ReadFields(f.Source);
        var button = fields.Single(w => w.Name == "Ver conclusão");
        Assert.Equal("Ver conclusão", button.ButtonLabel);
        Assert.Equal(PDFStudio.DocumentModel.PdfFormActionKind.LastPage, button.ButtonAction);
        Assert.Contains(fields, w => w.Name == "Dias" && w.ChoiceIndices.SequenceEqual([1, 2]));
        Assert.Contains(fields, w => w.Name == "Destino" && w.Value == "Porto");
        using var next = new Fixture();
        File.Copy(f.Source, next.Source, true);
        await next.Open();
        var fresh = next.Vm.Viewer!;
        Assert.True(fresh.InvokeFormFieldAt(0, (button.Bounds.Left + 10) * fresh.Zoom,
            (270 - button.Bounds.Bottom - 10) * fresh.Zoom));
        Assert.Equal(3, fresh.CurrentPage);
    });

    [Fact]
    public Task RadioGroupsUndoTogetherAndCustomCheckboxAppearancesSurviveSaving() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-button-states.pdf");
        static void CheckFaces(string path, bool after)
        {
            using var display = new PDFStudio.Rendering.PdfiumDocumentService().Open(path);
            using var p1 = display.RenderPage(0, 1);
            using var p2 = display.RenderPage(1, 1);
            using var tile = display.RenderRegion(1, 8, new SkiaSharp.SKRectI(230, 790, 440, 1040), default);
            var red = SkiaSharp.SKColors.Red;
            var inactive = p1.GetPixel(after ? 40 : 90, 110);
            Assert.InRange(inactive.Red, (byte)224, (byte)234);
            Assert.Equal(inactive.Red, inactive.Green);
            Assert.Equal(red, p1.GetPixel(after ? 90 : 40, 110));
            Assert.Equal(after ? red : inactive, p2.GetPixel(40, 110));
            Assert.Equal(p2.GetPixel(40, 110), tile.GetPixel(90, 90));
        }
        CheckFaces(f.Source, false);
        await f.Open();
        var fields = f.Vm.FormFields.ToArray();
        var pickup = Assert.Single(fields, w => w.OnState == "Retirada");
        var mail = Assert.Single(fields, w => w.OnState == "Correio");
        var accept = Assert.Single(fields, w => w.Name == "Aceito");
        f.Vm.SelectedFormField = fields.Single(w => w.Name == "Registro");
        Assert.False(f.Vm.UpdateSelectedFormFieldCommand.CanExecute(null));
        Assert.True(pickup.IsChecked);
        Assert.False(mail.IsChecked);
        var viewer = f.Vm.Viewer!;
        viewer.HighlightFormFields = true;
        Assert.Equal(2, viewer.Pages[0].Overlays.Count(box => box.Kind == PDFStudio.UI.Viewing.HighlightKind.FormField));
        Assert.False(viewer.InvokeFormFieldAt(1, 30 * viewer.Zoom, 180 * viewer.Zoom));
        Assert.True(viewer.InvokeFormFieldAt(1, 40 * viewer.Zoom, 110 * viewer.Zoom));
        Assert.Same(mail, f.Vm.SelectedFormField);
        var focus = Assert.Single(viewer.Pages[1].Overlays, box => box.Kind == PDFStudio.UI.Viewing.HighlightKind.FocusedFormField);
        Assert.Equal(30 * viewer.Zoom, focus.X, 3);
        Assert.Equal(100 * viewer.Zoom, focus.Y, 3);
        viewer.HighlightFormFields = false;
        Assert.DoesNotContain(viewer.Pages[0].Overlays, box => box.Kind == PDFStudio.UI.Viewing.HighlightKind.FormField);
        Assert.False(pickup.IsChecked);
        Assert.True(mail.IsChecked);
        f.Vm.UndoCommand.Execute(null);
        Assert.True(pickup.IsChecked);
        Assert.False(mail.IsChecked);
        f.Vm.RedoCommand.Execute(null);
        Assert.True(viewer.NavigateFormFields(backwards: true));
        Assert.Same(accept, f.Vm.SelectedFormField);
        Assert.Equal(1, viewer.CurrentPage);
        Assert.True(viewer.ActivateFocusedFormField());
        Assert.True(accept.IsChecked);
        Assert.True(viewer.NavigateFormFields(backwards: false));
        Assert.Same(mail, f.Vm.SelectedFormField);
        Assert.Equal(2, viewer.CurrentPage);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        CheckFaces(f.Source, true);
        var reopened = AcroFormEngine.ReadFields(f.Source);
        Assert.Contains(reopened, w => w.OnState == "Retirada" && !w.IsChecked && w.Value == "Correio" && w.HasStateAppearances);
        Assert.Contains(reopened, w => w.OnState == "Correio" && w.IsChecked && w.Value == "Correio" && w.HasStateAppearances);
        Assert.Contains(reopened, w => w.Name == "Aceito" && w.IsChecked && w.Value == "Aceitar" && w.HasStateAppearances);
        using var saved = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        foreach (var number in new[] { 7, 8, 9 })
        {
            var widget = (UglyToad.PdfPig.Tokens.DictionaryToken)saved.Structure.GetObject(new(number, 0))!.Data;
            var ap = (UglyToad.PdfPig.Tokens.DictionaryToken)widget.Data["AP"];
            var normal = (UglyToad.PdfPig.Tokens.DictionaryToken)ap.Data["N"];
            Assert.Equal(11, ((UglyToad.PdfPig.Tokens.IndirectReferenceToken)normal.Data["Off"]).Data.ObjectNumber);
            Assert.Equal(10, ((UglyToad.PdfPig.Tokens.IndirectReferenceToken)normal.Data.Single(k => k.Key != "Off").Value).Data.ObjectNumber);
        }
        saved.Dispose();
        var until = DateTime.UtcNow.AddSeconds(20);
        while ((f.Vm.IsClassifying || f.Vm.IsIndexing) && DateTime.UtcNow < until) await Task.Delay(20);
        Assert.True(f.Vm.FlattenFormsCommand.CanExecute(null), f.Vm.StatusText);
        f.Vm.FlattenFormsCommand.Execute(null);
        Assert.True(f.Vm.HasUnsavedEdits);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        Assert.Empty(AcroFormEngine.ReadFields(f.Source));
        using var flat = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        var form = (UglyToad.PdfPig.Tokens.DictionaryToken)flat.Structure.GetObject(new(5, 0))!.Data;
        Assert.Empty(((UglyToad.PdfPig.Tokens.ArrayToken)form.Data["Fields"]).Data);
        Assert.Empty(((UglyToad.PdfPig.Tokens.ArrayToken)form.Data["CO"]).Data);
        CheckFaces(f.Source, true);
    });

    [Fact]
    public Task FormTypingSurvivesTabSwitchUndoRedoAndSaveWithoutApply() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        f.Vm.NewFormFieldName = "Endereço";
        f.Vm.AddTextFormFieldCommand.Execute(null);
        var field = Assert.Single(f.Vm.FormFields);
        var tab = f.Vm.ActiveTab;
        f.Vm.FormFieldEditValue = "Rua";
        f.Vm.FormFieldEditValue = "Rua São João";
        Assert.Equal("Rua São João", field.Value);
        await f.Vm.OpenFileAsync(f.Other);
        f.Vm.ActiveTab = tab;
        Assert.Equal("Rua São João", f.Vm.FormFieldEditValue);
        f.Vm.UndoCommand.Execute(null);
        Assert.Equal(string.Empty, f.Vm.FormFieldEditValue);
        f.Vm.RedoCommand.Execute(null);
        Assert.Equal("Rua São João", f.Vm.FormFieldEditValue);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var saved = Assert.Single(AcroFormEngine.ReadFields(f.Source));
        Assert.Equal("Rua São João", saved.Value);
        Assert.InRange(Math.Abs(field.Bounds.Left - saved.Bounds.Left), 0, 0.000002);
        Assert.InRange(Math.Abs(field.Bounds.Bottom - saved.Bounds.Bottom), 0, 0.000002);
        Assert.InRange(Math.Abs(field.Bounds.Width - saved.Bounds.Width), 0, 0.000002);
        Assert.InRange(Math.Abs(field.Bounds.Height - saved.Bounds.Height), 0, 0.000002);
    });
}
