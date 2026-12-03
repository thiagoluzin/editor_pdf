using PDFStudio.Security;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using PDFStudio.Core.Outlines;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace PDFStudio.Analysis;

public sealed partial record AccessibleReadingPage
{
    public static void ExportXml(string path, string destination, bool includeImages, CancellationToken token,bool contentOrder = false)
    {
        if (!string.Equals(Path.GetExtension(destination), ".xml", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFullPath(path), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um arquivo XML com a extensão .xml.");
        string temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!, $".xml-{Guid.NewGuid():N}.tmp");
        try
        {
            token.ThrowIfCancellationRequested();
            using (var input = File.OpenRead(path))
            using (var pdf = PdfDocument.Open(input, PdfReadOptions.Create()))
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = XmlWriter.Create(file, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true }))
            {
                writer.WriteStartDocument();
                writer.WriteStartElement("document");
                if (!string.IsNullOrWhiteSpace(pdf.Information.Title)) writer.WriteAttributeString("title", CleanXml(pdf.Information.Title));
                var marks = new XElement("bookmarks");
                var levels = new List<XElement> { marks };
                foreach (var mark in PdfOutlineEngine.ReadBookmarks(path))
                {
                    token.ThrowIfCancellationRequested();
                    int level = Math.Clamp(mark.Level, 1, levels.Count);
                    levels.RemoveRange(level, levels.Count - level);
                    var next = new XElement("bookmark", new XAttribute("title", CleanXml(mark.Title)));
                    if (mark.HasPageDestination) next.SetAttributeValue("page", mark.OneBasedPage);
                    levels[^1].Add(next);
                    levels.Add(next);
                }
                if (marks.HasElements) marks.WriteTo(writer);
                for (int n = 1; n <= pdf.NumberOfPages; n++)
                {
                    var content = new XElement("content");
                    var reading = Read(pdf,n,token,content,contentOrder);
                    writer.WriteStartElement("page");
                    writer.WriteAttributeString("number", XmlConvert.ToString(n));
                    writer.WriteAttributeString("order", reading.Order);
                    content.WriteTo(writer);
                    if (includeImages)
                        foreach (var image in pdf.GetPage(n).GetImages())
                        {
                            token.ThrowIfCancellationRequested();
                            WriteImage(writer, image, n);
                        }
                    writer.WriteEndElement();
                }
                writer.WriteEndDocument();
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, true);
        }
        finally { File.Delete(temporary); }
    }

    private static void WriteImage(XmlWriter writer, IPdfImage image, int page)
    {
        string format;
        byte[] bytes;
        if (image.RawMemory.Span.StartsWith(new byte[] { 0xff, 0xd8, 0xff }))
        { format = "image/jpeg"; bytes = image.RawMemory.ToArray(); }
        else if (image.RawMemory.Span.StartsWith(new byte[] { 0, 0, 0, 12, 106, 80, 32, 32, 13, 10, 135, 10 }))
        { format = "image/jp2"; bytes = image.RawMemory.ToArray(); }
        else if (image.TryGetPng(out var png) && png.Length > 0) { format = "image/png"; bytes = png; }
        else throw new InvalidDataException($"Não foi possível exportar uma imagem da página {page}. Escolha XML sem imagens para exportar o texto.");
        writer.WriteStartElement("image");
        writer.WriteAttributeString("type", format);
        writer.WriteAttributeString("width", XmlConvert.ToString(image.WidthInSamples));
        writer.WriteAttributeString("height", XmlConvert.ToString(image.HeightInSamples));
        writer.WriteBase64(bytes, 0, bytes.Length);
        writer.WriteEndElement();
    }

    private static string CleanXml(string text)
    {
        if (text.All(XmlConvert.IsXmlChar)) return text;
        var cleaned = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
            cleaned.Append(rune.Value > char.MaxValue || XmlConvert.IsXmlChar((char)rune.Value) ? rune.ToString() : "�");
        return cleaned.ToString();
    }
}
