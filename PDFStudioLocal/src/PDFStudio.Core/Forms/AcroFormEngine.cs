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
        using var reader = PdfTextObjectReader.OpenForNavigation(pdfPath);
        return ReadFields(reader);
    }

    public static IReadOnlyList<PdfFormField> ReadFields(PdfTextObjectReader reader)
    {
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
        var destinations = new PdfOutlineReader.DestinationResolver(reader);
        var pageIndices = PdfOutlineReader.BuildPageIndex(tree);
        var formDict = reader.DictionaryEntry(catalog, "AcroForm") ?? "<<>>";
        var defaultResources = reader.DictionaryEntry(formDict, "DR");
        var defaultFonts = defaultResources is null ? null : reader.DictionaryEntry(defaultResources, "Font");
        var defaultAppearance = ReadPdfString(formDict, "DA");
        var fields = new List<PdfFormField>();
        var signedLocks = new Dictionary<int, IReadOnlyList<SignatureFieldLock>>();
        Dictionary<int, int>? structureOrder = null;
        var preferences = reader.DictionaryEntry(catalog, "ViewerPreferences");
        var rightToLeft = preferences is not null && ReadName(preferences, "Direction") == "R2L";
        var seenWidgets = new HashSet<int>();

        for (var pageIdx = 0; pageIdx < tree.PageOrder.Count; pageIdx++)
        {
            var pageObjNum = tree.PageOrder[pageIdx];
            if (!tree.Leaves.TryGetValue(pageObjNum, out var leaf))
            {
                continue;
            }

            var tabOrder = ResolveToken(RawEntry(leaf.Dictionary, "Tabs"), reader)?.TrimStart('/');
            if (tabOrder == "S") structureOrder ??= ReadWidgetStructureOrder(catalog, reader);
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

                var chain = new List<(int Number, string Dict)> { (annotObjNum, widgetDict) };
                var seenParents = new HashSet<int> { annotObjNum };
                var next = ReadReference(widgetDict, "Parent");
                while (next > 0 && seenParents.Add(next) && chain.Count < 128 && reader.DictionaryOf(next) is { } ancestor)
                {
                    chain.Add((next, ancestor));
                    next = ReadReference(ancestor, "Parent");
                }
                var ft = chain.Select(item => ReadName(item.Dict, "FT")).FirstOrDefault(value => value is not null);
                var names = chain.AsEnumerable().Reverse().Select(item => ReadPdfString(item.Dict, "T")).OfType<string>();
                var name = string.Join(".", names);
                var owner = chain.FirstOrDefault(item => ReadPdfString(item.Dict, "T") is not null).Number;
                if (owner == 0) owner = chain.FirstOrDefault(item => ReadName(item.Dict, "FT") is not null).Number;
                var rect = ReadRect(widgetDict, "Rect") ?? new ModelBounds(72, 700, 140, 20);
                var ff = chain.Select(item => ReadInt(item.Dict, "Ff")).FirstOrDefault(value => value.HasValue) ?? 0;
                var isReadOnly = (ff & 1) != 0;

                var kind = ft switch
                {
                    "Btn" when (ff & (1 << 16)) != 0 => PdfFormFieldKind.PushButton,
                    "Btn" when (ff & (1 << 15)) != 0 => PdfFormFieldKind.RadioButton,
                    "Btn" => PdfFormFieldKind.CheckBox,
                    "Ch" => PdfFormFieldKind.ComboBox,
                    "Sig" => PdfFormFieldKind.SignatureField,
                    "Tx" => PdfFormFieldKind.TextField,
                    _ => PdfFormFieldKind.Unknown,
                };

                var rawV = chain.Select(item => ReadValueToken(item.Dict, "V")).FirstOrDefault(value => value is not null) ?? string.Empty;
                var password = kind == PdfFormFieldKind.TextField && (ff & (1 << 13)) != 0;
                if (password) rawV = string.Empty;
                var appearance = chain.Select(item => ReadPdfString(item.Dict, "DA")).FirstOrDefault(v => v is not null) ?? defaultAppearance;
                var (font, sourceFont, size, color) = ReadTextStyle(appearance, defaultFonts, reader);
                var mk = reader.DictionaryEntry(widgetDict, "MK") ?? "<<>>";
                var action = PdfFormActionKind.None;
                int destination = -1;
                IReadOnlyList<string>? resetNames = null;
                IReadOnlyList<string> visibilityTargets = [];
                var excludeReset = false;
                if (kind == PdfFormFieldKind.PushButton)
                {
                    var up = reader.DictionaryEntry(widgetDict, "AA") is { } events ? reader.DictionaryEntry(events, "U") : null;
                    var buttonAction = up ?? reader.DictionaryEntry(widgetDict, "A");
                    if (buttonAction is not null && ReadName(buttonAction, "S") == "ResetForm")
                    {
                        action = PdfFormActionKind.ResetForm;
                        var selected = RawEntry(buttonAction, "Fields");
                        if (selected is not null)
                            resetNames = ArrayItems(ResolveToken(selected, reader)).Select(t => ResetFieldName(t, reader)).OfType<string>().ToArray();
                        excludeReset = (ReadInt(buttonAction, "Flags").GetValueOrDefault() & 1) != 0;
                    }
                    else if (buttonAction is not null && ReadName(buttonAction, "S") == "Hide")
                    {
                        action = ResolveToken(RawEntry(buttonAction, "H"), reader) == "false"
                            ? PdfFormActionKind.ShowFields : PdfFormActionKind.HideFields;
                        visibilityTargets = ReadVisibilityTargets(RawEntry(buttonAction, "T"), reader);
                    }
                    else if (buttonAction is not null && ReadName(buttonAction, "S") == "Named")
                    {
                        action = ReadName(buttonAction, "N") switch
                        {
                            "FirstPage" => PdfFormActionKind.FirstPage,
                            "PrevPage" => PdfFormActionKind.PreviousPage,
                            "NextPage" => PdfFormActionKind.NextPage,
                            "LastPage" => PdfFormActionKind.LastPage,
                            _ => PdfFormActionKind.None
                        };
                    }
                    else if (buttonAction is not null && ReadName(buttonAction, "S") == "GoTo" &&
                        destinations.Resolve($"<< /A {buttonAction} >>", out _) is { } target &&
                        pageIndices.TryGetValue(target, out var page))
                    {
                        action = PdfFormActionKind.GoToPage;
                        destination = page;
                    }
                }
                var border = reader.DictionaryEntry(widgetDict, "BS");
                var asName = ReadName(widgetDict, "AS");
                var isToggle = kind is PdfFormFieldKind.CheckBox or PdfFormFieldKind.RadioButton;
                var states = isToggle && reader.DictionaryEntry(widgetDict, "AP") is { } ap
                    && reader.DictionaryEntry(ap, "N") is { } normal ? AppearanceStateNames(normal) : [];
                var onState = states.FirstOrDefault(n => n != "Off") ??
                    (asName is { Length: > 0 } and not "Off" ? asName : "Yes");
                var isChecked = isToggle && (asName ?? rawV) == onState;
                var fieldValue = isToggle && rawV.Length == 0 ? (isChecked ? onState : "Off") : rawV;
                IReadOnlyList<PdfChoiceOption> choices = [];
                IReadOnlyList<int> selectedIndices = [];
                var choice = kind == PdfFormFieldKind.ComboBox;
                var dropDown = choice && (ff & (1 << 17)) != 0;
                string? Inherited(string key) => chain.Select(item => RawEntry(item.Dict, key)).FirstOrDefault(token => token is not null);
                bool signature = kind == PdfFormFieldKind.SignatureField;
                string? lockToken = signature ? Inherited("Lock") : null;
                var lockRule = ParseFieldLock(lockToken, reader);
                bool signed = signature && Inherited("V") is not (null or "null");
                if (signed && !signedLocks.ContainsKey(owner))
                    signedLocks[owner] = ReadSignedFieldLocks(Inherited("V")!, lockRule, reader);
                if (choice)
                {
                    choices = ReadChoices(Inherited("Opt"), reader);
                    var token = ResolveToken(Inherited("V"), reader);
                    var values = token?.StartsWith('[') == true
                        ? ArrayItems(token).Select(t => TextValue(t, reader)).ToArray()
                        : token is not null ? [TextValue(token, reader)] : Array.Empty<string>();
                    var indices = ArrayItems(ResolveToken(Inherited("I"), reader))
                        .Select(t => int.TryParse(t, out var i) ? i : -1).Where(i => i >= 0 && i < choices.Count).Distinct().Order().ToArray();
                    selectedIndices = indices.Length > 0 ? indices :
                        values.Select(v => Enumerable.Range(0, choices.Count).FirstOrDefault(i => choices[i].ExportValue == v, -1))
                            .Where(i => i >= 0).Distinct().Order().ToArray();
                    fieldValue = selectedIndices.Count > 0 ? string.Join(", ", selectedIndices.Select(i => choices[i].ExportValue)) :
                        string.Join(", ", values);
                }

                string? richValue = null;
                string richStyle = "";
                if (!password && kind == PdfFormFieldKind.TextField && (ff & (1 << 25)) != 0)
                {
                    richStyle = TextValue(Inherited("DS") ?? "", reader);
                    if (Inherited("RV") is { } token)
                    {
                        var (number, gen) = PdfDictionaryText.ReadReference(token, 0);
                        richValue = number > 0 ? reader.ReadShortTextStream(number, gen, 4_000_000, xml: true) : null;
                        richValue ??= TextValue(token, reader);
                        if (Inherited("V") is null)
                            fieldValue = string.Concat(RichFieldText.Read(richValue).Select(run => run.Text));
                    }
                }
                var (choiceCopy, otherAction) = choice ? ReadSelectionAction(chain, owner, reader) : default;
                var paper = reader.DictionaryEntry(widgetDict, "PMD");
                BarcodeSymbology? barcode = paper != null && Enum.TryParse<BarcodeSymbology>(ReadName(paper, "Symbology"), out var sym) &&
                    Enum.IsDefined(sym) ? sym : null;
                var (barcodeSources, editableBarcode) = barcode.HasValue && kind == PdfFormFieldKind.TextField
                    ? ReadBarcodeCalculation(chain, reader) : (Array.Empty<string>(), false);
                fields.Add(new PdfFormField
                {
                    Id = $"w/{annotObjNum}",
                    PageIndex = pageIdx,
                    Name = name.Length == 0 ? $"campo_{annotObjNum}" : name,
                    HasGeneratedName = name.Length == 0,
                    AlternateName = chain.Select(item => ReadPdfString(item.Dict, "TU")).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)),
                    IsRequired = (ff & 2) != 0,
                    Kind = kind,
                    Barcode = barcode,
                    BarcodePrint = barcode is { } type && RawEntry(widgetDict, "PSBarcodeSources") == null ? ReadBarcodePrint(paper!, type) : null,
                    BarcodeSources = barcodeSources,
                    Bounds = rect,
                    PageTabOrder = tabOrder,
                    StructureOrder = structureOrder?.TryGetValue(annotObjNum, out var order) == true ? order : null,
                    RightToLeftOrder = rightToLeft,
                    ButtonAction = action,
                    VisibilityTargets = visibilityTargets,
                    DefaultValues = password ? [] : ReadDefaultValues(chain.Select(v => RawEntry(v.Dict, "DV")).FirstOrDefault(v => v is not null), reader),
                    ResetFieldNames = resetNames,
                    ExcludeResetFields = excludeReset,
                    DestinationPageIndex = destination,
                    ButtonCaption = kind == PdfFormFieldKind.PushButton ? ReadPdfString(mk, "CA") : null,
                    OriginalValue = fieldValue,
                    OriginalRichValue = richValue, RichValue = richValue, DefaultRichStyle = richStyle,
                    IsSigned = signed, UnsupportedSignatureLock = lockToken is not null && (lockRule is null ||
                        ResolveToken(lockToken, reader) is { } lockDictionary && RawEntry(lockDictionary, "P") is not null),
                    OriginalSignatureLock = lockRule, SignatureLock = lockRule,
                    AppliedSignatureLocks = signed ? signedLocks[owner] : [],
                    OriginalChecked = isChecked,
                    Value = fieldValue,
                    Choices = choices,
                    ChoiceCopy = choiceCopy, OriginalChoiceCopy = choiceCopy, HasOtherSelectionAction = otherAction,
                    ChoiceIndices = selectedIndices,
                    OriginalChoiceIndices = selectedIndices,
                    IsDropDown = dropDown,
                    IsEditableChoice = dropDown && (ff & (1 << 18)) != 0,
                    AllowsMultiple = choice && !dropDown && (ff & (1 << 21)) != 0,
                    TopChoiceIndex = choice ? chain.Select(item => ReadInt(item.Dict, "TI")).FirstOrDefault(i => i.HasValue) ?? 0 : 0,
                    OnState = onState,
                    HasStateAppearances = states.Contains("Off") && states.Contains(onState),
                    RadiosInUnison = kind == PdfFormFieldKind.RadioButton && (ff & (1 << 25)) != 0,
                    OriginalFieldFlags = ff,
                    NoToggleToOff = kind == PdfFormFieldKind.RadioButton && (ff & (1 << 14)) != 0,
                    IsChecked = isChecked,
                    IsReadOnly = isReadOnly || paper != null && !editableBarcode,
                    IsPassword = password,
                    DatePattern = kind == PdfFormFieldKind.TextField && !password ? ReadDatePattern(chain, reader) : null,
                    IsMultiline = kind == PdfFormFieldKind.TextField && (ff & (1 << 12)) != 0,
                    IsComb = kind == PdfFormFieldKind.TextField && (ff & (1 << 24)) != 0,
                    MaxLength = Math.Max(0, chain.Select(item => ReadInt(item.Dict, "MaxLen")).FirstOrDefault(i => i.HasValue) ?? 0),
                    TextAlignment = Math.Clamp(chain.Select(item => ReadInt(item.Dict, "Q")).FirstOrDefault(i => i.HasValue) ?? 0, 0, 2),
                    TextSize = size,
                    TextFont = font,
                    SourceFont = sourceFont,
                    TextColor = color,
                    BackgroundColor = ReadAppearanceColor(RawEntry(mk, "BG")),
                    BorderColor = ReadAppearanceColor(RawEntry(mk, "BC")),
                    AppearanceRotation = ((ReadInt(mk, "R") ?? 0) % 360 + 360) % 360,
                    BorderWidth = border is not null && double.TryParse(RawEntry(border, "W"), CultureInfo.InvariantCulture, out var lineWidth) ?
                        Math.Max(0, lineWidth) : 1,
                    IsVisibleOnPage = ((ReadInt(widgetDict, "F") ?? 0) & (1 | 2 | 32)) == 0,
                    WidgetObjectNumber = annotObjNum,
                    ParentFieldObjectNumber = owner == annotObjNum ? 0 : owner,
                });
            }
        }

        foreach (var rule in signedLocks.Values.SelectMany(rules => rules))
            foreach (var field in fields.Where(f => rule.Locks(f.Name)))
            {
                field.IsReadOnly = true;
                field.IsSignatureLocked = true;
            }
        if (fields.Any(f => f.BarcodeSources.Count > 0))
        {
            var inputs = BarcodeInputs(fields);
            foreach (var field in fields.Where(f => f.BarcodeSources.Count > 0)) field.BindBarcodeInputs(inputs);
        }
        return fields;
    }

    private static List<string> AppearanceStateNames(string dictionary)
    {
        var result = new List<string>();
        // A single appearance stream has its own dictionary, not a list of states.
        if (PdfDictionaryText.FindTopLevelKey(dictionary, "Length") >= 0) return result;
        for (int at = PdfDictionaryText.SkipWhitespace(dictionary, 2); at < dictionary.Length && dictionary[at] == '/';)
        {
            var end = PdfDictionaryText.SkipValue(dictionary, at);
            result.Add(dictionary[(at + 1)..end]);
            at = PdfDictionaryText.SkipWhitespace(dictionary, PdfDictionaryText.SkipValue(dictionary, end));
        }
        return result;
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
            var toPage = page.DisplayToPage;
            toPage.TryInvert(out var toDisplay);
            var occupied = page.FormFields.Select(f => toDisplay.TransformBounds(f.Bounds)).ToList();
            var firstNew = detected.Count;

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
            for (var i = firstNew; i < detected.Count; i++)
            {
                detected[i].Bounds = toPage.TransformBounds(detected[i].Bounds);
                detected[i].AppearanceRotation = page.Rotation;
            }
        }

        return detected;
    }

    /// <summary>Constroi o dicionário e stream de aparência (<c>/AP /N</c>) do widget.</summary>
    public static (string Dictionary, byte[] StreamBytes) BuildWidgetAppearanceStream(PdfFormField field, bool? checkedState = null,
        int? embeddedFont = null, string? embeddedFamily = null)
        => BuildWidgetAppearanceStream(field, checkedState, embeddedFont, embeddedFamily, null);

    internal static (string Dictionary, byte[] StreamBytes) BuildWidgetAppearanceStream(PdfFormField field, bool? checkedState,
        int? embeddedFont, string? embeddedFamily, FormSourceFont? original, bool defaultDecoration = true, double opacity = 1,
        RichFormAppearance? rich = null)
    {
        ArgumentNullException.ThrowIfNull(field);
        var w = Math.Max(8.0, field.Bounds.Width);
        var h = Math.Max(8.0, field.Bounds.Height);
        var nativeBox = new ModelBounds(0, 0, w, h);
        var matrix = ModelMatrix.DisplayToPage(nativeBox, field.AppearanceRotation);
        if (field.AppearanceRotation is 90 or 270) (w, h) = (h, w);
        var transform = matrix.IsIdentity ? "" :
            $" /Matrix [{N(matrix.A)} {N(matrix.B)} {N(matrix.C)} {N(matrix.D)} {N(matrix.E)} {N(matrix.F)}]";

        var sb = new StringBuilder();
        sb.Append("q\n");
        string transparency = "";
        if (opacity < 1)
        {
            var alpha = N(Math.Clamp(opacity,0,1));
            transparency = $" /ExtGState << /Opacity << /Type /ExtGState /CA {alpha} /ca {alpha} >> >>";
            sb.Append("/Opacity gs\n");
        }
        var fill = field.BackgroundColor ?? (field.IsNew && defaultDecoration ? ModelColor.FromRgb(0.95, 0.97, 1) : null);
        var border = field.BorderColor ?? (field.IsNew && defaultDecoration ? ModelColor.FromRgb(0.25, 0.45, 0.85) : null);
        if (fill is { } bg) sb.Append($"{Rgb(bg)} rg 0 0 {N(w)} {N(h)} re f\n");
        if (border is { } outline && field.BorderWidth > 0)
            sb.Append($"{Rgb(outline)} RG {N(field.BorderWidth)} w 0 0 {N(w)} {N(h)} re S\n");

        if (field.Barcode is { } barcode)
            PaperBarcode.Draw(sb, barcode, field.Value, w, h, field.BarcodePrint);
        else if (field.Kind is PdfFormFieldKind.CheckBox or PdfFormFieldKind.RadioButton)
        {
            if (checkedState ?? field.IsChecked)
            {
                sb.Append("0.08 0.25 0.55 RG 2 w 1 J 1 j\n");
                sb.Append(N(w * 0.22)).Append(' ').Append(N(h * 0.48)).Append(" m ")
                  .Append(N(w * 0.42)).Append(' ').Append(N(h * 0.24)).Append(" l ")
                  .Append(N(w * 0.80)).Append(' ').Append(N(h * 0.76)).Append(" l S\n");
            }
        }
        else if (field.Kind == PdfFormFieldKind.PushButton && field.ButtonCaption is { Length: > 0 } caption)
        {
            DrawVariableText(sb, field, caption, w, h, embeddedFont.HasValue, embeddedFamily, original);
        }
        else if (field.IsChoice && !field.IsDropDown)
        {
            DrawChoiceList(sb, field, w, h, embeddedFont.HasValue, original);
        }
        else if (!field.IsPassword && !string.IsNullOrEmpty(field.Value))
        {
            var label = field.IsChoice && field.ChoiceIndices.Count > 0 ? field.Choices[field.ChoiceIndices[0]].Label : field.Value;
            if (rich is null) DrawVariableText(sb, field, label, w, h, embeddedFont.HasValue, embeddedFamily, original);
            else rich.Draw(sb, w, h);
        }

        sb.Append("Q\n");
        var bytes = Encoding.Latin1.GetBytes(sb.ToString());
        var fontResource = original?.Reference ?? (embeddedFont is { } number ? PdfDictionaryText.Reference(number) :
            $"<< /Type /Font /Subtype /Type1 /BaseFont /{StandardFont(field.TextFont)} /Encoding /WinAnsiEncoding >>");
        var dict = string.Create(
            CultureInfo.InvariantCulture,
            $"<< /Type /XObject /Subtype /Form /BBox [0 0 {N(w)} {N(h)}]{transform} /Resources << /Font << /Helv {fontResource} {rich?.FontResources} >>{transparency} >> /Length {bytes.Length} >>");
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
            if (field.Barcode is { } type)
            {
                var frame = ModelMatrix.DisplayToPage(b, field.AppearanceRotation);
                sb.Append($"{N(frame.A)} {N(frame.B)} {N(frame.C)} {N(frame.D)} {N(frame.E)} {N(frame.F)} cm\n");
                var (w, h) = field.AppearanceRotation is 90 or 270 ? (b.Height, b.Width) : (b.Width, b.Height);
                PaperBarcode.Draw(sb, type, field.Value, w, h, field.BarcodePrint, fontResourceName);
            }
            else if (field.Kind is PdfFormFieldKind.CheckBox or PdfFormFieldKind.RadioButton)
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
            else if (!field.IsPassword && !string.IsNullOrEmpty(field.Value))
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

    public static string BuildNewWidgetDictionary(PdfFormField field, int pageObjNum, int appearanceObjNum, int? offAppearance = null,
        string defaultFont = "Helv", int pageGeneration = 0)
    {
        var b = field.Bounds;
        var ft = field.Kind switch
        {
            PdfFormFieldKind.CheckBox or PdfFormFieldKind.RadioButton or PdfFormFieldKind.PushButton => "/Btn",
            PdfFormFieldKind.ComboBox => "/Ch",
            PdfFormFieldKind.SignatureField => "/Sig",
            _ => "/Tx",
        };

        var sb = new StringBuilder();
        sb.Append("<< /Type /Annot /Subtype /Widget /FT ").Append(ft);
        sb.Append(" /T ").Append(PdfDictionaryText.TextString(field.Name));
        if (field.Barcode is { } barcode) sb.Append(PaperBarcode.WidgetEntries(field, barcode));
        sb.Append(" /Rect [").Append(N(b.Left)).Append(' ').Append(N(b.Bottom)).Append(' ')
          .Append(N(b.Right)).Append(' ').Append(N(b.Top)).Append(']');
        if (pageObjNum > 0)
        {
            sb.Append(" /P ").Append(PdfDictionaryText.ReferenceWithGeneration(pageObjNum, pageGeneration));
        }

        if (field.IsToggle)
        {
            var state = field.IsChecked ? "/" + field.OnState : "/Off";
            sb.Append(" /V ").Append(state).Append(" /AS ").Append(state);
        }
        else if (field.IsChoice)
        {
            sb.Append(" /Opt [");
            foreach (var option in field.Choices)
                sb.Append('[').Append(PdfDictionaryText.TextString(option.ExportValue)).Append(' ')
                    .Append(PdfDictionaryText.TextString(option.Label)).Append("] ");
            sb.Append(']');
        }
        else if (!field.IsPassword && !string.IsNullOrEmpty(field.Value))
        {
            sb.Append(" /V ").Append(PdfDictionaryText.TextString(field.Value));
        }

        if (field.IsRichText)
        {
            if (field.DefaultRichStyle.Length > 0) sb.Append(" /DS ").Append(PdfDictionaryText.TextString(field.DefaultRichStyle));
            if (field.RichValue is not null) sb.Append(" /RV ").Append(PdfDictionaryText.TextString(field.RichValue));
        }
        var flags = (field.IsReadOnly ? 1 : 0) | (field.IsMultiline ? 1 << 12 : 0) | (field.IsPassword ? 1 << 13 : 0)
            | (field.NoToggleToOff ? 1 << 14 : 0) | (field.Kind == PdfFormFieldKind.RadioButton ? 1 << 15 : 0)
            | (field.Kind == PdfFormFieldKind.PushButton ? 1 << 16 : 0) | (field.IsDropDown ? 1 << 17 : 0)
            | (field.IsEditableChoice ? 1 << 18 : 0) | (field.AllowsMultiple ? 1 << 21 : 0)
            | (field.IsComb ? 1 << 24 : 0) | (field.RadiosInUnison || field.IsRichText ? 1 << 25 : 0);
        if (flags != 0) sb.Append(" /Ff ").Append(flags);
        if (field.MaxLength > 0) sb.Append(" /MaxLen ").Append(field.MaxLength);
        if (field.TextAlignment != 0) sb.Append(" /Q ").Append(field.TextAlignment);
        var bg = field.BackgroundColor ?? ModelColor.FromRgb(0.95, 0.97, 1);
        var bc = field.BorderColor ?? ModelColor.FromRgb(0.25, 0.45, 0.85);
        var rotation = field.AppearanceRotation == 0 ? "" : $" /R {field.AppearanceRotation}";
        var caption = field.ButtonCaption is null ? "" : $" /CA {PdfDictionaryText.TextString(field.ButtonCaption)}";
        sb.Append($" /MK << /BG [{Rgb(bg)}] /BC [{Rgb(bc)}]{rotation}{caption} >> /BS << /W {N(field.BorderWidth)} >>");
        if (field.Kind == PdfFormFieldKind.PushButton)
        {
            var action = field.ButtonAction switch
            {
                PdfFormActionKind.PreviousPage => "<< /S /Named /N /PrevPage >>",
                PdfFormActionKind.NextPage => "<< /S /Named /N /NextPage >>",
                PdfFormActionKind.FirstPage => "<< /S /Named /N /FirstPage >>",
                PdfFormActionKind.LastPage => "<< /S /Named /N /LastPage >>",
                PdfFormActionKind.HideFields or PdfFormActionKind.ShowFields => "<< /S /Hide /T [" +
                    string.Join(" ", field.VisibilityTargets.Select(PdfDictionaryText.TextString)) +
                    (field.ButtonAction == PdfFormActionKind.ShowFields ? "] /H false >>" : "] /H true >>"),
                PdfFormActionKind.ResetForm => "<< /S /ResetForm" +
                    (field.ResetFieldNames is { } names ? " /Fields [" + string.Join(" ", names.Select(PdfDictionaryText.TextString)) + "]" : "") +
                    (field.ExcludeResetFields ? " /Flags 1" : "") + " >>",
                _ => null
            };
            if (action != null) sb.Append(" /A ").Append(action);
        }
        sb.Append($" /DA (/{defaultFont} {N(field.TextSize)} Tf {Rgb(field.TextColor)} rg) /F 4");
        var normal = offAppearance.HasValue
            ? $"<< /Off {offAppearance} 0 R /{field.OnState} {appearanceObjNum} 0 R >>"
            : PdfDictionaryText.Reference(appearanceObjNum);
        sb.Append(" /AP << /N ").Append(normal).Append(" >> >>");
        return field.IsChoice ? WriteChoiceValue(sb.ToString(), field) : sb.ToString();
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
        return PdfOutlineReader.ReadTextStringAt(dict, valStart);
    }

    private static string? ReadValueToken(string dict, string key)
    {
        var at = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (at < 0) return null;
        var valStart = PdfDictionaryText.SkipWhitespace(dict, at);
        if (valStart >= dict.Length) return null;
        var valEnd = PdfDictionaryText.SkipValue(dict, valStart);
        var raw = dict[valStart..valEnd].Trim();
        if (PdfOutlineReader.ReadTextStringAt(raw, 0) is { } value) return value;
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

    private static string N(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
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
