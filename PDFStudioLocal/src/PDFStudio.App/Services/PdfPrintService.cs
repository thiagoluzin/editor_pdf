using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using PDFStudio.Core.Shell;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App.Services;

public static class PrintRangeParser
{
    public static IReadOnlyList<int> ResolveZeroBasedPages(
        int totalPages,
        PrintPageScope scope,
        int currentPageOneBased,
        string? customRange)
    {
        var mappedScope = scope switch
        {
            PrintPageScope.All => ShellPrintScope.All,
            PrintPageScope.CurrentPage => ShellPrintScope.CurrentPage,
            PrintPageScope.CustomRange => ShellPrintScope.CustomRange,
            _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "Escopo de impressão desconhecido.")
        };

        return PrintRangeResolver.ResolveZeroBasedPages(totalPages, mappedScope, currentPageOneBased, customRange);
    }
}

public sealed class PdfPrintService : IPdfPrintService
{
    public bool Print(IPdfDocument document, PrintRequest request)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(request);

        if (document.PageCount <= 0)
        {
            return false;
        }

        var dialog = new PrintDialog
        {
            UserPageRangeEnabled = true,
            CurrentPageEnabled = true,
            MinPage = 1,
            MaxPage = (uint)document.PageCount,
        };

        if (dialog.ShowDialog() != true)
        {
            return false;
        }

        IReadOnlyList<int> pageIndices;
        if (dialog.PageRangeSelection == PageRangeSelection.CurrentPage)
        {
            pageIndices = PrintRangeParser.ResolveZeroBasedPages(
                document.PageCount, PrintPageScope.CurrentPage, request.CurrentPageOneBased, null);
        }
        else if (dialog.PageRangeSelection == PageRangeSelection.UserPages)
        {
            var range = dialog.PageRange;
            pageIndices = PrintRangeParser.ResolveZeroBasedPages(
                document.PageCount,
                PrintPageScope.CustomRange,
                request.CurrentPageOneBased,
                $"{range.PageFrom}-{range.PageTo}");
        }
        else
        {
            pageIndices = PrintRangeParser.ResolveZeroBasedPages(
                document.PageCount, request.Scope, request.CurrentPageOneBased, request.CustomRange);
        }

        if (pageIndices.Count == 0)
        {
            return false;
        }

        var areaSize = new Size(dialog.PrintableAreaWidth, dialog.PrintableAreaHeight);
        if (areaSize.Width <= 0 || areaSize.Height <= 0)
        {
            areaSize = new Size(793.7, 1122.5);
        }

        var dpi = request.Dpi > 0 ? request.Dpi : 150.0;
        var paginator = new PdfPaginator(document, pageIndices, areaSize, dpi);
        dialog.PrintDocument(paginator, string.IsNullOrWhiteSpace(request.DocumentTitle) ? "PDF Studio Local" : request.DocumentTitle);
        return true;
    }

    private sealed class PdfPaginator(
        IPdfDocument document,
        IReadOnlyList<int> pageIndices,
        Size pageSize,
        double dpi) : DocumentPaginator
    {
        private Size _pageSize = pageSize;

        public override bool IsPageCountValid => true;
        public override int PageCount => pageIndices.Count;
        public override IDocumentPaginatorSource? Source => null;

        public override Size PageSize
        {
            get => _pageSize;
            set => _pageSize = value;
        }

        public override DocumentPage GetPage(int pageNumber)
        {
            if (pageNumber < 0 || pageNumber >= pageIndices.Count)
            {
                return DocumentPage.Missing;
            }

            var pdfPageIndex = pageIndices[pageNumber];
            var scale = dpi / 72.0;
            using var skBitmap = document.RenderPage(pdfPageIndex, scale);
            var source = SkiaBitmapConverter.ToBitmapSource(skBitmap, dpi, dpi);

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var srcWidthDip = source.Width;
                var srcHeightDip = source.Height;
                var fitScale = Math.Min(
                    _pageSize.Width / Math.Max(1.0, srcWidthDip),
                    _pageSize.Height / Math.Max(1.0, srcHeightDip));
                var drawWidth = srcWidthDip * fitScale;
                var drawHeight = srcHeightDip * fitScale;
                var offsetX = (_pageSize.Width - drawWidth) / 2.0;
                var offsetY = (_pageSize.Height - drawHeight) / 2.0;
                dc.DrawImage(source, new Rect(offsetX, offsetY, drawWidth, drawHeight));
            }

            return new DocumentPage(visual, _pageSize, new Rect(_pageSize), new Rect(_pageSize));
        }
    }
}
