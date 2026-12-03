using PDFStudio.Security;
using System.Text;
using PDFStudio.Core.Pdf;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;

namespace PDFStudio.Core.Signatures;

public static partial class PdfDigitalSigner
{
    // Only imports the resources of a single page generated locally by SignatureAppearance.
    // Number them in the destination revision without rewriting any previously signed objects.
    private static void AddSignatureFace(byte[] pagePdf, double width, double height, int rotation,
        int faceNumber, List<(int ObjNum, byte[] BodyBytes)> objects, Func<int> allocate)
    {
        using var document = PdfDocument.Open(pagePdf, PdfReadOptions.Create());
        var page = PdfTokenNavigator.FindPage(document, 0, default) ?? throw new InvalidDataException("Página de aparência ausente.");
        var content = PdfTokenNavigator.GetStream(document, page, "Contents") ?? throw new InvalidDataException("Conteúdo de aparência ausente.");
        if (!PdfStreamDecoder.TryDecode(document, content, out var bytes, out var error)) throw new InvalidDataException(error);
        var copied = new Dictionary<IndirectReference, int>();
        var writer = new TokenWriter();
        IToken Import(IToken token)
        {
            switch (token)
            {
                case IndirectReferenceToken link:
                    if (!copied.TryGetValue(link.Data, out int number))
                    {
                        number = allocate();
                        copied[link.Data] = number;
                        var source = document.Structure.GetObject(link.Data)?.Data ?? throw new InvalidDataException("Recurso de assinatura ausente.");
                        using var output = new MemoryStream();
                        output.Write(Encoding.ASCII.GetBytes($"{number} 0 obj\n"));
                        writer.WriteToken(Import(source), output);
                        output.Write("\nendobj\n"u8);
                        objects.Add((number, output.ToArray()));
                    }
                    return new IndirectReferenceToken(new(number, 0));
                case DictionaryToken dictionary:
                    return new DictionaryToken(dictionary.Data.ToDictionary(k => NameToken.Create(k.Key), k => Import(k.Value)));
                case ArrayToken array:
                    return new ArrayToken(array.Data.Select(Import).ToArray());
                case StreamToken stream:
                    return new StreamToken((DictionaryToken)Import(stream.StreamDictionary), stream.Data.ToArray());
                default:
                    return token;
            }
        }
        var resources = PdfTokenNavigator.GetDictionary(document, page, "Resources") ?? throw new InvalidDataException("Recursos da aparência ausentes.");
        using var encodedResources = new MemoryStream();
        writer.WriteToken(Import(resources), encodedResources);
        var matrix = rotation switch { 90 => " /Matrix [0 1 -1 0 0 0]", 180 => " /Matrix [-1 0 0 -1 0 0]",
            270 => " /Matrix [0 -1 1 0 0 0]", _ => "" };
        var dictionary = $"<< /Type /XObject /Subtype /Form /BBox [0 0 {N(width)} {N(height)}]{matrix} /Resources " +
            Encoding.Latin1.GetString(encodedResources.ToArray()) + $" /Length {bytes.Length} >>";
        objects.Add((faceNumber, BuildStreamObjBytes(faceNumber, dictionary, bytes)));
    }
}
