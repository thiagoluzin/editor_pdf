using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.Analysis;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private sealed class CursorProvider(params PageText[] pages) : IPageTextProvider
    {
        public int PageCount => pages.Length;
        public PageText GetPageText(int pageIndex) => pages[pageIndex];
    }

    [Fact]
    public void ReadingCursorMovesOverAnAccentedCharacterOrEmojiInOneStep()
    {
        const string text = "e\u0301😀A";
        var word = new WordBox(text,new(10,20,50,12));
        var source = new CursorProvider(new PageText(0,[word]));
        var navigator = new ReadingCursorNavigator(source,source.PageCount);
        var start = new ReadingCursor(0,0,0);
        double? column = null;
        var accent = navigator.Move(start,CursorMotion.Next,ref column);
        var emoji = navigator.Move(accent,CursorMotion.Next,ref column);
        Assert.Equal(2,accent.Offset);
        Assert.Equal(4,emoji.Offset);
        Assert.Equal(accent,navigator.Move(emoji,CursorMotion.Previous,ref column));
        Assert.Equal("😀",navigator.Select(emoji,accent,_ => new(120,90,0,1)).Text);
    }

    [Fact]
    public Task ReadingCursorSelectsCharactersAcrossPagesAndTagsOnlySelectedGlyphs() => Sta(async () =>
    {
        await using var scope = new Fixture();
        var settings = Path.Combine(scope.Folder,"reading.json");
        await using var f = new Fixture(new DocumentHistory(settings));
        static byte[] B(string text) => Encoding.ASCII.GetBytes(text);
        static byte[] Stream(string text) => B($"<< /Length {text.Length} >>\nstream\n{text}\nendstream");
        var original = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 3 /Kids [3 0 R 4 0 R 5 0 R] /MediaBox [0 0 240 160] /Resources << /Font << /F 6 0 R >> >> >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Contents 7 0 R >>")),
            (4,B("<< /Type /Page /Parent 2 0 R >>")),
            (5,B("<< /Type /Page /Parent 2 0 R /Rotate 90 /Contents 8 0 R >>")),
            (6,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (7,Stream("BT /F 16 Tf 20 120 Td (Wiiii curto) Tj 0 -30 Td (Segundo final) Tj ET")),
            (8,Stream("BT /F 16 Tf 20 120 Td (Terceira fim) Tj ET"))]);
        File.WriteAllBytes(f.Source,original);
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var window = new MainWindow(f.Vm,services) { Left=-16000,ShowInTaskbar=false,ShowActivated=false };
        try
        {
            window.Show();
            var reader = window.PrimaryViewerControl;
            var viewer = f.Vm.Viewer!;
            bool Press(Key key,ModifierKeys modifiers = ModifierKeys.None) =>
                reader.HandleReadingCursor(key,modifiers,reader.PageList);
            Assert.False(Press(Key.Right));
            window.ReadingCursorMenu.SetCurrentValue(MenuItem.IsCheckedProperty,true);
            Assert.True(viewer.KeyboardCursor);
            double start = viewer.Pages[0].KeyboardCaret!.X1;
            var arrow = new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(reader)!,0,Key.Right)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            reader.PageList.RaiseEvent(arrow);
            Assert.True(arrow.Handled);
            Assert.True(viewer.Pages[0].KeyboardCaret!.X1 > start);
            Assert.True(Press(Key.Home));
            Assert.True(Press(Key.Right,ModifierKeys.Shift));
            Assert.Equal("W",viewer.SelectedText);
            double afterW = viewer.Pages[0].KeyboardCaret!.X1;
            Assert.True(Press(Key.Right,ModifierKeys.Shift));
            Assert.Equal("Wi",viewer.SelectedText);
            Assert.True(afterW-start > 2*(viewer.Pages[0].KeyboardCaret!.X1-afterW));
            Assert.Contains("2 caracteres",AutomationProperties.GetItemStatus(reader.PageList));
            Assert.False(reader.HandleReadingCursor(Key.Left,ModifierKeys.None,new TextBox()));
            FormattedSelection? copy = null;
            await f.Vm.CopySelectionWithLayoutAsync(value => copy=value);
            Assert.Equal("Wi",copy?.Text);
            Assert.Contains(">Wi</span>",copy!.Html);
            Assert.True(Press(Key.End,ModifierKeys.Control | ModifierKeys.Shift));
            Assert.Equal(3,viewer.CurrentPage);
            Assert.Null(viewer.Pages[1].KeyboardCaret);
            Assert.NotNull(viewer.Pages[2].KeyboardCaret);
            Assert.Equal(string.Join(Environment.NewLine,"Wiiii curto","Segundo final","Terceira fim"),viewer.SelectedText);
            Assert.True(Press(Key.Home,ModifierKeys.Control));
            Assert.True(Press(Key.Down));
            Assert.True(Press(Key.End));
            Assert.True(Press(Key.Right,ModifierKeys.Shift));
            Assert.Equal(Environment.NewLine,viewer.SelectedText);
            await f.Vm.CopySelectionWithLayoutAsync(value => copy=value);
            Assert.Equal(Environment.NewLine,copy.Text);
            Assert.True(Press(Key.Home,ModifierKeys.Control));
            Assert.True(Press(Key.Right));
            Assert.True(Press(Key.Right,ModifierKeys.Shift));
            Assert.True(Press(Key.Right,ModifierKeys.Shift));
            Assert.Equal("ii",viewer.SelectedText);
            viewer.SetZoom(viewer.Zoom*1.25,true);
            Assert.NotNull(viewer.Pages[0].KeyboardCaret);
            Assert.Equal("ii",viewer.SelectedText);
            Assert.False(f.Vm.HasUnsavedEdits);
            Assert.Equal(original,File.ReadAllBytes(f.Source));
            await f.Vm.TagSelectedTextAsync("Span");
            Assert.True(f.Vm.HasUnsavedEdits,f.Dialogs.LastMessage);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            using var saved = UglyToad.PdfPig.PdfDocument.Open(f.Source);
            Assert.Equal("ii",string.Concat(Assert.Single(saved.GetPage(1).GetMarkedContents()).Letters.Select(l => l.Value)));
            f.Vm.Viewer!.IsEditMode = true;
            Assert.False(Press(Key.Left));
            Assert.Null(f.Vm.Viewer.Pages[0].KeyboardCaret);
            await using var reopened = new Fixture(new DocumentHistory(settings));
            Assert.True(reopened.Vm.KeyboardCursor);
        }
        finally { window.Close(); }
    });
}
