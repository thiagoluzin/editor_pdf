using System.Globalization;
using System.Text;
using PDFStudio.Core.Editing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace PDFStudio.UI.Viewing;

public partial class TextDraftPanel
{
    private void OnListFormat(object sender, RoutedEventArgs e)
    {
        var style = ((MenuItem)sender).Tag as string;
        int number = 0;
        string Marker() => style switch
        {
            "Bullet" => "• ",
            "Number" => (++number).ToString(CultureInfo.InvariantCulture) + ". ",
            _ => ""
        };
        if (StyledEditor.Visibility == Visibility.Visible)
        {
            var selection = StyledEditor.Selection;
            var rows = StyledRows().Where(row => row.End.CompareTo(selection.Start) >= 0 &&
                (selection.IsEmpty ? row.Start.CompareTo(selection.End) <= 0 : row.Start.CompareTo(selection.End) < 0)).ToList();
            StyledEditor.BeginChange();
            try { foreach (var row in rows) row.ReplaceMarker(Marker()); }
            finally { StyledEditor.EndChange(); }
            StyledEditor.Focus();
            return;
        }
        var content = DraftEditor.Text;
        var start = DraftEditor.SelectionStart;
        var end = start + DraftEditor.SelectionLength;
        var first = LineStart(content, start);
        var last = LineStart(content, Math.Max(start, end - 1));
        var edits = new List<(int Offset, int Delete, string Insert)>();
        for (var pos = first; pos <= last;)
        {
            var next = content.IndexOf('\n', pos);
            var stop = next < 0 ? content.Length : next;
            var prefix = TextListMarker.Read(content[pos..stop].TrimEnd('\r'));
            edits.Add((pos + prefix.Start, prefix.Length, Marker()));
            if (next < 0) break;
            pos = next + 1;
        }
        DraftEditor.BeginChange();
        try
        {
            for (int i = edits.Count - 1; i >= 0; i--)
            {
                var (offset, delete, insert) = edits[i];
                DraftEditor.Select(offset, delete);
                DraftEditor.SelectedText = insert;
                start = Translate(start);
                end = Translate(end);
                int Translate(int caret) => caret < offset ? caret :
                    offset + insert.Length + Math.Max(0, caret - offset - delete);
            }
            DraftEditor.Select(start, end - start);
        }
        finally { DraftEditor.EndChange(); }
        DraftEditor.Focus();
    }

    private bool ContinueList()
    {
        if (StyledEditor.IsKeyboardFocusWithin && StyledEditor.Selection.IsEmpty)
        {
            var caret = StyledEditor.CaretPosition;
            var row = StyledRows().FirstOrDefault(r => r.Start.CompareTo(caret) <= 0 && r.End.CompareTo(caret) >= 0);
            if (row is null) return false;
            var prefix = TextListMarker.Read(row.Value);
            if (prefix.Length == 0 || row.At(prefix.Start + prefix.Length).CompareTo(caret) > 0) return false;
            StyledEditor.BeginChange();
            try
            {
                if (row.Value.Length == prefix.Start + prefix.Length) row.ReplaceMarker("");
                else
                {
                    var pos = caret.InsertLineBreak();
                    var insertion = new TextRange(pos, pos) { Text = row.Value[..prefix.Start] + prefix.Next };
                    StyledEditor.CaretPosition = insertion.End;
                }
            }
            finally { StyledEditor.EndChange(); }
            return true;
        }
        if (!DraftEditor.IsKeyboardFocusWithin || DraftEditor.SelectionLength != 0) return false;
        var text = DraftEditor.Text;
        int caretIndex = DraftEditor.SelectionStart, first = LineStart(text, caretIndex);
        int next = text.IndexOf('\n', caretIndex);
        var line = text[first..(next < 0 ? text.Length : next)].TrimEnd('\r');
        var (indent, length, nextMarker) = TextListMarker.Read(line);
        if (length == 0 || caretIndex < first + indent + length) return false;
        if (line.Length == indent + length)
        {
            DraftEditor.Select(first + indent, length);
            DraftEditor.SelectedText = "";
            DraftEditor.Select(first + indent, 0);
        }
        else
        {
            string insertion = Environment.NewLine + line[..indent] + nextMarker;
            DraftEditor.SelectedText = insertion;
            DraftEditor.Select(caretIndex + insertion.Length, 0);
        }
        return true;
    }

    private static int LineStart(string text, int caret) => caret <= 0 ? 0 : text.LastIndexOf('\n', caret - 1) + 1;

    private sealed class StyledRow(TextPointer start)
    {
        private readonly List<(TextPointer Start, string Text)> _segments = [];
        private readonly StringBuilder _value = new();
        public string Value => _value.ToString();
        public TextPointer Start { get; } = start;
        public TextPointer End { get; set; } = start;

        public void Add(TextPointer position, string text)
        {
            _segments.Add((position, text));
            _value.Append(text);
        }

        public TextPointer At(int index)
        {
            foreach (var (position, text) in _segments)
            {
                if (index <= text.Length) return position.GetPositionAtOffset(index)!;
                index -= text.Length;
            }
            return Start.GetInsertionPosition(LogicalDirection.Forward);
        }

        public void ReplaceMarker(string marker)
        {
            var prefix = TextListMarker.Read(Value);
            var insert = At(prefix.Start);
            // Edit each original run in place so a marker spread across styles never merges its neighbours.
            var remaining = prefix.Length;
            var skip = prefix.Start;
            var spans = new List<TextRange>();
            foreach (var (position, text) in _segments)
            {
                if (remaining == 0) break;
                if (skip >= text.Length) { skip -= text.Length; continue; }
                var n = Math.Min(remaining, text.Length - skip);
                spans.Add(new TextRange(position.GetPositionAtOffset(skip)!, position.GetPositionAtOffset(skip + n)!));
                remaining -= n;
                skip = 0;
            }
            for (var i = spans.Count - 1; i >= 0; i--) spans[i].Text = "";
            if (marker.Length > 0) new TextRange(insert, insert).Text = marker;
        }
    }

    private IEnumerable<StyledRow> StyledRows()
    {
        foreach (var paragraph in StyledEditor.Document.Blocks.OfType<Paragraph>())
        {
            var row = new StyledRow(paragraph.ContentStart);
            for (var p = paragraph.ContentStart; p != null && p.CompareTo(paragraph.ContentEnd) < 0;
                 p = p.GetNextContextPosition(LogicalDirection.Forward))
            {
                var kind = p.GetPointerContext(LogicalDirection.Forward);
                if (kind == TextPointerContext.Text)
                {
                    var text = p.GetTextInRun(LogicalDirection.Forward);
                    int offset = 0;
                    foreach (var line in text.Split('\n'))
                    {
                        var segment = line.TrimEnd('\r');
                        if (segment.Length > 0) row.Add(p.GetPositionAtOffset(offset)!, segment);
                        offset += line.Length;
                        if (offset == text.Length) break;
                        row.End = p.GetPositionAtOffset(offset - (line.Length - segment.Length))!;
                        yield return row;
                        row = new StyledRow(p.GetPositionAtOffset(++offset)!);
                    }
                }
                else if (kind == TextPointerContext.ElementStart && p.GetAdjacentElement(LogicalDirection.Forward) is LineBreak lineBreak)
                {
                    row.End = p;
                    yield return row;
                    row = new StyledRow(lineBreak.ElementEnd);
                }
            }
            row.End = paragraph.ContentEnd;
            yield return row;
        }
    }
}
