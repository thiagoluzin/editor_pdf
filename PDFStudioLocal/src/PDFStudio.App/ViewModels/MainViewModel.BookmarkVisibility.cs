using System.Runtime.CompilerServices;
using PDFStudio.App.Services;
using PDFStudio.Core.Outlines;
using PDFStudio.DocumentModel;

namespace PDFStudio.App.ViewModels;

public sealed partial class MainViewModel
{
    internal event EventHandler<Uri>? BookmarkLinkRequested;
    internal event EventHandler<BookmarkFileDestination>? BookmarkFileRequested;

    internal async Task FollowBookmarkFileAsync(BookmarkFileDestination destination, string path)
    {
        if (IsBusy || !System.IO.Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase)) return;
        var tab = Tabs.FirstOrDefault(t => DocumentHistory.Same(t.FilePath, path));
        if (tab is not null) SelectTab(tab);
        else if (!await OpenInNewTabAsync(path)) return;
        if (_viewer is not { } viewer || !DocumentHistory.Same(viewer.FilePath, path)) return;
        if (destination.NamedDestination is { } name)
        {
            var names = await viewer.ListDestinationsAsync(default);
            if (_viewer != viewer) return;
            if (names.FirstOrDefault(n => n.Name == name) is { } target && await viewer.GoToNamedDestinationAsync(target)) return;
            if (_viewer == viewer) StatusText = $"Destino ausente no PDF escolhido: {name}.";
        }
        else if (destination.PageIndex is int page && (uint)page < viewer.PageCount)
            viewer.FollowBookmarkPage(page, destination.View);
        else StatusText = "A página de destino do marcador está ausente no PDF escolhido.";
    }
    private sealed class Expansion(PdfBookmarkNode node) { public bool Open = PdfOutlineEngine.InitiallyExpanded(node); }
    private readonly ConditionalWeakTable<PdfBookmarkNode, Expansion> _bookmarkExpansion = new();
    private IReadOnlyList<PdfBookmarkNode>? _visibleBookmarks;
    private readonly HashSet<PdfBookmarkNode> _bookmarkParents = [];
    public IReadOnlyList<PdfBookmarkNode> VisibleBookmarks => _visibleBookmarks ??= FilterBookmarks();

    private IReadOnlyList<PdfBookmarkNode> FilterBookmarks()
    {
        int closedLevel = int.MaxValue;
        var visible = new List<PdfBookmarkNode>();
        _bookmarkParents.Clear();
        var marks = Bookmarks;
        for (int i = 0; i < marks.Count; i++)
        {
            var mark = marks[i];
            if (i + 1 < marks.Count && marks[i + 1].Level > mark.Level) _bookmarkParents.Add(mark);
            if (mark.Level > closedLevel) continue;
            visible.Add(mark);
            closedLevel = _bookmarkExpansion.GetValue(mark, static n => new(n)).Open ? int.MaxValue : mark.Level;
        }
        return visible;
    }

    internal bool? BookmarkExpanded(PdfBookmarkNode mark)
    {
        _ = VisibleBookmarks;
        return _bookmarkParents.Contains(mark) ? _bookmarkExpansion.GetValue(mark, static n => new(n)).Open : null;
    }

    internal void ExpandBookmarks(bool expand, PdfBookmarkNode? only = null)
    {
        foreach (var mark in only is null ? Bookmarks : [only])
            _bookmarkExpansion.GetValue(mark, static n => new(n)).Open = expand;
        RefreshVisibleBookmarks();
    }

    private void RefreshVisibleBookmarks()
    {
        _visibleBookmarks = null;
        OnPropertyChanged(nameof(VisibleBookmarks));
    }

    internal bool CanPasteBookmarks => CanInteract && _viewer is not null && _session is not null && _objectClipboard.Bookmarks is not null;

    internal bool CopyBookmarks(PdfBookmarkNode? selected, bool cut)
    {
        if (_session is null || selected is null || !CanInteract) return false;
        var items = Bookmarks.ToList();
        int start = items.IndexOf(selected);
        if (start < 0) return false;
        int count = BookmarkEnd(items, start) - start;
        _objectClipboard.Bookmarks = new(_session.ActiveSegment.BaselinePdfPath, items.GetRange(start, count));
        if (cut)
        {
            items.RemoveRange(start, count);
            ChangeBookmarks(items, "Recortar marcadores");
        }
        StatusText = cut ? $"Marcadores recortados: {count}." : $"Marcadores copiados: {count}.";
        return true;
    }

    internal PdfBookmarkNode? PasteBookmarks(PdfBookmarkNode? selected, bool asChild = false)
    {
        if (!CanPasteBookmarks || _objectClipboard.Bookmarks is not { } branch) return null;
        var items = Bookmarks.ToList();
        int anchor = selected is null ? -1 : items.IndexOf(selected);
        if (anchor < 0 && (selected is not null || asChild)) return null;
        int index = anchor < 0 ? items.Count : BookmarkEnd(items, anchor);
        int level = (selected?.Level ?? 1) + (asChild ? 1 : 0);
        bool same = _session!.ActiveSegment.BaselinePdfPath == branch.SourceRevision;
        int missing = 0;
        int unresolved = 0;
        var copies = new List<PdfBookmarkNode>(branch.Nodes.Count);
        foreach (var node in branch.Nodes)
        {
            var copy = PdfOutlineEngine.CopyBookmark(node, level + node.Level - branch.Nodes[0].Level, _viewer!.PageCount, same);
            if (node.HasPageDestination && !copy.HasPageDestination) missing++;
            if (node.HasUnresolvedTarget && !copy.HasUnresolvedTarget) unresolved++;
            copies.Add(copy);
        }
        items.InsertRange(index, copies);
        ChangeBookmarks(items, "Colar marcadores");
        if (asChild) ExpandBookmarks(true, selected);
        StatusText = $"Marcadores colados: {copies.Count}." + (missing == 0 ? "" : $" Sem a página de destino neste PDF: {missing}.");
        if (unresolved > 0) StatusText += $" Ações ou destinos que exigem o documento de origem: {unresolved}.";
        return copies[0];
    }
}
