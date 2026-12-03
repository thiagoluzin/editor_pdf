using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using Serilog;

namespace PDFStudio.UI.Viewing;

internal sealed class LiveSpelling : IDisposable
{
    private readonly TextBoxBase _editor;
    private CancellationTokenSource? _pending;
    private SpellingUnderline? _underline;
    private AdornerLayer? _layer;

    internal LiveSpelling(TextBoxBase editor)
    {
        _editor = editor;
        editor.IsVisibleChanged += VisibilityChanged;
        editor.IsEnabledChanged += VisibilityChanged;
        editor.TextChanged += TextChanged;
        editor.Loaded += Loaded;
        editor.Unloaded += Unloaded;
        editor.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(ScrollChanged));
        if (editor.IsLoaded) StartListening();
    }

    private void TextChanged(object sender, TextChangedEventArgs e) => Refresh();
    private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => Refresh();
    private void Loaded(object sender, RoutedEventArgs e) => StartListening();
    private void StartListening()
    {
        SpellingDictionary.PersonalWordsChanged -= DictionaryChanged;
        SpellingDictionary.PersonalWordsChanged += DictionaryChanged;
        Refresh();
    }
    private void Unloaded(object sender, RoutedEventArgs e)
    {
        SpellingDictionary.PersonalWordsChanged -= DictionaryChanged;
        Clear();
    }
    private void DictionaryChanged(string code)
    {
        if (!_editor.Dispatcher.CheckAccess()) { _editor.Dispatcher.InvokeAsync(() => DictionaryChanged(code)); return; }
        if (_editor.IsLoaded && SpellingReview.GetPreferences(_editor).Language == code) Refresh();
    }
    private void ScrollChanged(object sender, ScrollChangedEventArgs e) => _underline?.InvalidateVisual();

    private void Clear()
    {
        _pending?.Cancel();
        _pending = null;
        if (_underline != null) _layer?.Remove(_underline);
        _underline = null;
        _layer = null;
    }

    internal async void Refresh()
    {
        Clear();
        var settings = SpellingReview.GetPreferences(_editor);
        if (!_editor.IsLoaded || !_editor.IsVisible || !_editor.IsEnabled || !settings.Underline || _editor.IsReadOnly) return;
        using var pending = new CancellationTokenSource();
        _pending = pending;
        try
        {
            await Task.Delay(350, pending.Token);
            var snapshot = new SpellingBuffer(_editor);
            if (string.IsNullOrWhiteSpace(snapshot.Text)) return;
            var ranges = await Task.Run(() =>
            {
                var languages = SpellingLanguage.Available();
                var language = languages.FirstOrDefault(l => l.Code == settings.Language) ?? languages.FirstOrDefault();
                return language == null ? [] : SpellingDictionary.Ranges(language, snapshot.Text, pending.Token);
            }, pending.Token);
            if (pending.IsCancellationRequested || ranges.Length == 0) return;
            _layer = AdornerLayer.GetAdornerLayer(_editor);
            if (_layer == null) return;
            _underline = new SpellingUnderline(_editor, snapshot, ranges);
            _layer.Add(_underline);
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception error) { Log.Warning(error, "Falha na revisão ortográfica durante a digitação"); }
        finally { if (ReferenceEquals(_pending, pending)) _pending = null; }
    }

    public void Dispose()
    {
        SpellingDictionary.PersonalWordsChanged -= DictionaryChanged;
        Clear();
        _editor.IsVisibleChanged -= VisibilityChanged;
        _editor.IsEnabledChanged -= VisibilityChanged;
        _editor.TextChanged -= TextChanged;
        _editor.Loaded -= Loaded;
        _editor.Unloaded -= Unloaded;
        _editor.RemoveHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(ScrollChanged));
    }
}

internal sealed class SpellingUnderline : Adorner
{
    private readonly SpellingBuffer _snapshot;
    internal IReadOnlyList<(int Start, int Length)> Ranges { get; }
    private static readonly Pen Ink = new(Brushes.Crimson, 1) { DashStyle = DashStyles.Dot };
    static SpellingUnderline() => Ink.Freeze();

    internal SpellingUnderline(TextBoxBase editor, SpellingBuffer snapshot, (int Start, int Length)[] ranges) : base(editor)
    {
        _snapshot = snapshot;
        Ranges = ranges;
        IsHitTestVisible = false;
        Focusable = false;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        var editor = (TextBoxBase)AdornedElement;
        if (!editor.IsArrangeValid || editor.RenderSize.IsEmpty) return;
        var viewport = new Rect(editor.RenderSize);
        if (editor.Template.FindName("PART_ContentHost", editor) is ScrollViewer scroll)
        {
            var presenter = scroll.Template?.FindName("PART_ScrollContentPresenter", scroll) as FrameworkElement;
            if (presenter != null) viewport = presenter.TransformToAncestor(editor).TransformBounds(new Rect(presenter.RenderSize));
        }
        if (viewport.Width < 2 || viewport.Height < 2) return;
        // Include entire boundary lines, even when horizontal scrolling hides part of a word.
        int first = _snapshot.VisibleLineBoundary(new Point(viewport.Left + 1, viewport.Top + 1), false);
        int last = _snapshot.VisibleLineBoundary(new Point(viewport.Right - 1, viewport.Bottom - 1), true);
        drawing.PushClip(new RectangleGeometry(viewport));
        foreach (var (start, length) in Ranges)
        {
            if (start + length <= first) continue;
            if (start >= last) break;
            for (var i = Math.Max(first, start); i < Math.Min(last, start + length); i++)
            {
                var a = _snapshot.CharacterEdge(i, false);
                var b = _snapshot.CharacterEdge(i, true);
                if (a.IsEmpty || b.IsEmpty || Math.Abs(a.Bottom - b.Bottom) > 1 || !viewport.IntersectsWith(Rect.Union(a, b))) continue;
                drawing.DrawLine(Ink, new Point(a.X, a.Bottom - 1), new Point(b.X, b.Bottom - 1));
            }
        }
        drawing.Pop();
    }
}
