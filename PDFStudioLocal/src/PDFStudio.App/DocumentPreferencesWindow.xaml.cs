using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.App.Services;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Signatures;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App;

public partial class DocumentPreferencesWindow : Window
{
    private sealed record TimestampServerOption(TimestampServerProfile Profile)
    {
        public string DisplayLabel => Profile.IsDefault
            ? $"{Profile.Name} · {Profile.Url} [Padrão]"
            : $"{Profile.Name} · {Profile.Url}";
    }

    private readonly DocumentHistory _history;
    private readonly string? _adminPolicyPath;
    private readonly DocumentHistory.State _initial;
    private readonly PageDisplayPreferences _display;
    private readonly ReadingPreferences _reading;
    private readonly SearchPreferences _search;
    private readonly GeneralPreferences _general;
    private readonly UserIdentityPreferences _identity;
    private readonly SignaturePreferences _signatures;
    private readonly FullScreenPreferences _fullScreen;
    private readonly ProtectedViewSettings _protectedView;
    private readonly ColorManagementPreferences _colorManagement;
    private readonly LanguagePreferences _language;
    private readonly ConvertPreferences _convert;
    private readonly CatalogPreferences _catalog;
    private readonly List<TimestampServerProfile> _timestampServers;
    private readonly List<string> _trustedFolders;
    private RulerUnit _spacingUnit;
    private double _spacingPt;
    private string _formattedSpacing = "";
    private static readonly Dictionary<PdfZoomMode, string> FitLabels = new()
    {
        [PdfZoomMode.FitPage] = "Ajustar página inteira",
        [PdfZoomMode.FitWidth] = "Ajustar à largura",
        [PdfZoomMode.FitHeight] = "Ajustar à altura"
    };

    internal DocumentPreferencesWindow(DocumentHistory history) : this(history, null) { }

