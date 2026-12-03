using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PDFStudio.Core;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Annotations;
using PDFStudio.DocumentModel;
using PDFStudio.Core.Editing;
using PDFStudio.UI.Viewing;
using Serilog;

namespace PDFStudio.App.Services;

public sealed record DocumentView(string Path, int Page, double Zoom, PdfZoomMode Mode,
    PdfPageDisplay Display = PdfPageDisplay.Continuous, bool HidePageGaps = false, bool HandTool = false,
    bool Grid = false, bool SnapToGrid = false, bool Rulers = false, bool Coordinates = false, int Rotation = 0,
    PageGuide[]? Guides = null, bool ShowGuides = true, bool SnapToGuides = true, bool DetectTextAddresses = true, bool ShowCoverPage = false);

public sealed class DocumentHistory
{
    internal const int DefaultRecentCount = 24;
    internal const int MaxRecentCount = 50;
    internal const int DefaultRecoverySeconds = 60;
    internal const int MaxRecoverySeconds = 3600;
    internal sealed record FormAnswer(string Name, string Value);
    internal sealed class State
    {
        public bool Enabled { get; set; } = true;
        public bool RestoreAtStartup { get; set; }
        public JsonElement? RecentLimit { get; set; }
        public JsonElement? RecoveryInterval { get; set; }
        public JsonElement? PageLayout { get; set; }
        public JsonElement? PageZoom { get; set; }
        public JsonElement? OverridePageDisplay { get; set; }
        public JsonElement? PageShadows { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public bool ShowPageShadows => PageShadows?.ValueKind != JsonValueKind.False;
        [System.Text.Json.Serialization.JsonIgnore]
        public int RecentCount => ReadNumber(RecentLimit, 0, MaxRecentCount, DefaultRecentCount);
        [System.Text.Json.Serialization.JsonIgnore]
        public int RecoverySeconds => ReadNumber(RecoveryInterval, 1, MaxRecoverySeconds, DefaultRecoverySeconds);
        public bool SingleKeyTools { get; set; }
        public bool KeyboardCursor { get; set; }
        public bool OfferSanitizedCopyOnClose { get; set; }
        public bool SanitizeEmailAttachment { get; set; }
        public JsonElement? DictionaryLanguage { get; set; }
        public JsonElement? UnderlineSpelling { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public SpellingPreferences Spelling => new(
            DictionaryLanguage is { ValueKind: JsonValueKind.String } code ? code.GetString()! : "pt-BR",
            UnderlineSpelling is not { ValueKind: JsonValueKind.False });
        public JsonElement? ReadingOptions { get; set; }
        public JsonElement? SearchOptions { get; set; }
        public JsonElement? MeasuringSnap { get; set; }
        public JsonElement? MeasuringRadius { get; set; }
        public JsonElement? MeasuringUnit { get; set; }
        public JsonElement? MeasuringPrecision { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        internal MeasuringPreferences Measuring => new(ReadEnum(MeasuringSnap, MeasurementSnap.All),
            ReadNumber(MeasuringRadius, 1, 48, 8),
            MeasuringUnit is { ValueKind: JsonValueKind.String } u && u.GetString() is string unit &&
                DrawingCalibration.Units.Contains(unit) ? unit : "cm", ReadNumber(MeasuringPrecision, 0, 6, 2));
        public JsonElement? RulerUnits { get; set; }
        public JsonElement? GridIntervalPt { get; set; }
        public JsonElement? GuideInk { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public PageGridSettings GridSettings => new(
            ReadEnum(RulerUnits, RulerUnit.Points),
            GridIntervalPt is { ValueKind: JsonValueKind.Number } interval && interval.TryGetDouble(out var points) &&
                PageGridSettings.ValidSpacing(points) ? points : 18,
            ReadEnum(GuideInk, GuideColor.Cyan));
        private static T ReadEnum<T>(JsonElement? element, T fallback) where T : struct, Enum =>
            element is { ValueKind: JsonValueKind.String } text && Enum.TryParse<T>(text.GetString(), out var value) &&
            Enum.IsDefined(value) ? value : fallback;
        public string? ScanPresetId { get; set; }
        public bool RecognizeScansOnExport { get; set; } = true;
        public Dictionary<string, PdfPageExportOptions> ExportSettings { get; set; } = [];
        public string? CommentAuthor { get; set; }
        public JsonElement? KeepCommentTool { get; set; }
        public JsonElement? ShowCommentConnectorLines { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public bool ShowConnectorLines => ShowCommentConnectorLines?.ValueKind != JsonValueKind.False;
        public JsonElement? BlockRiskyAttachments { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public bool TrustBlockRiskyAttachments => BlockRiskyAttachments?.ValueKind != JsonValueKind.False;
        public JsonElement? DefaultHandTool { get; set; }
        public JsonElement? DefaultDetectTextAddresses { get; set; }
        public JsonElement? IdentityOptions { get; set; }
        public JsonElement? SignatureOptions { get; set; }
        public JsonElement? FullScreenOptions { get; set; }
        public JsonElement? ProtectedViewOptions { get; set; }
        public JsonElement? ColorManagementOptions { get; set; }
        public JsonElement? LanguageOptions { get; set; }
        public JsonElement? ConvertOptions { get; set; }
        public JsonElement? CatalogOptions { get; set; }
        public Dictionary<string, JsonElement>? SchemaPreferences { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public GeneralPreferences General => new(
            Enabled,
            RestoreAtStartup && Enabled,
            DefaultHandTool?.ValueKind == JsonValueKind.True,
            DefaultDetectTextAddresses?.ValueKind != JsonValueKind.False);
        [System.Text.Json.Serialization.JsonIgnore]
        public UserIdentityPreferences Identity => UserIdentityPreferences.Read(IdentityOptions);
        [System.Text.Json.Serialization.JsonIgnore]
        public SignaturePreferences Signatures => SignaturePreferences.Read(SignatureOptions);
        [System.Text.Json.Serialization.JsonIgnore]
        public FullScreenPreferences FullScreen => FullScreenPreferences.Read(FullScreenOptions);
        [System.Text.Json.Serialization.JsonIgnore]
        public ProtectedViewSettings ProtectedView => ProtectedViewPreferences.Read(ProtectedViewOptions);
        [System.Text.Json.Serialization.JsonIgnore]
        public ColorManagementPreferences ColorManagement => ColorManagementPreferences.Read(ColorManagementOptions);
        [System.Text.Json.Serialization.JsonIgnore]
        public LanguagePreferences Language => LanguagePreferences.Read(LanguageOptions);
        [System.Text.Json.Serialization.JsonIgnore]
        public ConvertPreferences Convert => ConvertPreferences.Read(ConvertOptions);
        [System.Text.Json.Serialization.JsonIgnore]
        public CatalogPreferences Catalog => CatalogPreferences.Read(CatalogOptions);
        public JsonElement? CommentStyles { get; set; }
        public JsonElement? WebsiteAccess { get; set; }
        public bool SuggestFormAnswers { get; set; }
        public List<FormAnswer> FormAnswers { get; set; } = [];
        public List<string> PinnedTools { get; set; } = [];
        public List<DocumentView> Recent { get; set; } = [];
        public List<DocumentView> Tabs { get; set; } = [];
        public string? Selected { get; set; }
    }

    private readonly string _file;
    private readonly string _lockName;
    public DocumentHistory() : this(Path.Combine(AppPaths.LocalAppDataRoot, "document-history.json")) { }
    internal DocumentHistory(string file)
    {
        _file = Path.GetFullPath(file);
        _lockName = @"Local\PDFStudio.History." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_file.ToUpperInvariant())));
    }

    internal State Read() => Access(s => s, false, new());
    internal event Action<State>? DocumentPreferencesChanged;
    private static int ReadNumber(JsonElement? entry, int min, int max, int fallback) =>
        entry is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var number) &&
        number >= min && number <= max ? number : fallback;

    internal bool SetDocumentPreferences(int? recentCount, int? recoverySeconds, OpeningLayout? layout = null,
        OpeningZoom? zoom = null, bool? overrideDocument = null, bool? shadows = null,
        bool? keyboardCursor = null,bool? singleKeyTools = null,
        (ReadingPreferences Initial,ReadingPreferences Updated)? reading = null,
        RulerUnit? rulerUnit = null, double? gridIntervalPt = null, GuideColor? guideColor = null,
        bool? offerSanitizedCopyOnClose = null, bool? sanitizeEmailAttachment = null,
        string? dictionaryLanguage = null, bool? underlineSpelling = null,
        (SearchPreferences Initial, SearchPreferences Updated)? search = null,
        (MeasuringPreferences Initial, MeasuringPreferences Updated)? measuring = null,
        string? commentAuthor = null, bool? keepCommentTool = null,
        bool? showConnectorLines = null, bool? blockRiskyAttachments = null,
        (GeneralPreferences Initial, GeneralPreferences Updated)? general = null,
        (UserIdentityPreferences Initial, UserIdentityPreferences Updated)? identity = null,
        (SignaturePreferences Initial, SignaturePreferences Updated)? signatures = null,
        (FullScreenPreferences Initial, FullScreenPreferences Updated)? fullScreen = null,
        (ProtectedViewSettings Initial, ProtectedViewSettings Updated)? protectedView = null,
        (ColorManagementPreferences Initial, ColorManagementPreferences Updated)? colorManagement = null,
        (LanguagePreferences Initial, LanguagePreferences Updated)? language = null,
        (ConvertPreferences Initial, ConvertPreferences Updated)? convert = null,
        (CatalogPreferences Initial, CatalogPreferences Updated)? catalog = null)
    {
        if (recentCount is < 0 or > MaxRecentCount || recoverySeconds is < 1 or > MaxRecoverySeconds ||
            search is { Updated.Limit: < 1 or > SearchPreferences.MaxLimit } ||
            measuring is {} m && (!Enum.IsDefined(m.Updated.Snap) || m.Updated.Radius is < 1 or > 48 ||
                m.Updated.Precision is < 0 or > 6 || !DrawingCalibration.Units.Contains(m.Updated.Unit)) ||
            (layout.HasValue && !Enum.IsDefined(layout.Value)) || zoom is { IsValid: false } ||
            (rulerUnit.HasValue && !Enum.IsDefined(rulerUnit.Value)) || (guideColor.HasValue && !Enum.IsDefined(guideColor.Value)) ||
            (gridIntervalPt.HasValue && !PageGridSettings.ValidSpacing(gridIntervalPt.Value)) ||
            (signatures is { } sig && (!SignaturePreferences.ValidDigests.Contains(sig.Updated.Digest) ||
                !SignaturePreferences.IsValidTimestampUrl(sig.Updated.TimestampServerUrl) ||
                !Enum.IsDefined(sig.Updated.VerificationTimeMode) ||
                (sig.Updated.TimestampServers?.Any(t => !PDFStudio.Core.Signatures.TimestampServerProfile.IsValidUrl(t.Url)) ?? false))) ||
            (fullScreen is { } fs && fs.Updated.AdvanceSeconds is < 0 or > FullScreenPreferences.MaxAdvanceSeconds) ||
            (protectedView is { } pv && !Enum.IsDefined(pv.Updated.Mode)) ||
            (colorManagement is { } cm && (!ColorManagementPreferences.WorkingRgbProfiles.Contains(cm.Updated.WorkingRgbProfile) ||
                !ColorManagementPreferences.WorkingCmykProfiles.Contains(cm.Updated.WorkingCmykProfile) ||
                !ColorManagementPreferences.WorkingGrayProfiles.Contains(cm.Updated.WorkingGrayProfile) ||
                !Enum.IsDefined(cm.Updated.RenderingIntent))) ||
            (language is { } lang && (!LanguagePreferences.UiLanguages.Contains(lang.Updated.UiLanguage) ||
                !LanguagePreferences.DocumentLanguages.Contains(lang.Updated.DefaultDocumentLanguage) ||
                !LanguagePreferences.OcrLanguages.Contains(lang.Updated.DefaultOcrLanguage) ||
                !LanguagePreferences.UiDirections.Contains(lang.Updated.UiDirection))) ||
            (convert is { } conv && (!ConvertPreferences.ImageFormats.Contains(conv.Updated.DefaultImageFormat) ||
                !ConvertPreferences.OfficeModes.Contains(conv.Updated.DefaultOfficeMode) ||
                conv.Updated.DefaultImageDpi is < ConvertPreferences.MinDpi or > ConvertPreferences.MaxDpi ||
                conv.Updated.JpegQuality is < ConvertPreferences.MinQuality or > ConvertPreferences.MaxQuality)) ||
            (catalog is { } cat && cat.Updated.MaxWordsPerPage is < CatalogPreferences.MinWordsPerPage or > CatalogPreferences.MaxWordsLimit)) return false;
        var saved = Access<State?>(s =>
        {
            if (recentCount.HasValue) s.RecentLimit = JsonSerializer.SerializeToElement(recentCount.Value);
            if (recoverySeconds.HasValue) s.RecoveryInterval = JsonSerializer.SerializeToElement(recoverySeconds.Value);
            if (layout.HasValue) s.PageLayout = JsonSerializer.SerializeToElement(layout.Value.ToString());
            if (zoom != null) s.PageZoom = zoom.Mode == PdfZoomMode.Free ? JsonSerializer.SerializeToElement(zoom.Percent)
                : JsonSerializer.SerializeToElement(zoom.Mode.ToString());
            if (overrideDocument.HasValue) s.OverridePageDisplay = JsonSerializer.SerializeToElement(overrideDocument.Value);
            if (shadows.HasValue) s.PageShadows = JsonSerializer.SerializeToElement(shadows.Value);
            if (keyboardCursor.HasValue) s.KeyboardCursor = keyboardCursor.Value;
            if (singleKeyTools.HasValue) s.SingleKeyTools = singleKeyTools.Value;
            if (reading is { } change && change.Updated != change.Initial) change.Updated.SaveChanges(s,change.Initial);
            if (rulerUnit.HasValue) s.RulerUnits = JsonSerializer.SerializeToElement(rulerUnit.Value.ToString());
            if (gridIntervalPt.HasValue) s.GridIntervalPt = JsonSerializer.SerializeToElement(gridIntervalPt.Value);
            if (guideColor.HasValue) s.GuideInk = JsonSerializer.SerializeToElement(guideColor.Value.ToString());
            if (offerSanitizedCopyOnClose.HasValue) s.OfferSanitizedCopyOnClose = offerSanitizedCopyOnClose.Value;
            if (sanitizeEmailAttachment.HasValue) s.SanitizeEmailAttachment = sanitizeEmailAttachment.Value;
            if (dictionaryLanguage != null) s.DictionaryLanguage = JsonSerializer.SerializeToElement(dictionaryLanguage);
            if (underlineSpelling.HasValue) s.UnderlineSpelling = JsonSerializer.SerializeToElement(underlineSpelling.Value);
            if (search is { } preferences && preferences.Updated != preferences.Initial)
                preferences.Updated.SaveChanges(s, preferences.Initial);
            if (measuring is { } measure)
            {
                var (before, after) = measure;
                if (before.Snap != after.Snap) s.MeasuringSnap = JsonSerializer.SerializeToElement(after.Snap.ToString());
                if (before.Radius != after.Radius) s.MeasuringRadius = JsonSerializer.SerializeToElement(after.Radius);
                if (before.Unit != after.Unit) s.MeasuringUnit = JsonSerializer.SerializeToElement(after.Unit);
                if (before.Precision != after.Precision) s.MeasuringPrecision = JsonSerializer.SerializeToElement(after.Precision);
            }
            if (commentAuthor is not null) s.CommentAuthor = string.IsNullOrWhiteSpace(commentAuthor) ? "" : commentAuthor.Trim();
            if (keepCommentTool.HasValue) s.KeepCommentTool = JsonSerializer.SerializeToElement(keepCommentTool.Value);
            if (showConnectorLines.HasValue) s.ShowCommentConnectorLines = JsonSerializer.SerializeToElement(showConnectorLines.Value);
            if (blockRiskyAttachments.HasValue) s.BlockRiskyAttachments = JsonSerializer.SerializeToElement(blockRiskyAttachments.Value);
            if (general is { } gen && gen.Updated != gen.Initial)
            {
                if (gen.Updated.HistoryEnabled != gen.Initial.HistoryEnabled)
                {
                    s.Enabled = gen.Updated.HistoryEnabled;
                    if (!gen.Updated.HistoryEnabled)
                    {
                        s.Recent.Clear();
                        s.Tabs.Clear();
                        s.Selected = null;
                        s.RestoreAtStartup = false;
                    }
                }
                if (gen.Updated.RestoreAtStartup != gen.Initial.RestoreAtStartup)
                    s.RestoreAtStartup = gen.Updated.RestoreAtStartup && s.Enabled;
                if (gen.Updated.DefaultHandTool != gen.Initial.DefaultHandTool)
                    s.DefaultHandTool = JsonSerializer.SerializeToElement(gen.Updated.DefaultHandTool);
                if (gen.Updated.DetectTextAddresses != gen.Initial.DetectTextAddresses)
                    s.DefaultDetectTextAddresses = JsonSerializer.SerializeToElement(gen.Updated.DetectTextAddresses);
            }
            if (identity is { } id && id.Updated != id.Initial)
                s.IdentityOptions = JsonSerializer.SerializeToElement(id.Updated);
            if (signatures is { } sigChange && !Equals(sigChange.Updated, sigChange.Initial))
                s.SignatureOptions = JsonSerializer.SerializeToElement(sigChange.Updated);
            if (fullScreen is { } fsChange && fsChange.Updated != fsChange.Initial)
                s.FullScreenOptions = JsonSerializer.SerializeToElement(fsChange.Updated);
            if (protectedView is { } pvChange && !ProtectedViewPreferences.AreEqual(pvChange.Updated, pvChange.Initial))
                s.ProtectedViewOptions = JsonSerializer.SerializeToElement(pvChange.Updated.Normalize());
            if (colorManagement is { } cmChange && cmChange.Updated != cmChange.Initial)
                s.ColorManagementOptions = JsonSerializer.SerializeToElement(cmChange.Updated);
            if (language is { } langChange && langChange.Updated != langChange.Initial)
                s.LanguageOptions = JsonSerializer.SerializeToElement(langChange.Updated);
            if (convert is { } convChange && convChange.Updated != convChange.Initial)
                s.ConvertOptions = JsonSerializer.SerializeToElement(convChange.Updated);
            if (catalog is { } catChange && catChange.Updated != catChange.Initial)
                s.CatalogOptions = JsonSerializer.SerializeToElement(catChange.Updated);
            TrimRecent(s);
            return s;
        }, true, null);
        if (saved == null) return false;
        DocumentPreferencesChanged?.Invoke(saved);
        return true;
    }

    internal Dictionary<string, JsonElement> ReadSchemaPreferences()
    {
        var state = Read();
        return state.SchemaPreferences is not null
            ? new Dictionary<string, JsonElement>(state.SchemaPreferences, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
    }

    internal bool SetSchemaPreferences(Dictionary<string, JsonElement> updated)
    {
        ArgumentNullException.ThrowIfNull(updated);
        var saved = Access<State?>(state =>
        {
            state.SchemaPreferences = new Dictionary<string, JsonElement>(updated, StringComparer.OrdinalIgnoreCase);
            return state;
        }, true, null);
        if (saved is null) return false;
        DocumentPreferencesChanged?.Invoke(saved);
        return true;
    }

    internal bool UpdateProtectedView(Func<ProtectedViewSettings, ProtectedViewSettings> change)
    {
        var saved = Access<State?>(state =>
        {
            var current = ProtectedViewPreferences.Read(state.ProtectedViewOptions);
            var updated = change(current).Normalize();
            state.ProtectedViewOptions = JsonSerializer.SerializeToElement(updated);
            return state;
        }, true, null);
        if (saved is null) return false;
        DocumentPreferencesChanged?.Invoke(saved);
        return true;
    }

    private static void TrimRecent(State state)
    {
        int limit = state.RecentCount;
        if (state.Recent.Count > limit) state.Recent.RemoveRange(limit, state.Recent.Count - limit);
    }
    internal bool UpdateWebsiteAccess(Action<PdfWebsiteAccess> change) => Access(state =>
    {
        var settings = PdfWebsiteAccess.Read(state.WebsiteAccess);
        change(settings);
        state.WebsiteAccess = JsonSerializer.SerializeToElement(settings);
        return true;
    }, true, false);
    internal bool SetFormSuggestions(bool enabled) => Access(s =>
    {
        s.SuggestFormAnswers = enabled;
        if (!enabled) s.FormAnswers = [];
        return true;
    }, true, false);

    internal void RememberFormAnswers(IReadOnlyList<FormAnswer> answers) => Access(s =>
    {
        if (!s.SuggestFormAnswers) return false;
        s.FormAnswers = answers.Concat(s.FormAnswers ?? []).Where(a => a is { Name.Length: > 0, Value.Length: > 0 }).Distinct()
            .GroupBy(a => a.Name, StringComparer.Ordinal).SelectMany(g => g.Take(12)).Take(300).ToList();
        return true;
    }, true, false);

    internal bool ForgetFormAnswers(IReadOnlySet<FormAnswer> answers) => Access(s =>
    {
        s.FormAnswers?.RemoveAll(answers.Contains);
        return true;
    }, true, false);
    internal void SetEnabled(bool enabled) => Access(s =>
    {
        s.Enabled = enabled;
        if (!enabled) { s.Recent.Clear(); s.Tabs.Clear(); s.Selected = null; s.RestoreAtStartup = false; }
        return true;
    }, true, false);
    internal void RestoreOnStart(bool restore) => Access(s => s.RestoreAtStartup = restore && s.Enabled, true, false);
    internal void SetSingleKeyTools(bool enabled) => Access(s => s.SingleKeyTools = enabled, true, false);
    internal void SetKeyboardCursor(bool enabled) => Access(s => s.KeyboardCursor = enabled, true, false);
    internal void SetScanPreset(string id) => Access(s => { s.ScanPresetId = id; return true; }, true, false);
    internal void SetExportOcr(bool enabled) => Access(s => s.RecognizeScansOnExport = enabled, true, false);
    internal void RememberExportSettings(PdfPageExportOptions options) => Access(s =>
    {
        s.ExportSettings ??= [];
        s.ExportSettings[options.Format] = options with { Pages = "" };
        return true;
    }, true, false);
    internal void SetCommentAuthor(string name) => Access(s => { s.CommentAuthor = name; return true; }, true, false);
    internal void SetKeepCommentTool(bool keep) => Access(s => { s.KeepCommentTool=JsonSerializer.SerializeToElement(keep); return true; },true,false);
    internal void SetShowConnectorLines(bool show) => Access(s => { s.ShowCommentConnectorLines = JsonSerializer.SerializeToElement(show); return true; }, true, false);
    internal static Dictionary<PdfAnnotationKind,CommentToolStyle> ReadCommentStyles(State? state)
    {
        var styles = new Dictionary<PdfAnnotationKind,CommentToolStyle>();
        if (state?.CommentStyles is not { ValueKind: JsonValueKind.Object } saved) return styles;
        foreach (var entry in saved.EnumerateObject())
        {
            if (!Enum.TryParse<PdfAnnotationKind>(entry.Name,out var kind) || !Enum.IsDefined(kind)) continue;
            try
            {
                if (entry.Value.Deserialize<CommentToolStyle>() is { IsValid:true } style) styles[kind] = style;
            }
            catch (JsonException) { }
        }
        return styles;
    }
    internal bool SetCommentStyle(PdfAnnotationKind kind,CommentToolStyle? style) => Access(state =>
    {
        var styles = ReadCommentStyles(state);
        if (style == null) styles.Remove(kind); else styles[kind] = style;
        state.CommentStyles = JsonSerializer.SerializeToElement(styles);
        return true;
    },true,false);
    internal List<string> SetToolPinned(string id, bool pinned) => Access(s =>
    {
        s.PinnedTools ??= [];
        s.PinnedTools.RemoveAll(existing => existing == id);
        if (pinned) s.PinnedTools.Add(id);
        return s.PinnedTools;
    }, true, new List<string>());

    internal List<string> SetPinnedTools(IEnumerable<string> toolIds) => Access(s =>
    {
        s.PinnedTools = toolIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return s.PinnedTools;
    }, true, new List<string>());

    internal DocumentView? Opened(DocumentView initial) => Access<DocumentView?>(s =>
    {
        if (!s.Enabled || s.RecentCount == 0) return null;
        var view = s.Recent.Find(v => Same(v.Path, initial.Path));
        s.Recent.RemoveAll(v => Same(v.Path, initial.Path));
        s.Recent.Insert(0, view ?? initial);
        TrimRecent(s);
        return view;
    }, true, null);

    internal void Remember(DocumentView view) => Access(s =>
    {
        int index = s.Recent.FindIndex(v => Same(v.Path, view.Path));
        if (s.Enabled && index >= 0) s.Recent[index] = view;
        return true;
    }, true, false);

    internal void RememberSession(List<DocumentView> tabs, string? selected) => Access(s =>
    {
        if (!s.Enabled) return false;
        s.Tabs = tabs;
        s.Selected = selected;
        foreach (var item in tabs)
        {
            int index = s.Recent.FindIndex(v => Same(v.Path, item.Path));
            if (index >= 0) s.Recent[index] = item;
        }
        return true;
    }, true, false);

    internal void Clear() => Access(s =>
    {
        s.Recent.Clear(); s.Tabs.Clear(); s.Selected = null;
        return true;
    }, true, false);
    internal static bool Same(string first, string? second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private T Access<T>(Func<State,T> action, bool write, T fallback)
    {
        try
        {
            using var mutex = new Mutex(false, _lockName);
            try { if (!mutex.WaitOne(TimeSpan.FromMilliseconds(500))) return fallback; }
            catch (AbandonedMutexException) { }
            try
            {
                State state = new();
                if (File.Exists(_file))
                {
                    try { state = JsonSerializer.Deserialize<State>(File.ReadAllBytes(_file)) ?? new(); }
                    catch (JsonException) { }
                }
                state.Recent ??= [];
                state.Tabs ??= [];
                state.Recent.RemoveAll(Invalid);
                TrimRecent(state);
                state.Tabs.RemoveAll(Invalid);
                var result = action(state);
                if (write)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                    var stage = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try { File.WriteAllBytes(stage, JsonSerializer.SerializeToUtf8Bytes(state)); File.Move(stage, _file, true); }
                    finally { File.Delete(stage); }
                }
                return result;
            }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Falha ao acessar o histórico local de leitura.");
            return fallback;
        }
    }

    private static bool Invalid(DocumentView? view) =>
        view is null || string.IsNullOrWhiteSpace(view.Path) || !Path.IsPathFullyQualified(view.Path) ||
        view.Page < 1 || !double.IsFinite(view.Zoom) || view.Zoom <= 0;
}
