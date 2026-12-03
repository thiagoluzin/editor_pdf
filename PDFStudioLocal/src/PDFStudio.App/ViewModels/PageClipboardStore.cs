using System.Windows.Media.Imaging;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App.ViewModels;

// All windows use the application dispatcher. A pending paste retains its own
// source PDF even if another window copies a different selection meanwhile.
public sealed class PageClipboardStore : IDisposable
{
    private Entry? _current;
    internal sealed record BookmarkBranch(string SourceRevision, IReadOnlyList<PdfBookmarkNode> Nodes);
    internal BookmarkBranch? Bookmarks { get; set; }
    internal bool HasContent => _current is not null;
    internal event EventHandler? Changed;

    internal void Replace(PdfObjectClipboard content)
    {
        var previous = _current;
        _current = new Entry(content);
        previous?.Release();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal async Task PasteAsync(Func<PdfObjectClipboard, BitmapSource, Task> paste)
    {
        if (_current is not { } entry) return;
        entry.Retain();
        try
        {
            entry.Preview ??= await Task.Run(() =>
            {
                using var image = PdfiumDocumentService.RenderThumbnail(entry.Content.CreatePreviewPage(default),
                    0, 1200, transparent: true, default);
                return SkiaBitmapConverter.ToBitmapSource(image);
            });
            await paste(entry.Content, entry.Preview);
        }
        finally { entry.Release(); }
    }

    public void Dispose()
    {
        _current?.Release();
        _current = null;
        Bookmarks = null;
    }

    private sealed class Entry(PdfObjectClipboard content)
    {
        private int _references = 1;
        internal PdfObjectClipboard Content { get; } = content;
        internal BitmapSource? Preview { get; set; }
        internal void Retain() => _references++;
        internal void Release()
        {
            if (--_references == 0) Content.Dispose();
        }
    }
}
