using System.Windows;
using System.Windows.Input;
using System.Windows.Documents;
using System.Windows.Media;
using System.Text;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;

namespace PDFStudio.UI.Viewing;

public partial class TextDraftPanel : System.Windows.Controls.UserControl
{
    [TextElementEditingBehavior(IsMergeable = false, IsTypographicOnly = false)]
    public sealed class SourceSpan : Span
    {
        public SourceSpan() { }
        internal SourceSpan(Run run) : base(run) { }
    }

    private readonly PdfViewerViewModel _viewer;
    internal TextEditorLayoutStore LayoutStore { get; }
    internal double ReadingScale { get; private set; }
    private void CheckSpelling(object sender, RoutedEventArgs e) =>
        SpellingReview.Open(StyledEditor.Visibility == Visibility.Visible ? StyledEditor : DraftEditor);

    public event EventHandler? ExpandRequested;
    internal event EventHandler? PlacementRequested;
    private void RequestPlacement(object sender, RoutedEventArgs e)
    {
        PlacementRequested?.Invoke(this, EventArgs.Empty);
        if (ReferenceEquals(_viewer.TextDraft, DataContext)) FocusEditor();
    }
    public string Caption { get; private set; } = "Editar texto";

    public TextDraftPanel(PdfViewerViewModel viewer, InlineTextEdit draft) : this(viewer, draft, TextEditorLayoutStore.Default) { }

