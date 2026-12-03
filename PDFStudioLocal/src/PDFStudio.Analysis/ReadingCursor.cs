using System.Globalization;
using System.Text;
using PDFStudio.Core.Pdf;

namespace PDFStudio.Analysis;

public readonly record struct ReadingCursor(int Page,int Word,int Offset) : IComparable<ReadingCursor>
{
    public int CompareTo(ReadingCursor other) => (Page,Word,Offset).CompareTo((other.Page,other.Word,other.Offset));
}

public enum CursorMotion { Previous, Next, PreviousWord, NextWord, Up, Down, LineStart, LineEnd, DocumentStart, DocumentEnd }

public sealed class ReadingCursorNavigator(IPageTextProvider provider,int pageCount)
{
    public ReadingCursor? PageEdge(int page,int direction)
    {
        if (direction is not (1 or -1)) throw new ArgumentOutOfRangeException(nameof(direction));
        for (; (uint)page < pageCount; page += direction)
        {
            var words = provider.GetPageText(page).Words;
            if (words.Count > 0) return direction > 0 ? new(page,0,0) : new(page,words.Count-1,words[^1].Text.Length);
        }
        return null;
    }

    public ReadingCursor Move(ReadingCursor cursor, CursorMotion motion, ref double? column)
    {
        var words = provider.GetPageText(cursor.Page).Words;
        var word = words[cursor.Word];
        if (motion is not (CursorMotion.Up or CursorMotion.Down)) column = null;
        switch (motion)
        {
            case CursorMotion.DocumentStart: return PageEdge(0,1) ?? cursor;
            case CursorMotion.DocumentEnd: return PageEdge(pageCount-1,-1) ?? cursor;
            case CursorMotion.NextWord: return AdjacentWord(1);
            case CursorMotion.PreviousWord: return cursor.Offset > 0 ? cursor with { Offset = 0 } : AdjacentWord(-1) with { Offset = 0 };
            case CursorMotion.Next:
                return cursor.Offset == word.Text.Length ? AdjacentWord(1) :
                    cursor with { Offset = cursor.Offset + StringInfo.GetNextTextElementLength(word.Text.AsSpan(cursor.Offset)) };
            case CursorMotion.Previous:
                return cursor.Offset == 0 ? AdjacentWord(-1) :
                    cursor with { Offset = StringInfo.ParseCombiningCharacters(word.Text).Last(n => n < cursor.Offset) };
        }
        var (first,last) = Line(words,cursor.Word);
        if (motion == CursorMotion.LineStart) return new(cursor.Page,first,0);
        if (motion == CursorMotion.LineEnd) return new(cursor.Page,last,words[last].Text.Length);
        bool down = motion == CursorMotion.Down;
        var edge = word.CursorEdge(cursor.Offset);
        column ??= (edge.Top.X+edge.Bottom.X)/2;
        int next = down ? last+1 : first-1;
        int page = cursor.Page;
        if ((uint)next >= words.Count)
        {
            int step = down ? 1 : -1;
            if (PageEdge(page+step,step) is not { } adjacent) return cursor;
            page = adjacent.Page;
            next = adjacent.Word;
            words = provider.GetPageText(page).Words;
        }
        (first,last) = Line(words,next);
        double x = column.Value;
        int closest = Enumerable.Range(first,last-first+1).MinBy(i => Math.Max(0,Math.Max(words[i].Bounds.Left-x,x-words[i].Bounds.Right)));
        var target = words[closest];
        return new(page,closest,target.NearestBoundary(new(x,target.Bounds.Y+target.Bounds.Height/2)));

        ReadingCursor AdjacentWord(int step)
        {
            int i = cursor.Word + step;
            if ((uint)i < words.Count) return new(cursor.Page,i,step > 0 ? 0 : words[i].Text.Length);
            return PageEdge(cursor.Page+step,step) ?? cursor with { Offset = step > 0 ? word.Text.Length : 0 };
        }
    }

    private static (int First,int Last) Line(IReadOnlyList<WordBox> words,int i)
    {
        int first=i,last=i;
        while (first > 0 && !SelectionResolver.IsNewLine(words[first-1].Bounds,words[first].Bounds)) first--;
        while (last+1 < words.Count && !SelectionResolver.IsNewLine(words[last].Bounds,words[last+1].Bounds)) last++;
        return (first,last);
    }

    public SelectionResult Select(ReadingCursor a, ReadingCursor b, Func<int,PageGeometry> geometry)
    {
        if (a.CompareTo(b) > 0) (a,b)=(b,a);
        if (a == b) return new([],"");
        var text = new StringBuilder();
        var highlights = new List<PageHighlight>();
        bool previousPage = false;
        for (int page=a.Page;page<=b.Page;page++)
        {
            var words = provider.GetPageText(page).Words;
            if (words.Count == 0) continue;
            if (previousPage) text.AppendLine();
            previousPage = true;
            var row = new List<WordBox>();
            var g = geometry(page);
            int first = page == a.Page ? a.Word : 0, last = page == b.Page ? b.Word : words.Count-1;
            for (int i=first;i<=last;i++)
            {
                var w = words[i];
                int from = page == a.Page && i == a.Word ? a.Offset : 0;
                int to = page == b.Page && i == b.Word ? b.Offset : w.Text.Length;
                var slice = new WordSlice(w.Text,from,to);
                var part = w.Slice(slice);
                row.Add(part);
                if (to > from) highlights.Add(new(page,g.ToPixels(part.Bounds),w.Bounds,
                    from == 0 && to == w.Text.Length ? null : slice));
            }
            SelectionResolver.AppendWords(text,row);
        }
        return new(highlights,text.ToString(),isCharacterSelection: true);
    }
}
