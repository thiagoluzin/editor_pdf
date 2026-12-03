using System.Windows;
using System.Windows.Controls;
using SkiaSharp;

namespace PDFStudio.UI.Viewing;

public partial class PdfViewerControl
{
    private Point? _loupePoint;
    private Point? _lastLoupePoint;
    private CancellationTokenSource? _loupeWork;

    private void HideLoupe()
    {
        _loupeWork?.Cancel();
        _loupePoint = null;
        _lastLoupePoint = null;
        LoupeFrame.Visibility = Visibility.Collapsed;
        LoupeImage.Source = null;
    }

    internal void QueueLoupe(Point point)
    {
        _lastLoupePoint = _loupePoint = point;
        if (_loupeWork is null) _ = UpdateLoupeAsync();
    }

    private async Task UpdateLoupeAsync()
    {
        using var work = new CancellationTokenSource();
        _loupeWork = work;
        try
        {
            while (_loupePoint is not null && ViewModel is { ShowLoupe: true, SupportsDetail: true } viewer)
            {
                await Task.Delay(35, work.Token);
                if (_loupePoint is not { } point) break;
                _loupePoint = null;
                if (PageAt(point) is not { } hit) { LoupeFrame.Visibility = Visibility.Collapsed; continue; }
                const double magnification = 3;
                var scale = viewer.DpiScale * magnification;
                int size = Math.Max(1, (int)Math.Round((LoupeFrame.Width - 4) * viewer.DpiScale));
                int width = Math.Max(1, (int)Math.Ceiling(hit.Page.Width * scale));
                int height = Math.Max(1, (int)Math.Ceiling(hit.Page.Height * scale));
                int w = Math.Min(size, width), h = Math.Min(size, height);
                int x = Math.Clamp((int)Math.Round(hit.Local.X * scale) - w / 2, 0, width - w);
                int y = Math.Clamp((int)Math.Round(hit.Local.Y * scale) - h / 2, 0, height - h);
                var bitmap = await viewer.RenderDetailAsync(hit.Page.PageIndex, new SKRectI(x, y, x + w, y + h), work.Token, magnification);
                work.Token.ThrowIfCancellationRequested();
                if (bitmap is null || _loupePoint.HasValue) continue;
                LoupeImage.Source = bitmap;
                double left = point.X + LoupeFrame.Width + 16 < ActualWidth ? point.X + 12 : point.X - LoupeFrame.Width - 12;
                Canvas.SetLeft(LoupeFrame, Math.Max(0, left));
                Canvas.SetTop(LoupeFrame, Math.Clamp(point.Y - LoupeFrame.Height / 2, 0, Math.Max(0, ActualHeight - LoupeFrame.Height)));
                LoupeFrame.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Não foi possível ampliar a região da página.");
            LoupeFrame.Visibility = Visibility.Collapsed;
        }
        finally
        {
            _loupeWork = null;
            if (_loupePoint is not null && ViewModel is { ShowLoupe: true, SupportsDetail: true }) _ = UpdateLoupeAsync();
        }
    }
}
