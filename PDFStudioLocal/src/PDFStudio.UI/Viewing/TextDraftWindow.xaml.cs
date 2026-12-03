using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Runtime.InteropServices;

namespace PDFStudio.UI.Viewing;

public partial class TextDraftWindow : Window
{
    public TextDraftPanel Editor { get; }
    public TextDraftWindow(PdfViewerViewModel viewer, InlineTextEdit draft) : this(new TextDraftPanel(viewer, draft)) { }

    internal TextDraftWindow(TextDraftPanel editor)
    {
        InitializeComponent();
        Editor = editor;
        Content = editor;
        Title = editor.Caption;
        editor.SetExpanded(true);
        Size initialSize = Size.Empty;
        SourceInitialized += (_, _) =>
        {
            if (Owner != null)
                SetBinding(SpellingReview.PreferencesProperty, new System.Windows.Data.Binding
                {
                    Source = Owner, Path = new PropertyPath(SpellingReview.PreferencesProperty)
                });
            var area = SystemParameters.WorkArea.Size;
            var reference = Owner ?? this;
            var monitor = MonitorFromWindow(new WindowInteropHelper(reference).Handle, 2);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (monitor != 0 && GetMonitorInfo(monitor, ref info))
            {
                var dpi = VisualTreeHelper.GetDpi(reference);
                area = new Size((info.Work.Right - info.Work.Left) / dpi.DpiScaleX,
                    (info.Work.Bottom - info.Work.Top) / dpi.DpiScaleY);
            }
            var chosen = editor.LayoutStore.ReadSize(true);
            Width = Math.Min(area.Width, chosen?.Width ?? Math.Min(1120, area.Width * .88));
            Height = Math.Min(area.Height, chosen?.Height ?? Math.Min(780, area.Height * .82));
            initialSize = new Size(Width, Height);
            MinWidth = Math.Min(320, Width);
            MinHeight = Math.Min(235, Height);
        };
        Closing += (_, _) =>
        {
            if (initialSize.IsEmpty || WindowState != WindowState.Normal || ActualWidth <= 0 || ActualHeight <= 0) return;
            if (Math.Abs(ActualWidth - initialSize.Width) > 1 || Math.Abs(ActualHeight - initialSize.Height) > 1)
                editor.LayoutStore.WriteSize(true, new Size(ActualWidth, ActualHeight));
        };
    }

    [StructLayout(LayoutKind.Sequential)] private struct Bounds { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Bounds Monitor, Work; public int Flags; }
    [DllImport("user32")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
}
