using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PDFStudio.Core.Annotations;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Forms;

/// <summary>
/// Leitura de campos AcroForm (<c>/Widget</c>), criação automática (<c>Prepare Form</c>),
/// geração de fluxos de aparência (<c>/AP</c>) e achatamento (<c>Flatten</c>).
/// </summary>
public static partial class AcroFormEngine
{
    [GeneratedRegex(@"(\d+)\s+\d+\s+R", RegexOptions.Compiled)]
    private static partial Regex IndirectRefRegex();

    public static IReadOnlyList<PdfFormField> ReadFields(string pdfPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        var reader = PdfTextObjectReader.FromFile(pdfPath);
        var root = reader.RootObjectNumber();
        var catalog = root > 0 ? reader.DictionaryOf(root) : null;
        if (catalog is null)
        {
            return [];
        }

        var pagesRef = ReadReference(catalog, "Pages");
        if (pagesRef <= 0)
        {
            return [];
        }

        var tree = PdfPageTree.Read(pagesRef, reader);
        var fields = new List<PdfFormField>();
        var seenWidgets = new HashSet<int>();

        for (var pageIdx = 0; pageIdx < tree.PageOrder.Count; pageIdx++)
        {
            var pageObjNum = tree.PageOrder[pageIdx];
            if (!tree.Leaves.TryGetValue(pageObjNum, out var leaf))
            {
                continue;
            }

            foreach (var annotObjNum in ReadAnnotsRefs(leaf.Dictionary, reader))
            {
                if (!seenWidgets.Add(annotObjNum))
                {
                    continue;
                }

                var widgetDict = reader.DictionaryOf(annotObjNum);
                if (widgetDict is null)
                {
                    continue;
                }

                if (!string.Equals(ReadName(widgetDict, "Subtype"), "Widget", StringComparison.Ordinal))
                {
                    continue;
                }

                var parentObj = ReadReference(widgetDict, "Parent");
                var parentDict = parentObj > 0 ? reader.DictionaryOf(parentObj) : null;

                var ft = ReadName(widgetDict, "FT") ?? (parentDict is null ? null : ReadName(parentDict, "FT"));
                var name = ReadPdfString(widgetDict, "T") ?? (parentDict is null ? null : ReadPdfString(parentDict, "T")) ?? $"campo_{annotObjNum}";
                var rect = ReadRect(widgetDict, "Rect") ?? new ModelBounds(72, 700, 140, 20);
                var ff = ReadInt(widgetDict, "Ff") ?? (parentDict is null ? 0 : ReadInt(parentDict, "Ff") ?? 0);
                var isReadOnly = (ff & 1) != 0;

                var kind = ft switch
                {
                    "Btn" when (ff & (1 << 15)) != 0 => PdfFormFieldKind.RadioButton,
                    "Btn" => PdfFormFieldKind.CheckBox,
                    "Ch" => PdfFormFieldKind.ComboBox,
                    "Sig" => PdfFormFieldKind.SignatureField,
                    _ => PdfFormFieldKind.TextField,
                };

                var rawV = ReadValueToken(widgetDict, "V") ?? (parentDict is null ? null : ReadValueToken(parentDict, "V")) ?? string.Empty;
                var asName = ReadName(widgetDict, "AS");
                var isChecked = kind is PdfFormFieldKind.CheckBox or PdfFormFieldKind.RadioButton
                    && (!string.IsNullOrEmpty(rawV) && !string.Equals(rawV, "Off", StringComparison.OrdinalIgnoreCase)
                        || !string.IsNullOrEmpty(asName) && !string.Equals(asName, "Off", StringComparison.OrdinalIgnoreCase));

                fields.Add(new PdfFormField
                {
                    Id = $"w/{annotObjNum}",
                    PageIndex = pageIdx,
                    Name = name,
                    Kind = kind,
                    Bounds = rect,
                    OriginalValue = kind == PdfFormFieldKind.CheckBox ? (isChecked ? "Yes" : "Off") : rawV,
                    OriginalChecked = isChecked,
                    Value = kind == PdfFormFieldKind.CheckBox ? (isChecked ? "Yes" : "Off") : rawV,
                    IsChecked = isChecked,
                    IsReadOnly = isReadOnly,
                    WidgetObjectNumber = annotObjNum,
                    ParentFieldObjectNumber = parentObj > 0 ? parentObj : 0,
                });
            }
        }

        return fields;
    }

