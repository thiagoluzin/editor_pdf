using System.Text;
using System.Runtime.InteropServices;
using PDFStudio.Core.Pdf;
using PDFStudio.Rendering.Native;

namespace PDFStudio.Rendering;

internal sealed partial class PdfiumDocument
{
    public (IReadOnlyDictionary<string, bool> State, IPdfDocument View) OpenLayerView(PdfLayerAction action,
        IReadOnlyDictionary<string, bool> state, CancellationToken token)
        => PdfiumDocumentService.OpenLayerView(this, action, state, token, NavigationPassword());

    private string? NavigationPassword()
    {
        if (_navigationPassword == null) return null;
        var buffer = Marshal.SecureStringToBSTR(_navigationPassword);
        try { return Marshal.PtrToStringBSTR(buffer); }
        finally { Marshal.ZeroFreeBSTR(buffer); }
    }

    public IReadOnlyDictionary<int, string> ReadPageLabels(CancellationToken token)
    {
        var labels = new Dictionary<int, string>();
        int pages = PageCount;
        // Release the native gate between pages so an active viewer can continue rendering.
        for (int i = 0; i < pages; i++)
        {
            PdfiumLibrary.Gate.Wait(token);
            try
            {
                EnsureNotDisposed();
                uint size = PdfiumNative.FPDF_GetPageLabel(_document, i, null, 0);
                if (size < 4 || size > 131072 || size % 2 != 0) continue;
                var buffer = new byte[size];
                if (PdfiumNative.FPDF_GetPageLabel(_document, i, buffer, size) == size)
                    labels.Add(i, Encoding.Unicode.GetString(buffer, 0, (int)size - 2));
            }
            finally { PdfiumLibrary.Gate.Release(); }
        }
        return labels;
    }
    public IReadOnlyList<PdfNamedDestination> NamedDestinations(CancellationToken token)
    {
        var names = new List<PdfNamedDestination>();
        PdfiumLibrary.Gate.Wait(token);
        try
        {
            EnsureNotDisposed();
            var count = PdfiumNative.FPDF_CountNamedDests(_document);
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                int size = 0;
                if (PdfiumNative.FPDF_GetNamedDest(_document, i, null, ref size) == 0 || size is <= 0 or > 131072) continue;
                var buffer = new byte[size];
                var dest = PdfiumNative.FPDF_GetNamedDest(_document, i, buffer, ref size);
                if (dest == 0 || size <= 0 || size > buffer.Length) continue;
                var page = PdfiumNative.FPDFDest_GetDestPageIndex(_document, dest);
                if (page < 0 || page >= PageCount) continue;
                names.Add(new(i, Encoding.Unicode.GetString(buffer, 0, size).TrimEnd('\0'), page + 1));
            }
        }
        finally { PdfiumLibrary.Gate.Release(); }
        return names;
    }

    public PdfLinkTarget? ReadNamedDestination(int index)
    {
        if (index < 0) return null;
        PdfiumLibrary.Gate.Wait();
        try
        {
            EnsureNotDisposed();
            int size = 0;
            return ReadDestination(PdfiumNative.FPDF_GetNamedDest(_document, index, null, ref size));
        }
        finally { PdfiumLibrary.Gate.Release(); }
    }

    public PdfLinkTarget? LinkAt(int pageIndex, double horizontalFraction, double verticalFraction, bool detectTextAddresses = false)
    {
        if (!double.IsFinite(horizontalFraction) || !double.IsFinite(verticalFraction) ||
            horizontalFraction is < 0 or > 1 || verticalFraction is < 0 or > 1) return null;
        const int grid = 1000000;
        ValidatePageIndex(pageIndex);
        PdfiumLibrary.Gate.Wait();
        nint page = 0;
        int annotationIndex = -1;
        string? password = null;
        try
        {
            EnsureNotDisposed();
            page = LoadPage(pageIndex);
            if (PdfiumNative.FPDF_DeviceToPage(page, 0, 0, grid, grid, 0, (int)Math.Round(grid * horizontalFraction),
                (int)Math.Round(grid * verticalFraction), out var x, out var y) == 0) return null;
            var link = PdfiumNative.FPDFLink_GetLinkAtPoint(page, x, y);
            if (link == 0) return detectTextAddresses ? ReadTextAddress(page, x, y) : null;
            var action = PdfiumNative.FPDFLink_GetAction(link);
            var kind = action == 0 ? 0 : PdfiumNative.FPDFAction_GetType(action);
            // An embedded action's page number belongs to the target PDF.
            var destination = kind == 5 ? 0 : PdfiumNative.FPDFLink_GetDest(_document, link);
            if (destination == 0)
            {
                if (action == 0) return null;
                if (kind == 3) return ReadWebAddress(action);
                if (kind == 1) destination = PdfiumNative.FPDFAction_GetDest(_document, action);
                else if (kind is 0 or 5)
                {
                    var annotation = PdfiumNative.FPDFLink_GetAnnot(page, link);
                    if (annotation == 0) return null;
                    try
                    {
                        annotationIndex = PdfiumNative.FPDFPage_GetAnnotIndex(page, annotation);
                        if (annotationIndex >= 0) password = NavigationPassword();
                    }
                    finally { PdfiumNative.FPDFPage_CloseAnnot(annotation); }
                }
                else return null;
            }
            if (annotationIndex < 0) return ReadDestination(destination);
        }
        finally
        {
            if (page != 0) PdfiumNative.FPDF_ClosePage(page);
            PdfiumLibrary.Gate.Release();
        }
        try
        {
            if (NamedPageLinks.Read(SourcePath, pageIndex, annotationIndex, out var passage, out var file, out var embedded, out var layers, password) is { } named)
                return new(pageIndex, Action: named);
            if (layers != null) return new(pageIndex, Layers: layers);
            if (embedded != null) return new(pageIndex, Embedded: embedded);
            if (file != null) return new(pageIndex, ArticleFile: file);
            if (passage is null || !DisplayToPage(passage.PageIndex).TryInvert(out var toDisplay)) return null;
            var size = GetPageSize(passage.PageIndex);
            var region = toDisplay.TransformBounds(passage.Bounds);
            double left = Math.Clamp(region.Left / size.Width, 0, 1), right = Math.Clamp(region.Right / size.Width, 0, 1);
            double top = Math.Clamp(1 - region.Top / size.Height, 0, 1), bottom = Math.Clamp(1 - region.Bottom / size.Height, 0, 1);
            return right > left && bottom > top
                ? new(passage.PageIndex, 5, left, top, RegionWidth: right - left, RegionHeight: bottom - top)
                : null;
        }
        catch (Exception ex) when (ex is IOException or FormatException or ArgumentException or
            UglyToad.PdfPig.Core.PdfDocumentFormatException or NotSupportedException) { return null; }
    }

    private PdfLinkTarget? ReadDestination(nint destination)
    {
        if (destination == 0) return null;
        nint target = 0;
        const int grid = 1000000;
        try
        {
            var index = PdfiumNative.FPDFDest_GetDestPageIndex(_document, destination);
            if (index < 0 || index >= PageCount) return null;
            var values = new float[4];
            var fit = PdfiumNative.FPDFDest_GetView(destination, out var count, values);
            if (fit is 0 or 2 or 6) return new(index, fit);
            target = LoadPage(index);
            if (PdfiumNative.FPDF_DeviceToPage(target, 0, 0, grid, grid, 0, 0, 0, out var left, out var top) == 0)
                return new(index, fit);
            double? zoom = null;
            if (fit == 1 && PdfiumNative.FPDFDest_GetLocationInPage(destination, out var hasX, out var hasY, out var hasZoom,
                    out var pdfX, out var pdfY, out var pdfZoom) != 0)
            {
                if (hasX != 0) left = pdfX;
                if (hasY != 0) top = pdfY;
                if (hasZoom != 0 && pdfZoom > 0) zoom = pdfZoom;
            }
            if (fit is 3 or 7 && count > 0) top = values[0];
            if (fit is 4 or 8 && count > 0) left = values[0];
            bool region = fit == 5 && count == 4;
            if (region) { left = values[0]; top = values[3]; }
            if (PdfiumNative.FPDF_PageToDevice(target, 0, 0, grid, grid, 0, left, top, out int px, out int py) == 0)
                return new(index, fit);
            if (region && PdfiumNative.FPDF_PageToDevice(target, 0, 0, grid, grid, 0, values[2], values[1], out int right, out int bottom) != 0)
                return new(index, fit, (double)Math.Min(px, right) / grid, (double)Math.Min(py, bottom) / grid, null,
                    Math.Abs((double)px - right) / grid, Math.Abs((double)py - bottom) / grid);
            return new(index, fit, (double)px / grid, (double)py / grid, zoom);
        }
        finally
        {
            if (target != 0) PdfiumNative.FPDF_ClosePage(target);
        }
    }

    private static PdfLinkTarget? ReadTextAddress(nint page, double x, double y)
    {
        nint text = PdfiumNative.FPDFText_LoadPage(page);
        if (text == 0) return null;
        nint links = 0;
        try
        {
            links = PdfiumNative.FPDFLink_LoadWebLinks(text);
            if (links == 0) return null;
            int count = PdfiumNative.FPDFLink_CountWebLinks(links);
            for (int i = 0; i < count; i++)
            {
                int areas = PdfiumNative.FPDFLink_CountRects(links, i);
                for (int j = 0; j < areas; j++)
                {
                    if (PdfiumNative.FPDFLink_GetRect(links, i, j, out var left, out var top, out var right, out var bottom) == 0 ||
                        x < left || x > right || y < bottom || y > top) continue;
                    int units = PdfiumNative.FPDFLink_GetURL(links, i, null, 0);
                    if (units is < 2 or > 32768) return null;
                    var bytes = new byte[units * 2];
                    if (PdfiumNative.FPDFLink_GetURL(links, i, bytes, units) != units) return null;
                    return SafeWebAddress(Encoding.Unicode.GetString(bytes, 0, bytes.Length - 2));
                }
            }
            return null;
        }
        finally
        {
            if (links != 0) PdfiumNative.FPDFLink_CloseWebLinks(links);
            PdfiumNative.FPDFText_ClosePage(text);
        }
    }

    private PdfLinkTarget? ReadWebAddress(nint action)
    {
        var size = PdfiumNative.FPDFAction_GetURIPath(_document, action, null, 0);
        if (size is < 2 or > 65536) return null;
        var bytes = new byte[size];
        if (PdfiumNative.FPDFAction_GetURIPath(_document, action, bytes, size) != size) return null;
        return SafeWebAddress(Encoding.UTF8.GetString(bytes, 0, bytes.Length - 1));
    }

    private static PdfLinkTarget? SafeWebAddress(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" or "mailto"
            ? new(-1, Address: uri) : null;
}
