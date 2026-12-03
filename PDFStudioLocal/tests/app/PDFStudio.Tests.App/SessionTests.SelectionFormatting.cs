using System.Windows.Controls;
using PDFStudio.App;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData("left")]
    [InlineData("center")]
    [InlineData("right")]
    [InlineData("justify")]
    public Task ApplyingParagraphAlignmentKeepsTheTextAndPositionsTheShortLineWithinTheColumn(string alignment) => Sta(async () =>
    {
        using var f = new Fixture();
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Courier);
        var page = builder.AddPage(400, 240);
        page.AddText("Uma linha mais extensa", 14, new(35, 165), font);
        page.AddText("Outra linha", 14, new(35, 148), font);
        page.AddText("VIZINHO", 14, new(35, 35), font);
        File.WriteAllBytes(f.Source, builder.Build());
        await f.Open();
        await f.Vm.FormatTextSelectionAsync((paragraphs, _) =>
        {
            var phrase = paragraphs.Single(p => p.Text.Contains("Uma") && p.Text.Contains("Outra"));
            var dialog = new FormatSelectionWindow([phrase], null);
            try
            {
                dialog.SourceText.Select(0, 0);
                dialog.Format.SelectedItem = dialog.Format.Items.Cast<ComboBoxItem>().Single(item => Equals(item.Tag, alignment));
                return Assert.IsType<PDFStudio.Core.Editing.ParagraphFormatSelection>(dialog.ReadSelection());
            }
            finally { dialog.Close(); }
        });
        Assert.True(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        using var pdf = PdfDocument.Open(f.Source);
        var letters = pdf.GetPage(1).Letters;
        var first = letters.Single(l => l.Value == "U");
        var last = letters.Single(l => l.Value == "O" && l.StartBaseLine.Y > 100);
        var external = letters.Single(l => l.Value == "V");
        double aligned = alignment switch { "right" => 92.4, "center" => 46.2, _ => 0 };
        Assert.Equal(35, first.StartBaseLine.X, 1);
        Assert.Equal(165, first.StartBaseLine.Y, 1);
        Assert.Equal(first.StartBaseLine.X + aligned, last.StartBaseLine.X, 1);
        Assert.Equal(35, external.StartBaseLine.Y, 1);
    });

    [Fact]
    public Task ChangingParagraphLineSpacingKeepsItsFirstBaselineAndAdjacentParagraph() => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string value) => System.Text.Encoding.ASCII.GetBytes(value);
        const string paint = "BT /F1 14 Tf 35 180 Td (Primeira linha extensa) Tj 0 -17 Td (Segunda linha extensa) Tj ET BT /F1 12 Tf 35 45 Td (VIZINHO) Tj ET";
        File.WriteAllBytes(f.Source, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 360 260] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")),
            (4,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (5,B($"<< /Length {paint.Length} >>\nstream\n{paint}\nendstream"))]));
        await f.Open();
        await f.Vm.FormatTextSelectionAsync((paragraphs, _) =>
        {
            var phrase = paragraphs.Single(p => p.Text.Contains("Primeira") && p.Text.Contains("Segunda"));
            var dialog = new FormatSelectionWindow([phrase], null);
            try
            {
                dialog.Format.SelectedItem = dialog.Format.Items.Cast<ComboBoxItem>().Single(item => Equals(item.Tag, "line_spacing"));
                dialog.SourceText.Select(0, 0);
                dialog.ValueBox.Text = "180";
                return Assert.IsType<PDFStudio.Core.Editing.ParagraphFormatSelection>(dialog.ReadSelection());
            }
            finally { dialog.Close(); }
        });
        Assert.True(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        using var pdf = PdfDocument.Open(f.Source);
        var letters = pdf.GetPage(1).Letters;
        double Y(string ch) => letters.Single(l => l.Value == ch).StartBaseLine.Y;
        Assert.Equal(180, Y("P"), 2);
        Assert.Equal(25.2, Y("P") - Y("S"), 1);
        Assert.Equal(45, Y("V"), 2);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ASelectedWordCanUseTheBoldFaceAlreadyEmbeddedInThePdfAndUndoTheChange(bool chooseFont) => Sta(async () =>
    {
        using var f = new Fixture();
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        var plain = builder.AddTrueTypeFont(File.ReadAllBytes(Path.Combine(fonts, "arial.ttf")));
        var bold = builder.AddTrueTypeFont(File.ReadAllBytes(Path.Combine(fonts, "arialbd.ttf")));
        var page = builder.AddPage(360, 180);
        page.AddText("Avó pede CO2 hoje", 18, new(35, 120), plain);
        page.AddText("CO2 VIZINHO", 12, new(35, 35), bold);
        var original = builder.Build();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        await f.Vm.FormatTextSelectionAsync((paragraphs, _) =>
        {
            var phrase = paragraphs.Single(p => p.Text.StartsWith("Avó", StringComparison.Ordinal));
            if (chooseFont)
            {
                var dialog = new FormatSelectionWindow([phrase], "CO2");
                try
                {
                    dialog.Format.SelectedItem = dialog.Format.Items.Cast<ComboBoxItem>().Single(item => Equals(item.Tag, "font_resource"));
                    dialog.Typeface.SelectedItem = phrase.Fonts.Single(f => f.Bold);
                    Assert.Equal("CO2", dialog.SourceText.SelectedText);
                    return Assert.IsType<PDFStudio.Core.Editing.ParagraphFormatSelection>(dialog.ReadSelection());
                }
                finally { dialog.Close(); }
            }
            return new(phrase, phrase.Text.IndexOf("CO2", StringComparison.Ordinal), 3, "bold");
        });
        Assert.True(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage);
        f.Vm.UndoCommand.Execute(null);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (f.Vm.IsBusy || f.Vm.HasUnsavedEdits) await Task.Delay(20, timeout.Token);
        f.Vm.RedoCommand.Execute(null);
        while (f.Vm.IsBusy || !f.Vm.HasUnsavedEdits) await Task.Delay(20, timeout.Token);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        using var pdf = PdfDocument.Open(f.Source);
        var letters = pdf.GetPage(1).Letters;
        var chosen = letters.First(l => l.Value == "C" && l.StartBaseLine.Y > 100);
        Assert.Contains("Bold", chosen.FontName);
        var neighbour = letters.First(l => l.Value == "V");
        Assert.Contains("Bold", neighbour.FontName);
        Assert.Equal(35, neighbour.StartBaseLine.Y, 2);
        Assert.DoesNotContain("Bold", letters.First(l => l.Value == "A").FontName);
    });

    [Theory]
    [InlineData("bold")]
    [InlineData("italic")]
    [InlineData("superscript")]
    [InlineData("subscript")]
    [InlineData("underline")]
    [InlineData("char_spacing")]
    [InlineData("scale")]
    [InlineData("size")]
    [InlineData("color")]
    public Task FormattingAnAccentedParagraphChangesOnlyTheSelectedCharacters(string action) => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string value) => System.Text.Encoding.ASCII.GetBytes(value);
        const string paint = "BT /F1 18 Tf 35 120 Td (Av\\363 pede CO2 hoje) Tj ET BT /F1 12 Tf 35 35 Td (VIZINHO) Tj ET";
        var bytes = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 360 180] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")),
            (4,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")),
            (5,B($"<< /Length {paint.Length} >>\nstream\n{paint}\nendstream"))]);
        File.WriteAllBytes(f.Source, bytes);
        await f.Open();
        await f.Vm.FormatTextSelectionAsync((paragraphs, _) =>
        {
            var dialog = new FormatSelectionWindow(paragraphs, "CO2");
            try
            {
                Assert.Contains("Avó pede", dialog.SourceText.Text);
                Assert.Equal("CO2", dialog.SourceText.SelectedText);
                dialog.Format.SelectedItem = dialog.Format.Items.Cast<ComboBoxItem>().Single(item => Equals(item.Tag, action));
                if (action == "char_spacing") dialog.ValueBox.Text = "3";
                if (action == "scale") dialog.ValueBox.Text = "140";
                if (action == "size") dialog.ValueBox.Text = "22";
                if (action == "color") dialog.ValueBox.Text = "#0080FF";
                return Assert.IsType<PDFStudio.Core.Editing.ParagraphFormatSelection>(dialog.ReadSelection());
            }
            finally { dialog.Close(); }
        });
        Assert.True(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        Assert.Equal(bytes, File.ReadAllBytes(f.Source));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        using var pdf = PdfDocument.Open(f.Source);
        var page = pdf.GetPage(1);
        var saved = page.Letters;
        Assert.Contains("Avó pede CO2 hoje", page.Text);
        var first = saved.First(x => x.Value == "A");
        var co = saved.First(x => x.Value == "C");
        var two = saved.First(x => x.Value == "2");
        var other = saved.First(x => x.Value == "V");
        Assert.Equal(35, first.StartBaseLine.X, 2);
        Assert.Equal(120, first.StartBaseLine.Y, 2);
        Assert.Equal(35, other.StartBaseLine.X, 2);
        Assert.Equal(35, other.StartBaseLine.Y, 2);
        Assert.Equal("Helvetica", first.FontName);
        Assert.Equal("Helvetica", other.FontName);
        if (action == "bold") Assert.Contains("Bold", co.FontName);
        if (action == "italic") Assert.Contains("Oblique", co.FontName);
        if (action == "superscript") Assert.True(co.StartBaseLine.Y > first.StartBaseLine.Y && co.PointSize < first.PointSize);
        if (action == "subscript") Assert.True(co.StartBaseLine.Y < first.StartBaseLine.Y && co.PointSize < first.PointSize);
        if (action == "underline") Assert.NotEmpty(page.Paths);
        if (action == "size") { Assert.Equal(22, co.PointSize, 2); Assert.Equal(18, first.PointSize, 2); }
        if (action == "color")
        {
            var (r, g, b) = co.FillColor.ToRGBValues();
            Assert.Equal(0, r, 2); Assert.Equal(.502, g, 2); Assert.Equal(1, b, 2);
            Assert.Equal(0, first.FillColor.ToRGBValues().b, 2);
        }
        if (action is "char_spacing" or "scale")
        {
            using var before = PdfDocument.Open(bytes);
            var old = before.GetPage(1).Letters;
            double previous = old.First(x => x.Value == "2").StartBaseLine.X - old.First(x => x.Value == "C").StartBaseLine.X;
            Assert.True(two.StartBaseLine.X - co.StartBaseLine.X > previous + 3);
        }
    });
}
