using System.Runtime.InteropServices;

namespace PDFStudio.Rendering.Native;

/// <summary>
/// Binding P/Invoke minimo do PDFium.
///
/// Regras do contrato (§2):
/// - PDFium renderiza e devolve geometria. Ele NUNCA salva documento.
/// - Por isso <c>FPDF_SaveAsCopy</c> / <c>FPDF_SaveWithVersion</c> / qualquer
///   funcao de escrita nao sao declaradas aqui. Se alguem precisar gravar,
///   o caminho correto e o Incremental Patch Writer (S12).
/// </summary>
internal static class PdfiumNative
{
    internal const string LibraryName = "pdfium";

    // --- Formatos de bitmap -------------------------------------------------
    internal const int FPDFBitmap_Bgra = 4;

    // --- Flags de render ----------------------------------------------------
    internal const int FPDF_ANNOT = 0x01;          // desenha anotacoes
    internal const int FPDF_LCD_TEXT = 0x02;       // anti-alias otimizado para LCD
    internal const int FPDF_NO_NATIVETEXT = 0x04;
    internal const int FPDF_GRAYSCALE = 0x08;
    internal const int FPDF_REVERSE_BYTE_ORDER = 0x10;

    /// <summary>Flags usadas pelo viewer: anotacoes + texto com LCD.</summary>
    internal const int DefaultRenderFlags = FPDF_ANNOT | FPDF_LCD_TEXT;
    internal const int PrintRenderFlags = FPDF_ANNOT | 0x800; // FPDF_PRINTING

    // --- Codigos de erro (FPDF_GetLastError) --------------------------------
    internal const uint FPDF_ERR_SUCCESS = 0;
    internal const uint FPDF_ERR_UNKNOWN = 1;
    internal const uint FPDF_ERR_FILE = 2;
    internal const uint FPDF_ERR_FORMAT = 3;
    internal const uint FPDF_ERR_PASSWORD = 4;
    internal const uint FPDF_ERR_SECURITY = 5;
    internal const uint FPDF_ERR_PAGE = 6;

    [DllImport(LibraryName, EntryPoint = "FPDF_InitLibrary")]
    internal static extern void FPDF_InitLibrary();

    [DllImport(LibraryName, EntryPoint = "FPDF_DestroyLibrary")]
    internal static extern void FPDF_DestroyLibrary();

    /// <summary>
    /// Abre um documento. Os parametros sao passados como UTF-8 terminado em NUL,
    /// para que caminhos com acento funcionem fora da codepage do sistema.
    /// </summary>
    [DllImport(LibraryName, EntryPoint = "FPDF_LoadDocument")]
    internal static extern IntPtr FPDF_LoadDocument(byte[] filePath, byte[]? password);

    [DllImport(LibraryName, EntryPoint = "FPDF_GetPageCount")]
    internal static extern int FPDF_GetPageCount(IntPtr document);

    [DllImport(LibraryName)]
    internal static extern int FPDF_GetSecurityHandlerRevision(IntPtr document);

    [DllImport(LibraryName)]
    internal static extern uint FPDF_GetDocUserPermissions(IntPtr document);

    [DllImport(LibraryName)]
    internal static extern int FPDF_GetPageSizeByIndex(IntPtr document, int pageIndex, out double width, out double height);

    [DllImport(LibraryName)]
    internal static extern uint FPDF_GetPageLabel(IntPtr document, int pageIndex, [Out] byte[]? buffer, uint bufferLength);

    [DllImport(LibraryName, EntryPoint = "FPDF_LoadPage")]
    internal static extern IntPtr FPDF_LoadPage(IntPtr document, int pageIndex);

    [DllImport(LibraryName, EntryPoint = "FPDF_GetPageWidthF")]
    internal static extern float FPDF_GetPageWidthF(IntPtr page);

    [DllImport(LibraryName)]
    internal static extern int FPDFPage_GetArtBox(IntPtr page, out float left, out float bottom, out float right, out float top);
    [DllImport(LibraryName)]
    internal static extern int FPDFPage_GetTrimBox(IntPtr page, out float left, out float bottom, out float right, out float top);
    [DllImport(LibraryName)]
    internal static extern int FPDFPage_GetBleedBox(IntPtr page, out float left, out float bottom, out float right, out float top);

    [DllImport(LibraryName, EntryPoint = "FPDF_GetPageHeightF")]
    internal static extern float FPDF_GetPageHeightF(IntPtr page);

    [DllImport(LibraryName, EntryPoint = "FPDFBitmap_CreateEx")]
    internal static extern IntPtr FPDFBitmap_CreateEx(int width, int height, int format, IntPtr firstScan, int stride);

