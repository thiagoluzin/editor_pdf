using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace PDFStudio.App;

/// <summary>Hosts the top-level editor window of the bundled Windows build in a WPF-owned child window.</summary>
internal sealed class PdfCraftDesktopHost : HwndHost
{
    private nint _container, _child;
    private const uint Child = 0x40000000, Visible = 0x10000000, ClipChildren = 0x02000000, ClipSiblings = 0x04000000;
    internal bool HasEditor => _child != 0 && GetParent(_child) == _container && _container != 0;

    internal static nint FindEditorWindow(int processId)
    {
        nint editor = 0;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out int owner);
            if (owner != processId || !IsWindowVisible(window)) return true;
            // The launcher may already own a visible console or startup window.
            // winit creates the document viewport separately after loading the renderer.
            var name = new StringBuilder(64);
            GetClassName(window, name, name.Capacity);
            if (name.ToString() != "Window Class") return true;
            var title = new StringBuilder(1024);
            GetWindowText(window, title, title.Capacity);
            if (!title.ToString().Contains("PdfCraft", StringComparison.OrdinalIgnoreCase)) return true;
            editor = window;
            return false;
        }, 0);
        return editor;
    }

    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        _container = CreateWindowEx(0, "STATIC", "", Child | Visible | ClipChildren | ClipSiblings, 0, 0, 1, 1,
            parent.Handle, 0, 0, 0);
        if (_container == 0) throw new Win32Exception();
        return new HandleRef(this, _container);
    }

    internal void Attach(nint window)
    {
        if (_container == 0) throw new InvalidOperationException("A janela do editor ainda não está pronta.");
        long style = GetWindowLongPtr(window, -16).ToInt64();
        // Preserve the editor's input and rendering styles but let the WPF window own the frame.
        long childStyle = (style & ~(0x80000000L | 0x00CF0000L)) | Child | Visible;
        if (SetWindowLongPtr(window, -16, (nint)childStyle) == 0 && Marshal.GetLastPInvokeError() != 0)
            throw new Win32Exception();
        if (SetParent(window, _container) == 0 && Marshal.GetLastPInvokeError() != 0)
        {
            int code = Marshal.GetLastPInvokeError();
            SetWindowLongPtr(window, -16, (nint)style);
            throw new Win32Exception(code);
        }
        _child = window;
        SizeChild();
    }

    protected override void OnWindowPositionChanged(Rect rectangle)
    {
        base.OnWindowPositionChanged(rectangle);
        SizeChild();
    }

    private void SizeChild()
    {
        if (_child != 0 && GetClientRect(_container, out var rect))
            SetWindowPos(_child, 0, 0, 0, Math.Max(1, rect.Right), Math.Max(1, rect.Bottom), 0x0020 | 0x0004 | 0x0010 | 0x0040);
    }

    internal void RequestClose(nint firstWindow)
    {
        nint window = HasEditor ? _child : firstWindow;
        if (window != 0) PostMessage(window, 0x0010, 0, 0);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _child = 0;
        DestroyWindow(hwnd.Handle);
        _container = 0;
    }

    [StructLayout(LayoutKind.Sequential)] private struct ClientRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint exStyle, string name, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] private static extern nint SetWindowLongPtr(nint window, int index, nint value);
    [DllImport("user32", SetLastError = true)] private static extern nint SetParent(nint child, nint parent);
    [DllImport("user32")] private static extern bool GetClientRect(nint window, out ClientRect rect);
    [DllImport("user32")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32", EntryPoint = "PostMessageW")] private static extern bool PostMessage(nint window, uint msg, nint w, nint l);
    [DllImport("user32")] private static extern bool DestroyWindow(nint window);
    private delegate bool EnumWindowCallback(nint window, nint state);
    [DllImport("user32")] private static extern bool EnumWindows(EnumWindowCallback callback, nint state);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out int processId);
    [DllImport("user32")] private static extern nint GetParent(nint window);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int length);
    [DllImport("user32", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder title, int length);
}
