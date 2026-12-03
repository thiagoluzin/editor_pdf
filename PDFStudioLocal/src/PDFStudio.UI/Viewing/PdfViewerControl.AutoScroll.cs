using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace PDFStudio.UI.Viewing;

public partial class PdfViewerControl
{
    public static RoutedUICommand AutomaticScrollCommand { get; } = new("Rolagem automática", "AutomaticScroll", typeof(PdfViewerControl));
    private static readonly DependencyPropertyKey AutoScrollingKey = DependencyProperty.RegisterReadOnly(nameof(IsAutoScrolling),
        typeof(bool), typeof(PdfViewerControl), new PropertyMetadata(false));
    public static readonly DependencyProperty IsAutoScrollingProperty = AutoScrollingKey.DependencyProperty;
    public bool IsAutoScrolling => (bool)GetValue(IsAutoScrollingProperty);
    private readonly DispatcherTimer _readingScroll = new() { Interval = TimeSpan.FromMilliseconds(32) };
    private readonly Stopwatch _readingClock = new();
    private int _readingSpeed = 4;
    private bool _readingUp;
    private double _readingRemainder;

    public void ToggleAutomaticScroll()
    {
        if (IsAutoScrolling) { StopAutomaticScroll(); return; }
        if (ViewModel is not { } viewer || !viewer.CommitPendingText() || ScrollViewer is not { } scroll) return;
        if (!viewer.IsContinuous)
        {
            viewer.DisplayMode = viewer.IsFacingPages ? PdfPageDisplay.FacingContinuous : PdfPageDisplay.Continuous;
            UpdateLayout();
        }
        if (scroll.ScrollableHeight <= 0) return;
        _readingUp = scroll.VerticalOffset >= scroll.ScrollableHeight - 1;
        _readingRemainder = 0;
        SetValue(AutoScrollingKey, true);
        UpdateReadingLabel();
        _readingClock.Restart();
        _readingScroll.Start();
        PageList.Focus();
    }

    private void UpdateReadingLabel() => ReadingScrollLabel.Text =
        $"Rolagem {(_readingUp ? "↑" : "↓")} · velocidade {_readingSpeed} · Esc para parar";

    private void StopAutomaticScroll()
    {
        _readingScroll.Stop();
        _readingClock.Stop();
        SetValue(AutoScrollingKey, false);
    }

    private void AdvanceReadingScroll(object? sender, EventArgs e)
    {
        if (!IsVisible || ViewModel?.IsContinuous != true || ScrollViewer is not { } scroll)
        { StopAutomaticScroll(); return; }
        double elapsed = Math.Min(.20, _readingClock.Elapsed.TotalSeconds);
        _readingClock.Restart();
        _readingRemainder += elapsed * 10 * Math.Pow(1.55, _readingSpeed);
        double step = Math.Truncate(_readingRemainder);
        if (step == 0) return;
        _readingRemainder -= step;
        var next = Math.Clamp(scroll.VerticalOffset + (_readingUp ? -step : step), 0, scroll.ScrollableHeight);
        scroll.ScrollToVerticalOffset(next);
        if (next <= 0 || next >= scroll.ScrollableHeight) StopAutomaticScroll();
    }

    internal bool ChangeAutomaticScroll(Key key)
    {
        if (!IsAutoScrolling) return false;
        switch (key)
        {
            case Key.Escape: StopAutomaticScroll(); return true;
            case Key.OemMinus or Key.Subtract: _readingUp = !_readingUp; break;
            case Key.Up: _readingSpeed = Math.Clamp(_readingSpeed + (_readingUp ? 1 : -1), 0, 9); break;
            case Key.Down: _readingSpeed = Math.Clamp(_readingSpeed + (_readingUp ? -1 : 1), 0, 9); break;
            case >= Key.D0 and <= Key.D9: _readingSpeed = key - Key.D0; break;
            case >= Key.NumPad0 and <= Key.NumPad9: _readingSpeed = key - Key.NumPad0; break;
            default: return false;
        }
        UpdateReadingLabel();
        return true;
    }
}
