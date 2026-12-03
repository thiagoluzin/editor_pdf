using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Documents.Serialization;
using System.Windows.Xps;
using System.Windows.Xps.Serialization;
using System.Printing;
using PDFStudio.Core.Pdf;
using System.Windows.Media.Imaging;
using SkiaSharp;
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
    internal static PdfPrintPreferences ReadPreferences(string source)
    {
        if (!System.IO.File.Exists(source)) return new();
        try { return PdfPrintPreferences.Read(source); }
        catch (Exception ex) when (ex is System.IO.IOException or ArgumentException or NotSupportedException or
            UglyToad.PdfPig.Core.PdfDocumentFormatException or UglyToad.PdfPig.Exceptions.PdfDocumentEncryptedException)
        { return new(); }
    }

    public bool Print(IPdfDocument document, PrintRequest request) => Print(document, request, dialog => dialog.ShowDialog());

    internal bool Print(IPdfDocument document, PrintRequest request, Func<PrintDialog, bool?> choose)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(request);

        if (document.PageCount <= 0)
        {
            return false;
        }

        var dialog = new PrintDialog
        {
            UserPageRangeEnabled = request.Area is null,
            CurrentPageEnabled = request.Area is null,
            MinPage = 1,
            MaxPage = (uint)document.PageCount,
        };

        var preferences = ReadPreferences(document.SourcePath);
        bool matchPaper = request.PickTrayBySize ?? preferences.PickTrayBySize;
        bool pageSized = request.Area == null && matchPaper;
        var range = preferences.Pages.Length == 0 ? null :
            PDFStudio.Core.Split.PageRangeParser.Parse(preferences.Pages, document.PageCount);
        var presetPages = range?.Ranges.SelectMany(r => r.Pages).Select(p => p-1).ToArray();
        bool useRange = request.Scope == PrintPageScope.All && request.Area is null && presetPages is { Length: > 0 };
        if (useRange && range!.Ranges.Count == 1)
        {
            dialog.PageRange = new System.Windows.Controls.PageRange(range.Ranges[0].From,range.Ranges[0].To);
            dialog.PageRangeSelection = PageRangeSelection.UserPages;
        }
        else if (useRange)
        {
            dialog.SelectedPagesEnabled = true;
            dialog.PageRangeSelection = PageRangeSelection.SelectedPages;
        }
        if (preferences.Copies.HasValue || preferences.Duplex != null || matchPaper)
        {
            var ticket = dialog.PrintTicket?.Clone() ?? new PrintTicket();
            if (preferences.Copies.HasValue) ticket.CopyCount = preferences.Copies;
            if (preferences.Duplex != null) ticket.Duplexing = preferences.Duplex switch
            {
                "DuplexFlipLongEdge" => Duplexing.TwoSidedLongEdge, "DuplexFlipShortEdge" => Duplexing.TwoSidedShortEdge, _ => Duplexing.OneSided
            };
            if (matchPaper)
            {
                int first = 0;
                if (useRange) first = presetPages![0];
                else if (request.Area != null || request.Scope == PrintPageScope.CurrentPage)
                    first = Math.Clamp(request.CurrentPageOneBased - 1, 0, document.PageCount - 1);
                else if (request.Scope == PrintPageScope.CustomRange)
                    first = PrintRangeParser.ResolveZeroBasedPages(document.PageCount, request.Scope, request.CurrentPageOneBased, request.CustomRange)[0];
                var size = document.GetPageSize(first);
                SetPaper(ticket, size, []);
                ticket.InputBin = InputBin.AutoSelect;
            }
            dialog.PrintTicket = ticket;
        }
        if (choose(dialog) != true)
        {
            return false;
        }

        IReadOnlyList<int> pageIndices;
        if (request.Area is not null || dialog.PageRangeSelection == PageRangeSelection.CurrentPage)
        {
            pageIndices = PrintRangeParser.ResolveZeroBasedPages(
                document.PageCount, PrintPageScope.CurrentPage, request.CurrentPageOneBased, null);
        }
        else if (dialog.PageRangeSelection == PageRangeSelection.UserPages)
        {
            var chosenRange = dialog.PageRange;
            pageIndices = PrintRangeParser.ResolveZeroBasedPages(
                document.PageCount,
                PrintPageScope.CustomRange,
                request.CurrentPageOneBased,
                $"{chosenRange.PageFrom}-{chosenRange.PageTo}");
        }
        else if (useRange && dialog.PageRangeSelection == PageRangeSelection.SelectedPages) pageIndices = presetPages!;
        else
        {
            pageIndices = PrintRangeParser.ResolveZeroBasedPages(
                document.PageCount, request.Scope, request.CurrentPageOneBased, request.CustomRange);
        }

        if (pageIndices.Count == 0)
        {
            return false;
        }

        var dpi = request.Dpi > 0 ? request.Dpi : 150.0;
        var title = string.IsNullOrWhiteSpace(request.DocumentTitle) ? "PDF Studio Local" : request.DocumentTitle;
        if (pageSized)
        {
            var queue = dialog.PrintQueue;
            queue.CurrentJobSettings.Description = title;
            var ticket = dialog.PrintTicket;
            var papers = queue.GetPrintCapabilities(ticket).PageMediaSizeCapability;
            WritePageSizedJob(PrintQueue.CreateXpsDocumentWriter(queue), document, pageIndices, dpi, request.ActualSize ?? preferences.ActualSize,
                ticket, papers, pageTicket => queue.GetPrintCapabilities(pageTicket).PageImageableArea);
            return true;
        }
        var areaSize = new Size(dialog.PrintableAreaWidth, dialog.PrintableAreaHeight);
        if (areaSize.Width <= 0 || areaSize.Height <= 0)
        {
            areaSize = new Size(793.7, 1122.5);
        }

        var paginator = new PdfPaginator(document, pageIndices, areaSize, dpi, request.Area, (request.ActualSize ?? preferences.ActualSize) && request.Area is null);
        dialog.PrintDocument(paginator, title);
        return true;
    }

    internal static Size SetPaper(PrintTicket ticket, PdfSize pdf, IReadOnlyCollection<PageMediaSize> supported)
    {
        double width = Math.Min(pdf.Width, pdf.Height) * 96 / 72, height = Math.Max(pdf.Width, pdf.Height) * 96 / 72;
        var paper = supported.Where(p => p.Width > 0 && p.Height > 0)
            .Select(p => (Paper: p, Error: Math.Max(Math.Abs(p.Width!.Value - width), Math.Abs(p.Height!.Value - height))))
            .Where(p => p.Error <= 2).OrderBy(p => p.Error).FirstOrDefault().Paper ?? new PageMediaSize(width, height);
        ticket.PageMediaSize = paper;
        bool landscape = pdf.Width > pdf.Height;
        ticket.PageOrientation = landscape ? PageOrientation.Landscape : PageOrientation.Portrait;
        return landscape ? new Size(paper.Height!.Value, paper.Width!.Value) : new Size(paper.Width!.Value, paper.Height!.Value);
    }

    private sealed record Sheet(PrintTicket Ticket, Size Size, Rect Printable);

    internal static void WritePageSizedJob(XpsDocumentWriter writer, IPdfDocument document, IReadOnlyList<int> pages,
        double dpi, bool actualSize, PrintTicket job, IReadOnlyCollection<PageMediaSize> supported,
        Func<PrintTicket, PageImageableArea?> imageable)
    {
        var formats = new Dictionary<PdfSize, Sheet>();
        Sheet ForPage(int index)
        {
            var size = document.GetPageSize(index);
            if (formats.TryGetValue(size, out var sheet)) return sheet;
            var ticket = new PrintTicket();
            var paper = SetPaper(ticket, size, supported);
            var settings = job.Clone();
            settings.PageMediaSize = ticket.PageMediaSize;
            settings.PageOrientation = ticket.PageOrientation;
            var area = imageable(settings);
            var printable = new Rect(paper);
            if (area is { ExtentWidth: > 0, ExtentHeight: > 0 })
            {
                var bounds = Rect.Intersect(printable, new Rect(area.OriginWidth, area.OriginHeight, area.ExtentWidth, area.ExtentHeight));
                if (!bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0) printable = bounds;
            }
            return formats[size] = new Sheet(ticket, paper, printable);
        }
        void SetTicket(object sender, WritingPrintTicketRequiredEventArgs e)
        {
            if (e.CurrentPrintTicketLevel == PrintTicketLevel.FixedDocumentSequencePrintTicket) e.CurrentPrintTicket = job;
            if (e.CurrentPrintTicketLevel == PrintTicketLevel.FixedPagePrintTicket) e.CurrentPrintTicket = ForPage(pages[e.Sequence - 1]).Ticket;
        }
        writer.WritingPrintTicketRequired += SetTicket;
        try { writer.Write(new PdfPaginator(document, pages, ForPage(pages[0]).Size, dpi, null, actualSize, ForPage)); }
        finally { writer.WritingPrintTicketRequired -= SetTicket; }
    }

    internal static BitmapSource RenderSelection(IPdfDocument document, int page, double dpi, PagePrintArea area)
    {
        var r = area.DisplayFraction;
        var original = area.ViewRotation switch
        {
            90 => new Rect(r.Top, 1 - r.Right, r.Height, r.Width),
            180 => new Rect(1 - r.Right, 1 - r.Bottom, r.Width, r.Height),
            270 => new Rect(1 - r.Bottom, r.Left, r.Height, r.Width),
            _ => r,
        };
        var size = document.GetPageSize(page);
        double scale = Math.Min(dpi / 72, 4800 / Math.Max(size.Width * original.Width, size.Height * original.Height));
        int w = Math.Max(1, checked((int)Math.Round(size.Width * scale)));
        int h = Math.Max(1, checked((int)Math.Round(size.Height * scale)));
        int x = Math.Clamp((int)Math.Round(original.Left * w), 0, w - 1);
        int y = Math.Clamp((int)Math.Round(original.Top * h), 0, h - 1);
        var bounds = new SKRectI(x, y, Math.Clamp((int)Math.Round(original.Right * w), x + 1, w),
            Math.Clamp((int)Math.Round(original.Bottom * h), y + 1, h));
        using var region = document.RenderForPrint(page, scale, bounds);
        var source = SkiaBitmapConverter.ToBitmapSource(region, scale * 72, scale * 72);
        return Rotate(source, area.ViewRotation);
    }

    internal static BitmapSource Rotate(BitmapSource source, int rotation)
    {
        if (rotation == 0) return source;
        var rotated = new TransformedBitmap(source, new RotateTransform(rotation));
        rotated.Freeze();
        return rotated;
    }

    private sealed class PdfPaginator(
        IPdfDocument document,
        IReadOnlyList<int> pageIndices,
        Size pageSize,
        double dpi, PagePrintArea? area, bool actualSize, Func<int, Sheet>? sheetForPage = null) : DocumentPaginator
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
            var sheet = sheetForPage?.Invoke(pdfPageIndex);
            var paper = sheet?.Size ?? _pageSize;
            var printable = sheet?.Printable ?? new Rect(paper);
            BitmapSource source;
            if (area is not null) source = RenderSelection(document, pdfPageIndex, dpi, area);
            else
            {
                using var bitmap = document.RenderForPrint(pdfPageIndex, dpi / 72);
                source = SkiaBitmapConverter.ToBitmapSource(bitmap, dpi, dpi);
            }

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var srcWidthDip = source.Width;
                var srcHeightDip = source.Height;
                var fitScale = actualSize ? 1 : Math.Min(
                    printable.Width / Math.Max(1.0, srcWidthDip),
                    printable.Height / Math.Max(1.0, srcHeightDip));
                var drawWidth = srcWidthDip * fitScale;
                var drawHeight = srcHeightDip * fitScale;
                // A composed sheet at actual size has coordinates relative to the paper edges.
                var placement = actualSize && sheet != null ? new Rect(paper) : printable;
                var offsetX = placement.Left + (placement.Width - drawWidth) / 2.0;
                var offsetY = placement.Top + (placement.Height - drawHeight) / 2.0;
                if (sheet != null) dc.PushClip(new RectangleGeometry(printable));
                dc.DrawImage(source, new Rect(offsetX, offsetY, drawWidth, drawHeight));
                if (sheet != null) dc.Pop();
            }

            return new DocumentPage(visual, paper, new Rect(paper), printable);
        }
    }
}
