using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace PDFStudio.Rendering.Native;

// Read-only host for widget appearances. PDFium draws the page content and form widgets in separate passes.
internal sealed unsafe class PdfiumFormRenderer : IDisposable
{
    // FPDF_FORMFILLINFO version 1, followed by the current page owned by this host.
    [StructLayout(LayoutKind.Sequential)]
    private struct Host
    {
        public int Version;
        public nint Release;
        public delegate* unmanaged[Cdecl]<Host*, nint, double, double, double, double, void> Invalidate;
        public nint OutputSelectedRect;
        public delegate* unmanaged[Cdecl]<Host*, int, void> SetCursor;
        public delegate* unmanaged[Cdecl]<Host*, int, nint, int> SetTimer;
        public delegate* unmanaged[Cdecl]<Host*, int, void> KillTimer;
        public delegate* unmanaged[Cdecl]<Host*, SystemTime> GetLocalTime;
        public nint OnChange;
        public delegate* unmanaged[Cdecl]<Host*, nint, int, nint> GetPage;
        public delegate* unmanaged[Cdecl]<Host*, nint, nint> GetCurrentPage;
        public delegate* unmanaged[Cdecl]<Host*, nint, int> GetRotation;
        public delegate* unmanaged[Cdecl]<Host*, nint, void> ExecuteNamedAction;
        public nint SetTextFieldFocus, DoUriAction, DoGoToAction, JsPlatform;
        public nint Page;
        public int PageIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemTime
    {
        public ushort Year, Month, Weekday, Day, Hour, Minute, Second, Milliseconds;
    }

    private Host* _host;
    private readonly nint _form;

    internal PdfiumFormRenderer(nint document)
    {
        _host = (Host*)NativeMemory.AllocZeroed((nuint)sizeof(Host));
        _host->Version = 1;
        _host->Invalidate = &Invalidate;
        _host->SetCursor = &IgnoreInteger;
        _host->SetTimer = &NoTimer;
        _host->KillTimer = &IgnoreInteger;
        _host->GetLocalTime = &GetTime;
        _host->GetPage = &GetPage;
        _host->GetCurrentPage = &CurrentPage;
        _host->GetRotation = &Rotation;
        _host->ExecuteNamedAction = &IgnoreAction;
        _form = FPDFDOC_InitFormFillEnvironment(document, (nint)_host);
        if (_form == 0)
        {
            NativeMemory.Free(_host);
            throw new InvalidOperationException("Não foi possível desenhar os campos do formulário.");
        }
    }

    internal void Draw(nint bitmap, nint page, int pageIndex, int x, int y, int width, int height, int flags)
        => WithPage(page,pageIndex,form => FPDF_FFLDraw(form,bitmap,page,x,y,width,height,0,flags));

    internal void WithPage(nint page,int pageIndex,Action<nint> read)
    {
        _host->Page = page;
        _host->PageIndex = pageIndex;
        FORM_OnAfterLoadPage(page, _form);
        try { read(_form); }
        finally
        {
            FORM_OnBeforeClosePage(page, _form);
            _host->Page = 0;
        }
    }

    public void Dispose()
    {
        if (_host == null) return;
        FPDFDOC_ExitFormFillEnvironment(_form);
        NativeMemory.Free(_host);
        _host = null;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint GetPage(Host* h, nint doc, int index) => h->PageIndex == index ? h->Page : 0;
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint CurrentPage(Host* h, nint doc) => h->Page;
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Rotation(Host* h, nint page) => 0;
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Invalidate(Host* h, nint page, double left, double top, double right, double bottom) { }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void IgnoreInteger(Host* h, int value) { }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void IgnoreAction(Host* h, nint action) { }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int NoTimer(Host* h, int delay, nint callback) => 0;
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static SystemTime GetTime(Host* h)
    {
        var t = DateTime.Now;
        return new() { Year = (ushort)(t.Year - 1900), Month = (ushort)(t.Month - 1), Weekday = (ushort)t.DayOfWeek,
            Day = (ushort)t.Day, Hour = (ushort)t.Hour, Minute = (ushort)t.Minute, Second = (ushort)t.Second, Milliseconds = (ushort)t.Millisecond };
    }

    [DllImport(PdfiumNative.LibraryName)] internal static extern int FPDF_GetFormType(nint document);
    [DllImport(PdfiumNative.LibraryName)] private static extern nint FPDFDOC_InitFormFillEnvironment(nint document, nint host);
    [DllImport(PdfiumNative.LibraryName)] private static extern void FPDFDOC_ExitFormFillEnvironment(nint form);
    [DllImport(PdfiumNative.LibraryName)] private static extern void FORM_OnAfterLoadPage(nint page, nint form);
    [DllImport(PdfiumNative.LibraryName)] private static extern void FORM_OnBeforeClosePage(nint page, nint form);
    [DllImport(PdfiumNative.LibraryName)] private static extern void FPDF_FFLDraw(nint form, nint bitmap, nint page,
        int x, int y, int width, int height, int rotation, int flags);
}
