using System.Runtime.InteropServices;
using PDFStudio.Rendering.Native;
using SkiaSharp;

namespace PDFStudio.Rendering;

internal sealed partial class PdfiumDocument
{
    // The document opened by ReadImagePixels is private. Changing the placement for the
    // rasterization cannot move the user's image in the viewer or on disk.
    internal unsafe SKBitmap RasterizeImage(int pageIndex, int imageIndex, int width, int height, ReadOnlyMemory<byte> raw)
    {
        if (width <= 0 || height <= 0 || (long)width * height > int.MaxValue / 4 || raw.IsEmpty)
            throw new InvalidDataException("Dimensões ou conteúdo de imagem inválidos.");
        PdfiumLibrary.Gate.Wait();
        try
        {
            var page = PdfiumNative.FPDF_LoadPage(_document, pageIndex);
            if (page == 0) throw new InvalidDataException("Não foi possível ler a página da imagem.");
            try
            {
                var images = new List<nint>();
                Collect(page, true, 0);
                bool Matches(nint entry)
                {
                    if (FPDFImageObj_GetImagePixelSize(entry, out uint w, out uint h) == 0 || w != width || h != height ||
                        FPDFImageObj_GetImageDataRaw(entry, null, 0) != raw.Length) return false;
                    var data = new byte[raw.Length];
                    fixed (byte* buffer = data)
                        return FPDFImageObj_GetImageDataRaw(entry, buffer, (uint)data.Length) == data.Length && raw.Span.SequenceEqual(data);
                }
                nint obj = 0;
                if ((uint)imageIndex < images.Count && Matches(images[imageIndex])) obj = images[imageIndex];
                else if (images.Where(Matches).Take(2).ToArray() is [var unique]) obj = unique;
                if (obj == 0 || FPDFImageObj_SetMatrix(obj, width, 0, 0, height, 0, 0) == 0)
                    throw new InvalidDataException("Não foi possível identificar a imagem selecionada na página.");
                var pixels = FPDFImageObj_GetRenderedBitmap(_document, page, obj);
                if (pixels == 0) throw new InvalidDataException("Não foi possível decodificar os pixels da imagem.");
                try
                {
                    int stride = FPDFBitmap_GetStride(pixels);
                    var start = (byte*)FPDFBitmap_GetBuffer(pixels);
                    if (start == null || FPDFBitmap_GetWidth(pixels) != width || FPDFBitmap_GetHeight(pixels) != height ||
                        FPDFBitmap_GetFormat(pixels) != PdfiumNative.FPDFBitmap_Bgra || stride < width * 4)
                        throw new InvalidDataException("O leitor retornou dimensões ou canais inesperados.");
                    var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
                    var dest = (byte*)bitmap.GetPixels();
                    if (dest == null) { bitmap.Dispose(); throw new OutOfMemoryException(); }
                    for (int y = 0; y < height; y++)
                        Buffer.MemoryCopy(start + (long)y * stride, dest + (long)y * bitmap.RowBytes, bitmap.RowBytes, width * 4);
                    return bitmap;
                }
                finally { PdfiumNative.FPDFBitmap_Destroy(pixels); }

                void Collect(nint owner, bool isPage, int depth)
                {
                    if (depth > 64) throw new InvalidDataException("A imagem está em uma estrutura de grupos muito profunda.");
                    int count = isPage ? FPDFPage_CountObjects(owner) : FPDFFormObj_CountObjects(owner);
                    for (int i = 0; i < count; i++)
                    {
                        var child = isPage ? FPDFPage_GetObject(owner, i) : FPDFFormObj_GetObject(owner, (uint)i);
                        switch (FPDFPageObj_GetType(child))
                        {
                            case 3: images.Add(child); break;
                            case 5: Collect(child, false, depth + 1); break;
                        }
                    }
                }
            }
            finally { PdfiumNative.FPDF_ClosePage(page); }
        }
        finally { PdfiumLibrary.Gate.Release(); }
    }

    [DllImport(PdfiumNative.LibraryName)] private static extern int FPDFPage_CountObjects(nint page);
    [DllImport(PdfiumNative.LibraryName)] private static extern nint FPDFPage_GetObject(nint page, int index);
    [DllImport(PdfiumNative.LibraryName)] private static extern int FPDFFormObj_CountObjects(nint form);
    [DllImport(PdfiumNative.LibraryName)] private static extern nint FPDFFormObj_GetObject(nint form, uint index);
    [DllImport(PdfiumNative.LibraryName)] private static extern int FPDFPageObj_GetType(nint obj);
    [DllImport(PdfiumNative.LibraryName)] private static extern unsafe uint FPDFImageObj_GetImageDataRaw(nint obj, byte* buffer, uint length);
    [DllImport(PdfiumNative.LibraryName)] private static extern int FPDFImageObj_GetImagePixelSize(nint obj, out uint width, out uint height);
    [DllImport(PdfiumNative.LibraryName)] private static extern int FPDFImageObj_SetMatrix(nint obj, double a, double b, double c, double d, double e, double f);
    [DllImport(PdfiumNative.LibraryName)] private static extern nint FPDFImageObj_GetRenderedBitmap(nint doc, nint page, nint obj);
    [DllImport(PdfiumNative.LibraryName)] private static extern int FPDFBitmap_GetWidth(nint bmp);
    [DllImport(PdfiumNative.LibraryName)] private static extern int FPDFBitmap_GetHeight(nint bmp);
    [DllImport(PdfiumNative.LibraryName)] private static extern int FPDFBitmap_GetFormat(nint bmp);
    [DllImport(PdfiumNative.LibraryName)] private static extern int FPDFBitmap_GetStride(nint bmp);
    [DllImport(PdfiumNative.LibraryName)] private static extern nint FPDFBitmap_GetBuffer(nint bmp);
}