    internal TextDraftPanel(PdfViewerViewModel viewer, InlineTextEdit draft, TextEditorLayoutStore layoutStore)
    {
        InitializeComponent();
        SizeChanged += (_, e) => OptionsScroll.MaxHeight = Math.Clamp(e.NewSize.Height * .24, 36, 145);
        _viewer = viewer;
        LayoutStore = layoutStore;
        OpenExpanded.IsChecked = layoutStore.ReadOpenExpanded();
        SetReadingScale(layoutStore.ReadScale(), remember: false);
        DataContext = draft;
        DraftEditor.FlowDirection = TextDirection(draft.Text);
        DraftEditor.TextChanged += (_, _) =>
        {
            var direction = TextDirection(DraftEditor.Text);
            if (DraftEditor.FlowDirection != direction) DraftEditor.FlowDirection = direction;
        };
        var source = viewer.SourcePath;
        if (viewer.IsInsertingText)
        {
            Caption = "Inserir texto";
            FontDescription.Text = "Texto do novo bloco";
            AllowLayout.Visibility = Visibility.Collapsed;
            ApplyButton.Content = "Continuar";
            DraftEditor.AcceptsReturn = true;
        }
        else if (viewer.SelectedObject is { } text)
        {
            DraftEditor.ToolTip = "Enter aplica a edição. Shift+Enter insere uma quebra de linha.";
            FontDescription.Text = $"{text.CurrentFontFamily ?? text.Font?.BaseFont ?? draft.FontFamily}  ·  {text.CurrentFontSize ?? text.FontSize:0.##} pt";
        }
        if (draft.StyledRowStarts is { } starts && draft.ParagraphLines is { } runs)
        {
            Caption = starts.Count == 1 ? "Editar linha" : "Editar parágrafo";
            StyledEditor.ToolTip = starts.Count > 1
                ? "Enter insere uma quebra de linha. Ctrl+Enter aplica a edição."
                : "Enter aplica a edição. Shift+Enter insere uma quebra de linha.";
            FontDescription.Text = "Manter fontes e cores do texto original";
            DraftEditor.Visibility = Visibility.Collapsed;
            StyledEditor.Visibility = Visibility.Visible;
            var document = new FlowDocument();
            Paragraph? paragraph = null;
            TextPointer? initialCaret = null;
            var values = draft.StyledValues ?? draft.Text.ReplaceLineEndings("\n").Split('\n');
            for (var i = 0; i < runs.Count; i++)
            {
                var run = runs[i];
                if (paragraph is null || starts.Contains(run))
                {
                    paragraph = new Paragraph { Margin = new Thickness(0), Tag = run };
                    document.Blocks.Add(paragraph);
                }
                var fill = run.CurrentFillColor ?? run.FillColor;
                var paper = ContrastingPaper(fill);
                if (i == 0) StyledEditor.Background = paper;
                var family = run.CurrentFontFamily ?? TextEngine.FamilyOf(run);
                var styled = new SourceSpan(new Run(i < values.Length ? values[i] : run.CurrentText))
                {
                    Tag = run,
                    FontFamily = new FontFamily(family == "Helvetica" ? "Helvetica, Arial" : family),
                    FontSize = Math.Clamp((run.CurrentFontSize ?? run.FontSize) * 96 / 72, 9, 96),
                    FontWeight = run.FontWeight >= 600 || run.Font?.IsBold == true ? FontWeights.Bold : FontWeights.Normal,
                    FontStyle = run.Font?.IsItalic == true ? FontStyles.Italic : FontStyles.Normal,
                    Foreground = new SolidColorBrush(Color.FromRgb(fill.R, fill.G, fill.B)),
                };
                if (paper != StyledEditor.Background) styled.Background = paper;
                paragraph.Inlines.Add(styled);
                if (ReferenceEquals(run, viewer.SelectedObject)) initialCaret = styled.ContentEnd;
                Loaded += async (_, _) =>
                {
                    if (await viewer.DraftFonts.FindAsync(source, run) is { } original)
                        styled.FontFamily = original;
                };
            }
            foreach (var row in document.Blocks.OfType<Paragraph>())
                row.FlowDirection = TextDirection(new TextRange(row.ContentStart, row.ContentEnd).Text);
            StyledEditor.Document = document;
            if (initialCaret is not null) StyledEditor.CaretPosition = initialCaret;
            StyledEditor.TextChanged += (_, _) => UpdateStyledText(draft, runs);
            DataObject.AddPastingHandler(StyledEditor, (_, e) =>
            {
                if (e.DataObject.GetData(DataFormats.UnicodeText) is not string plain) { e.CancelCommand(); return; }
                if (plain.Contains('\n') || plain.Contains('\r'))
                {
                    e.CancelCommand();
                    StyledEditor.BeginChange();
                    try
                    {
                        var parts = plain.ReplaceLineEndings("\n").Split('\n');
                        for (int i = 0; i < parts.Length; i++)
                        {
                            if (i > 0) StyledEditor.CaretPosition = StyledEditor.CaretPosition.InsertLineBreak();
                            StyledEditor.Selection.Text = parts[i];
                            StyledEditor.CaretPosition = StyledEditor.Selection.End;
                        }
                    }
                    finally { StyledEditor.EndChange(); }
                    return;
                }
                e.DataObject = new DataObject(DataFormats.UnicodeText, plain);
                e.FormatToApply = DataFormats.UnicodeText;
            });
            Loaded += (_, _) => StyledEditor.Focus();
        }
        else if (draft.ParagraphLines is { } lines)
        {
            Caption = "Editar parágrafo";
            DraftEditor.AcceptsReturn = true;
            FontDescription.Text += $"  ·  {lines.Count} linha(s) no PDF";
        }
        if (draft.FontFamily == "Helvetica") DraftEditor.FontFamily = new System.Windows.Media.FontFamily("Helvetica, Arial");
        if (draft.StyledRowStarts is null)
        {
            var firstLoad = true;
            Loaded += async (_, _) =>
            {
                DraftEditor.Focus();
                if (!firstLoad) return;
                firstLoad = false;
                DraftEditor.CaretIndex = DraftEditor.Text.Length;
                if (viewer.SelectedObject is { } selected && await viewer.DraftFonts.FindAsync(source, selected) is { } original)
                    DraftEditor.FontFamily = original;
            };
        }
    }

    private static SolidColorBrush ContrastingPaper(ModelColor ink)
    {
        static double Linear(byte channel)
        {
            double value = channel / 255d;
            return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
        }
        double luminance = .2126 * Linear(ink.R) + .7152 * Linear(ink.G) + .0722 * Linear(ink.B);
        double againstBlack = (luminance + .05) / .05, againstWhite = 1.05 / (luminance + .05);
        return againstBlack > againstWhite ? Brushes.Black : Brushes.White;
    }

    private static FlowDirection TextDirection(string text) => WindowsTextShaper.IsRightToLeft(text)
        ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    private void UpdateStyledText(InlineTextEdit draft, IReadOnlyList<TextObject> runs)
    {
        var values = runs.ToDictionary(run => run, _ => new StringBuilder());
        var owner = runs[0];
        for (var p = StyledEditor.Document.ContentStart; p is not null; p = p.GetNextContextPosition(LogicalDirection.Forward))
        {
            if (p.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.ElementStart)
            {
                var element = p.GetAdjacentElement(LogicalDirection.Forward);
                if (element is FrameworkContentElement { Tag: TextObject next } && values.ContainsKey(next)) owner = next;
                if (element is LineBreak) values[owner].Append('\n');
            }
            if (p.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.Text) continue;
            for (var parent = p.Parent as FrameworkContentElement; parent is not null; parent = parent.Parent as FrameworkContentElement)
                if (parent is SourceSpan { Tag: TextObject run } && values.ContainsKey(run)) { owner = run; break; }
            values[owner].Append(p.GetTextInRun(LogicalDirection.Forward));
        }
        draft.SetStyledValues(runs.Select(run => values[run].ToString()).ToArray());
    }

