using System.Text.RegularExpressions;

namespace PDFStudio.Analysis;

public static class FolderPdfSearch
{
    public sealed record Hit(string FilePath, string RelativePath, int Page, int Count, string Excerpt);
    public sealed record Result(int FilesRead, IReadOnlyList<Hit> Pages, IReadOnlyList<string> UnreadFiles);

    internal static Regex LiteralSearch(string phrase, bool wholeWords, bool matchCase)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(phrase);
        var words = phrase.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        string pattern = string.Join(@"\s+", words.Select(Regex.Escape));
        if (wholeWords) pattern = @"(?<![\p{L}\p{M}\p{N}_])" + pattern + @"(?![\p{L}\p{M}\p{N}_])";
        var options = RegexOptions.CultureInvariant | (matchCase ? RegexOptions.None : RegexOptions.IgnoreCase);
        return new Regex(pattern, options, TimeSpan.FromSeconds(3));
    }

    public static Result Find(string folder, string phrase, bool recursive, bool wholeWords, bool matchCase,
        CancellationToken cancellationToken, IProgress<string>? progress = null)
    {
        string root = Path.GetFullPath(folder);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        var search = LiteralSearch(phrase, wholeWords, matchCase);
        List<Hit> hits = [];
        List<string> unread = [];
        int files = 0;
        Visit(root, recursive, cancellationToken, progress, unread, (file, relative) =>
        {
            using var document = new PdfPigTextExtractor(file.FullName);
            int count = document.PageCount;
            for (int i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var text = string.Join(" ", document.Extract(i).Words.Select(w => w.Text));
                var matches = search.Matches(text);
                if (matches.Count == 0) continue;
                var first = matches[0];
                int start = Math.Max(0, first.Index - 48);
                int end = Math.Min(text.Length, first.Index + first.Length + 64);
                hits.Add(new Hit(file.FullName, relative, i + 1, matches.Count, text[start..end]));
            }
            files++;
        });
        return new(files, hits.OrderBy(h => h.RelativePath, StringComparer.OrdinalIgnoreCase).ThenBy(h => h.Page).ToArray(), unread);
    }

    internal static void Visit(string root, bool recursive, CancellationToken cancellationToken, IProgress<string>? progress,
        List<string> unread, Action<FileInfo, string> visit)
    {
        var directories = new Stack<string>();
        directories.Push(root);
        while (directories.TryPop(out var directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (entry is DirectoryInfo)
                    {
                        if (recursive) directories.Push(entry.FullName);
                        continue;
                    }
                    if (!entry.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) continue;
                    var relative = Path.GetRelativePath(root, entry.FullName);
                    progress?.Report(relative);
                    try
                    {
                        visit((FileInfo)entry, relative);
                    }
                    catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                    {
                        unread.Add(relative + " · " + ex.Message);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                unread.Add(Path.GetRelativePath(root, directory) + " · " + ex.Message);
            }
        }

    }
}