    internal DocumentPreferencesWindow(DocumentHistory history, string? adminPolicyPath)
    {
        InitializeComponent();
        _history = history;
        _adminPolicyPath = adminPolicyPath;
        _initial = history.Read();
        var measure = _initial.Measuring;
        MeasureSnap.ItemsSource = MeasuringPreferences.SnapLabels;
        MeasureSnap.SelectedIndex = (int)measure.Snap;
        SnapRadius.Text = measure.Radius.ToString(CultureInfo.CurrentCulture);
        CalibrationUnit.ItemsSource = DrawingCalibration.Units;
        CalibrationUnit.SelectedItem = measure.Unit;
        CalibrationPrecision.Text = measure.Precision.ToString(CultureInfo.CurrentCulture);
        _search = SearchPreferences.Read(_initial.SearchOptions);
        SearchCase.IsChecked = _search.MatchCase;
        SearchWhole.IsChecked = _search.WholeWords;
        SearchComments.IsChecked = _search.Comments;
        SearchBookmarks.IsChecked = _search.Bookmarks;
        SearchSubfolders.IsChecked = _search.Subfolders;
        SearchLimit.Text = _search.Limit.ToString(CultureInfo.CurrentCulture);
        CleanOnClose.IsChecked = _initial.OfferSanitizedCopyOnClose;
        CleanOnEmail.IsChecked = _initial.SanitizeEmailAttachment;
        BlockRiskyAttachmentsCheck.IsChecked = _initial.TrustBlockRiskyAttachments;
        CommentAuthorBox.Text = string.IsNullOrWhiteSpace(_initial.CommentAuthor) ? Environment.UserName : _initial.CommentAuthor;
        KeepCommentToolCheck.IsChecked = _initial.KeepCommentTool?.ValueKind == System.Text.Json.JsonValueKind.True;
        ShowConnectorLinesCheck.IsChecked = _initial.ShowConnectorLines;
        var dictionaries = SpellingLanguage.Available();
        SpellingChoice.ItemsSource = dictionaries;
        SpellingChoice.SelectedItem = dictionaries.FirstOrDefault(l => l.Code == _initial.Spelling.Language) ?? dictionaries.FirstOrDefault();
        PersonalWords.IsEnabled = dictionaries.Count != 0;
        UnderlineSpelling.IsChecked = _initial.Spelling.Underline;
        _display = PageDisplayPreferences.Read(_initial);
        _reading = ReadingPreferences.Read(_initial.ReadingOptions);
        var grid = _initial.GridSettings;
        _spacingUnit = grid.Unit;
        UnitChoice.SelectedValue = grid.Unit.ToString();
        GuideChoice.SelectedValue = grid.Color.ToString();
        DisplaySpacing(grid.SpacingPt);
        UnitChoice.SelectionChanged += ChangeSpacingUnit;
        Palette.SelectedValue = _reading.Colors.ToString();
        CaretEnabled.IsChecked = _initial.KeyboardCursor;
        LetterShortcuts.IsChecked = _initial.SingleKeyTools;
        ReadingSize.Value = _reading.TextSize;
        ContentOrder.IsChecked = _reading.ContentOrder;
        SpeechOptions.LoadPreferences(_reading,[]);
        SpeechOptions.IsVisibleChanged += LoadVoices;
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height * .9);
        MaxWidth = Math.Max(MinWidth,SystemParameters.WorkArea.Width);
        LayoutChoice.SelectedValue = _display.Layout.ToString();
        ZoomChoice.ItemsSource = FitLabels.Values.Concat(["50%", "75%", "100%", "125%", "150%", "200%", "400%"]).ToArray();
        ZoomChoice.Text = _display.Zoom.Mode == PdfZoomMode.Free ? $"{_display.Zoom.Percent}%" : FitLabels[_display.Zoom.Mode];
        OverrideDisplay.IsChecked = _display.OverrideDocument;
        ShowShadows.IsChecked = _initial.ShowPageShadows;
        RecentCount.Text = _initial.RecentCount.ToString(CultureInfo.CurrentCulture);
        RecoverySeconds.Text = _initial.RecoverySeconds.ToString(CultureInfo.CurrentCulture);
        _general = _initial.General;
        KeepHistoryCheck.IsChecked = _general.HistoryEnabled;
        RestoreSessionCheck.IsChecked = _general.RestoreAtStartup;
        RestoreSessionCheck.IsEnabled = _general.HistoryEnabled;
        DefaultHandToolCheck.IsChecked = _general.DefaultHandTool;
        DetectAddressesCheck.IsChecked = _general.DetectTextAddresses;
        _identity = _initial.Identity;
        IdentityNameBox.Text = _identity.Name;
        IdentityTitleBox.Text = _identity.Title;
        IdentityOrgBox.Text = _identity.Organization;
        IdentityUnitBox.Text = _identity.OrganizationUnit;
        IdentityEmailBox.Text = _identity.Email;
        _signatures = _initial.Signatures;
        _timestampServers = _signatures.NormalizedServers.ToList();
        SignatureVerifyOnOpenCheck.IsChecked = _signatures.VerifyOnOpen;
        SignatureDigestChoice.ItemsSource = SignaturePreferences.ValidDigests;
        SignatureDigestChoice.SelectedItem = _signatures.Digest;
        SignatureFormatChoice.SelectedValue = _signatures.UseCompatibilityFormat ? "PKCS7" : "PAdES";
        SignatureDefaultReasonBox.Text = _signatures.DefaultReason;
        SignatureDefaultLocationBox.Text = _signatures.DefaultLocation;
        VerificationTimeChoice.SelectedValue = _signatures.VerificationTimeMode.ToString();
        IncludeTimestampOnSignCheck.IsChecked = _signatures.IncludeTimestampOnSign;
        SignatureTimestampUrlBox.Text = _signatures.TimestampServerUrl;
        RefreshTimestampServerList();
        _protectedView = _initial.ProtectedView;
        _trustedFolders = (_protectedView.TrustedFolders ?? []).ToList();
        ProtectedViewModeChoice.SelectedValue = _protectedView.Mode.ToString();
        RefreshTrustedFoldersList();
        _fullScreen = _initial.FullScreen;
        FullScreenAdvanceBox.Text = _fullScreen.AdvanceSeconds.ToString(CultureInfo.CurrentCulture);
        FullScreenLoopCheck.IsChecked = _fullScreen.Loop;
        FullScreenClickCheck.IsChecked = _fullScreen.ClickToAdvance;
        FullScreenEscapeCheck.IsChecked = _fullScreen.EscapeExits;
        _colorManagement = _initial.ColorManagement;
        WorkingRgbChoice.ItemsSource = ColorManagementPreferences.WorkingRgbProfiles;
        WorkingRgbChoice.SelectedItem = _colorManagement.WorkingRgbProfile;
        WorkingCmykChoice.ItemsSource = ColorManagementPreferences.WorkingCmykProfiles;
        WorkingCmykChoice.SelectedItem = _colorManagement.WorkingCmykProfile;
        WorkingGrayChoice.ItemsSource = ColorManagementPreferences.WorkingGrayProfiles;
        WorkingGrayChoice.SelectedItem = _colorManagement.WorkingGrayProfile;
        RenderingIntentChoice.SelectedValue = _colorManagement.RenderingIntent.ToString();
        BlackPointCompCheck.IsChecked = _colorManagement.BlackPointCompensation;
        _language = _initial.Language;
        UiLanguageChoice.SelectedValue = _language.UiLanguage;
        UiDirectionChoice.SelectedValue = _language.UiDirection;
        DefaultDocLanguageChoice.SelectedValue = _language.DefaultDocumentLanguage;
        DefaultOcrLanguageChoice.SelectedValue = _language.DefaultOcrLanguage;
        _convert = _initial.Convert;
        ConvertImageFormatChoice.ItemsSource = ConvertPreferences.ImageFormats;
        ConvertImageFormatChoice.SelectedItem = _convert.DefaultImageFormat;
        ConvertImageDpiBox.Text = _convert.DefaultImageDpi.ToString(CultureInfo.CurrentCulture);
        ConvertJpegQualityBox.Text = _convert.JpegQuality.ToString(CultureInfo.CurrentCulture);
        ConvertOfficeModeChoice.SelectedValue = _convert.DefaultOfficeMode;
        ConvertPreserveBookmarksCheck.IsChecked = _convert.PreserveBookmarks;
        _catalog = _initial.Catalog;
        CatalogAutoUpdateCheck.IsChecked = _catalog.AutoUpdateIndex;
        CatalogIncludeNumbersCheck.IsChecked = _catalog.IncludeNumbers;
        CatalogIgnoreShortWordsCheck.IsChecked = _catalog.IgnoreShortWords;
        CatalogMaxWordsBox.Text = _catalog.MaxWordsPerPage.ToString(CultureInfo.CurrentCulture);
        BuildSchemaControls();
    }

    private void ToggleHistoryEnabled(object sender, RoutedEventArgs e)
    {
        if (RestoreSessionCheck == null || KeepHistoryCheck == null) return;
        bool enabled = KeepHistoryCheck.IsChecked == true;
        RestoreSessionCheck.IsEnabled = enabled;
        if (!enabled) RestoreSessionCheck.IsChecked = false;
    }

    private void EditPersonalDictionary(object sender, RoutedEventArgs e)
    {
        if (SpellingChoice.SelectedItem is SpellingLanguage language)
            new PersonalDictionaryWindow(language) { Owner = this }.ShowDialog();
    }

    private void LoadVoices(object sender,DependencyPropertyChangedEventArgs e)
    {
        if (!SpeechOptions.IsVisible) return;
        SpeechOptions.IsVisibleChanged -= LoadVoices;
        try
        {
            using var speech = new LocalSpeech();
            SpeechOptions.LoadPreferences(SpeechOptions.Read(_reading),speech.Voices);
        }
        catch (Exception error)
        {
            ShowError("Não foi possível listar as vozes locais. " + error.Message);
        }
    }

    private void DisplaySpacing(double points)
    {
        _spacingPt = points;
        _formattedSpacing = (points / PageGridSettings.PointsPerUnit(_spacingUnit)).ToString("G12", CultureInfo.CurrentCulture);
        GridInterval.Text = _formattedSpacing;
        IntervalUnit.Text = new PageGridSettings(_spacingUnit).Suffix;
    }

    private double ReadSpacing()
    {
        if (GridInterval.Text == _formattedSpacing) return _spacingPt;
        if (double.TryParse(GridInterval.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) ||
            double.TryParse(GridInterval.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            return value * PageGridSettings.PointsPerUnit(_spacingUnit);
        return double.NaN;
    }

    private void ChangeSpacingUnit(object sender, SelectionChangedEventArgs e)
    {
        var points = ReadSpacing();
        _spacingUnit = Enum.Parse<RulerUnit>((string)UnitChoice.SelectedValue);
        IntervalUnit.Text = new PageGridSettings(_spacingUnit).Suffix;
        if (double.IsFinite(points)) DisplaySpacing(points);
    }

    private void Apply(object sender, RoutedEventArgs e)
    {
        if (!Enum.TryParse<OpeningLayout>(LayoutChoice.SelectedValue as string, out var layout)) return;
        var zoom = ReadZoom();
        if (zoom == null)
        {
            Categories.SelectedItem = DocumentsTab;
            ShowError("Escolha um ajuste de página ou digite um zoom entre 7,5% e 3200%.");
            ZoomChoice.Focus();
            return;
        }
        if (!ReadNumber(RecentCount, 0, DocumentHistory.MaxRecentCount, out int count) ||
            !ReadNumber(RecoverySeconds, 1, DocumentHistory.MaxRecoverySeconds, out int seconds)) return;
        if (!ReadNumber(SearchLimit, 1, SearchPreferences.MaxLimit, out int limit, SearchTab)) return;
        if (!ReadNumber(CatalogMaxWordsBox, CatalogPreferences.MinWordsPerPage, CatalogPreferences.MaxWordsLimit, out int catalogMaxWords, SearchTab)) return;
        if (!ReadNumber(SnapRadius, 1, 48, out int radius, MeasuringTab) ||
            !ReadNumber(CalibrationPrecision, 0, 6, out int precision, MeasuringTab)) return;
        if (!ReadNumber(FullScreenAdvanceBox, 0, FullScreenPreferences.MaxAdvanceSeconds, out int advanceSeconds, FullScreenTab)) return;
        if (!ReadNumber(ConvertImageDpiBox, ConvertPreferences.MinDpi, ConvertPreferences.MaxDpi, out int convertDpi, ConvertTab) ||
            !ReadNumber(ConvertJpegQualityBox, ConvertPreferences.MinQuality, ConvertPreferences.MaxQuality, out int convertQuality, ConvertTab)) return;
        if (!SignaturePreferences.IsValidTimestampUrl(SignatureTimestampUrlBox.Text))
        {
            Categories.SelectedItem = SignaturesTab;
            ShowError("Informe uma URL HTTP ou HTTPS válida para o servidor de carimbo de tempo, ou deixe o campo em branco.");
            SignatureTimestampUrlBox.Focus();
            SignatureTimestampUrlBox.SelectAll();
            return;
        }
        var general = new GeneralPreferences(
            KeepHistoryCheck.IsChecked == true,
            KeepHistoryCheck.IsChecked == true && RestoreSessionCheck.IsChecked == true,
            DefaultHandToolCheck.IsChecked == true,
            DetectAddressesCheck.IsChecked == true);
        var identity = new UserIdentityPreferences(
            IdentityNameBox.Text.Trim(),
            IdentityTitleBox.Text.Trim(),
            IdentityOrgBox.Text.Trim(),
            IdentityUnitBox.Text.Trim(),
            IdentityEmailBox.Text.Trim());
        var verificationMode = Enum.TryParse<SignatureVerificationTimeMode>(VerificationTimeChoice.SelectedValue as string, out var parsedMode)
            ? parsedMode
            : SignatureVerificationTimeMode.CurrentTime;
        var timestampUrlText = SignatureTimestampUrlBox.Text.Trim();
        var serverList = NormalizeServerList(_timestampServers, timestampUrlText);
        var signatures = new SignaturePreferences(
            SignatureVerifyOnOpenCheck.IsChecked == true,
            SignatureDigestChoice.SelectedItem as string ?? "SHA-256",
            Equals(SignatureFormatChoice.SelectedValue, "PKCS7"),
            SignatureDefaultReasonBox.Text.Trim(),
            SignatureDefaultLocationBox.Text.Trim(),
            timestampUrlText,
            verificationMode,
            serverList,
            IncludeTimestampOnSignCheck.IsChecked == true);
        var protectedViewMode = Enum.TryParse<ProtectedViewMode>(ProtectedViewModeChoice.SelectedValue as string, out var parsedPv)
            ? parsedPv
            : ProtectedViewMode.UntrustedOnly;
        var protectedView = new ProtectedViewSettings(
            protectedViewMode,
            _trustedFolders.ToArray(),
            _protectedView.TrustedFiles).Normalize();
        var fullScreen = new FullScreenPreferences(
            advanceSeconds,
            FullScreenLoopCheck.IsChecked == true,
            FullScreenClickCheck.IsChecked == true,
            FullScreenEscapeCheck.IsChecked == true);
        var colorManagement = new ColorManagementPreferences(
            WorkingRgbChoice.SelectedItem as string ?? "sRGB IEC61966-2.1",
            WorkingCmykChoice.SelectedItem as string ?? "U.S. Web Coated (SWOP) v2",
            WorkingGrayChoice.SelectedItem as string ?? "Gray Gamma 2.2",
            Enum.TryParse<ColorRenderingIntent>(RenderingIntentChoice.SelectedValue as string, out var intent)
                ? intent
                : ColorRenderingIntent.RelativeColorimetric,
            BlackPointCompCheck.IsChecked == true);
        var language = new LanguagePreferences(
            UiLanguageChoice.SelectedValue as string ?? "pt-BR",
            DefaultDocLanguageChoice.SelectedValue as string ?? "pt-BR",
            DefaultOcrLanguageChoice.SelectedValue as string ?? "por",
            UiDirectionChoice.SelectedValue as string ?? "Auto");
        var convert = new ConvertPreferences(
            ConvertImageFormatChoice.SelectedItem as string ?? "PNG",
            convertDpi,
            convertQuality,
            ConvertOfficeModeChoice.SelectedValue as string ?? "Fidelity",
            ConvertPreserveBookmarksCheck.IsChecked == true);
        var catalog = new CatalogPreferences(
            CatalogAutoUpdateCheck.IsChecked == true,
            CatalogIncludeNumbersCheck.IsChecked == true,
            catalogMaxWords,
            CatalogIgnoreShortWordsCheck.IsChecked == true);
        var measuring = new MeasuringPreferences((MeasurementSnap)MeasureSnap.SelectedIndex, radius,
            (string)CalibrationUnit.SelectedItem, precision);
        var search = new SearchPreferences(SearchCase.IsChecked == true, SearchWhole.IsChecked == true,
            SearchComments.IsChecked == true, SearchBookmarks.IsChecked == true, SearchSubfolders.IsChecked == true, limit);
        var spacing = ReadSpacing();
        if (!PageGridSettings.ValidSpacing(spacing))
        {
            Categories.SelectedItem = GridTab;
            var scale = PageGridSettings.PointsPerUnit(_spacingUnit);
            ShowError($"Informe um espaçamento equivalente a 0,1–1440 pt (até {1440 / scale:0.###} {IntervalUnit.Text}).");
            GridInterval.Focus();
            GridInterval.SelectAll();
            return;
        }
        var guideColor = Enum.Parse<GuideColor>((string)GuideChoice.SelectedValue);
        var grid = _initial.GridSettings;
        var reading = SpeechOptions.Read(_reading) with {
            Colors = Enum.Parse<PageReadingColors>((string)Palette.SelectedValue),
            TextSize = (int)ReadingSize.Value, ContentOrder = ContentOrder.IsChecked == true
        };
        var currentAuthor = string.IsNullOrWhiteSpace(_initial.CommentAuthor) ? Environment.UserName : _initial.CommentAuthor;
        var nextAuthor = string.IsNullOrWhiteSpace(CommentAuthorBox.Text) ? Environment.UserName : CommentAuthorBox.Text.Trim();
        bool currentKeepTool = _initial.KeepCommentTool?.ValueKind == System.Text.Json.JsonValueKind.True;
        bool nextKeepTool = KeepCommentToolCheck.IsChecked == true;
        bool nextConnector = ShowConnectorLinesCheck.IsChecked == true;
        bool nextBlockRisky = BlockRiskyAttachmentsCheck.IsChecked == true;
        if (!TryBuildUpdatedSchemaPreferences(out var updatedSchema, out var schemaError))
        {
            Categories.SelectedItem = SchemaTab;
            ShowError(schemaError ?? "Há valores inválidos na aba Esquema.");
            return;
        }
        if (!_history.SetDocumentPreferences(count == _initial.RecentCount ? null : count,
                seconds == _initial.RecoverySeconds ? null : seconds,
                layout == _display.Layout ? null : layout, zoom == _display.Zoom ? null : zoom,
                OverrideDisplay.IsChecked == _display.OverrideDocument ? null : OverrideDisplay.IsChecked,
                ShowShadows.IsChecked == _initial.ShowPageShadows ? null : ShowShadows.IsChecked,
                CaretEnabled.IsChecked == _initial.KeyboardCursor ? null : CaretEnabled.IsChecked,
                LetterShortcuts.IsChecked == _initial.SingleKeyTools ? null : LetterShortcuts.IsChecked,(_reading,reading),
                grid.Unit == _spacingUnit ? null : _spacingUnit, grid.SpacingPt == spacing ? null : spacing,
                grid.Color == guideColor ? null : guideColor,
                CleanOnClose.IsChecked == _initial.OfferSanitizedCopyOnClose ? null : CleanOnClose.IsChecked,
                CleanOnEmail.IsChecked == _initial.SanitizeEmailAttachment ? null : CleanOnEmail.IsChecked,
                SpellingChoice.SelectedValue is string code && code != _initial.Spelling.Language ? code : null,
                UnderlineSpelling.IsChecked == _initial.Spelling.Underline ? null : UnderlineSpelling.IsChecked,
                (_search, search), (_initial.Measuring, measuring),
                nextAuthor == currentAuthor ? null : nextAuthor,
                nextKeepTool == currentKeepTool ? null : nextKeepTool,
                nextConnector == _initial.ShowConnectorLines ? null : nextConnector,
                nextBlockRisky == _initial.TrustBlockRiskyAttachments ? null : nextBlockRisky,
                (_general, general), (_identity, identity), (_signatures, signatures), (_fullScreen, fullScreen),
                (_protectedView, protectedView), (_colorManagement, colorManagement), (_language, language),
                (_convert, convert), (_catalog, catalog)) ||
            !_history.SetSchemaPreferences(updatedSchema))
        {
            ShowError("Não foi possível gravar as preferências. Tente aplicar novamente.");
            return;
        }
        try { DialogResult = true; }
        catch (InvalidOperationException) { Close(); }
    }

    private OpeningZoom? ReadZoom()
    {
        var text = ZoomChoice.Text.Trim();
        foreach (var (mode, label) in FitLabels)
            if (text == label) return new(mode);
        if (text.EndsWith('%')) text = text[..^1].TrimEnd();
        if (!double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var value) &&
            !double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)) return null;
        var zoom = new OpeningZoom(PdfZoomMode.Free, value);
        return zoom.IsValid ? zoom : null;
    }

    private bool ReadNumber(TextBox input, int min, int max, out int value, TabItem? tab = null)
    {
        if (int.TryParse(input.Text, out value) && value >= min && value <= max) return true;
        Categories.SelectedItem = tab ?? DocumentsTab;
        ShowError($"Informe um número inteiro entre {min} e {max}.");
        input.Focus();
        input.SelectAll();
        return false;
    }

    private void RefreshTimestampServerList()
    {
        TimestampServerList.ItemsSource = _timestampServers.Select(p => new TimestampServerOption(p)).ToList();
        if (_timestampServers.Count > 0 && TimestampServerList.SelectedIndex < 0)
            TimestampServerList.SelectedIndex = Math.Max(0, _timestampServers.FindIndex(p => p.IsDefault));
    }

    private void RefreshTrustedFoldersList()
    {
        TrustedFoldersList.ItemsSource = _trustedFolders.ToList();
        if (_trustedFolders.Count > 0 && TrustedFoldersList.SelectedIndex < 0)
            TrustedFoldersList.SelectedIndex = 0;
    }

    private void AddTimestampServerClick(object sender, RoutedEventArgs e)
    {
        var url = SignatureTimestampUrlBox.Text.Trim();
        if (!TimestampServerProfile.IsValidUrl(url))
        {
            Categories.SelectedItem = SignaturesTab;
            ShowError("Informe uma URL HTTP ou HTTPS válida antes de adicionar o servidor.");
            SignatureTimestampUrlBox.Focus();
            SignatureTimestampUrlBox.SelectAll();
            return;
        }
        var name = string.IsNullOrWhiteSpace(TimestampServerNameBox.Text) ? url : TimestampServerNameBox.Text.Trim();
        var existingIdx = _timestampServers.FindIndex(s => string.Equals(s.Url, url, StringComparison.OrdinalIgnoreCase));
        if (existingIdx >= 0)
        {
            var wasDefault = _timestampServers[existingIdx].IsDefault;
            _timestampServers[existingIdx] = new TimestampServerProfile(name, url, wasDefault);
        }
        else
        {
            bool makeDefault = _timestampServers.Count == 0;
            _timestampServers.Add(new TimestampServerProfile(name, url, makeDefault));
        }
        ValidationMessage.Visibility = Visibility.Collapsed;
        TimestampServerNameBox.Clear();
        RefreshTimestampServerList();
        TimestampServerList.SelectedIndex = _timestampServers.FindIndex(s => string.Equals(s.Url, url, StringComparison.OrdinalIgnoreCase));
    }

    private void SetDefaultTimestampServerClick(object sender, RoutedEventArgs e)
    {
        if (TimestampServerList.SelectedItem is not TimestampServerOption selected) return;
        for (int i = 0; i < _timestampServers.Count; i++)
        {
            bool isTarget = string.Equals(_timestampServers[i].Url, selected.Profile.Url, StringComparison.OrdinalIgnoreCase);
            _timestampServers[i] = _timestampServers[i] with { IsDefault = isTarget };
        }
        SignatureTimestampUrlBox.Text = selected.Profile.Url;
        RefreshTimestampServerList();
        TimestampServerList.SelectedIndex = _timestampServers.FindIndex(s => s.IsDefault);
    }

    private void RemoveTimestampServerClick(object sender, RoutedEventArgs e)
    {
        if (TimestampServerList.SelectedItem is not TimestampServerOption selected) return;
        int idx = _timestampServers.FindIndex(s => string.Equals(s.Url, selected.Profile.Url, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;
        bool removedDefault = _timestampServers[idx].IsDefault;
        _timestampServers.RemoveAt(idx);
        if (removedDefault && _timestampServers.Count > 0)
        {
            _timestampServers[0] = _timestampServers[0] with { IsDefault = true };
            SignatureTimestampUrlBox.Text = _timestampServers[0].Url;
        }
        else if (removedDefault && string.Equals(SignatureTimestampUrlBox.Text.Trim(), selected.Profile.Url, StringComparison.OrdinalIgnoreCase))
        {
            SignatureTimestampUrlBox.Text = "";
        }
        RefreshTimestampServerList();
    }

    private void AddTrustedFolderClick(object sender, RoutedEventArgs e)
    {
        var raw = TrustedFolderBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(raw)) return;
        try
        {
            var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
            if (!_trustedFolders.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                _trustedFolders.Add(normalized);
            TrustedFolderBox.Clear();
            ValidationMessage.Visibility = Visibility.Collapsed;
            RefreshTrustedFoldersList();
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            Categories.SelectedItem = PrivacyTab;
            ShowError("Informe um caminho de pasta válido.");
            TrustedFolderBox.Focus();
        }
    }

    private void RemoveTrustedFolderClick(object sender, RoutedEventArgs e)
    {
        if (TrustedFoldersList.SelectedItem is not string folder) return;
        _trustedFolders.RemoveAll(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
        RefreshTrustedFoldersList();
    }

    private static IReadOnlyList<TimestampServerProfile> NormalizeServerList(
        List<TimestampServerProfile> servers,
        string activeUrl)
    {
        var result = new List<TimestampServerProfile>(servers);
        if (!string.IsNullOrWhiteSpace(activeUrl) && TimestampServerProfile.IsValidUrl(activeUrl))
        {
            int idx = result.FindIndex(s => string.Equals(s.Url, activeUrl, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                for (int i = 0; i < result.Count; i++)
                    result[i] = result[i] with { IsDefault = i == idx };
            }
            else if (result.Count == 0)
            {
                result.Add(new TimestampServerProfile("Servidor padrão", activeUrl, IsDefault: true));
            }
        }
        return result;
    }

    private void ShowError(string message)
    {
        ValidationMessage.Text = message;
        ValidationMessage.Visibility = Visibility.Visible;
    }
}