    /// <summary>
    /// Analisa caminhos vetoriais e rótulos textuais para criar campos interativos (<c>Prepare Form</c>).
    /// </summary>
    public static IReadOnlyList<PdfFormField> PrepareFormFields(IReadOnlyList<PageModel> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var detected = new List<PdfFormField>();
        var counter = 1;

        foreach (var page in pages)
        {
            var occupied = new List<ModelBounds>(page.FormFields.Select(f => f.Bounds));

            // 1. Caixas e linhas de preenchimento nos caminhos vetoriais
            foreach (var vp in page.VectorPaths)
            {
                if (vp.IsClipping || !vp.IsStroked)
                {
                    continue;
                }

                var b = vp.BoundingBox;
                if (b.Width is >= 8 and <= 22 && b.Height is >= 8 and <= 22 && Math.Abs(b.Width - b.Height) <= 4)
                {
                    if (!OverlapsAny(b, occupied))
                    {
                        var cb = new PdfFormField
                        {
                            Id = $"pf/cb_{page.PageIndex}_{counter}",
                            PageIndex = page.PageIndex,
                            Name = $"checkbox_{counter++}",
                            Kind = PdfFormFieldKind.CheckBox,
                            Bounds = b,
                        };
                        detected.Add(cb);
                        occupied.Add(b);
                    }
                    continue;
                }

                if (b.Width >= 60 && b.Height <= 38)
                {
                    var fieldBounds = b.Height < 14
                        ? new ModelBounds(b.Left, b.Bottom + 2, b.Width, 18)
                        : b;
                    if (!OverlapsAny(fieldBounds, occupied))
                    {
                        var label = FindNearestLeftLabel(page.TextObjects, fieldBounds) ?? $"campo_{counter}";
                        var tf = new PdfFormField
                        {
                            Id = $"pf/tx_{page.PageIndex}_{counter++}",
                            PageIndex = page.PageIndex,
                            Name = SanitizeFieldName(label, counter),
                            Kind = PdfFormFieldKind.TextField,
                            Bounds = fieldBounds,
                        };
                        detected.Add(tf);
                        occupied.Add(fieldBounds);
                    }
                }
            }

            // 2. Rótulos terminando em ":" com espaço em branco à direita ou "____"
            foreach (var txt in page.TextObjects)
            {
                if (txt.IsInvisible || txt.IsDeleted || string.IsNullOrWhiteSpace(txt.CurrentText))
                {
                    continue;
                }

                var trimmed = txt.CurrentText.Trim();
                if (trimmed.Contains("____", StringComparison.Ordinal))
                {
                    var b = new ModelBounds(txt.BoundingBox.Left, txt.BoundingBox.Bottom, Math.Max(80, txt.BoundingBox.Width), Math.Max(16, txt.BoundingBox.Height + 2));
                    if (!OverlapsAny(b, occupied))
                    {
                        detected.Add(new PdfFormField
                        {
                            Id = $"pf/ul_{page.PageIndex}_{counter++}",
                            PageIndex = page.PageIndex,
                            Name = SanitizeFieldName(trimmed.Replace("_", string.Empty), counter),
                            Kind = PdfFormFieldKind.TextField,
                            Bounds = b,
                        });
                        occupied.Add(b);
                    }
                    continue;
                }

                if (trimmed.EndsWith(':') && txt.BoundingBox.Right + 150 < page.WidthPt)
                {
                    var candidate = new ModelBounds(
                        txt.BoundingBox.Right + 6,
                        txt.BoundingBox.Bottom - 2,
                        140,
                        Math.Max(18, txt.BoundingBox.Height + 4));

                    var hitsText = page.TextObjects.Any(other =>
                        !ReferenceEquals(other, txt) && !other.IsDeleted && Intersects(candidate, other.BoundingBox));
                    if (!hitsText && !OverlapsAny(candidate, occupied))
                    {
                        detected.Add(new PdfFormField
                        {
                            Id = $"pf/lbl_{page.PageIndex}_{counter++}",
                            PageIndex = page.PageIndex,
                            Name = SanitizeFieldName(trimmed.TrimEnd(':'), counter),
                            Kind = PdfFormFieldKind.TextField,
                            Bounds = candidate,
                        });
                        occupied.Add(candidate);
                    }
                }
            }
        }

        return detected;
    }

