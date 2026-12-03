using PDFStudio.Analysis;
using PDFStudio.Core.Pdf;

namespace PDFStudio.UI.Viewing;

public sealed record PageTextCursor(double X1,double Y1,double X2,double Y2);

public sealed partial class PdfViewerViewModel
{
    private ReadingCursor? _cursor, _cursorAnchor;
    private double? _cursorColumn;
    private int? _paintedCursor;
    private bool _keyboardCursor;

    internal string CursorAnnouncement()
    {
        if (_cursor is not { } cursor || _textProvider == null) return "";
        var text = _textProvider.GetPageText(cursor.Page).Words[cursor.Word].Text;
        string description = HasSelection ? $"{SelectedText.Length} caracteres selecionados" :
            $"{text}. Posição {cursor.Offset + 1}";
        return $"Página {cursor.Page + 1}. {description}.";
    }

    public bool KeyboardCursor
    {
        get => _keyboardCursor;
        set
        {
            if (!SetProperty(ref _keyboardCursor,value)) return;
            ResetCursorToPage();
        }
    }

    public IReadOnlyDictionary<(int Page,PdfRect Bounds),WordSlice>? SelectedCharacterRanges()
    {
        if (_selection is not { IsCharacterSelection: true }) return null;
        return _selection.Highlights.Where(h => h.Slice.HasValue)
            .GroupBy(h => (h.Page,h.SourceBounds)).ToDictionary(g => g.Key,g => g.First().Slice!.Value);
    }

    private void ResetCursorToPage()
    {
        _cursorAnchor = null;
        _cursorColumn = null;
        _cursor = KeyboardCursor && !IsEditMode && _textProvider != null && (uint)_currentPageIndex < Pages.Count &&
            _textProvider.GetPageText(_currentPageIndex).Words.Count > 0 ? new(_currentPageIndex,0,0) : null;
        PaintCursor();
    }

    private void PaintCursor()
    {
        if (_paintedCursor is int old && (uint)old < Pages.Count) Pages[old].KeyboardCaret = null;
        _paintedCursor = null;
        if (!KeyboardCursor || IsEditMode || _cursor is not { } cursor || _textProvider == null ||
            (uint)cursor.Page >= Pages.Count) return;
        var word = _textProvider.GetPageText(cursor.Page).Words[cursor.Word];
        var edge = word.CursorEdge(cursor.Offset);
        var geometry = GetGeometry(cursor.Page);
        var a = geometry.ToPixels(edge.Top.X,edge.Top.Y);
        var b = geometry.ToPixels(edge.Bottom.X,edge.Bottom.Y);
        Pages[cursor.Page].KeyboardCaret = new(a.X,a.Y,b.X,b.Y);
        _paintedCursor = cursor.Page;
    }

    internal bool MoveReadingCursor(CursorMotion motion,bool extend)
    {
        if (!KeyboardCursor || IsEditMode || _textProvider == null) return false;
        var navigation = new ReadingCursorNavigator(_textProvider,PageCount);
        bool backward = motion is CursorMotion.Previous or CursorMotion.PreviousWord or CursorMotion.Up or CursorMotion.LineStart or CursorMotion.DocumentStart;
        var start = _cursor ?? navigation.PageEdge(_currentPageIndex,backward ? -1 : 1) ??
            (motion == CursorMotion.DocumentStart ? navigation.PageEdge(0,1) :
             motion == CursorMotion.DocumentEnd ? navigation.PageEdge(PageCount-1,-1) : null);
        if (start is not { } at) return false;
        var anchor = _cursorAnchor ?? at;
        if (_allText != null && !extend)
        {
            at = navigation.PageEdge(backward ? 0 : PageCount-1,backward ? 1 : -1) ?? at;
        }
        else if (!extend && anchor != at && motion is CursorMotion.Previous or CursorMotion.Next)
            at = (at.CompareTo(anchor) > 0) == backward ? anchor : at;
        else at = navigation.Move(at,motion,ref _cursorColumn);
        ClearSelection();
        if (at.Page != _currentPageIndex)
        {
            var column = _cursorColumn;
            ScrollToPage(at.Page);
            _cursorColumn = column;
        }
        _cursor = at;
        _cursorAnchor = extend ? anchor : at;
        if (extend) ShowSelection(navigation.Select(anchor,at,GetGeometry));
        PaintCursor();
        return true;
    }

    private bool PointCursor(int page,double x,double y,bool extend)
    {
        if (!KeyboardCursor || IsEditMode || _textProvider == null || AnchorAt(page,x,y) is not { } anchor) return false;
        var word = _textProvider.GetPageText(page).Words[anchor.Word];
        var position = new ReadingCursor(page,anchor.Word,word.NearestBoundary(GetGeometry(page).ToPoints(x,y)));
        if (!extend) ClearSelection();
        _cursorAnchor = extend ? _cursorAnchor ?? position : position;
        _cursor = position;
        _cursorColumn = null;
        if (extend) ShowSelection(new ReadingCursorNavigator(_textProvider,PageCount).Select(_cursorAnchor.Value,position,GetGeometry));
        PaintCursor();
        return true;
    }
}
