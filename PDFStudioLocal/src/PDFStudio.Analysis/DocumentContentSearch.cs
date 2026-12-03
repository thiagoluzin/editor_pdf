using PDFStudio.Security;
using PDFStudio.Core.Outlines;
using UglyToad.PdfPig;

namespace PDFStudio.Analysis;

public static class DocumentContentSearch
{
    public sealed record Options(string Phrase, bool PageText = true, bool Comments = true, bool Bookmarks = true, bool Whole = false, bool MatchCase = false);
    public sealed record Hit(int? Page, string Source, int Count, string Excerpt);

    public static IReadOnlyList<Hit> Find(string path, Options options, CancellationToken token)
    {
        var search = FolderPdfSearch.LiteralSearch(options.Phrase, options.Whole, options.MatchCase);
        if (!options.PageText && !options.Comments && !options.Bookmarks) throw new ArgumentException("Escolha onde pesquisar.");
        var results = new List<Hit>();
        using var text = options.PageText ? new PdfPigTextExtractor(path) : null;
        using var notes = options.Comments ? PdfDocument.Open(path, PdfReadOptions.Create()) : null;
        int total = text?.PageCount ?? notes?.NumberOfPages ?? 0;
        for (int i = 0; i < total; i++)
        {
            token.ThrowIfCancellationRequested();
            if (text is not null) Match(i + 1, "Texto", string.Join(" ", text.Extract(i).Words.Select(w => w.Text)));
            if (notes is null) continue;
            var page = notes.GetPage(i + 1);
            var frame = PdfPageDisplayFrame.Read(notes, page);
            foreach (var comment in PdfCommentReader.Read(notes, page.Dictionary, i, frame.Crop, frame.Rotation))
                Match(i + 1, comment.ReplyToObject > 0 ? "Resposta" : "Comentário", comment.Text);
        }
        if (options.Bookmarks)
        {
            foreach (var mark in PdfOutlineEngine.ReadBookmarks(path))
            {
                token.ThrowIfCancellationRequested();
                Match(mark.PageIndex >= 0 ? mark.PageIndex + 1 : null, "Marcador", mark.Title);
            }
        }
        return results.OrderBy(m => m.Page ?? int.MaxValue).ToArray();

        void Match(int? page, string source, string contents)
        {
            token.ThrowIfCancellationRequested();
            var matches = search.Matches(contents);
            if (matches.Count == 0) return;
            var first = matches[0];
            int start = Math.Max(0, first.Index - 42), end = Math.Min(contents.Length, first.Index + first.Length + 68);
            results.Add(new(page, source, matches.Count, contents[start..end]));
        }
    }
}