    /// <summary>Constroi o dicionário e stream de aparência (<c>/AP /N</c>) do widget.</summary>
    public static (string Dictionary, byte[] StreamBytes) BuildWidgetAppearanceStream(PdfFormField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        var w = Math.Max(8.0, field.Bounds.Width);
        var h = Math.Max(8.0, field.Bounds.Height);

        var sb = new StringBuilder();
        sb.Append("q\n");
        sb.Append("0.95 0.97 1 rg 0.25 0.45 0.85 RG 1 w\n");
        sb.Append("0 0 ").Append(N(w)).Append(' ').Append(N(h)).Append(" re B\n");

        if (field.Kind is PdfFormFieldKind.CheckBox or PdfFormFieldKind.RadioButton)
        {
            if (field.IsChecked)
            {
                sb.Append("0.08 0.25 0.55 RG 2 w 1 J 1 j\n");
                sb.Append(N(w * 0.22)).Append(' ').Append(N(h * 0.48)).Append(" m ")
                  .Append(N(w * 0.42)).Append(' ').Append(N(h * 0.24)).Append(" l ")
                  .Append(N(w * 0.80)).Append(' ').Append(N(h * 0.76)).Append(" l S\n");
            }
        }
        else if (!string.IsNullOrEmpty(field.Value))
        {
            var fontPt = Math.Clamp(h * 0.62, 7.0, 13.0);
            sb.Append("0.1 0.1 0.12 rg BT /Helv ").Append(N(fontPt)).Append(" Tf\n");
            sb.Append("1 0 0 1 4 ").Append(N((h - fontPt) * 0.45 + 1)).Append(" Tm\n");
            sb.Append('(').Append(PdfAnnotationEngine.EscapePdfString(field.Value)).Append(") Tj ET\n");
        }

        sb.Append("Q\n");
        var bytes = Encoding.Latin1.GetBytes(sb.ToString());
        var dict = string.Create(
            CultureInfo.InvariantCulture,
            $"<< /Type /XObject /Subtype /Form /BBox [0 0 {N(w)} {N(h)}] /Resources << /Font << /Helv << /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >> >> >> /Length {bytes.Length} >>");
        return (dict, bytes);
    }

    /// <summary>Constroi operadores de stream estático para campos achatados (<c>Flatten</c>).</summary>
    public static byte[] BuildFlattenedContentStream(
        IReadOnlyList<PdfFormField> fields,
        string fontResourceName,
        string? displayFrameCm = null)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var sb = new StringBuilder();
        sb.Append("q\n");
        if (!string.IsNullOrWhiteSpace(displayFrameCm))
        {
            sb.Append(displayFrameCm).Append('\n');
        }

        foreach (var field in fields)
        {
            var b = field.Bounds;
            sb.Append("q\n");
            if (field.Kind is PdfFormFieldKind.CheckBox or PdfFormFieldKind.RadioButton)
            {
                sb.Append("0.2 0.2 0.2 RG 1 w ").Append(N(b.Left)).Append(' ').Append(N(b.Bottom)).Append(' ')
                  .Append(N(b.Width)).Append(' ').Append(N(b.Height)).Append(" re S\n");
                if (field.IsChecked)
                {
                    sb.Append("0.08 0.25 0.55 RG 2 w 1 J 1 j\n");
                    sb.Append(N(b.Left + b.Width * 0.22)).Append(' ').Append(N(b.Bottom + b.Height * 0.48)).Append(" m ")
                      .Append(N(b.Left + b.Width * 0.42)).Append(' ').Append(N(b.Bottom + b.Height * 0.24)).Append(" l ")
                      .Append(N(b.Left + b.Width * 0.80)).Append(' ').Append(N(b.Bottom + b.Height * 0.76)).Append(" l S\n");
                }
            }
            else if (!string.IsNullOrEmpty(field.Value))
            {
                var fontPt = Math.Clamp(b.Height * 0.62, 7.0, 13.0);
                sb.Append("0.08 0.08 0.1 rg BT /").Append(fontResourceName).Append(' ').Append(N(fontPt)).Append(" Tf\n");
                sb.Append("1 0 0 1 ").Append(N(b.Left + 3)).Append(' ')
                  .Append(N(b.Bottom + (b.Height - fontPt) * 0.45 + 1)).Append(" Tm\n");
                sb.Append('(').Append(PdfAnnotationEngine.EscapePdfString(field.Value)).Append(") Tj ET\n");
            }
            sb.Append("Q\n");
        }

