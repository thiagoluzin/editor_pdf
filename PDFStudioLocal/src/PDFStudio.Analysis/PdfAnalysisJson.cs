using System.Text;
using System.Text.Json;
using PDFStudio.DocumentModel;

namespace PDFStudio.Analysis;

/// <summary>
/// Serializa o <see cref="PdfDocumentModel"/> em JSON.
/// </summary>
/// <remarks>
/// <para>
/// Serve para tres coisas: evidencia visual das sessoes (o JSON ao lado dos
/// PNGs de sobreposicao), depuracao do analyzer e os testes de golden. Por isso
/// a saida e <b>deterministica</b>: propriedades em ordem fixa, numeros em
/// cultura invariante e sem campos que dependem de tempo.
/// </para>
/// <para>
/// A ordem dos campos aqui e um contrato: mudar a ordem muda os arquivos de
/// evidencia versionados.
/// </para>
/// </remarks>
public static class PdfAnalysisJson
{
    private static readonly JsonWriterOptions Options = new() { Indented = true };

    /// <summary>Escreve o modelo completo em JSON.</summary>
    public static string Write(PdfDocumentModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, Options))
        {
            writer.WriteStartObject();
            writer.WriteString("file", Path.GetFileName(model.FilePath));
            writer.WriteNumber("pages", model.PageCount);
            writer.WriteNumber("pdfVersion", model.PdfVersion);
            writer.WriteBoolean("encrypted", model.IsEncrypted);
            WriteDiagnostics(writer, "diagnostics", model.Diagnostics);

            writer.WriteStartArray("pageModels");
            foreach (var page in model.Pages)
            {
                WritePage(writer, page);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WritePage(Utf8JsonWriter writer, PageModel page)
    {
        writer.WriteStartObject();
        writer.WriteNumber("index", page.PageIndex);
        writer.WriteNumber("widthPt", page.WidthPt);
        writer.WriteNumber("heightPt", page.HeightPt);
        writer.WriteNumber("rotation", page.Rotation);
        WriteBounds(writer, "mediaBox", page.MediaBox);

        writer.WriteStartObject("resources");
        writer.WriteBoolean("inherited", page.Resources.InheritedFromParent);
        writer.WriteNumber("inheritanceDepth", page.Resources.InheritanceDepth);

        writer.WriteStartArray("fonts");
        foreach (var font in page.Resources.Fonts.Values.OrderBy(f => f.ResourceName, StringComparer.Ordinal))
        {
            writer.WriteStartObject();
            writer.WriteString("resourceName", font.ResourceName);
            writer.WriteString("baseFont", font.BaseFont);
            writer.WriteString("subtype", font.Subtype);
            writer.WriteString("encoding", font.Encoding);
            writer.WriteBoolean("toUnicode", font.HasToUnicode);
            writer.WriteBoolean("subset", font.IsSubset);
            writer.WriteBoolean("embedded", font.IsEmbedded);
            writer.WriteString("embeddedFile", font.EmbeddedFileKey);
            writer.WriteBoolean("standard14", font.IsStandard14);
            writer.WriteNumber("weight", font.Weight);
            writer.WriteBoolean("italic", font.IsItalic);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WriteStartArray("xobjects");
        foreach (var xobject in page.Resources.XObjects.Values.OrderBy(x => x.ResourceName, StringComparer.Ordinal))
        {
            writer.WriteStartObject();
            writer.WriteString("resourceName", xobject.ResourceName);
            writer.WriteString("subtype", xobject.Subtype);
            writer.WriteString("reference", xobject.Reference);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();

        writer.WriteStartArray("contentStreams");
        foreach (var id in page.ContentStreamIds)
        {
            writer.WriteStringValue(id);
        }

        writer.WriteEndArray();

        writer.WriteStartArray("texts");
        foreach (var text in page.TextObjects)
        {
            WriteText(writer, text);
        }

        writer.WriteEndArray();

        writer.WriteStartArray("images");
        foreach (var image in page.ImageObjects)
        {
            writer.WriteStartObject();
            writer.WriteString("id", image.Id);
            writer.WriteString("resourceName", image.ResourceName);
            writer.WriteBoolean("inline", image.IsInline);
            WriteBounds(writer, "bounds", image.BoundingBox);
            writer.WriteNumber("widthSamples", image.WidthInSamples);
            writer.WriteNumber("heightSamples", image.HeightInSamples);
            writer.WriteNumber("bitsPerComponent", image.BitsPerComponent);
            writer.WriteBoolean("imageMask", image.IsImageMask);
            writer.WriteString("colorSpace", image.ColorSpace);
            WriteStrings(writer, "filters", image.Filters);
            writer.WriteString("streamId", image.SourceStreamId);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WriteStartArray("paths");
        foreach (var path in page.VectorPaths)
        {
            writer.WriteStartObject();
            writer.WriteString("id", path.Id);
            WriteBounds(writer, "bounds", path.BoundingBox);
            writer.WriteBoolean("filled", path.IsFilled);
            writer.WriteBoolean("stroked", path.IsStroked);
            writer.WriteBoolean("clipping", path.IsClipping);
            writer.WriteString("fill", path.FillColor.ToString());
            writer.WriteString("stroke", path.StrokeColor.ToString());
            writer.WriteNumber("lineWidth", path.LineWidth);
            writer.WriteNumber("segments", path.SegmentCount);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        WriteDiagnostics(writer, "diagnostics", page.Diagnostics);
        writer.WriteEndObject();
    }

    private static void WriteText(Utf8JsonWriter writer, TextObject text)
    {
        writer.WriteStartObject();
        writer.WriteString("id", text.Id);
        writer.WriteString("operator", text.OperatorRange.ToString());
        writer.WriteString("text", text.OriginalText);
        writer.WriteString("currentText", text.CurrentText);
        WriteBounds(writer, "bounds", text.BoundingBox);
        writer.WriteString("matrix", text.TransformMatrix.ToString());
        writer.WriteString("resourceName", text.ResourceName);
        writer.WriteString("baseFont", text.Font?.BaseFont);
        writer.WriteString("subtype", text.Font?.Subtype);
        writer.WriteString("encoding", text.Encoding);
        writer.WriteBoolean("toUnicode", text.Font?.HasToUnicode ?? false);
        writer.WriteNumber("fontSize", text.FontSize);
        writer.WriteNumber("fontWeight", text.FontWeight);
        writer.WriteString("fontStyle", text.FontStyle.ToString());
        writer.WriteString("renderMode", text.TextRenderMode.ToString());
        writer.WriteBoolean("invisible", text.IsInvisible);
        writer.WriteNumber("horizScale", text.HorizScale);
        writer.WriteNumber("rise", text.Rise);
        writer.WriteNumber("letterSpacing", text.LetterSpacing);
        writer.WriteNumber("wordSpacing", text.WordSpacing);
        writer.WriteNumber("lineSpacing", text.LineSpacing);
        writer.WriteString("writingMode", text.WritingMode.ToString());
        writer.WriteString("alignment", text.TextAlignment.ToString());
        writer.WriteString("fill", text.FillColor.ToString());
        writer.WriteString("stroke", text.StrokeColor.ToString());
        writer.WriteString("streamId", text.SourceStreamId);
        writer.WriteNumber("letters", text.LetterCount);
        writer.WriteNumber("confidence", text.Confidence);
        writer.WriteString("confidenceReason", text.ConfidenceReason);
        writer.WriteString("capability", text.EditCapability.ToString());
        writer.WriteEndObject();
    }

    private static void WriteDiagnostics(
        Utf8JsonWriter writer,
        string propertyName,
        IReadOnlyList<AnalysisDiagnostic> diagnostics)
    {
        writer.WriteStartArray(propertyName);
        foreach (var diagnostic in diagnostics)
        {
            writer.WriteStartObject();
            writer.WriteString("severity", diagnostic.Severity.ToString());
            writer.WriteString("code", diagnostic.Code);
            writer.WriteString("message", diagnostic.Message);
            if (diagnostic.PageIndex is { } page)
            {
                writer.WriteNumber("page", page);
            }

            writer.WriteString("context", diagnostic.Context);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteBounds(Utf8JsonWriter writer, string propertyName, ModelBounds bounds)
    {
        writer.WriteStartObject(propertyName);
        writer.WriteNumber("left", bounds.Left);
        writer.WriteNumber("bottom", bounds.Bottom);
        writer.WriteNumber("width", bounds.Width);
        writer.WriteNumber("height", bounds.Height);
        writer.WriteEndObject();
    }

    private static void WriteStrings(Utf8JsonWriter writer, string propertyName, IReadOnlyList<string> values)
    {
        writer.WriteStartArray(propertyName);
        foreach (var value in values)
        {
            writer.WriteStringValue(value);
        }

        writer.WriteEndArray();
    }
}
