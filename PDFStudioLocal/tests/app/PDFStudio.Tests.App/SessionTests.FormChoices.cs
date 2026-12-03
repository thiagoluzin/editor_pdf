using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.Core.Forms;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task SuggestionHistorySkipsUnnamedAndNonExportableFieldsEvenWhenTheirValuesAreSaved() => Sta(async () =>
    {
        await using var storage = new Fixture();
        var history = new DocumentHistory(Path.Combine(storage.Folder, "preferences.json"));
        await using var f = new Fixture(history: history);
        static byte[] B(string text) => System.Text.Encoding.ASCII.GetBytes(text);
        File.WriteAllBytes(f.Source, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R 5 0 R 6 0 R] >> >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 250 200] /Resources << >> /Annots [4 0 R 5 0 R 6 0 R] >>")),
            (4,B("<< /FT /Tx /Subtype /Widget /Rect [10 110 200 135] >>")),
            (5,B("<< /FT /Tx /Subtype /Widget /Ff 4 /T (Privado) /Rect [10 70 200 95] >>")),
            (6,B("<< /FT /Tx /Subtype /Widget /T (Cidade) /Rect [10 30 200 55] >>"))]));
        await f.Open();
        f.Vm.SuggestFormAnswers = true;
        foreach (var current in f.Vm.FormFields.ToArray())
        {
            f.Vm.SelectedFormField = current;
            f.Vm.FormFieldEditValue = current.Name == "Cidade" ? "Recife" : "Manter no documento";
        }
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var saved = AcroFormEngine.ReadFields(f.Source);
        Assert.Equal(2, saved.Count(v => v.Value == "Manter no documento"));
        Assert.Equal(new DocumentHistory.FormAnswer("Cidade", "Recife"), Assert.Single(history.Read().FormAnswers));
    });

    [Fact]
    public Task SavedFormAnswersCompleteMatchingFieldsAcrossDocumentsAndCanBeForgotten() => Sta(async () =>
    {
        await using var storage = new Fixture();
        var path = Path.Combine(storage.Folder, "preferences.json");
        DocumentHistory History() => new(path);
        await using var first = new Fixture(history: History());
        CopyFormFixture(first, "form-text-layout.pdf");
        await first.Open();
        Assert.False(first.Vm.SuggestFormAnswers);
        first.Vm.SuggestFormAnswers = true;
        first.Vm.SelectedFormField = first.Vm.FormFields.Single(f => f.Name == "Codigo");
        first.Vm.FormFieldEditValue = "AB";
        first.Vm.FormFieldEditValue = "AB12";
        Assert.Empty(History().Read().FormAnswers);
        first.Vm.SelectedFormField = first.Vm.FormFields.Single(f => f.Name == "Notas");
        first.Vm.FormFieldEditValue = "AB outra resposta";
        first.Vm.SelectedFormField = first.Vm.FormFields.Single(f => f.IsPassword);
        Assert.False(first.Vm.Viewer!.UpdateFormField(first.Vm.SelectedFormField, "segredo", false));
        await first.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(first.Vm.HasUnsavedEdits, first.Vm.StatusText);
        var remembered = History().Read().FormAnswers;
        Assert.Equal(2, remembered.Count);
        Assert.Contains(remembered, item => item.Name == "Codigo" && item.Value == "AB12");
        Assert.Contains(remembered, item => item.Name == "Notas" && item.Value == "AB outra resposta");

        await using var second = new Fixture(history: History());
        CopyFormFixture(second, "form-text-layout.pdf");
        await second.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var window = new MainWindow(second.Vm, services) { Left = -15000, ShowInTaskbar = false };
        try
        {
            window.Show();
            second.Vm.OpenInspectorTabCommand.Execute("Formularios");
            second.Vm.SelectedFormField = second.Vm.FormFields.Single(f => f.Name == "Codigo");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(window.SuggestAnswers.IsChecked);
            window.FormValueEditor.Text = "X";
            Assert.Empty(window.PreviousAnswers.Items);
            window.FormValueEditor.Text = "ab";
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var suggestion = Assert.Single(Descendants<Button>(window.PreviousAnswers));
            Assert.Equal("AB12", suggestion.Content);
            suggestion.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("AB12", window.FormValueEditor.Text);
            await second.Vm.SaveCommand.ExecuteAsync(null);
            Assert.Equal("AB12", AcroFormEngine.ReadFields(second.Source).Single(f => f.Name == "Codigo").Value);
            Assert.Equal(2, History().Read().FormAnswers.Count);
            var manager = new FormAnswerHistoryWindow(History()) { Owner = window };
            try
            {
                manager.Show();
                manager.Filter.Text = "outra";
                Assert.Single(manager.Entries.Items);
                manager.Entries.SelectedIndex = 0;
                Assert.True(manager.Forget.IsEnabled);
                manager.Forget.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Empty(manager.Entries.Items);
                manager.Filter.Text = "";
                Assert.Equal("AB12", Assert.IsType<DocumentHistory.FormAnswer>(Assert.Single(manager.Entries.Items)).Value);
                Assert.Equal("Codigo", Assert.Single(History().Read().FormAnswers).Name);
            }
            finally { manager.Close(); }
            window.SuggestAnswers.IsChecked = false;
            Assert.False(History().Read().SuggestFormAnswers);
            Assert.Empty(History().Read().FormAnswers);
            window.SuggestAnswers.IsChecked = true;
            second.Vm.FormFieldEditValue = "a";
            Assert.Empty(window.PreviousAnswers.Items);
            second.Vm.FormFieldEditValue = "AB12";
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task MultilineCombAndPasswordFieldsKeepLayoutAndPrivateInputOutOfSavedFiles() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-text-layout.pdf");
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            main.Show();
            f.Vm.OpenInspectorTabCommand.Execute("Formularios");
            var password = f.Vm.FormFields.Single(w => w.Name == "Senha");
            var notes = f.Vm.FormFields.Single(w => w.Name == "Notas");
            var code = f.Vm.FormFields.Single(w => w.Name == "Codigo");
            Assert.Equal("Courier", notes.TextFont);
            Assert.Equal("Times-Bold", code.TextFont);
            f.Vm.SelectedFormField = password;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var secretEditor = (FormPasswordEditor)main.FindName("PasswordEditor");
            var input = Assert.IsType<PasswordBox>(secretEditor.Content);
            const string temporary = "teste-privado-formulario";
            input.Password = temporary;
            Assert.False(f.Vm.Viewer!.UpdateFormField(password, temporary, false));
            Assert.False(f.Vm.HasUnsavedEdits);
            f.Vm.SelectedFormField = notes;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var text = (TextBox)main.FindName("FormValueEditor");
            Assert.True(text.AcceptsReturn);
            text.Text = "Αθήνα\nКиев";
            f.Vm.SelectedFormField = code;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.False(text.AcceptsReturn);
            Assert.Equal(4, text.MaxLength);
            text.Text = "A7";
            f.Vm.SelectedFormField = password;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Same(input, secretEditor.Content);
            Assert.Equal(temporary, input.Password);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            var bytes = File.ReadAllBytes(f.Source);
            var ascii = System.Text.Encoding.ASCII.GetString(bytes);
            Assert.DoesNotContain(temporary, ascii);
            Assert.DoesNotContain(Convert.ToHexString(System.Text.Encoding.BigEndianUnicode.GetBytes(temporary)), ascii);
            var reopened = AcroFormEngine.ReadFields(f.Source);
            Assert.Contains(reopened, w => w.IsPassword && w.Value.Length == 0);
            Assert.Contains(reopened, w => w.IsMultiline && w.Value.ReplaceLineEndings("\n") == "Αθήνα\nКиев");
            var until = DateTime.UtcNow.AddSeconds(20);
            while ((f.Vm.IsClassifying || f.Vm.IsIndexing) && DateTime.UtcNow < until) await Task.Delay(20);
            f.Vm.FlattenFormsCommand.Execute(null);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(f.Source);
            var page = pdf.GetPage(1);
            Assert.Contains("Αθήνα", page.Text);
            Assert.Contains("Киев", page.Text);
            Assert.DoesNotContain(temporary, page.Text);
            var comb = page.Letters.Where(l => l.StartBaseLine.Y is > 80 and < 110).ToArray();
            Assert.Equal(["A", "7"], comb.Select(l => l.Value));
            Assert.InRange(comb[0].BoundingBox.Centroid.X, 82, 88);
            Assert.InRange(comb[1].BoundingBox.Centroid.X, 132, 138);
            Assert.All(comb, l => Assert.Contains("Times", l.FontName));
            var greek = page.Letters.First(l => l.Value == "Α");
            var cyrillic = page.Letters.First(l => l.Value == "К");
            Assert.True(greek.StartBaseLine.Y > cyrillic.StartBaseLine.Y + 11);
        }
        finally { main.Close(); }
    });

    private static void CopyFormFixture(Fixture f, string name)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        File.Copy(Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures", name), f.Source, true);
    }

    [Fact]
    public Task FilledFieldKeepsPrivateCidFontCodesMetricsAndShapesAfterSavingAndFlattening() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-private-font.pdf");
        await f.Open();
        var field = Assert.Single(f.Vm.FormFields);
        Assert.Equal("StudioQATriangles", field.SourceFont?.BaseFont);
        f.Vm.SelectedFormField = field;
        f.Vm.FormFieldEditValue = "ΩÁ";
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        Assert.Equal("ΩÁ", Assert.Single(AcroFormEngine.ReadFields(f.Source)).Value);
        var until = DateTime.UtcNow.AddSeconds(20);
        while ((f.Vm.IsClassifying || f.Vm.IsIndexing) && DateTime.UtcNow < until) await Task.Delay(20);
        f.Vm.FlattenFormsCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        Assert.Empty(AcroFormEngine.ReadFields(f.Source));
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        var letters = pdf.GetPage(1).Letters;
        Assert.Equal("ΩÁΩÁ", string.Concat(letters.Select(l => l.Value)));
        Assert.All(letters, l => Assert.Equal("StudioQATriangles", l.FontName));
        Assert.InRange(letters[3].StartBaseLine.X - letters[2].StartBaseLine.X, 16.19, 16.21);
        using var display = new PDFStudio.Rendering.PdfiumDocumentService().Open(f.Source);
        using var painted = display.RenderPage(0, 2);
        int black = 0;
        for (var y = 35; y < 75; y++)
        for (var x = 38; x < 110; x++)
        {
            var reference = painted.GetPixel(x, y);
            if (reference.Red < 16) black++;
            Assert.Equal(reference, painted.GetPixel(x, y + 180));
        }
        Assert.True(black > 200);
    });

    [Fact]
    public Task MultilineFieldKeepsItsPrivateFontEvenWhenTheSubsetHasNoSpace() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-private-font.pdf");
        const string originalValue = "/V<FEFF00C1>";
        var encoding = System.Text.Encoding.Latin1;
        var content = encoding.GetString(File.ReadAllBytes(f.Source));
        Assert.Contains(originalValue, content);
        File.WriteAllBytes(f.Source, encoding.GetBytes(content.Replace(originalValue, "/Ff 4096".PadRight(originalValue.Length))
            .Replace("[20 50 180 74]", "[20 12 180 74]")));
        await f.Open();
        var field = Assert.Single(f.Vm.FormFields);
        Assert.True(field.IsMultiline);
        f.Vm.SelectedFormField = field;
        f.Vm.FormFieldEditValue = "ΩÁ\nÁΩ";
        f.Vm.FlattenFormsCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        var letters = pdf.GetPage(1).Letters;
        Assert.Equal("ΩÁΩÁÁΩ", string.Concat(letters.Select(l => l.Value)));
        Assert.All(letters, l => Assert.Equal("StudioQATriangles", l.FontName));
        Assert.True(letters[2].StartBaseLine.Y > letters[4].StartBaseLine.Y + 16);
    });

    [Fact]
    public Task AddingTextFieldRetainsAnExistingPrivateHelvResource() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-private-font.pdf");
        var encoding = System.Text.Encoding.Latin1;
        var source = encoding.GetString(File.ReadAllBytes(f.Source));
        Assert.Contains("/Private ", source);
        File.WriteAllBytes(f.Source, encoding.GetBytes(source.Replace("/Private ", "/Helv    ", StringComparison.Ordinal)));
        await f.Open();
        var imported = Assert.Single(f.Vm.FormFields);
        Assert.Equal("StudioQATriangles", imported.SourceFont?.BaseFont);
        f.Vm.NewFormFieldName = "Cidade";
        f.Vm.AddTextFormFieldCommand.Execute(null);
        f.Vm.FormFieldEditValue = "Porto";
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var saved = AcroFormEngine.ReadFields(f.Source);
        Assert.Equal("StudioQATriangles", saved.Single(w => w.Name == imported.Name).SourceFont?.BaseFont);
        Assert.Equal("Helvetica", saved.Single(w => w.Name == "Cidade").SourceFont?.BaseFont);
        Assert.Equal("Porto", saved.Single(w => w.Name == "Cidade").Value);
    });

    [Fact]
    public Task CreatedFieldOnRotatedPageKeepsHorizontalTextAfterEditingAndFlattening() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-choices-rotated.pdf");
        await f.Open();
        f.Vm.NewFormFieldName = "Cidade";
        f.Vm.AddTextFormFieldCommand.Execute(null);
        f.Vm.FormFieldEditValue = "Porto";
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var field = AcroFormEngine.ReadFields(f.Source).Single(w => w.Name == "Cidade");
        Assert.Equal(90, field.AppearanceRotation);
        Assert.True(field.Bounds.Height > field.Bounds.Width);
        var until = DateTime.UtcNow.AddSeconds(20);
        while ((f.Vm.IsClassifying || f.Vm.IsIndexing) && DateTime.UtcNow < until) await Task.Delay(20);
        f.Vm.SelectedFormField = f.Vm.FormFields.Single(w => w.Name == "Cidade");
        f.Vm.FormFieldEditValue = "Porto Azul";
        f.Vm.FlattenFormsCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        Assert.Empty(AcroFormEngine.ReadFields(f.Source));
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        var letters = pdf.GetPage(1).Letters;
        var start = string.Concat(letters.Select(l => l.Value)).IndexOf("Porto Azul", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var first = letters[start].StartBaseLine;
        var last = letters[start + 9].StartBaseLine;
        Assert.True(last.X > first.X + 15);
        Assert.InRange(Math.Abs(last.Y - first.Y), 0, 0.001);
    });

    [Fact]
    public Task ChoiceControlsOnRotatedPageSaveExportValuesAndMultipleSelections() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-choices-rotated.pdf");
        var original = File.ReadAllBytes(f.Source);
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            main.Show();
            f.Vm.OpenInspectorTabCommand.Execute("Formularios");
            var viewer = f.Vm.Viewer!;
            Assert.True(viewer.InvokeFormFieldAt(0, 57 * viewer.Zoom, 100 * viewer.Zoom));
            var trip = f.Vm.SelectedFormField!;
            Assert.Equal("Reserva.Trecho", trip.Name);
            Assert.Equal(["Trem", "Avião", "Balsa"], trip.Options);
            Assert.Equal("TR", trip.Value);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var editor = (FormChoiceEditor)main.FindName("ChoiceEditor");
            var combo = (ComboBox)editor.FindName("DropDown");
            Assert.True(combo.IsVisible);
            Assert.Equal(0, combo.SelectedIndex);
            combo.SelectedIndex = 1;
            Assert.Equal("AIR", trip.Value);
            var days = f.Vm.FormFields.Single(w => w.Name == "Dias");
            f.Vm.SelectedFormField = days;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var list = (ListBox)editor.FindName("OptionsList");
            Assert.True(list.IsVisible);
            Assert.Equal(2, list.SelectedItems.Count);
            list.SelectedItems.Remove(days.Choices[0]);
            list.SelectedItems.Add(days.Choices[1]);
            Assert.Equal([1, 2], days.ChoiceIndices);
            f.Vm.UndoCommand.Execute(null);
            Assert.Equal([2], days.ChoiceIndices);
            Assert.Single(list.SelectedItems);
            f.Vm.RedoCommand.Execute(null);
            Assert.Equal(2, list.SelectedItems.Count);
            f.Vm.SelectedFormField = f.Vm.FormFields.Single(w => w.Name == "Outro");
            f.Vm.FormFieldEditValue = "Visitante — região Sul";
            Assert.Equal(original, File.ReadAllBytes(f.Source));
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            var fields = AcroFormEngine.ReadFields(f.Source);
            Assert.Contains(fields, w => w.Name == "Reserva.Trecho" && w.Value == "AIR" && w.ChoiceIndices.SequenceEqual([1]));
            Assert.Contains(fields, w => w.Name == "Dias" && w.ChoiceIndices.SequenceEqual([1, 2]));
            Assert.Contains(fields, w => w.Name == "Outro" && w.Value == "Visitante — região Sul" && w.ChoiceIndices.Count == 0);
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(f.Source);
            var multi = (UglyToad.PdfPig.Tokens.DictionaryToken)pdf.Structure.GetObject(new(8, 0))!.Data;
            var values = (UglyToad.PdfPig.Tokens.ArrayToken)multi.Data["V"];
            Assert.Equal(["TER", "SEX"], values.Data.Cast<UglyToad.PdfPig.Tokens.StringToken>().Select(t => t.Data));
        }
        finally { main.Close(); }
    });
}
