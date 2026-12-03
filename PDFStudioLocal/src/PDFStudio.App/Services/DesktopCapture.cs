using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PDFStudio.App.Services;

internal static class DesktopCapture
{
    internal static BitmapSource Capture(out Int32Rect bounds)
    {
        // Win32 virtual-screen coordinates include monitors to the left or above the primary one.
        int left = GetSystemMetrics(76), top = GetSystemMetrics(77);
        int width = GetSystemMetrics(78), height = GetSystemMetrics(79);
        if (width <= 0 || height <= 0) throw new InvalidOperationException("Nenhuma tela disponível para captura.");
        bounds = new Int32Rect(left, top, width, height);
        var screen = GetDC(0);
        if (screen == 0) throw new Win32Exception();
        nint context = 0, bitmap = 0, previous = 0;
        try
        {
            context = CreateCompatibleDC(screen);
            if (context == 0) throw new Win32Exception();
            bitmap = CreateCompatibleBitmap(screen, width, height);
            if (bitmap == 0) throw new Win32Exception();
            previous = SelectObject(context, bitmap);
            if (previous == 0 || previous == -1) throw new Win32Exception();
            const uint copyScreen = 0x00CC0020 | 0x40000000;
            if (!BitBlt(context, 0, 0, width, height, screen, left, top, copyScreen)) throw new Win32Exception();
            var frame = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            // The fourth byte of a GDI desktop bitmap is padding.
            var opaque = new FormatConvertedBitmap(frame, PixelFormats.Bgr32, null, 0);
            opaque.Freeze();
            return opaque;
        }
        finally
        {
            if (previous != 0 && previous != -1) SelectObject(context, previous);
            if (bitmap != 0) DeleteObject(bitmap);
            if (context != 0) DeleteDC(context);
            ReleaseDC(0, screen);
        }
    }

    [DllImport("user32")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32")] private static extern nint GetDC(nint window);
    [DllImport("user32")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32", SetLastError = true)] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32", SetLastError = true)] private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32", SetLastError = true)] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32", SetLastError = true)] private static extern bool BitBlt(nint target, int x, int y, int width, int height, nint source, int sx, int sy, uint op);
    [DllImport("gdi32")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint obj);
}
