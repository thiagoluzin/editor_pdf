using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed class TextColorPaletteTests
{
    private static readonly ModelColor Red = new(255, 255, 0, 0);
    private static readonly ModelColor Blue = new(255, 0, 0, 255);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PaletteButtonsKeepTwoWayBindingAndCustomRgb(bool insertion) => SessionTests.Sta(async () =>
    {
        var style = new TextStylePanelViewModel(new EmptyCatalog());
        var insert = new TextInsertionPanelViewModel(new EmptyCatalog());
        var palette = new TextColorPalette { DataContext = insertion ? (object)insert : style };
        palette.SetBinding(TextColorPalette.SelectedColorProperty,
            new Binding("SelectedColor") { Mode = BindingMode.TwoWay });
        var host = new Window { Content = palette, Width = 240, Height = 150,
            Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            host.Show(); host.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var swatches = Assert.IsType<ItemsControl>(palette.FindName("Swatches"));
            var buttons = Descendants<Button>(swatches).ToArray();
            Assert.Equal(12, buttons.Length);
            Assert.Equal(12, palette.Colors.Select(s => s.Color).Distinct().Count());
            Assert.All(palette.Colors, swatch =>
            {
                Assert.Equal((byte)255, swatch.Color.A);
                Assert.True(swatch.Brush.IsFrozen);
            });
            Assert.All(buttons, button =>
            {
                Assert.True(button.Focusable);
                Assert.NotNull(button.Command);
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)));
                Assert.NotNull(button.ToolTip);
                var rectangle = Assert.IsType<System.Windows.Shapes.Rectangle>(button.Content);
                Assert.True(rectangle.ActualWidth >= 16);
                Assert.True(rectangle.ActualHeight >= 16);
            });

            foreach (var expected in new[] { Red, Blue, Red })
            {
                var button = Assert.Single(buttons, b => Assert.IsType<TextColorSwatch>(b.DataContext).Color == expected);
                var peer = new ButtonAutomationPeer(button);
                Assert.IsAssignableFrom<IInvokeProvider>(peer.GetPattern(PatternInterface.Invoke)).Invoke();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal(expected, palette.SelectedColor);
                Assert.Equal(expected, insertion ? insert.SelectedColor : style.SelectedColor);
                Assert.Equal(expected.ToString(), insertion ? insert.ColorHex : style.ColorHex);
                Assert.True(BindingOperations.IsDataBound(palette, TextColorPalette.SelectedColorProperty));
            }

            // Digitar RGB continua atualizando a mesma selecao; nao volta ao preset.
            if (insertion) { insert.Red = 17; insert.Green = 34; insert.Blue = 51; }
            else { style.Red = 17; style.Green = 34; style.Blue = 51; }
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(new ModelColor(255, 17, 34, 51), palette.SelectedColor);
            Assert.Equal("#112233", insertion ? insert.ColorHex : style.ColorHex);
            var brush = Assert.IsType<SolidColorBrush>(insertion ? insert.ColorBrush : style.ColorBrush);
            Assert.Equal(Color.FromRgb(17, 34, 51), brush.Color);
        }
        finally { host.Close(); }
    });

    [Fact]
    public Task StyleChoicePreviewsOnceAndOnlyAppliesColorWithUndo() => SessionTests.Sta(() =>
    {
        var target = MakeTarget();
        var engine = new RecordingEngine();
        var vm = new TextStylePanelViewModel(new EmptyCatalog());
        ChangeTextStyleCommand? command = null;
        vm.Load(target, engine, [], (request, _) =>
        {
            command = new ChangeTextStyleCommand(target, request, engine);
            command.Execute();
            return true;
        });
        Assert.Equal(0, engine.Calls);
        vm.SelectedColor = new ModelColor(255, 17, 34, 51);
        Assert.Equal(1, engine.Calls);
        var previewRequest = Assert.IsType<TextStyleRequest>(engine.LastRequest);
        Assert.Equal(vm.SelectedColor, previewRequest.FillColor);
        Assert.Null(previewRequest.FontFamily);
        Assert.Null(previewRequest.FontFilePath);
        Assert.Null(previewRequest.FontSizePt);
        Assert.Null(target.CurrentFillColor); // Escolher nao aplica.
        Assert.True(vm.ApplyCommand.CanExecute(null));
        vm.SelectedColor = new ModelColor(255, 17, 34, 51);
        Assert.Equal(1, engine.Calls);

        vm.ApplyCommand.Execute(null);
        Assert.Equal(new ModelColor(255, 17, 34, 51), target.CurrentFillColor);
        Assert.False(vm.ApplyCommand.CanExecute(null));
        Assert.NotNull(command);
        command.Undo();
        Assert.Null(target.CurrentFillColor);
        vm.Load(target, engine, [], (_, _) => false);
        Assert.Equal(ModelColor.Black, vm.SelectedColor);
        vm.Clear();
        Assert.False(vm.HasTarget);
        Assert.False(vm.ApplyCommand.CanExecute(null));
        return Task.CompletedTask;
    });

    [Fact]
    public Task RefusedColorChoiceDoesNotEnableApply() => SessionTests.Sta(() =>
    {
        var target = MakeTarget();
        var vm = new TextStylePanelViewModel(new EmptyCatalog());
        vm.Load(target, new RecordingEngine { Accept = false }, [], (_, _) =>
            throw new InvalidOperationException("A refused preview must not apply."));
        vm.SelectedColor = Red;
        Assert.True(vm.IsRefused);
        Assert.Equal("controlled refusal", vm.Message);
        Assert.False(vm.ApplyCommand.CanExecute(null));
        vm.ApplyCommand.Execute(null);
        Assert.Null(target.CurrentFillColor);
        return Task.CompletedTask;
    });

    [Fact]
    public Task InsertionKeepsChosenColorForTheNextBox() => SessionTests.Sta(() =>
    {
        var vm = new TextInsertionPanelViewModel(new EmptyCatalog());
        var page = new PageModel { PageIndex = 0, WidthPt = 600, HeightPt = 800 };
        var engine = new RecordingEngine();
        vm.SelectedColor = Blue;
        vm.Load(page, new ModelBounds(30, 50, 200, 30), engine, _ => null);
        Assert.Equal(Blue, vm.Draft().FillColor);
        vm.Clear();
        vm.Load(page, new ModelBounds(30, 100, 200, 30), engine, _ => null);
        Assert.Equal(Blue, vm.SelectedColor);
        Assert.Equal("#0000FF", vm.ColorHex);
        Assert.Equal(Blue, vm.Draft().FillColor);
        Assert.False(vm.ApplyCommand.CanExecute(null)); // Nenhum texto digitado.
        return Task.CompletedTask;
    });

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static TextObject MakeTarget() => new()
    {
        Id = "p0/t0", PageIndex = 0, OriginalText = "Total", CurrentText = "Total",
        Font = new FontInfo { ResourceName = "F1", BaseFont = "Helvetica" },
        FontSize = 12, RawFontSize = 12, FillColor = ModelColor.Black,
    };

    private sealed class EmptyCatalog : IFontCatalog
    {
        public IReadOnlyList<FontChoice> Installed => [];
        public FontChoice? Find(string family) => null;
        public IReadOnlyList<FontChoice> BuildChoices(IEnumerable<string>? documentFamilies) =>
            documentFamilies?.Select(f => new FontChoice(f, null, false, true)).ToArray() ?? [];
    }

    // Verifica o transporte da UI, nao substitui os testes do motor/writer.
    private sealed class RecordingEngine : ITextEngine
    {
        public bool Accept { get; init; } = true;
        public int Calls { get; private set; }
        public TextStyleRequest? LastRequest { get; private set; }
        public TextEditPlan Edit(TextObject obj, string newText) =>
            throw new InvalidOperationException("Expected a style request.");
        public TextEditPlan EditWithStyle(TextObject obj, string newText, TextStyleRequest? style,
            IReadOnlyList<ModelBounds>? obstacles)
        {
            Calls++;
            LastRequest = style;
            return new TextEditPlan(TextEditLevel.Native, Accept, newText,
                new TextEditState(obj.Id, "p0/c0", default, "Helvetica", 400, false,
                    12, 100, 0, 0, 30, 50, ModelColor.Black, false, 12),
                [], Accept ? null : "controlled refusal", 1, [], TextEncodingKind.Literal, 30, 200, false);
        }
    }
}
