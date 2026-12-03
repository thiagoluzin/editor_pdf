using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using PDFStudio.Analysis;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task WideningAReopenedParagraphPreservesEmbeddedAccentsAndRecentEdits() => Sta(async () =>
    {
        await using var f = new Fixture();
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        var font = builder.AddTrueTypeFont(File.ReadAllBytes(Path.Combine(fonts, "arial.ttf")));
        var sheet = builder.AddPage(420, 260);
        const string phrase = "Revisão da posição das três áreas";
        sheet.AddText(phrase, 15, new(32,210), font);
        sheet.AddText("Casa", 15, new(32,50), font);
        File.WriteAllBytes(f.Source, builder.Build());
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var page = viewer.GetPageModel(0)!;
        var target = page.TextObjects.First(t => t.OriginalBaselineStart is { Y: > 150 } && !string.IsNullOrWhiteSpace(t.OriginalText));
        void Select(PdfViewerViewModel v, PageModel p, TextObject t)
        {
            v.IsEditMode = true;
            v.SelectObjectAt(0, t.BoundingBox.CenterX * v.Zoom, (p.HeightPt - t.BoundingBox.CenterY) * v.Zoom);
            Assert.Same(t, v.SelectedObject);
        }
        var neighbor = page.TextObjects.First(t => t.OriginalBaselineStart is { Y: < 100 } && !string.IsNullOrWhiteSpace(t.OriginalText));
        Select(viewer, page, neighbor);
        viewer.EditParagraphCommand.Execute(null);
        viewer.TextDraft!.Text = viewer.TextDraft.Text.Replace("Casa", "Cais");
        Assert.Equal("Cais", viewer.TextDraft.Text);
        Assert.True(viewer.CommitPendingText(), viewer.EditMessage);
        Select(viewer, page, target);
        viewer.GridSettings = viewer.GridSettings with { Unit = RulerUnit.Points };
        viewer.TextBoxWidth = "100";
        await viewer.ResizeTextBoxCommand.ExecuteAsync(null);
        Assert.Equal("Largura do parágrafo ajustada.", f.Vm.StatusText);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var narrow = new PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects;
        Assert.Contains(narrow, t => t.OriginalText == "Cais");
        var rows = narrow.Where(t => t.OriginalText != "Cais").ToArray();
        Assert.True(rows.Length > 1);
        Assert.Equal(phrase, string.Join(" ", rows.Select(t => t.OriginalText.Trim())));
        await f.WaitForAnalysis();
        viewer = f.Vm.Viewer!;
        page = viewer.GetPageModel(0)!;
        Select(viewer, page, page.TextObjects.First(t => t.CurrentText != "Cais"));
        viewer.GridSettings = viewer.GridSettings with { Unit = RulerUnit.Points };
        viewer.TextBoxWidth = "355";
        await viewer.ResizeTextBoxCommand.ExecuteAsync(null);
        Assert.Equal("Largura do parágrafo ajustada.", f.Vm.StatusText);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var wide = new PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects;
        var line = Assert.Single(wide, t => t.OriginalText == phrase);
        Assert.True(line.Font!.IsEmbedded);
        Assert.Equal(target.Font!.BaseFont, line.Font.BaseFont);
        Assert.Equal(target.FontSize, line.FontSize, 2);
        Assert.Equal(target.OriginalBaselineStart, line.OriginalBaselineStart);
        Assert.Contains(wide, t => t.OriginalText == "Cais");
    });

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public Task ResizingOriginalParagraphByItsGripKeepsTheSelectedOccurrenceAndItsFaces(int rotation) => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string text) => Encoding.ASCII.GetBytes(text);
        const string phrase = "Primeira linha com quatro palavras";
        const string ops = "BT /F1 12 Tf 40 70 Td (" + phrase + ") Tj ET " +
            "BT /F1 12 Tf 40 220 Td (" + phrase + ") Tj 0.8 0.2 0.1 rg /F2 12 Tf ( em negrito) Tj 0 -15 Td 0 g /F1 12 Tf (segunda linha continua) Tj ET";
        var original = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 380 280] /Rotate {rotation} /Resources << /Font << /F1 4 0 R /F2 5 0 R >> >> /Contents 6 0 R >>")),
            (4,B("<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>")), (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>")),
            (6,B($"<< /Length {ops.Length} >>\nstream\n{ops}\nendstream"))]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        viewer.SetZoom(1.25, true);
        var page = viewer.GetPageModel(0)!;
        var occurrences = page.TextObjects.Where(t => t.CurrentText == phrase).ToArray();
        Assert.Equal(2, occurrences.Length);
        var target = occurrences[1];
        var reader = new PdfViewerControl { DataContext = viewer };
        var window = new Window { Content = reader, Width = 820, Height = 680, Left = -16000, ShowInTaskbar = false };
        try
        {
            window.Show();
            var b = target.BoundingBox;
            viewer.SelectObjectAt(0, b.CenterX * viewer.Zoom, (page.HeightPt - b.CenterY) * viewer.Zoom);
            Assert.Same(target, viewer.SelectedObject);
            Assert.True(viewer.CanResizeTextBox);
            viewer.TextBoxWidth = "99999";
            await viewer.ResizeTextBoxCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits);
            Assert.Contains("borda", f.Dialogs.LastMessage);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var frame = Assert.IsType<InsertBox>(viewer.Pages[0].TextBoxFrame);
            var grip = Assert.Single(Descendants<Thumb>(reader), t => t.Name == "TextWidthGrip");
            var center = new Point(grip.ActualWidth / 2, grip.ActualHeight / 2);
            var pointer = grip.TranslatePoint(center, reader);
            Assert.True(reader.InputHitTest(pointer) is DependencyObject hit && (hit == grip || grip.IsAncestorOf(hit)));
            double delta = 110 * viewer.Zoom - frame.Width;
            grip.RaiseEvent(new DragStartedEventArgs(center.X, center.Y) { RoutedEvent = Thumb.DragStartedEvent });
            reader.PreviewTextBoxWidthAt(pointer + (rotation switch {
                90 => new Vector(0,delta), 180 => new Vector(-delta,0), 270 => new Vector(0,-delta), _ => new Vector(delta,0) }));
            Assert.Equal(110 * viewer.Zoom, frame.Width, 4);
            grip.RaiseEvent(new DragCompletedEventArgs(0,0,false) { RoutedEvent = Thumb.DragCompletedEvent });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (f.Vm.IsBusy) await Task.Delay(10, timeout.Token);
            Assert.True(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage);
            Assert.NotNull(f.Vm.Viewer!.SelectedObject);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
            await f.Vm.UndoCommand.ExecuteAsync(null);
            while (f.Vm.IsBusy) await Task.Delay(10, timeout.Token);
            Assert.Equal(2, f.Vm.Viewer!.GetPageModel(0)!.TextObjects.Count(t => t.CurrentText == phrase));
            await f.Vm.RedoCommand.ExecuteAsync(null);
            while (f.Vm.IsBusy) await Task.Delay(10, timeout.Token);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            var reopened = new PdfAnalyzer().Analyze(f.Source).Pages.Single().TextObjects;
            var neighbor = Assert.Single(reopened, t => t.OriginalText == phrase);
            Assert.Equal(occurrences[0].OriginalBaselineStart, neighbor.OriginalBaselineStart);
            var resized = reopened.Where(t => t != neighbor).ToArray();
            Assert.Equal("Primeiralinhacomquatropalavrasemnegritosegundalinhacontinua",
                string.Concat(resized.Select(t => t.OriginalText.Replace(" ", ""))));
            Assert.Equal(target.OriginalBaselineStart, resized[0].OriginalBaselineStart);
            Assert.All(resized, t => {
                Assert.Equal(12, t.FontSize, 2);
                bool bold = t.OriginalText.Trim() is "em" or "negrito";
                Assert.Equal(bold ? "Helvetica-Bold" : "Courier", t.Font!.BaseFont);
                Assert.Equal(bold ? page.TextObjects.Single(run => run.OriginalText.Contains("negrito")).FillColor : target.FillColor, t.FillColor);
                Assert.True((rotation is 90 or 270 ? t.BoundingBox.Height : t.BoundingBox.Width) <= 110.1);
            });
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task ChangingAnInsertedParagraphOrItsTypeSizeUpdatesTheMovableBoxAndUndoRestoresIt() => Sta(async () =>
    {
        await using var f = new Fixture();
        var pdf = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        pdf.AddPage(320, 260);
        File.WriteAllBytes(f.Source, pdf.Build());
        await f.Open();
        var v = f.Vm.Viewer!;
        v.IsInsertMode = true;
        v.SetZoom(1, true);
        Assert.True(v.BeginInsertDrag(0, 20, 20));
        Assert.True(v.EndInsertDrag(0, 105, 40));
        v.TextDraft!.Text = "Um";
        Assert.True(v.CommitPendingText());
        v.IsInsertMode = false;
        v.IsEditMode = true;
        var block = Assert.Single(v.GetPageModel(0)!.InsertedTextObjects);
        var initial = block.BoundingBox;
        v.SelectObjectAt(0, initial.CenterX, 260 - initial.CenterY);
        v.EditSelectedTextCommand.Execute(null);
        v.TextDraft!.Text = "Um dois três quatro cinco seis sete oito";
        Assert.True(v.CommitInlineEdit(), v.EditMessage);
        var edited = block.BoundingBox;
        Assert.Equal(initial.Top, edited.Top, 4);
        Assert.True(edited.Height > initial.Height);
        Assert.Equal(v.WrittenInsertionLayout(block).BlockHeightPt, edited.Height, 4);
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.Equal(initial, block.BoundingBox);
        Assert.Equal("Um", block.CurrentText);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        v.TextStyle.SizePt = 18;
        Assert.True(v.TextStyle.ApplyCommand.CanExecute(null), v.TextStyle.Message);
        v.TextStyle.ApplyCommand.Execute(null);
        var styled = block.BoundingBox;
        Assert.Equal(edited.Top, styled.Top, 4);
        Assert.True(styled.Height > edited.Height);
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.Equal(edited, block.BoundingBox);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        Assert.True(v.NudgeSelectedObject(0, 1000));
        Assert.Equal(0, block.BoundingBox.Bottom, 4);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var lines = new PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects;
        Assert.Equal("Um dois três quatro cinco seis sete oito", string.Join(" ", lines.Select(l => l.CurrentText.Trim())));
        Assert.All(lines, line => { Assert.Equal(18, line.FontSize, 3); Assert.True(line.BoundingBox.Bottom >= 0); });
    });

    [Fact]
    public Task SavingAnInsertionThatRunsBelowThePageKeepsTheDraftAndCanBeCorrected() => Sta(async () =>
    {
        await using var f = new Fixture();
        var pdf = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        pdf.AddPage(300, 240);
        var original = pdf.Build();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var v = f.Vm.Viewer!;
        v.IsInsertMode = true;
        v.SetZoom(1, true);
        Assert.True(v.BeginInsertDrag(0, 20, 212));
        Assert.True(v.EndInsertDrag(0, 190, 232));
        var draft = v.TextDraft!;
        const string lines = "Primeira\nSegunda\nTerceira\nQuarta";
        draft.Text = lines;
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.Same(draft, v.TextDraft);
        Assert.Equal(lines, draft.Text);
        Assert.Contains("borda inferior", draft.Warning);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        Assert.Empty(v.GetPageModel(0)!.InsertedTextObjects);
        draft.Text = "Rodapé";
        Assert.True(v.CommitPendingText(), v.EditMessage);
        Assert.True(v.BeginInsertDrag(0, 20, 15));
        Assert.True(v.EndInsertDrag(0, 190, 35));
        v.TextDraft!.Text = lines;
        Assert.True(v.CommitPendingText(), v.EditMessage);
        var block = v.GetPageModel(0)!.InsertedTextObjects.Single(b => b.CurrentText == lines);
        var layout = v.WrittenInsertionLayout(block);
        Assert.Equal(4, layout.Lines.Count);
        Assert.Equal(225, block.BoundingBox.Top, 3);
        Assert.Equal(layout.BlockHeightPt, block.BoundingBox.Height, 3);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var saved = new PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects;
        Assert.Equal(5, saved.Count);
        foreach (var line in lines.Split('\n').Append("Rodapé"))
            Assert.True(Assert.Single(saved, t => t.OriginalText == line).BoundingBox.Bottom >= 0);
    });

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public Task ResizingAnInsertedBoxReflowsItsWordsAndKeepsTheFontAndTopEdge(int rotation) => Sta(async () =>
    {
        await using var f = new Fixture();
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        builder.AddPage(340, 260);
        var original = builder.Build();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var v = f.Vm.Viewer!;
        v.SetZoom(1, true);
        v.IsInsertMode = true;
        Assert.True(v.BeginInsertDrag(0, 22, 38));
        Assert.True(v.EndInsertDrag(0, 310, 100));
        const string words = "Revisão da planta com escala e medidas";
        v.TextDraft!.Text = words;
        Assert.True(v.CommitPendingText(), v.EditMessage);
        v.IsInsertMode = false;
        v.IsEditMode = true;
        var page = v.GetPageModel(0)!;
        var text = Assert.Single(page.InsertedTextObjects);
        var initial = text.BoundingBox;
        var initialPlan = v.WrittenInsertionLayout(text);
        Assert.Single(initialPlan.Lines);
        var reader = new PdfViewerControl(new TextEditorLayoutStore(f.Folder)) { DataContext = v };
        var inspector = new ObjectInspectorPanel { Width = 260, DataContext = v };
        var host = new DockPanel();
        DockPanel.SetDock(inspector, Dock.Right);
        host.Children.Add(inspector);
        host.Children.Add(reader);
        var window = new Window { Content = host, Width = 950, Height = 620, Left = -16000, ShowInTaskbar = false };
        try
        {
            window.Show();
            v.ViewRotation = rotation;
            v.SetZoom(1.25, true);
            v.SelectObjectAt(0, initial.CenterX * v.Zoom, (page.HeightPt - initial.CenterY) * v.Zoom);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            Assert.Same(text, v.SelectedObject);
            var grip = Assert.Single(Descendants<Thumb>(reader), t => t.Name == "TextWidthGrip");
            var undo = v.Stack!.UndoCount;
            void Drag(bool canceled)
            {
                var center = new Point(grip.ActualWidth / 2, grip.ActualHeight / 2);
                var pointer = grip.TranslatePoint(center, reader);
                Assert.True(reader.InputHitTest(pointer) is DependencyObject hit &&
                    (hit == grip || grip.IsAncestorOf(hit)));
                grip.RaiseEvent(new DragStartedEventArgs(center.X, center.Y) { RoutedEvent = Thumb.DragStartedEvent });
                double distance = (108 - initial.Width) * v.Zoom;
                reader.PreviewTextBoxWidthAt(pointer + (rotation == 90 ? new Vector(0, distance) : new Vector(distance, 0)));
                Assert.Equal(108 * v.Zoom, v.Pages[0].TextBoxFrame!.Width, 4);
                Assert.Equal(initial, text.BoundingBox);
                grip.RaiseEvent(new DragCompletedEventArgs(0, 0, canceled) { RoutedEvent = Thumb.DragCompletedEvent });
            }
            Drag(true);
            Assert.Equal(undo, v.Stack.UndoCount);
            Assert.Equal(initial.Width * v.Zoom, v.Pages[0].TextBoxFrame!.Width, 4);
            Drag(false);
            Assert.Equal(undo + 1, v.Stack.UndoCount);
            Assert.Equal(108, text.BoundingBox.Width, 4);
            Assert.Equal(initial.Top, text.BoundingBox.Top, 4);
            Assert.Equal(initial.Left, text.BoundingBox.Left, 4);
            var resized = text.BoundingBox;
            var plan = v.WrittenInsertionLayout(text);
            Assert.True(plan.Lines.Count > 1);
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.Equal(initial, text.BoundingBox);
            await f.Vm.RedoCommand.ExecuteAsync(null);
            Assert.Equal(resized, text.BoundingBox);
            v.GridSettings = v.GridSettings with { Unit = RulerUnit.Centimeters };
            inspector.BoxWidth.Text = "2,54";
            inspector.BoxHeight.Text = "0,5";
            inspector.ApplyBoxSize.Command.Execute(null);
            Assert.Equal(resized, text.BoundingBox);
            Assert.Equal(undo + 1, v.Stack.UndoCount);
            inspector.BoxHeight.Text = "";
            inspector.ApplyBoxSize.Command.Execute(null);
            Assert.Equal(72, text.BoundingBox.Width, 4);
            var final = v.WrittenInsertionLayout(text);
            Assert.True(final.Lines.Count >= plan.Lines.Count);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            var saved = new PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects;
            Assert.Equal(final.Lines.Select(line => line.Text.Trim()), saved.Select(line => line.OriginalText.Trim()));
            Assert.Equal(words, string.Join(" ",saved.Select(line => line.OriginalText.Trim())));
            for (int i = 0; i < saved.Count; i++)
            {
                Assert.True(saved[i].Font?.IsEmbedded);
                Assert.Equal(initialPlan.RawFontSize, saved[i].FontSize, 3);
                Assert.Equal(initialPlan.BaselineX, saved[i].OriginalBaselineStart!.Value.X, 3);
                Assert.Equal(initialPlan.BaselineY - i * final.LineStepPt, saved[i].OriginalBaselineStart!.Value.Y, 3);
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task NewlyTypedTextCanBeRepositionedAndConvertedBeforeItsFirstSave() => Sta(async () =>
    {
        using var f = new Fixture();
        var blank = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        blank.AddPage(320, 210);
        File.WriteAllBytes(f.Source, blank.Build());
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.SetZoom(1);
        viewer.IsInsertMode = true;
        Assert.True(viewer.BeginInsertDrag(0, 20, 35));
        Assert.True(viewer.EndInsertDrag(0, 200, 90));
        viewer.TextDraft!.Text = "Revisão";
        Assert.True(viewer.CommitPendingText(), viewer.EditMessage);
        viewer.IsEditMode = true;
        var page = viewer.GetPageModel(0)!;
        var added = Assert.Single(page.InsertedTextObjects);
        viewer.SelectObjectAt(0, added.BoundingBox.CenterX, page.HeightPt - added.BoundingBox.CenterY);
        Assert.Same(added, viewer.SelectedObject);
        var initial = PDFStudio.Core.Editing.EditPlanBuilder.InsertionRequestOf(added);
        viewer.TextLeftPt = "32,75";
        viewer.TextTopPt = "44.5";
        viewer.PositionSelectedTextCommand.Execute(null);
        Assert.Equal(32.75, added.BoundingBox.Left, 3);
        Assert.Equal(44.5, page.HeightPt - added.BoundingBox.Top, 3);
        Assert.True(viewer.ConvertTextColorCommand.CanExecute("DeviceCMYK"));
        viewer.ConvertTextColorCommand.Execute("DeviceCMYK");
        Assert.Equal("DeviceCMYK", added.EffectiveColorSpace);
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.NotEqual("DeviceCMYK", added.EffectiveColorSpace);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var saved = Assert.Single(new PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects);
        Assert.Equal("Revisão", saved.CurrentText);
        Assert.Equal("DeviceCMYK", saved.EffectiveColorSpace);
        Assert.Equal(initial.FontSizePt, saved.FontSize, 3);
        Assert.NotNull(PdfEmbeddedTypeface.Read(f.Source, saved.Font!));
        using var reader = PdfDocument.Open(f.Source);
        var first = reader.GetPage(1).Letters[0];
        Assert.Equal(initial.BaselineX + 12.75, first.StartBaseLine.X, 3);
        Assert.Equal(initial.BaselineY - 9.5, first.StartBaseLine.Y, 3);
    });

    [Theory]
    [InlineData("DeviceGray")]
    [InlineData("DeviceCMYK")]
    [InlineData("DeviceRGB")]
    public Task ImageInspectorConvertsOnlyTheSelectedOccurrenceAndKeepsAlpha(string space) => Sta(async () =>
    {
        using var f = new Fixture();
        using var bitmap = new SKBitmap(3, 2);
        bitmap.Pixels = [SKColors.Red, SKColors.Green, SKColors.Blue, SKColors.Black, SKColors.White, new SKColor(0, 255, 0, 128)];
        var source = SharedScanDocument(bitmap);
        File.WriteAllBytes(f.Source, source);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        viewer.SetZoom(1);
        var page = viewer.GetPageModel(0)!;
        var original = Assert.Single(page.ImageObjects);
        var box = original.BoundingBox;
        Assert.Same(original, viewer.SelectImageAt(0, box.CenterX, page.HeightPt - box.CenterY));
        var inspector = new ObjectInspectorPanel { DataContext = viewer };
        var window = new Window { Content = inspector, DataContext = f.Vm, Width = 290, Height = 440, Left = -18000, ShowInTaskbar = false };
        try
        {
            window.Show();
            window.UpdateLayout();
            async Task Convert(string target)
            {
                var button = Descendants<Button>(inspector).Single(b => b.Command == f.Vm.ConvertImageColorCommand && Equals(b.CommandParameter, target));
                Assert.True(button.IsEnabled);
                await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)button.Command).ExecuteAsync(target);
                Assert.Equal(target, viewer.ImageColorSpaceText.TrimStart('/'));
            }
            await Convert("DeviceRGB");
            Assert.False(f.Vm.HasUnsavedEdits);
            if (space == "DeviceRGB") await Convert("DeviceGray");
            await Convert(space);
            Assert.True(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.NotEqual(space, viewer.ImageColorSpaceText.TrimStart('/'));
            await f.Vm.RedoCommand.ExecuteAsync(null);
            Assert.Equal(space, viewer.ImageColorSpaceText.TrimStart('/'));
            Assert.Equal(source, File.ReadAllBytes(f.Source));
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            var saved = Assert.Single(PdfAnalyzer.ReadPageImages(f.Source, 0));
            Assert.Equal(space, saved.ColorSpace?.TrimStart('/'));
            Assert.Equal(box, saved.BoundingBox);
            using var result = PdfiumDocumentService.ReadImagePixels(f.Source, 1, 0);
            using var neighbor = PdfiumDocumentService.ReadImagePixels(f.Source, 2, 0);
            Assert.Equal((3, 2), (result.Width, result.Height));
            Assert.Equal((byte)128, result.GetPixel(2, 1).Alpha);
            Assert.Equal(bitmap.Pixels, neighbor.Pixels);
            using var pdf = PdfDocument.Open(f.Source);
            Assert.All(pdf.GetPages(), p => Assert.Equal("Rodape", p.Text));
            var raw = pdf.GetPage(1).GetImages().Single().RawMemory.ToArray();
            using var packed = new MemoryStream(raw);
            using var unpack = new ZLibStream(packed, CompressionMode.Decompress);
            using var samples = new MemoryStream();
            unpack.CopyTo(samples);
            byte[] firstPixel = space switch { "DeviceGray" => [76], "DeviceRGB" => [76, 76, 76], _ => [0, 255, 255, 0] };
            Assert.Equal(6 * firstPixel.Length, samples.Length);
            Assert.Equal(firstPixel, samples.ToArray()[..firstPixel.Length]);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(0, 0, "DeviceGray")]
    [InlineData(90, 90, "DeviceCMYK")]
    [InlineData(270, 180, "DeviceRGB")]
    [InlineData(180, 270, "DeviceGray")]
    public Task TextInspectorPositionsAndConvertsOnlyTheChosenTextWithoutChangingItsFont(int rotation, int viewRotation, string space) => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        // First switch from an explicit RGB space to CMYK, then let the next text inherit that CMYK.
        string color = space == "DeviceRGB" ? "0 0 0 .4 k" : "0 .6 .8 .15 k";
        string ops = $"/DeviceRGB cs 1 0 0 sc {color} BT /F1 13 Tf 70 112 Td [(Con) -45 (trato)] TJ 0 -38 Td (Rodape) Tj ET";
        var source = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 270 205] /CropBox [12 9 252 195] /Rotate {rotation} /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>")),
            (4,B($"<< /Length {ops.Length} >>\nstream\n{ops}\nendstream")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"))]);
        File.WriteAllBytes(f.Source, source);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.GetPageModel(0)!;
        var text = page.TextObjects.Single(t => t.OriginalText == "Contrato");
        var neighbor = page.TextObjects.Single(t => t.OriginalText == "Rodape");
        var original = text.BoundingBox;
        var adjacent = neighbor.BoundingBox;
        viewer.SetZoom(1.75);
        viewer.ViewRotation = viewRotation;
        viewer.SelectObjectAt(0, original.CenterX * viewer.Zoom, (page.HeightPt - original.CenterY) * viewer.Zoom);
        Assert.Same(text, viewer.SelectedObject);
        var inspector = new ObjectInspectorPanel { DataContext = viewer };
        var window = new Window { Content = inspector, Width = 290, Height = 440, Left = -18000, ShowInTaskbar = false };
        try
        {
            window.Show();
            window.UpdateLayout();
            var left = (TextBox)inspector.FindName("TextLeft");
            var top = (TextBox)inspector.FindName("TextTop");
            var move = (Button)inspector.FindName("MoveTextTo");
            var outputSpace = (TextBlock)inspector.FindName("TextColorSpace");
            Assert.Equal("DeviceCMYK", outputSpace.Text);
            double x = double.Parse(left.Text, CultureInfo.CurrentCulture);
            double y = double.Parse(top.Text, CultureInfo.CurrentCulture);
            left.Text = "-9999";
            move.Command.Execute(null);
            Assert.False(f.Vm.HasUnsavedEdits);
            Assert.Contains("fora da página", ((TextBlock)inspector.FindName("EditFeedback")).Text);
            left.Text = (x + 12.25).ToString("0.####", CultureInfo.GetCultureInfo("pt-BR"));
            top.Text = (y + 7.5).ToString("0.####", CultureInfo.InvariantCulture);
            move.Command.Execute(null);
            var expectedShift = viewRotation switch
            {
                0 => (12.25, -7.5), 90 => (7.5, 12.25), 180 => (-12.25, 7.5), _ => (-7.5, -12.25)
            };
            Assert.Equal(original.Left + expectedShift.Item1, text.BoundingBox.Left, 3);
            Assert.Equal(original.Bottom + expectedShift.Item2, text.BoundingBox.Bottom, 3);
            // Exercise conversions in succession even when the requested final space was the original one.
            void Convert(string name)
            {
                var button = Descendants<Button>(inspector).Single(b => b.Command == viewer.ConvertTextColorCommand && Equals(b.CommandParameter, name));
                Assert.True(button.Command.CanExecute(name));
                button.Command.Execute(name);
                Assert.Equal(name, outputSpace.Text);
            }
            Convert(space == "DeviceRGB" ? "DeviceGray" : "DeviceRGB");
            Convert(space);
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.NotEqual(space, outputSpace.Text);
            await f.Vm.RedoCommand.ExecuteAsync(null);
            Assert.Equal(space, outputSpace.Text);
            Assert.Equal(source, File.ReadAllBytes(f.Source));
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            var reopened = new PdfAnalyzer().Analyze(f.Source).Pages[0];
            var moved = reopened.TextObjects.Single(t => t.OriginalText == "Contrato");
            Assert.Equal(original.Left + expectedShift.Item1, moved.BoundingBox.Left, 3);
            Assert.Equal(original.Bottom + expectedShift.Item2, moved.BoundingBox.Bottom, 3);
            Assert.Equal(original.Width, moved.BoundingBox.Width, 3);
            Assert.Equal(text.Font?.BaseFont, moved.Font?.BaseFont);
            Assert.Equal(text.FontSize, moved.FontSize);
            Assert.Equal(space, moved.EffectiveColorSpace);
            var next = reopened.TextObjects.Single(t => t.OriginalText == "Rodape");
            Assert.Equal(adjacent, next.BoundingBox);
            Assert.Equal(neighbor.FillColorOperator, next.FillColorOperator);
            using var pdf = PdfDocument.Open(f.Source);
            var letters = pdf.GetPage(1).Letters;
            Assert.Equal("ContratoRodape", string.Concat(letters.Select(letter => letter.Value)));
            Assert.All(letters.Take("Contrato".Length), letter => Assert.Equal(space, letter.FillColor.ColorSpace.ToString()));
            Assert.All(letters.Skip("Contrato".Length), letter => Assert.Equal("DeviceCMYK", letter.FillColor.ColorSpace.ToString()));
        }
        finally { window.Close(); }
    });
}
