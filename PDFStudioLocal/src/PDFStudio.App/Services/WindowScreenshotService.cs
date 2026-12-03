using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PDFStudio.App.Services;

/// <summary>
/// Captura da janela ou de uma região específica para arquivo PNG via canal visual local.
/// </summary>
public static class WindowScreenshotService
{
    public static void CaptureWindowToPng(Window window, string outputPath, Int32Rect? region = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        CaptureVisualToPng(window, outputPath, region);
    }

    public static void CaptureVisualToPng(FrameworkElement target, string outputPath, Int32Rect? region = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        target.UpdateLayout();
        int width = Math.Max(1, (int)Math.Ceiling(target.ActualWidth));
        int height = Math.Max(1, (int)Math.Ceiling(target.ActualHeight));

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(target);

        BitmapSource source = bitmap;
        if (region is { } rect)
        {
            int x = Math.Clamp(rect.X, 0, Math.Max(0, bitmap.PixelWidth - 1));
            int y = Math.Clamp(rect.Y, 0, Math.Max(0, bitmap.PixelHeight - 1));
            int w = Math.Clamp(rect.Width, 1, Math.Max(1, bitmap.PixelWidth - x));
            int h = Math.Clamp(rect.Height, 1, Math.Max(1, bitmap.PixelHeight - y));
            source = new CroppedBitmap(bitmap, new Int32Rect(x, y, w, h));
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));

        var fullPath = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var temp = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                encoder.Save(stream);
            File.Move(temp, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
