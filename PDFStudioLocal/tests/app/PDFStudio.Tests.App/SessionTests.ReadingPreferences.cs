using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.Analysis;
using PDFStudio.App.Services;
using PDFStudio.Rendering;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task ReadingOrderPreferenceFollowsRecordedLinesInTheReaderAndInTextAndXmlExports() => Sta(async () =>
    {
        await using var f = new Fixture();
        var pdf = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = pdf.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        var page = pdf.AddPage(500,240);
        for (int row=1;row<=3;row++)
        {
            page.AddText($"Right {row}",14,new(310,205-row*18),font);
            page.AddText($"Left {row}",14,new(24,205-row*18),font);
        }
        var original = pdf.Build();
        File.WriteAllBytes(f.Source,original);
        var history = new DocumentHistory(Path.Combine(f.Folder,"reading.json"));
        var dialog = new DocumentPreferencesWindow(history) { Left=-16000,ShowInTaskbar=false };
        dialog.Loaded += (_,_) =>
        {
            dialog.Categories.SelectedItem = dialog.ReadingTab;
            dialog.ContentOrder.IsChecked = true;
            dialog.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        Assert.True(dialog.ShowDialog());
        var reader = new ReadingWindow(f.Source,1,history) { Left=-16000,ShowInTaskbar=false };
        try
        {
            reader.Show();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (reader.Body.Text.Length == 0) await Task.Delay(20,timeout.Token);
            string[] lines = ["Right 1","Left 1","Right 2","Left 2","Right 3","Left 3"];
            Assert.Equal(lines,reader.Body.Text.Split(Environment.NewLine,StringSplitOptions.RemoveEmptyEntries));
            string txt = Path.Combine(f.Folder,"documento.txt"), xml = Path.Combine(f.Folder,"documento.xml");
            bool byContent = ReadingPreferences.Read(history.Read().ReadingOptions).ContentOrder;
            AccessibleReadingPage.ExportText(f.Source,txt,default,byContent);
            Assert.Equal(reader.Body.Text,File.ReadAllText(txt));
            AccessibleReadingPage.ExportXml(f.Source,xml,false,default,byContent);
            Assert.Equal(lines,System.Xml.Linq.XDocument.Load(xml).Descendants("P").Select(p => p.Value));
            Assert.StartsWith("Left 1",AccessibleReadingPage.Read(f.Source,1,default).Text);
            Assert.Equal(original,File.ReadAllBytes(f.Source));
            CopyFormFixture(f,"reading-order.pdf");
            var tagged = AccessibleReadingPage.Read(f.Source,1,default,true);
            Assert.Equal("Ordem das tags",tagged.Order);
            Assert.Equal(AccessibleReadingPage.Read(f.Source,1,default).Text,tagged.Text);
        }
        finally { reader.Close(); }
    });

    [Fact]
    public Task AccessibilityPreferencesApplyToOpenPagesAndKeepOtherWindowChanges() => Sta(async () =>
    {
        await using var scope = new Fixture();
        var file = Path.Combine(scope.Folder,"preferences.json");
        File.WriteAllText(file,"""{"ReadingOptions":{"Volume":36,"Rate":"antiga","Colors":"desconhecida"}}""");
        var history = new DocumentHistory(file);
        await using var f = new Fixture(history);
        await f.Open();
        var original = File.ReadAllBytes(f.Source);
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm,services) { Left=-16000,ShowInTaskbar=false };
        try
        {
            main.Show();
            Exception? failure = null;
            _ = main.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(() =>
            {
                var dialog = main.OwnedWindows.OfType<DocumentPreferencesWindow>().Single();
                try
                {
                    dialog.SizeToContent = SizeToContent.Manual;
                    dialog.Width = 320;
                    dialog.Height = 250;
                    dialog.Categories.SelectedItem = dialog.AccessibilityTab;
                    Assert.Equal("Original",dialog.Palette.SelectedValue);
                    dialog.CaretEnabled.IsChecked = true;
                    dialog.LetterShortcuts.IsChecked = true;
                    dialog.Palette.SelectedValue = "YellowOnBlack";
                    dialog.Categories.SelectedItem = dialog.ReadingTab;
                    dialog.UpdateLayout();
                    var point = dialog.SavePreferences.TranslatePoint(new(0,dialog.SavePreferences.ActualHeight),dialog);
                    Assert.InRange(point.Y,1,dialog.ActualHeight);
                    Assert.Equal(0,dialog.SpeechOptions.Rate.Value);
                    Assert.Equal(36,dialog.SpeechOptions.Volume.Value);
                    var concurrent = new DocumentHistory(file);
                    var settings = ReadingPreferences.Read(concurrent.Read().ReadingOptions);
                    Assert.True(concurrent.SetDocumentPreferences(null,7,reading:(settings,settings with { Volume=66 })));
                    dialog.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception error) { failure=error; }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }));
            main.DocumentPreferencesMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            Assert.True(f.Vm.SingleKeyTools);
            Assert.True(f.Vm.Viewer!.KeyboardCursor);
            Assert.NotNull(f.Vm.Viewer.Pages[0].KeyboardCaret);
            Assert.Equal(PageReadingColors.YellowOnBlack,f.Vm.Viewer.ReadingColors);
            Assert.True(await f.Vm.OpenInNewTabAsync(f.Other));
            Assert.Equal(PageReadingColors.YellowOnBlack,f.Vm.Viewer!.ReadingColors);
            Assert.True(f.Vm.Viewer.KeyboardCursor);
            var restored = new DocumentHistory(file).Read();
            Assert.Equal(7,restored.RecoverySeconds);
            Assert.Equal(66,ReadingPreferences.Read(restored.ReadingOptions).Volume);
            Assert.False(f.Vm.HasUnsavedEdits);
            Assert.Equal(original,File.ReadAllBytes(f.Source));
            f.Vm.ReadingColors = PageReadingColors.WhiteOnBlack;
            await using var again = new Fixture(new DocumentHistory(file));
            await again.Open();
            Assert.Equal(PageReadingColors.WhiteOnBlack,again.Vm.Viewer!.ReadingColors);
            Assert.True(again.Vm.KeyboardCursor);
        }
        finally { main.Close(); }
    });

    [Fact]
    public Task VoiceAndReadingSizePersistAcrossDocumentsWithALocalVoiceFallback() => Sta(async () =>
    {
        await using var scope = new Fixture();
        var file = Path.Combine(scope.Folder,"voice.json");
        var history = new DocumentHistory(file);
        var initial = new ReadingPreferences();
        Assert.True(history.SetDocumentPreferences(null,null,reading:(initial,initial with
            { Voice="missing-token",Colors=PageReadingColors.YellowOnBlack,Volume=42 })));
        var dialog = new DocumentPreferencesWindow(history) { Left=-16000,ShowInTaskbar=false };
        dialog.Loaded += (_,_) =>
        {
            dialog.Categories.SelectedItem = dialog.ReadingTab;
            dialog.ReadingSize.Value = 34;
            dialog.SpeechOptions.Rate.Value = 4;
            dialog.SpeechOptions.Tone.Value = -3;
            dialog.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        Assert.True(dialog.ShowDialog());
        await using var f = new Fixture(history);
        await f.Open();
        var original = File.ReadAllBytes(f.Source);
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm,services) { Left=-16000,ShowInTaskbar=false };
        try
        {
            main.Show();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            async Task Inspect()
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                ReadingWindow? reader;
                while ((reader=main.OwnedWindows.OfType<ReadingWindow>().FirstOrDefault()) == null) await Task.Delay(20,timeout.Token);
                try
                {
                    while (reader.Body.Text.Length == 0) await Task.Delay(20,timeout.Token);
                    Assert.Equal(34,reader.Body.FontSize);
                    Assert.Equal(Brushes.Yellow,reader.Body.Foreground);
                    Assert.Equal("missing-token",reader.SpeechOptions.Voice.SelectedValue);
                    Assert.True(reader.ReadPage.IsEnabled,reader.Status.Text);
                    using var speech = new LocalSpeech();
                    Assert.Equal(speech.DefaultVoice,reader.SpeechOptions.VoiceIndex(speech));
                    Assert.Equal(4,reader.SpeechOptions.Rate.Value);
                    Assert.Equal(-3,reader.SpeechOptions.Tone.Value);
                    Assert.Equal(42,reader.SpeechOptions.Volume.Value);
                    reader.Width = 360;
                    reader.Height = 320;
                    reader.OptionsExpander.IsExpanded = true;
                    reader.UpdateLayout();
                    Assert.True(reader.Body.ActualHeight >= 35);
                    Assert.True(reader.ReadingOptionsScroll.ScrollableHeight > 0);
                    reader.SaveReadingDefaults.BringIntoView();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Assert.True(reader.ReadingOptionsScroll.VerticalOffset > 0);
                    reader.TypeSize.Value = 38;
                    reader.SpeechOptions.Voice.SelectedValue = speech.Voices[0].Id;
                    reader.SpeechOptions.Volume.Value = 61;
                    reader.SaveReadingDefaults.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    reader.SpeechOptions.Volume.Value = 11;
                }
                finally { reader.Close(); }
            }
            var inspect = Inspect();
            main.AccessibleReadingMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await inspect;
            var restarted = new DocumentHistory(file);
            var second = new ReadingWindow(f.Other,1,restarted) { Left=-16000,ShowInTaskbar=false };
            try
            {
                second.Show();
                while (second.Body.Text.Length == 0) await Task.Delay(20,timeout.Token);
                using var speech = new LocalSpeech();
                Assert.Equal(speech.Voices[0].Id,second.SpeechOptions.Voice.SelectedValue);
                Assert.Equal(38,second.Body.FontSize);
                Assert.Equal(61,second.SpeechOptions.Volume.Value);
                Assert.Equal(0,second.SpeechOptions.VoiceIndex(speech));
            }
            finally { second.Close(); }
            Assert.Equal(original,File.ReadAllBytes(f.Source));
            Assert.False(f.Vm.HasUnsavedEdits);
        }
        finally { main.Close(); }
    });
}