    internal void SetReadingScale(double scale, bool remember)
    {
        ReadingScale = Math.Clamp(scale, .75, 3);
        TypingArea.LayoutTransform = new ScaleTransform(ReadingScale, ReadingScale);
        EditorZoomMenu.Header = $"_Zoom {ReadingScale:P0}";
        if (remember) LayoutStore.WriteScale(ReadingScale);
    }
    private void IncreaseReadingSize(object sender, RoutedEventArgs e) => SetReadingScale(ReadingScale + .25, true);
    private void DecreaseReadingSize(object sender, RoutedEventArgs e) => SetReadingScale(ReadingScale - .25, true);
    private void ResetReadingSize(object sender, RoutedEventArgs e) => SetReadingScale(1, true);
    private void ChangeOpeningMode(object sender, RoutedEventArgs e) =>
        LayoutStore.WriteOpenExpanded(OpenExpanded.IsChecked);

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        if ((modifiers == ModifierKeys.Control || modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) &&
            e.Key is Key.Add or Key.OemPlus or Key.Subtract or Key.OemMinus or Key.D0 or Key.NumPad0)
        {
            double scale = e.Key is Key.D0 or Key.NumPad0 ? 1 :
                ReadingScale + (e.Key is Key.Add or Key.OemPlus ? .25 : -.25);
            SetReadingScale(scale, true);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && ContinueList())
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter && StyledEditor.IsKeyboardFocusWithin &&
            (Keyboard.Modifiers == ModifierKeys.Shift || (Keyboard.Modifiers == ModifierKeys.None &&
                DataContext is InlineTextEdit { StyledRowStarts.Count: > 1 })))
        {
            e.Handled = true;
            StyledEditor.BeginChange();
            try
            {
                if (!StyledEditor.Selection.IsEmpty) StyledEditor.Selection.Text = "";
                StyledEditor.CaretPosition = StyledEditor.CaretPosition.InsertLineBreak();
            }
            finally { StyledEditor.EndChange(); }
            return;
        }
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CancelClick(this, e);
            return;
        }
        if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
        {
            var window = Window.GetWindow(this);
            var save = (window is TextDraftWindow ? window.Owner : window)?.InputBindings.OfType<KeyBinding>()
                .FirstOrDefault(b => b.Key == Key.S && b.Modifiers == ModifierKeys.Control)?.Command;
            e.Handled = true;
            if (save is not null && Apply())
                Dispatcher.BeginInvoke(() => { if (save.CanExecute(null)) save.Execute(null); });
            return;
        }
        if (e.Key == Key.Enter && (Keyboard.Modifiers == ModifierKeys.Control ||
            (!DraftEditor.AcceptsReturn && Keyboard.Modifiers == ModifierKeys.None)))
        {
            e.Handled = true;
            Apply();
            return;
        }
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Shift && DraftEditor.IsKeyboardFocusWithin &&
            !DraftEditor.AcceptsReturn)
        {
            e.Handled = true;
            int start = DraftEditor.SelectionStart;
            DraftEditor.SelectedText = Environment.NewLine;
            DraftEditor.Select(start + Environment.NewLine.Length, 0);
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    internal void SetExpanded(bool expanded)
    {
        ExpandButton.Content = expanded ? "Voltar à página" : "Ampliar";
        MoveGrip.Visibility = SizeGrip.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
    }
    private void ExpandClick(object sender, RoutedEventArgs e) => ExpandRequested?.Invoke(this, EventArgs.Empty);
    private void CancelClick(object sender, RoutedEventArgs e)
    {
        if (_viewer.IsInsertingText) _viewer.CancelInsertText();
        else _viewer.CancelInlineEdit();
    }

    private void ApplyClick(object sender, RoutedEventArgs e) => Apply();

    private bool Apply()
    {
        var accepted = _viewer.IsInsertingText ? _viewer.CommitInsertText() : _viewer.CommitInlineEdit();
        if (!accepted) FocusEditor();
        return accepted;
    }

    private void FocusEditor()
    {
        if (StyledEditor.IsVisible) StyledEditor.Focus();
        else DraftEditor.Focus();
    }
}
