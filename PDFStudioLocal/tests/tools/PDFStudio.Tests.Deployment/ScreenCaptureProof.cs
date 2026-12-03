using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using PDFStudio.App;
using PDFStudio.App.Services;
using SkiaSharp;

internal static class ScreenCaptureProof
{
    internal static async Task VerifyAsync(string folder)
    {
        var window = new Window
        {
            Width = 130, Height = 100, Left = 26, Top = 26, WindowStyle = WindowStyle.None,
            Background = new SolidColorBrush(Color.FromRgb(19, 187, 42)), Topmost = true, ShowInTaskbar = false
        };
        var expected = new SKColor(19, 187, 42);
        try
        {
            window.Show();
            window.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var position = window.PointToScreen(new Point(20, 20));
            // The compositor can present the window a frame after WPF finishes layout.
            for (int i = 0; i < 10; i++)
            {
                await Task.Delay(120);
                var capture = DesktopCapture.Capture(out var bounds);
                var selector = new ScreenRegionWindow(capture);
                try
                {
                    var start = new Point(Math.Round(position.X - bounds.X), Math.Round(position.Y - bounds.Y));
                    selector.SelectArea(start, start + new Vector(24, 12));
                    string path = selector.SaveCapture(new DirectoryInfo(folder));
                    try
                    {
                        using var image = SKBitmap.Decode(path);
                        if (image.Width == 24 && image.Height == 12 && image.Pixels.All(pixel => pixel == expected)) return;
                    }
                    finally { File.Delete(path); }
                }
                finally { selector.Close(); }
            }
            throw new InvalidDataException("Os pixels recortados da janela de teste não apareceram na captura.");
        }
        finally { window.Close(); }
    }
}
