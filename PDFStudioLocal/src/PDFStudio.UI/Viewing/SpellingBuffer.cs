using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;

namespace PDFStudio.UI.Viewing;

internal sealed class SpellingBuffer
{
    private readonly TextBoxBase _editor;
    private readonly List<(int Offset, TextPointer Pointer, int Length)> _segments = [];
    public string Text { get; }

    public SpellingBuffer(TextBoxBase editor)
    {
        _editor = editor;
        if (editor is TextBox plain) { Text = plain.Text; return; }
        var document = ((RichTextBox)editor).Document;
        var text = new StringBuilder();
        for (var p = document.ContentStart; p is not null; p = p.GetNextContextPosition(LogicalDirection.Forward))
        {
            var kind = p.GetPointerContext(LogicalDirection.Forward);
            if (kind == TextPointerContext.Text)
            {
                var segment = p.GetTextInRun(LogicalDirection.Forward);
                _segments.Add((text.Length, p, segment.Length));
                text.Append(segment);
            }
            else if (kind == TextPointerContext.ElementEnd && p.Parent is Paragraph ||
                     kind == TextPointerContext.ElementStart && p.GetAdjacentElement(LogicalDirection.Forward) is LineBreak)
                text.Append('\n');
        }
        Text = text.ToString();
    }

    public Rect CharacterEdge(int index, bool trailing)
    {
        if (_editor is TextBox plain) return plain.GetRectFromCharacterIndex(index, trailing);
        int i = _segments.BinarySearch((index, null!, 0), SegmentComparer);
        if (i < 0) i = ~i - 1;
        if (i < 0) return Rect.Empty;
        var s = _segments[i];
        var offset = index - s.Offset;
        if (offset >= s.Length) return Rect.Empty;
        return s.Pointer.GetPositionAtOffset(offset + (trailing ? 1 : 0))!
            .GetCharacterRect(trailing ? LogicalDirection.Backward : LogicalDirection.Forward);
    }

    private static readonly IComparer<(int Offset, TextPointer Pointer, int Length)> SegmentComparer =
        Comparer<(int Offset, TextPointer Pointer, int Length)>.Create((x, y) => x.Offset.CompareTo(y.Offset));

    public int VisibleLineBoundary(Point point, bool end)
    {
        if (_editor is TextBox plain)
        {
            int index = plain.GetCharacterIndexFromPoint(point, true);
            if (index < 0) return end ? Text.Length : 0;
            int line = plain.GetLineIndexFromCharacterIndex(index);
            if (line < 0) return end ? Text.Length : 0;
            int start = plain.GetCharacterIndexFromLineIndex(line);
            return end ? start + plain.GetLineLength(line) : start;
        }
        var pointer = ((RichTextBox)_editor).GetPositionFromPoint(point, true);
        pointer = pointer?.GetLineStartPosition(end ? 1 : 0);
        if (pointer is null) return end ? Text.Length : 0;
        int low = 0, high = _segments.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (_segments[mid].Pointer.CompareTo(pointer) <= 0) low = mid + 1;
            else high = mid;
        }
        if (low == 0) return 0;
        var s = _segments[low - 1];
        return s.Offset + Math.Clamp(s.Pointer.GetOffsetToPosition(pointer), 0, s.Length);
    }

    public void Replace(SpellingIssue issue, string replacement)
    {
        if (!Text.AsSpan(issue.Start, issue.Word.Length).SequenceEqual(issue.Word))
            throw new InvalidOperationException("O texto mudou durante a revisão.");
        if (_editor is TextBox plain)
        {
            plain.Select(issue.Start, issue.Word.Length);
            plain.SelectedText = replacement;
            return;
        }
        var rich = (RichTextBox)_editor;
        // Retain source spans, including when a word crosses two embedded fonts.
        var prefix = 0;
        while (prefix < Math.Min(issue.Word.Length, replacement.Length) && issue.Word[prefix] == replacement[prefix]) prefix++;
        if (prefix < issue.Word.Length && char.IsLowSurrogate(issue.Word[prefix])) prefix--;
        int end = issue.Word.Length, newEnd = replacement.Length;
        while (end > prefix && newEnd > prefix && issue.Word[end - 1] == replacement[newEnd - 1]) { end--; newEnd--; }
        if (end < issue.Word.Length && char.IsLowSurrogate(issue.Word[end])) { end++; newEnd++; }
        var from = issue.Start + prefix;
        var to = issue.Start + end;
        var change = replacement[prefix..newEnd];
        var spans = _segments.Where(s => from == to ? s.Offset <= from && from <= s.Offset + s.Length :
            s.Offset < to && s.Offset + s.Length > from).ToList();
        if (spans.Count == 0) throw new InvalidOperationException("O trecho mudou durante a revisão.");
        if (from == to) spans = [spans[0]];
        var edits = new List<(TextRange Range, string Value)>();
        var used = 0;
        foreach (var s in spans)
        {
            int left = Math.Max(0, from - s.Offset), right = Math.Min(s.Length, to - s.Offset);
            var take = edits.Count == spans.Count - 1 ? change.Length - used : Math.Min(right - left, change.Length - used);
            if (used + take < change.Length && take > 0 && char.IsLowSurrogate(change[used + take])) take--;
            edits.Add((new TextRange(s.Pointer.GetPositionAtOffset(left)!, s.Pointer.GetPositionAtOffset(right)!), change.Substring(used, take)));
            used += take;
        }
        rich.BeginChange();
        try { for (int i = edits.Count - 1; i >= 0; i--) edits[i].Range.Text = edits[i].Value; }
        finally { rich.EndChange(); }
    }
}
