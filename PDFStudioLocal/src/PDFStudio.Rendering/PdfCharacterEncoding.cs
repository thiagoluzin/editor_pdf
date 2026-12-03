using System.Text;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Pdf;
using PDFStudio.Rendering.Native;

namespace PDFStudio.Rendering;

public static class PdfCharacterEncoding
{
    public static IReadOnlyList<CharacterMappingFinding> Inspect(string path, IReadOnlyList<int>? pages, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var document = (PdfiumDocument)new PdfiumDocumentService().Open(path);
        return Inspect(document, pages, token);
    }

    internal static IReadOnlyList<CharacterMappingFinding> Inspect(PdfiumDocument document, IReadOnlyList<int>? pages, CancellationToken token)
    {
        var findings = new List<CharacterMappingFinding>();
        foreach (int page in pages?.Distinct() ?? Enumerable.Range(1, document.PageCount))
        {
            if (page < 1 || page > document.PageCount) throw new ArgumentOutOfRangeException(nameof(pages));
            document.InspectCharacterMappings(page - 1, findings, token);
        }
        return findings;
    }
}

internal sealed partial class PdfiumDocument
{
    internal void InspectCharacterMappings(int index, List<CharacterMappingFinding> findings, CancellationToken token)
    {
        PdfiumLibrary.Gate.Wait(token);
        nint page = 0, text = 0;
        try
        {
            EnsureNotDisposed();
            page = LoadPage(index);
            text = PdfiumNative.FPDFText_LoadPage(page);
            int count = text == 0 ? -1 : PdfiumNative.FPDFText_CountChars(text);
            if (count < 0) throw new InvalidDataException($"Não foi possível verificar os caracteres da página {index + 1}.");
            var objects = new Dictionary<nint,string>();
            var invalid = new Dictionary<string,(int Count,PdfRect? Bounds)>(StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                int error = PdfiumNative.FPDFText_HasUnicodeMapError(text,i);
                if (error < 0) throw new InvalidDataException($"Falha ao verificar o caractere {i + 1} na página {index + 1}.");
                uint unicode = PdfiumNative.FPDFText_GetUnicode(text,i);
                if (error == 0 && unicode != 0) continue;
                if (PdfiumNative.FPDFText_IsGenerated(text,i) == 1) continue;
                var obj = PdfiumNative.FPDFText_GetTextObject(text,i);
                if (!objects.TryGetValue(obj,out string? font))
                    objects[obj] = font = FontName(text,i);
                var (errors,bounds) = invalid.GetValueOrDefault(font);
                if (bounds == null && PdfiumNative.FPDFText_CountRects(text,i,1) > 0 &&
                    PdfiumNative.FPDFText_GetRect(text,0,out var l,out var t,out var r,out var b) != 0 &&
                    NormalizedTextBounds(page,l,t,r,b) is { IsEmpty: false } first) bounds = first;
                invalid[font] = (errors + 1,bounds);
            }
            foreach (var (font, issue) in invalid)
                findings.Add(new(index + 1,font,issue.Count,issue.Bounds));
        }
        finally
        {
            if (text != 0) PdfiumNative.FPDFText_ClosePage(text);
            if (page != 0) PdfiumNative.FPDF_ClosePage(page);
            PdfiumLibrary.Gate.Release();
        }
    }

    private static string FontName(nint text, int index)
    {
        uint length = PdfiumNative.FPDFText_GetFontInfo(text,index,null,0,0);
        if (length < 2 || length > 65536) return "sem nome";
        byte[] bytes = new byte[length];
        if (PdfiumNative.FPDFText_GetFontInfo(text,index,bytes,length,0) != length) return "sem nome";
        return Encoding.UTF8.GetString(bytes,0,bytes.Length - 1);
    }
}
