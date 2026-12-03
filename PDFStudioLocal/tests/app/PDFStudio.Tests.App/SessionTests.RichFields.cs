using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.Core.Forms;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task CreatingRichFieldPreservesTwoParagraphsAndDefaultTypeface() => Sta(async () =>
    {
        await using var f = new Fixture();
        await f.Open();
        f.Vm.NewFormFieldName = "Observações";
        f.Vm.AddRichFormFieldCommand.Execute(null);
        var field = Assert.IsType<PDFStudio.DocumentModel.PdfFormField>(f.Vm.SelectedFormField);
        Assert.True(field.IsRichText && field.IsMultiline);
        var editor = new RichFieldWindow(field);
        var first = Assert.IsType<Paragraph>(editor.Editor.Document.Blocks.FirstBlock);
        first.Inlines.Add(new Run("Uma linha"));
        var second = new Paragraph(new Run("Outra ação") { TextDecorations = TextDecorations.Underline }) { TextAlignment = TextAlignment.Right };
        editor.Editor.Document.Blocks.Add(second);
        Assert.True(editor.ReadResult());
        Assert.Equal("Uma linha\nOutra ação", editor.Value);
        f.Vm.Viewer!.UpdateFormField(field, editor.Value, false, rich: editor.Markup);
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.Empty(field.Value);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var saved = Assert.Single(AcroFormEngine.ReadFields(f.Source), item => item.Name == "Observações");
        Assert.True(saved.IsMultiline && saved.IsRichText);
        Assert.Equal(field.DefaultRichStyle, saved.DefaultRichStyle);
        var paragraphs = System.Xml.Linq.XElement.Parse(saved.RichValue!).Elements().ToArray();
        Assert.Equal(2, paragraphs.Length);
        Assert.Equal("text-align:right", (string?)paragraphs[1].Attribute("style"));
        var runs = RichFieldText.Read(saved.RichValue);
        Assert.Equal(editor.Value, saved.Value.ReplaceLineEndings("\n"));
        Assert.Equal(editor.Value, string.Concat(runs.Select(r => r.Text)));
        var style = RichFieldText.ResolveStyle(runs.Last().Style, saved);
        Assert.Equal("Arial", style.Family);
        Assert.Equal(11, style.Size);
        Assert.Equal(2, style.Alignment);
        Assert.True(style.Underline);
        editor.Close();
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task RichFieldEditsKeepTheStyledValueAndBothWidgetAppearancesAfterReopening(bool streamValue) => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        static string PdfText(string s) => "<FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(s)) + ">";
        string xml = "<body xmlns='http://www.w3.org/1999/xhtml'><p><span style='font-family:Arial;font-size:11pt'>Nome: </span>" +
            "<span style='font-family:Arial;font-size:16pt;font-style:italic;color:#cc2222'>João</span></p></body>";
        var data = Encoding.UTF8.GetBytes(xml);
        var original = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R] >> >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 320 180] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Annots [6 0 R] /Resources << >> >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /Annots [7 0 R] /Resources << >> >>")),
            (5,B($"<< /T (Cliente) /FT /Tx /Ff 33558528 /V {PdfText("Nome: João")} /RV {(streamValue ? "8 0 R" : PdfText(xml))} /Kids [6 0 R 7 0 R] >>")),
            (6,B("<< /Type /Annot /Subtype /Widget /Parent 5 0 R /Rect [20 30 280 140] >>")),
            (7,B("<< /Type /Annot /Subtype /Widget /Parent 5 0 R /Rect [20 25 280 135] >>")),
            (8,[.. B($"<< /Length {data.Length} >>\nstream\n"), ..data, ..B("\nendstream")])]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var vm = f.Vm;
        var field = vm.FormFields.First();
        Assert.True(field.IsRichText);
        Assert.Equal(xml, field.RichValue);
        vm.SelectedFormField = field;
        vm.FormFieldEditValue = "Nome: José";
        Assert.Contains("José", string.Concat(RichFieldText.Read(field.RichValue).Select(r => r.Text)));
        Assert.Contains("color:#cc2222", RichFieldText.Read(field.RichValue).Last().Style);
        await vm.UndoCommand.ExecuteAsync(null);
        Assert.Equal(xml, field.RichValue);
        await vm.RedoCommand.ExecuteAsync(null);
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(vm, services) { Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            main.Show();
            vm.OpenInspectorTabCommand.Execute("Formularios");
            vm.SelectedFormField = field;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(main.FormatRichAnswer.IsVisible);
            Exception? failure = null;
            _ = main.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                var dialog = Assert.Single(main.OwnedWindows.OfType<RichFieldWindow>());
                try
                {
                    var para = Assert.IsType<Paragraph>(dialog.Editor.Document.Blocks.FirstBlock);
                    var last = Assert.IsType<Run>(para.Inlines.LastInline);
                    Assert.Equal(FontStyles.Italic, last.FontStyle);
                    dialog.Editor.Selection.Select(last.ContentStart,last.ContentEnd);
                    dialog.Editor.Selection.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Bold);
                    dialog.ColorBox.Text = "#14803C";
                    dialog.ApplyColor.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(dialog.ReadResult());
                    dialog.DialogResult = true;
                }
                catch (Exception e) { failure = e; dialog.Close(); }
            });
            main.FormatRichAnswer.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            Assert.Contains("font-weight:bold", field.RichValue);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
            await vm.SaveCommand.ExecuteAsync(null);
            Assert.False(vm.HasUnsavedEdits, f.Dialogs.LastMessage ?? vm.StatusText);
            var fields = AcroFormEngine.ReadFields(f.Source);
            Assert.Equal(2, fields.Count);
            foreach (var reopened in fields)
            {
                Assert.Equal("Nome: José", reopened.Value);
                var runs = RichFieldText.Read(reopened.RichValue);
                Assert.Equal(reopened.Value, string.Concat(runs.Select(r => r.Text)));
                Assert.Contains("font-weight:bold", runs.Last().Style);
            }
            if (streamValue)
            {
                var saved = vm.FormFields.First();
                var differentColor = saved.RichValue!.Replace("#14803C", "#2299AA", StringComparison.Ordinal);
                Assert.True(vm.Viewer!.UpdateFormField(saved, saved.Value, false, rich: differentColor));
                await vm.UndoCommand.ExecuteAsync(null);
                Assert.Equal(saved.OriginalRichValue, saved.RichValue);
                await vm.RedoCommand.ExecuteAsync(null);
            }
            vm.FlattenFormsCommand.Execute(null);
            await vm.SaveCommand.ExecuteAsync(null);
            Assert.False(vm.HasUnsavedEdits, vm.StatusText);
            using var flat = PdfDocument.Open(f.Source);
            foreach (var page in flat.GetPages())
            {
                Assert.Contains("José", page.Text);
                var name = Assert.Single(page.Letters, l => l.Value == "J");
                var label = Assert.Single(page.Letters, l => l.Value == "N");
                Assert.Equal(16, name.PointSize, 1);
                Assert.Equal(11, label.PointSize, 1);
                Assert.NotEqual(label.FontName, name.FontName);
                var (red, green, blue) = name.Color.ToRGBValues();
                Assert.Equal((streamValue ? 34 : 20) / 255d, red, 3);
                Assert.Equal((streamValue ? 153 : 128) / 255d, green, 3);
                Assert.Equal((streamValue ? 170 : 60) / 255d, blue, 3);
            }
        }
        finally { main.Close(); }
    });
}