    [DllImport(LibraryName, EntryPoint = "FPDFBitmap_FillRect")]
    internal static extern void FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);

    [DllImport(LibraryName, EntryPoint = "FPDF_RenderPageBitmap")]
    internal static extern void FPDF_RenderPageBitmap(
        IntPtr bitmap, IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);

    [DllImport(LibraryName, EntryPoint = "FPDFBitmap_Destroy")]
    internal static extern void FPDFBitmap_Destroy(IntPtr bitmap);

    [DllImport(LibraryName, EntryPoint = "FPDF_ClosePage")]
    internal static extern void FPDF_ClosePage(IntPtr page);

    [StructLayout(LayoutKind.Sequential)]
    internal struct AnnotationRect { internal float Left, Top, Right, Bottom; }
    [DllImport(LibraryName)] internal static extern int FPDFPage_GetAnnotCount(IntPtr page);
    [DllImport(LibraryName)] internal static extern IntPtr FPDFPage_GetAnnot(IntPtr page, int index);
    [DllImport(LibraryName)] internal static extern int FPDFAnnot_GetRect(IntPtr annotation, out AnnotationRect rect);
    [DllImport(LibraryName)] internal static extern void FPDFPage_CloseAnnot(IntPtr annotation);
    [DllImport(LibraryName)] internal static extern int FPDFAnnot_GetSubtype(nint annotation);
    [DllImport(LibraryName)] internal static extern int FPDFAnnot_GetFlags(nint annotation);
    [DllImport(LibraryName)] internal static extern int FPDFAnnot_SetFlags(nint annotation, int flags);

    [DllImport(LibraryName)] internal static extern IntPtr FPDFText_LoadPage(IntPtr page);
    [DllImport(LibraryName)] internal static extern void FPDFText_ClosePage(IntPtr text);
    [DllImport(LibraryName, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern IntPtr FPDFText_FindStart(IntPtr text, string phrase, uint flags, int index);
    [DllImport(LibraryName)] internal static extern int FPDFText_FindNext(IntPtr search);
    [DllImport(LibraryName)] internal static extern void FPDFText_FindClose(IntPtr search);
    [DllImport(LibraryName)] internal static extern int FPDFText_GetSchResultIndex(IntPtr search);
    [DllImport(LibraryName)] internal static extern int FPDFText_GetSchCount(IntPtr search);
    [DllImport(LibraryName)] internal static extern uint FPDFText_GetUnicode(IntPtr text, int index);
    [DllImport(LibraryName)] internal static extern int FPDFText_HasUnicodeMapError(IntPtr text, int index);
    [DllImport(LibraryName)] internal static extern int FPDFText_IsGenerated(IntPtr text, int index);
    [DllImport(LibraryName)] internal static extern IntPtr FPDFText_GetTextObject(IntPtr text, int index);
    [DllImport(LibraryName)] internal static extern uint FPDFText_GetFontInfo(IntPtr text, int index, [Out] byte[]? buffer, uint length, IntPtr flags);
    [DllImport(LibraryName)] internal static extern int FPDFText_CountChars(IntPtr text);
    [DllImport(LibraryName)] internal static extern int FPDFText_CountRects(IntPtr text, int start, int count);
    [DllImport(LibraryName)] internal static extern int FPDFText_GetRect(IntPtr text, int index, out double left, out double top, out double right, out double bottom);
    [DllImport(LibraryName)] internal static extern int FPDF_PageToDevice(IntPtr page, int x, int y, int width, int height, int rotate,
        double pageX, double pageY, out int deviceX, out int deviceY);
    [DllImport(LibraryName)] internal static extern int FPDF_DeviceToPage(IntPtr page, int x, int y, int width, int height, int rotate,
        int deviceX, int deviceY, out double pageX, out double pageY);

    [DllImport(LibraryName, EntryPoint = "FPDF_CloseDocument")]
    internal static extern void FPDF_CloseDocument(IntPtr document);

    [DllImport(LibraryName)] internal static extern nint FPDFLink_GetLinkAtPoint(nint page, double x, double y);
    [DllImport(LibraryName)] internal static extern nint FPDFLink_GetAnnot(nint page, nint link);
    [DllImport(LibraryName)] internal static extern int FPDFPage_GetAnnotIndex(nint page, nint annotation);
    [DllImport(LibraryName)] internal static extern nint FPDFLink_LoadWebLinks(nint textPage);
    [DllImport(LibraryName)] internal static extern void FPDFLink_CloseWebLinks(nint links);
    [DllImport(LibraryName)] internal static extern int FPDFLink_CountWebLinks(nint links);
    [DllImport(LibraryName)] internal static extern int FPDFLink_CountRects(nint links, int index);
    [DllImport(LibraryName)] internal static extern int FPDFLink_GetRect(nint links, int index, int rectangle,
        out double left, out double top, out double right, out double bottom);
    [DllImport(LibraryName)] internal static extern int FPDFLink_GetURL(nint links, int index, [Out] byte[]? buffer, int units);
    [DllImport(LibraryName)] internal static extern nint FPDFLink_GetDest(nint document, nint link);
    [DllImport(LibraryName)] internal static extern nint FPDFLink_GetAction(nint link);
    [DllImport(LibraryName)] internal static extern uint FPDF_CountNamedDests(nint document);
    [DllImport(LibraryName)] internal static extern nint FPDF_GetNamedDest(nint document, int index, [Out] byte[]? buffer, ref int size);
    [DllImport(LibraryName)] internal static extern uint FPDFAction_GetType(nint action);
    [DllImport(LibraryName)] internal static extern nint FPDFAction_GetDest(nint document, nint action);
    [DllImport(LibraryName)] internal static extern uint FPDFAction_GetURIPath(nint document, nint action, [Out] byte[]? buffer, uint size);
    [DllImport(LibraryName)] internal static extern int FPDFDest_GetDestPageIndex(nint document, nint destination);
    [DllImport(LibraryName)] internal static extern uint FPDFDest_GetView(nint destination, out uint count, [Out] float[] parameters);
    [DllImport(LibraryName)] internal static extern int FPDFDest_GetLocationInPage(nint destination, out int hasX, out int hasY,
        out int hasZoom, out float x, out float y, out float zoom);

    [DllImport(LibraryName, EntryPoint = "FPDF_GetLastError")]
    internal static extern uint FPDF_GetLastError();
}