        sb.Append("Q\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    public static string BuildNewWidgetDictionary(PdfFormField field, int pageObjNum, int appearanceObjNum)
    {
        var b = field.Bounds;
        var ft = field.Kind switch
        {
            PdfFormFieldKind.CheckBox or PdfFormFieldKind.RadioButton => "/Btn",
            PdfFormFieldKind.ComboBox => "/Ch",
            PdfFormFieldKind.SignatureField => "/Sig",
            _ => "/Tx",
        };

        var sb = new StringBuilder();
        sb.Append("<< /Type /Annot /Subtype /Widget /FT ").Append(ft);
        sb.Append(" /T (").Append(PdfAnnotationEngine.EscapePdfString(field.Name)).Append(')');
        sb.Append(" /Rect [").Append(N(b.Left)).Append(' ').Append(N(b.Bottom)).Append(' ')
          .Append(N(b.Right)).Append(' ').Append(N(b.Top)).Append(']');
        if (pageObjNum > 0)
        {
            sb.Append(" /P ").Append(pageObjNum).Append(" 0 R");
        }

        if (field.Kind == PdfFormFieldKind.CheckBox)
        {
            var state = field.IsChecked ? "/Yes" : "/Off";
            sb.Append(" /V ").Append(state).Append(" /AS ").Append(state);
        }
        else if (!string.IsNullOrEmpty(field.Value))
        {
            sb.Append(" /V (").Append(PdfAnnotationEngine.EscapePdfString(field.Value)).Append(')');
        }

        sb.Append(" /DA (/Helv 11 Tf 0 g) /F 4");
        sb.Append(" /AP << /N ").Append(appearanceObjNum).Append(" 0 R >> >>");
        return sb.ToString();
    }

    private static IEnumerable<int> ReadAnnotsRefs(string pageDict, PdfTextObjectReader reader)
    {
        var at = PdfDictionaryText.FindTopLevelKey(pageDict, "Annots");
        if (at < 0)
        {
            yield break;
        }

        var valStart = PdfDictionaryText.SkipWhitespace(pageDict, at);
        string arrayText;
        if (valStart < pageDict.Length && pageDict[valStart] == '[')
        {
            var valEnd = PdfDictionaryText.SkipValue(pageDict, valStart);
            arrayText = pageDict[valStart..valEnd];
        }
        else
        {
            var reference = PdfDictionaryText.ReadReference(pageDict, valStart);
            if (reference.objNum <= 0)
            {
                yield break;
            }
            arrayText = reader.ObjectBodyOf(reference.objNum) ?? string.Empty;
        }

        foreach (Match m in IndirectRefRegex().Matches(arrayText))
        {
            if (int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var objNum))
            {
                yield return objNum;
            }
        }
    }

    private static int ReadReference(string dict, string key)
    {
        var at = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (at < 0) return -1;
        var valStart = PdfDictionaryText.SkipWhitespace(dict, at);
        return PdfDictionaryText.ReadReference(dict, valStart).objNum;
    }

    private static string? ReadName(string dict, string key)
    {
        var at = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (at < 0) return null;
        var valStart = PdfDictionaryText.SkipWhitespace(dict, at);
        if (valStart >= dict.Length || dict[valStart] != '/') return null;
        var valEnd = PdfDictionaryText.SkipValue(dict, valStart);
        return dict[(valStart + 1)..valEnd].Trim();
    }

    private static string? ReadPdfString(string dict, string key)
    {
        var at = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (at < 0) return null;
        var valStart = PdfDictionaryText.SkipWhitespace(dict, at);
        if (valStart >= dict.Length || dict[valStart] != '(') return null;
        var valEnd = PdfDictionaryText.SkipValue(dict, valStart);
        if (valEnd - valStart < 2) return string.Empty;
        return UnescapePdfString(dict[(valStart + 1)..(valEnd - 1)]);
    }

    private static string? ReadValueToken(string dict, string key)
    {
        var at = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (at < 0) return null;
        var valStart = PdfDictionaryText.SkipWhitespace(dict, at);
        if (valStart >= dict.Length) return null;
        var valEnd = PdfDictionaryText.SkipValue(dict, valStart);
        var raw = dict[valStart..valEnd].Trim();
        if (raw.StartsWith('(') && raw.EndsWith(')') && raw.Length >= 2)
        {
            return UnescapePdfString(raw[1..^1]);
        }
        return raw.StartsWith('/') ? raw[1..] : raw;
    }

