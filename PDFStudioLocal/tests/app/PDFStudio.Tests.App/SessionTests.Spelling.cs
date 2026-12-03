using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Data;
using System.Windows.Threading;
using PDFStudio.App;
using PDFStudio.App.Services;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.Analysis;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task SpellingCorrectionKeepsTheSourceFontsAndTextPositionsInTheSavedPdf() => Sta(async () =>
    {
        await using var f = new Fixture();
        CopyFormFixture(f, "mixed-font-line.pdf");
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.ObjectProvider!.GetPageModel(0)!;
        var anchor = page.TextObjects.Single(t => t.OriginalText == "BETA");
        var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), anchor.Quad);
        viewer.BeginInlineEdit(0, corners.Average(c => c.X), corners.Average(c => c.Y));
        var window = new TextDraftWindow(viewer, viewer.TextDraft!) { Left = -16000, ShowInTaskbar = false };
        try
        {
            window.Show();
            var editor = window.Editor.StyledEditor;
            var paragraph = Assert.IsType<Paragraph>(editor.Document.Blocks.FirstBlock);
            var spans = paragraph.Inlines.Cast<Span>().ToArray();
            Assert.IsType<Run>(spans[0].Inlines.FirstInline).Text = "O ";
            Assert.IsType<Run>(spans[1].Inlines.FirstInline).Text = "projetoo";
            var openReview = window.Dispatcher.InvokeAsync(() => SpellingReview.Open(editor));
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (!window.OwnedWindows.OfType<SpellingWindow>().Any()) await Task.Delay(25, limit.Token);
            var review = window.OwnedWindows.OfType<SpellingWindow>().Single();
            try
            {
                while (!review.Suggestions.Items.Contains("projeto")) await Task.Delay(25, limit.Token);
                review.Suggestions.SelectedItem = "projeto";
                review.ReplaceButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (review.Status.Text != "Revisão concluída.") await Task.Delay(25, limit.Token);
            }
            finally { review.Close(); }
            await openReview;
            Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage);
        }
        finally { window.Close(); }
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var saved = new PdfAnalyzer().Analyze(f.Source).Pages.Single();
        foreach (var (original, updated) in new[] { ("ALFA", "O"), ("BETA", "projeto"), ("TOTAL", "TOTAL") })
        {
            var before = page.TextObjects.Single(t => t.OriginalText.Trim() == original);
            var after = saved.TextObjects.Single(t => t.OriginalText.Trim() == updated);
            Assert.Equal(before.Font!.BaseFont, after.Font!.BaseFont);
            Assert.Equal(before.FontSize, after.FontSize);
            Assert.Equal(before.TransformMatrix, after.TransformMatrix);
        }
    });

    [Fact]
    public Task FormFieldSpellingRespectsInheritedPdfFlagsAndPasswordFields() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string text) => System.Text.Encoding.ASCII.GetBytes(text);
        var source = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R 6 0 R 7 0 R] >> >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 250 200] /Resources << >> /Annots [5 0 R 6 0 R 7 0 R] >>")),
            (4,B("<< /FT /Tx /T (Codigo) /Ff 4194304 /Kids [5 0 R] >>")),
            (5,B("<< /Subtype /Widget /Parent 4 0 R /Rect [10 110 200 135] >>")),
            (6,B("<< /FT /Tx /Subtype /Widget /Ff 8192 /T (Senha) /Rect [10 70 200 95] >>")),
            (7,B("<< /FT /Tx /Subtype /Widget /T (Descricao) /Rect [10 30 200 55] >>"))]);
        System.IO.File.WriteAllBytes(f.Source, source);
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, ShowInTaskbar = false };
        try
        {
            main.Show();
            f.Vm.OpenInspectorTabCommand.Execute("Formularios");
            foreach (var name in new[] { "Descricao", "Codigo", "Senha", "Descricao" })
            {
                f.Vm.SelectedFormField = f.Vm.FormFields.Single(w => w.Name == name);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal(name == "Descricao", SpellingReview.GetEnabled(main.FormValueEditor));
            }
            Assert.False(f.Vm.HasUnsavedEdits);
            Assert.Equal(source, System.IO.File.ReadAllBytes(f.Source));
        }
        finally { main.Close(); }
    });

    [Fact]
    public Task SpellingPreferencesPersistAndUnderlineTypedWordsWithoutChangingTheDocument() => Sta(async () =>
    {
        using var scope = new Fixture();
        var path = System.IO.Path.Combine(scope.Folder, "history.json");
        var history = new DocumentHistory(path);
        await using var f = new Fixture(history);
        var prefix = new Run("O ") { FontWeight = FontWeights.Bold };
        var word = new Run("projeto") { FontStyle = FontStyles.Italic };
        var paragraph = new Paragraph(prefix);
        paragraph.Inlines.Add(word);
        var rich = new RichTextBox(new FlowDocument(paragraph)) { Height = 80 };
        var plain = new TextBox { Text = "projeto", Height = 45 };
        var panel = new StackPanel();
        panel.Children.Add(plain);
        panel.Children.Add(rich);
        var host = new Window { Content = panel, Width = 340, Height = 220, Left = -16000, ShowInTaskbar = false };
        host.SetBinding(SpellingReview.PreferencesProperty, new Binding("Spelling") { Source = f.Vm });
        SpellingReview.SetEnabled(plain, true);
        SpellingReview.SetEnabled(rich, true);
        static SpellingUnderline? Mark(UIElement editor) =>
            AdornerLayer.GetAdornerLayer(editor)?.GetAdorners(editor)?.OfType<SpellingUnderline>().SingleOrDefault();
        static async Task WaitUntil(Func<bool> condition)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (!condition()) await Task.Delay(35, timeout.Token);
        }
        try
        {
            host.Show();
            plain.AppendText("o");
            word.Text += "o";
            await WaitUntil(() => Mark(rich) != null && Mark(plain) != null);
            Assert.Equal((2, 8), Assert.Single(Mark(rich)!.Ranges));
            Assert.Equal((0, 8), Assert.Single(Mark(plain)!.Ranges));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            foreach (var mark in new[] { Mark(plain)!, Mark(rich)! })
            {
                var bitmap = new RenderTargetBitmap((int)mark.ActualWidth, (int)mark.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(mark);
                var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
                bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
                Assert.True(Enumerable.Range(0, pixels.Length / 4).Any(i => pixels[4 * i + 2] > pixels[4 * i + 1] + 20),
                    "A revisão deve desenhar o sublinhado na área de texto.");
            }
            var dialog = new DocumentPreferencesWindow(history) { Left = -16000, ShowInTaskbar = false };
            Exception? failure = null;
            dialog.Loaded += (_, _) =>
            {
                try
                {
                    dialog.Categories.SelectedItem = dialog.SpellingTab;
                    dialog.SpellingChoice.SelectedValue = "en-US";
                    dialog.UnderlineSpelling.IsChecked = false;
                    Assert.True(new DocumentHistory(path).SetDocumentPreferences(3, null));
                    dialog.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception error) { failure = error; dialog.Close(); }
            };
            dialog.ShowDialog();
            if (failure != null) throw failure;
            var saved = new DocumentHistory(path).Read();
            Assert.Equal(new SpellingPreferences("en-US", false), saved.Spelling);
            Assert.Equal(3, saved.RecentCount);
            await WaitUntil(() => Mark(rich) == null && Mark(plain) == null);
            Assert.Equal(saved.Spelling, SpellingReview.GetPreferences(rich));
            var review = new SpellingWindow(rich);
            review.Show();
            try { Assert.Equal("en-US", ((SpellingLanguage)review.LanguageBox.SelectedItem).Code); }
            finally { review.Close(); }
            Assert.True(history.SetDocumentPreferences(null, null, underlineSpelling: true));
            await WaitUntil(() => Mark(rich) != null);
            word.Text = "project";
            prefix.Text = "A ";
            await Task.Delay(650);
            Assert.Null(Mark(rich));
            Assert.Equal("A project", new SpellingBuffer(rich).Text.TrimEnd());
            Assert.Equal(FontWeights.Bold, prefix.FontWeight);
            Assert.Equal(FontStyles.Italic, word.FontStyle);
        }
        finally { host.Close(); }
    });

    [Fact]
    public Task PortugueseSpellingCorrectsStyledTextAndKeepsPersonalWordsByLanguage() => Sta(async () =>
    {
        using var f = new Fixture();
        var original = new Run("O pro") { FontWeight = FontWeights.Bold };
        var ending = new Run("jetoo foi aprovado.") { Foreground = Brushes.DarkRed };
        var paragraph = new Paragraph(original);
        paragraph.Inlines.Add(ending);
        var editor = new RichTextBox(new FlowDocument(paragraph));
        var dialog = new SpellingWindow(editor);
        dialog.Show();
        try
        {
            async Task WaitFor(Func<bool> condition)
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                while (!condition()) await Task.Delay(30, limit.Token);
            }
            var lang = dialog.LanguageBox.Items.Cast<SpellingLanguage>().Single(l => l.Code == "pt-BR");
            dialog.LanguageBox.SelectedItem = lang;
            await WaitFor(() => dialog.Status.Text.Contains("projetoo", StringComparison.Ordinal));
            Assert.Contains("projeto", dialog.Suggestions.Items.Cast<string>());
            dialog.Suggestions.SelectedItem = "projeto";
            dialog.ReplaceButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => dialog.Status.Text == "Revisão concluída.");
            Assert.Equal("O pro", original.Text);
            Assert.Equal("jeto foi aprovado.", ending.Text);
            Assert.Equal(FontWeights.Bold, original.FontWeight);
            Assert.Equal(Brushes.DarkRed, ending.Foreground);
            const string personal = "Zulpramerix";
            Assert.NotNull(SpellingDictionary.Next(lang, personal, 0, default, f.Folder));
            SpellingDictionary.Add(lang, personal, f.Folder);
            Assert.Null(SpellingDictionary.Next(lang, personal, 0, default, f.Folder));
            var english = dialog.LanguageBox.Items.Cast<SpellingLanguage>().Single(l => l.Code == "en-US");
            var irishEnglish = dialog.LanguageBox.Items.Cast<SpellingLanguage>().Single(l => l.Code == "en-IE");
            Assert.Equal("en_GB.dic", System.IO.Path.GetFileName(irishEnglish.FileName));
            Assert.Contains(dialog.LanguageBox.Items.Cast<SpellingLanguage>(), l => l.Code == "de-DE" && l.FileName.EndsWith("de_DE_frami.dic"));
            Assert.NotNull(SpellingDictionary.Next(english, personal, 0, default, f.Folder));
            var personalEditor = new PersonalDictionaryWindow(lang, f.Folder);
            personalEditor.Show();
            try
            {
                Assert.Contains(personal, personalEditor.Entries.Items.Cast<string>());
                personalEditor.Word.Text = "duas palavras";
                personalEditor.AddButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("Digite uma palavra por vez.", personalEditor.Status.Text);
                personalEditor.Word.Text = "Qaxiruta";
                personalEditor.AddButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Null(SpellingDictionary.Next(lang, "Qaxiruta", 0, default, f.Folder));
                personalEditor.Entries.SelectedItem = personal;
                personalEditor.RemoveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.DoesNotContain(personal, personalEditor.Entries.Items.Cast<string>());
                Assert.NotNull(SpellingDictionary.Next(lang, personal, 0, default, f.Folder));
                Assert.Null(SpellingDictionary.Next(lang, "Qaxiruta", 0, default, f.Folder));
            }
            finally { personalEditor.Close(); }
        }
        finally { dialog.Close(); }
    });
}
