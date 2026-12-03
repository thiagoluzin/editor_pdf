using PDFStudio.Core.Annotations;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;

namespace PDFStudio.UI.Viewing;

public sealed partial class PdfViewerViewModel
{
    private readonly HashSet<int> _pagesWithCommentPopups = new();
    private readonly HashSet<string> _openCommentPopups = new(StringComparer.Ordinal);
    private readonly HashSet<string> _closedCommentPopups = new(StringComparer.Ordinal);
    private PageRange _popupOverlayRange = PageRange.Empty;
    private bool _showConnectorLines = true;

    /// <summary>
    /// Exibe linhas conectoras entre marcações e suas janelas de comentário abertas.
    /// </summary>
    public bool ShowConnectorLines
    {
        get => _showConnectorLines;
        set
        {
            if (!SetProperty(ref _showConnectorLines, value)) return;
            MarkPaintedPagesDirty();
            MarkVisiblePagesDirty();
            RefreshOverlays();
        }
    }

    internal static bool SupportsCommentPopup(PdfAnnotationItem item) =>
        !item.Removed &&
        !item.HiddenInViewer &&
        item.ReplyToObject == 0 &&
        item.Kind is not (PdfAnnotationKind.Watermark or PdfAnnotationKind.BatesNumber or
            PdfAnnotationKind.HeaderFooter or PdfAnnotationKind.Redaction);

    public bool IsCommentPopupOpen(PdfAnnotationItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return SupportsCommentPopup(item) && ShowComments &&
               (_openCommentPopups.Contains(item.Id) ||
                (item.PopupInitiallyOpen && !_closedCommentPopups.Contains(item.Id)));
    }

    public void OpenCommentPopup(PdfAnnotationItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!SupportsCommentPopup(item)) return;
        _closedCommentPopups.Remove(item.Id);
        _openCommentPopups.Add(item.Id);
        if (!ShowComments)
        {
            ShowComments = true;
            return;
        }

        _pagesNeedingOverlay.Add(item.PageIndex);
        RefreshOverlays();
    }

    public void CloseCommentPopup(PdfAnnotationItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _openCommentPopups.Remove(item.Id);
        if (item.PopupInitiallyOpen) _closedCommentPopups.Add(item.Id);
        _pagesNeedingOverlay.Add(item.PageIndex);
        RefreshOverlays();
    }

    public void ToggleCommentPopup(PdfAnnotationItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (IsCommentPopupOpen(item)) CloseCommentPopup(item);
        else OpenCommentPopup(item);
    }

    /// <summary>
    /// Move a janela de comentário aberta para a posição indicada (em pontos da página exibida), com suporte a Undo/Redo.
    /// </summary>
    public bool MoveCommentPopup(PdfAnnotationItem item, ModelBounds bounds)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_stack is null || IsRestrictedReadOnly || item.IsLocked || item.Removed ||
            GetPageModel(item.PageIndex) is not { } page)
        {
            return false;
        }

        if (!(page.Annotations.Contains(item) || page.ExistingComments.Contains(item)))
        {
            return false;
        }

        var clamped = ClampPopupBounds(page, bounds);
        if (item.PopupBounds == clamped)
        {
            return false;
        }

        _stack.Push(new MoveCommentPopupCommand(item, clamped));
        OnPropertyChanged(nameof(HasUnsavedEdits));
        _pagesNeedingOverlay.Add(item.PageIndex);
        RefreshOverlays();
        return true;
    }

    internal static ModelBounds DefaultPopupBounds(PageModel page, PdfAnnotationItem item)
    {
        const double defaultWidth = 160.0;
        const double defaultHeight = 88.0;
        const double gap = 18.0;
        double width = Math.Min(defaultWidth, Math.Max(48.0, page.WidthPt));
        double height = Math.Min(defaultHeight, Math.Max(40.0, page.HeightPt));
        double left = item.Bounds.Right + gap + width <= page.WidthPt
            ? item.Bounds.Right + gap
            : Math.Max(0, item.Bounds.Left - gap - width);
        double bottom = Math.Clamp(item.Bounds.Top - height, 0, Math.Max(0, page.HeightPt - height));
        return new ModelBounds(left, bottom, width, height);
    }

    internal static ModelBounds ClampPopupBounds(PageModel page, ModelBounds bounds)
    {
        double width = Math.Clamp(bounds.Width, 32.0, Math.Max(32.0, page.WidthPt));
        double height = Math.Clamp(bounds.Height, 24.0, Math.Max(24.0, page.HeightPt));
        double left = Math.Clamp(bounds.Left, 0, Math.Max(0, page.WidthPt - width));
        double bottom = Math.Clamp(bounds.Bottom, 0, Math.Max(0, page.HeightPt - height));
        return new ModelBounds(left, bottom, width, height);
    }

    internal static ModelBounds EffectivePopupBounds(PageModel page, PdfAnnotationItem item) =>
        item.PopupBounds is { IsEmpty: false } existing
            ? ClampPopupBounds(page, existing)
            : DefaultPopupBounds(page, item);

    private void ClearCommentPopupState()
    {
        foreach (var index in _pagesWithCommentPopups)
        {
            if (index >= 0 && index < Pages.Count) Pages[index].CommentPopups.Clear();
        }
        _pagesWithCommentPopups.Clear();
        _openCommentPopups.Clear();
        _closedCommentPopups.Clear();
        _popupOverlayRange = PageRange.Empty;
    }

    private void RefreshCommentPopups()
    {
        if (!ShowComments || _objectProvider is null)
        {
            foreach (var index in _pagesWithCommentPopups)
            {
                if (index >= 0 && index < Pages.Count) Pages[index].CommentPopups.Clear();
            }
            _pagesWithCommentPopups.Clear();
            return;
        }

        foreach (var pageIndex in _pagesNeedingOverlay)
        {
            if (pageIndex < 0 || pageIndex >= Pages.Count) continue;

            var page = Pages[pageIndex];
            var model = _objectProvider.GetPageModel(pageIndex);
            if (model is null)
            {
                page.CommentPopups.Clear();
                _pagesWithCommentPopups.Remove(pageIndex);
                continue;
            }

            var openItems = model.ExistingComments
                .Concat(model.Annotations)
                .Where(IsCommentPopupOpen)
                .ToList();

            if (openItems.Count == 0)
            {
                page.CommentPopups.Clear();
                _pagesWithCommentPopups.Remove(pageIndex);
                continue;
            }

            bool sameOrder = page.CommentPopups.Count == openItems.Count;
            if (sameOrder)
            {
                for (int i = 0; i < openItems.Count; i++)
                {
                    if (!ReferenceEquals(page.CommentPopups[i].Item, openItems[i]))
                    {
                        sameOrder = false;
                        break;
                    }
                }
            }

            if (sameOrder)
            {
                for (int i = 0; i < openItems.Count; i++)
                {
                    var item = openItems[i];
                    page.CommentPopups[i].UpdateGeometry(
                        model.HeightPt,
                        _zoom,
                        EffectivePopupBounds(model, item),
                        ShowConnectorLines);
                }
            }
            else
            {
                page.CommentPopups.Clear();
                foreach (var item in openItems)
                {
                    page.CommentPopups.Add(new CommentPopupOverlay(
                        item,
                        model.HeightPt,
                        _zoom,
                        EffectivePopupBounds(model, item),
                        ShowConnectorLines));
                }
            }

            _pagesWithCommentPopups.Add(pageIndex);
        }
    }
}