    private static int? ReadInt(string dict, string key)
    {
        var at = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (at < 0) return null;
        var valStart = PdfDictionaryText.SkipWhitespace(dict, at);
        var valEnd = PdfDictionaryText.SkipValue(dict, valStart);
        return int.TryParse(dict.AsSpan(valStart, valEnd - valStart).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n
            : null;
    }

    private static ModelBounds? ReadRect(string dict, string key)
    {
        var at = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (at < 0) return null;
        var valStart = PdfDictionaryText.SkipWhitespace(dict, at);
        var valEnd = PdfDictionaryText.SkipValue(dict, valStart);
        var raw = dict[valStart..valEnd].Trim();
        if (!raw.StartsWith('[') || !raw.EndsWith(']')) return null;

        var parts = raw[1..^1].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4) return null;

        if (double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x1)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y1)
            && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var x2)
            && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var y2))
        {
            var left = Math.Min(x1, x2);
            var bottom = Math.Min(y1, y2);
            return new ModelBounds(left, bottom, Math.Max(4, Math.Abs(x2 - x1)), Math.Max(4, Math.Abs(y2 - y1)));
        }

        return null;
    }

    private static string UnescapePdfString(string raw) => raw
        .Replace("\\(", "(", StringComparison.Ordinal)
        .Replace("\\)", ")", StringComparison.Ordinal)
        .Replace("\\\\", "\\", StringComparison.Ordinal);

    private static string? FindNearestLeftLabel(IReadOnlyList<TextObject> texts, ModelBounds box)
    {
        TextObject? best = null;
        var bestDist = double.MaxValue;
        foreach (var t in texts)
        {
            if (t.IsDeleted || string.IsNullOrWhiteSpace(t.CurrentText)) continue;
            if (t.BoundingBox.Right <= box.Left + 8 && Math.Abs(t.BoundingBox.Bottom - box.Bottom) < 20)
            {
                var d = box.Left - t.BoundingBox.Right;
                if (d >= -10 && d < 180 && d < bestDist)
                {
                    bestDist = d;
                    best = t;
                }
            }
        }
        return best?.CurrentText.Trim().TrimEnd(':');
    }

    private static string SanitizeFieldName(string raw, int fallbackIndex)
    {
        var clean = new string(raw.Trim().Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray()).Trim('_');
        return string.IsNullOrWhiteSpace(clean) ? $"campo_{fallbackIndex}" : clean;
    }

    private static bool OverlapsAny(ModelBounds candidate, List<ModelBounds> existing)
    {
        foreach (var b in existing)
        {
            if (Intersects(candidate, b))
            {
                return true;
            }
        }
        return false;
    }

    private static bool Intersects(ModelBounds a, ModelBounds b) =>
        a.Left < b.Right && a.Right > b.Left && a.Bottom < b.Top && a.Top > b.Bottom;

    private static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}

/// <summary>Motor rápido Fill &amp; Sign para assinatura visual, ✓ e ✕ em qualquer página PDF.</summary>
public static class FillAndSignEngine
{
    public static PdfAnnotationItem CreateSignatureMark(int pageIndex, double xPt, double yPt, string signerName, ModelColor? inkColor = null)
    {
        var label = string.IsNullOrWhiteSpace(signerName) ? "ASSINATURA" : signerName.Trim();
        return PdfAnnotationEngine.CreateStamp(
            pageIndex,
            new ModelBounds(xPt, yPt, Math.Max(140, label.Length * 9.5 + 24), 34),
            label,
            inkColor ?? ModelColor.FromRgb(0.08, 0.24, 0.62));
    }

    public static PdfAnnotationItem CreateCheckMark(int pageIndex, double xPt, double yPt, ModelColor? inkColor = null)
    {
        var pts = new ModelPoint[]
        {
            new(xPt + 2, yPt + 8),
            new(xPt + 7, yPt + 3),
            new(xPt + 15, yPt + 14),
        };
        return PdfAnnotationEngine.CreateInk(pageIndex, pts, inkColor ?? ModelColor.FromRgb(0.07, 0.45, 0.16));
    }

    public static PdfAnnotationItem CreateCrossMark(int pageIndex, double xPt, double yPt, ModelColor? inkColor = null)
    {
        // Um traço contínuo desenhando um 'X' limpo sem necessidade de fontes especiais
        var pts = new ModelPoint[]
        {
            new(xPt + 2, yPt + 14),
            new(xPt + 14, yPt + 2),
            new(xPt + 8, yPt + 8),
            new(xPt + 14, yPt + 14),
            new(xPt + 2, yPt + 2),
        };
        return PdfAnnotationEngine.CreateInk(pageIndex, pts, inkColor ?? ModelColor.FromRgb(0.80, 0.12, 0.12));
    }
}
