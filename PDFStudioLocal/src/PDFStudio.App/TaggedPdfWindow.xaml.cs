using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Text;
using Microsoft.Win32;
using PDFStudio.Core.Compliance;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App;

public partial class TaggedPdfWindow : Window
{
    private readonly CancellationTokenSource _cancel = new();
    private readonly HashSet<string> _protectedPaths;
    private readonly string _document;
    private TaggedPdfSession? _session;
    private Task _work = Task.CompletedTask;
    private IReadOnlyList<TaggedPdfSession.Tag> _tags = [];
    private Dictionary<(int Object, int Generation, string Property), string> _edits = [];
    private Dictionary<(int Object, int Generation, string Property), string>? _undoneEdits;
    private int _draftPosition;
    private bool _loadingValue;
    private sealed record ContentItem(int Page, int Mcid, string Text)
    {
        public override string ToString() => $"Página {Page} · MCID {Mcid}";
    }
    public string? SavedPath { get; private set; }
    internal Task CurrentWork => _work;

    public TaggedPdfWindow(string source, string document, IEnumerable<string> openPaths) : this(source, document, openPaths, null) { }

    internal TaggedPdfWindow(string source, string document, IEnumerable<string> openPaths, Func<bool>? confirmDiscard)
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * 0.94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * 0.90);
        _document = document;
        _protectedPaths = openPaths.Append(source).Append(document).Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Property.ItemsSource = TaggedPdfSession.Properties;
        Property.SelectedIndex = 0;
        Loaded += (_, _) => Start(async () =>
        {
            _session = await Task.Run(() => new TaggedPdfSession(source), _cancel.Token);
            await Refresh();
        });
        Closing += (_, e) =>
        {
            if (SavedPath is null && (_edits.Count > 0 || _session?.CanUndo == true || !_work.IsCompleted) &&
                !(confirmDiscard?.Invoke() ?? (MessageBox.Show(this, "Fechar a revisão e descartar alterações pendentes?", Title,
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes))) e.Cancel = true;
        };
        Closed += async (_, _) =>
        {
            _cancel.Cancel();
            await _work;
            _session?.Dispose();
            _cancel.Dispose();
        };
    }

    private void Start(Func<Task> action)
    {
        if (_work.IsCompleted) _work = Run();
        async Task Run()
        {
            Controls.IsEnabled = false;
            Status.Text = "Processando o documento…";
            try { await action(); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Status.Text = ex.Message; }
            finally { Controls.IsEnabled = _session is not null; }
        }
    }

    private async Task Refresh(int? selected = null, int index = -1)
    {
        _tags = await _session!.ReadAsync(_cancel.Token);
        Tags.ItemsSource = _tags;
        Tags.SelectedItem = index >= 0 && index < _tags.Count ? _tags[index] :
            _tags.FirstOrDefault(t => t.Object == selected) ?? _tags.FirstOrDefault();
        if (Tags.SelectedItem is { } item) Tags.ScrollIntoView(item);
        UpdateHistoryButtons();
        Status.Text = _tags.Count == 0 ? "Sem tags de estrutura." : $"{_tags.Count} tags em ordem de leitura.";
        UpdateSelection();
        ClearReport();
    }

    private void Change(Func<TaggedPdfSession, Task> action, bool keepReadingPosition = false)
    {
        if (_session is not { } session) return;
        var id = (Tags.SelectedItem as TaggedPdfSession.Tag)?.Object;
        int readingPosition = keepReadingPosition ? Tags.SelectedIndex : -1;
        Start(async () =>
        {
            int position = session.UndoCount;
            try { await action(session); }
            finally
            {
                if (position != session.UndoCount) _undoneEdits = null;
                await Refresh(id,readingPosition);
            }
        });
    }

    private void AutoTag(object sender, RoutedEventArgs e) => Change(async s => { await ApplyDraftsAsync(); await s.AutoTagAsync(_cancel.Token); });
    private void EditRoles(object sender, RoutedEventArgs e) => Change(async session =>
    {
        var roles = await session.ReadRoleMapAsync(_cancel.Token);
        var editor = new StructureRolesWindow(roles) { Owner = this };
        if (editor.ShowDialog() == true)
        {
            await ApplyDraftsAsync();
            await session.SetRoleMapAsync(editor.Values,_cancel.Token);
        }
    });
    private void TagFields(object sender, RoutedEventArgs e) => Change(async s => { await ApplyDraftsAsync(); await s.TagFieldsAsync(_cancel.Token); });
    private void EditClasses(object sender, RoutedEventArgs e) => Change(async session =>
    {
        int index = Tags.SelectedIndex;
        var tags = _tags;
        if (_edits.Count != 0)
        {
            await ApplyDraftsAsync();
            tags = await session.ReadAsync(_cancel.Token);
        }
        var selected = index >= 0 && index < tags.Count ? tags[index] : null;
        var map = await session.ReadClassMapAsync(selected,_cancel.Token);
        var dialog = new StructureClassesWindow(map,selected?.Display.Trim()) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is { } change)
            await session.EditClassAsync(map,change,_cancel.Token);
    }, keepReadingPosition: true);
    private void MarkArtifact(object sender, RoutedEventArgs e)
    {
        if (Tags.SelectedItem is TaggedPdfSession.Tag tag)
            Change(async s => { await ApplyDraftsAsync(); await s.MarkArtifactAsync(tag, _cancel.Token); });
    }
    private void EditTable(object sender, RoutedEventArgs e) => Change(async session =>
    {
        int index = Tags.SelectedIndex;
        var tags = _tags;
        if (_edits.Count != 0)
        {
            await ApplyDraftsAsync();
            tags = await session.ReadAsync(_cancel.Token);
        }
        var editor = await session.ReadTablesAsync(tags,_cancel.Token);
        if (editor.Cells.Count == 0) throw new InvalidOperationException("Nenhuma célula de tabela marcada foi encontrada no documento.");
        var references = editor.Cells.Select(c => c.Reference).ToHashSet();
        var byReference = tags.ToDictionary(t => $"{t.Object} {t.Generation} R");
        string? selected = null;
        var current = index >= 0 && index < tags.Count ? tags[index] : null;
        var seen = new HashSet<int>();
        while (current != null && seen.Add(current.Object))
        {
            string reference = $"{current.Object} {current.Generation} R";
            if (references.Contains(reference)) { selected = reference; break; }
            if (current.Type is "Table" or "TR") break;
            current = byReference.GetValueOrDefault($"{current.Parent} {current.ParentGeneration ?? 0} R");
        }
        selected ??= tags.Skip(Math.Max(0,index)).Select(t => $"{t.Object} {t.Generation} R").FirstOrDefault(references.Contains);
        var dialog = new TaggedTableWindow(editor,selected, async (id,token) =>
        {
            var content = await session.ContentAsync(byReference[id],token);
            return string.Join(Environment.NewLine,content["content"]!.AsArray().Select(c => (string?)c!["text"]).Where(s => !string.IsNullOrWhiteSpace(s)));
        }) { Owner = this };
        bool apply = dialog.ShowDialog() == true;
        await dialog.Reading;
        if (apply && dialog.Result is { } result)
            await session.EditCellAsync(editor,result,_cancel.Token);
        else if (apply && dialog.ConvertToBlocks is { } table)
            await session.ConvertLayoutTableAsync(table,_cancel.Token);
    }, keepReadingPosition: true);
    private void UpdateHistoryButtons()
    {
        UndoButton.IsEnabled = _edits.Count > 0 || _session?.CanUndo == true;
        RedoButton.IsEnabled = _edits.Count == 0 && (_session?.CanRedo == true ||
            (_undoneEdits is not null && _session?.UndoCount == _draftPosition));
    }
    private void Undo(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        if (_edits.Count > 0)
        {
            _undoneEdits = _edits;
            _edits = [];
            _draftPosition = _session.UndoCount;
            UpdateSelection();
            UpdateHistoryButtons();
        }
        else NavigateHistory(false);
    }
    private void Redo(object sender, RoutedEventArgs e)
    {
        if (_undoneEdits is not null && _session?.UndoCount == _draftPosition)
        {
            _edits = _undoneEdits;
            _undoneEdits = null;
            UpdateSelection();
            UpdateHistoryButtons();
        }
        else NavigateHistory(true);
    }
    private void NavigateHistory(bool forward)
    {
        if (_session is not { } session) return;
        var selected = (Tags.SelectedItem as TaggedPdfSession.Tag)?.Object;
        Start(() =>
        {
            if (forward) session.Redo(); else session.Undo();
            return Refresh(selected);
        });
    }
    private void OnTagChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Tabs.SelectedItem == ContentTab) Tabs.SelectedIndex = 0;
        ContentItems.ItemsSource = null;
        ContentPreview.Source = null;
        TagContent.Clear();
        ContentTab.Visibility = Visibility.Collapsed;
        UpdateSelection();
    }
    private void OnPropertyChanged(object sender, SelectionChangedEventArgs e) => UpdateSelection();

    private TaggedPdfSession.Tag? Sibling(TaggedPdfSession.Tag tag, int direction)
    {
        var peers = _tags.Where(t => t.Parent == tag.Parent && t.ParentGeneration == tag.ParentGeneration && t.Depth == tag.Depth).ToList();
        var index = peers.IndexOf(tag) + direction;
        return index >= 0 && index < peers.Count ? peers[index] : null;
    }
    private void UpdateSelection()
    {
        var tag = Tags.SelectedItem as TaggedPdfSession.Tag;
        var key = Property.SelectedValue as string;
        _loadingValue = true;
        try
        {
            Value.Text = tag is null || key is null ? "" :
                _edits.GetValueOrDefault((tag.Object, tag.Generation, key), (string?)tag.Properties[key] ?? "");
        }
        finally { _loadingValue = false; }
        Up.IsEnabled = tag is not null && Sibling(tag, -1) is not null;
        ContentButton.IsEnabled = tag is not null;
        ArtifactButton.IsEnabled = tag is not null && !_tags.Any(t => t.Parent == tag.Object && t.ParentGeneration == tag.Generation);
        Down.IsEnabled = tag is not null && Sibling(tag, 1) is not null;
        ApplyButton.IsEnabled = Value.IsEnabled = tag is not null && key is not null;
    }
    private void OnValueEdited(object sender, TextChangedEventArgs e)
    {
        if (_loadingValue || Tags?.SelectedItem is not TaggedPdfSession.Tag tag || Property.SelectedValue is not string key) return;
        var id = (tag.Object, tag.Generation, key);
        if (Value.Text == ((string?)tag.Properties[key] ?? "")) _edits.Remove(id);
        else _edits[id] = Value.Text;
        _undoneEdits = null;
        UpdateHistoryButtons();
    }
    private void SetProperty(object sender, RoutedEventArgs e)
    {
        if (Tags.SelectedItem is TaggedPdfSession.Tag tag && Property.SelectedValue is string key)
            Change(async s =>
            {
                await s.SetAsync(tag, key, Value.Text, _cancel.Token);
                _edits.Remove((tag.Object, tag.Generation, key));
            });
    }
    private void Earlier(object sender, RoutedEventArgs e) => Move(-1);
    private void Later(object sender, RoutedEventArgs e) => Move(1);
    private void Move(int direction)
    {
        if (Tags.SelectedItem is TaggedPdfSession.Tag tag && Sibling(tag, direction) is { } anchor)
            Change(async s => { await ApplyDraftsAsync(); await s.MoveAsync(tag, anchor, direction < 0, _cancel.Token); });
    }

    private void ShowContent(object sender, RoutedEventArgs e)
    {
        if (Tags.SelectedItem is not TaggedPdfSession.Tag tag) return;
        Start(async () =>
        {
            var result = await _session!.ContentAsync(tag, _cancel.Token);
            var items = result["content"]!.AsArray().Select(entry =>
                new ContentItem((int)entry!["page"]!, (int)entry["mcid"]!, (string?)entry["text"] ?? "")).ToArray();
            ContentItems.ItemsSource = items;
            ContentItems.SelectedIndex = items.Length == 0 ? -1 : 0;
            ContentTab.Visibility = Visibility.Visible;
            Tabs.SelectedItem = ContentTab;
            await RenderContentAsync();
            Status.Text = $"Conteúdo de {tag.Display.Trim()}";
        });
    }
    private void ContentSelected(object sender, SelectionChangedEventArgs e)
    {
        if (Tabs.SelectedItem == ContentTab && ContentItems.SelectedItem is ContentItem) Start(RenderContentAsync);
    }
    private async Task RenderContentAsync()
    {
        ContentPreview.Source = null;
        if (ContentItems.SelectedItem is not ContentItem item)
        {
            TagContent.Text = "Esta tag não contém trechos marcados diretamente.";
            return;
        }
        TagContent.Text = item.Text.Length > 0 ? item.Text : "Sem texto extraível.";
        var path = _session!.CurrentRevisionPath;
        var token = _cancel.Token;
        ContentPreview.Source = await Task.Run(() =>
        {
            using var bitmap = PdfiumDocumentService.RenderThumbnail(path, item.Page - 1, 1152, false, token);
            return SkiaBitmapConverter.ToBitmapSource(bitmap);
        }, token);
        Status.Text = item.ToString();
    }
    private void Check(object sender, RoutedEventArgs e) => Start(() => ShowReport(false));
    private void FindUntagged(object sender, RoutedEventArgs e) => Start(() => ShowReport(true));
    private sealed record EncodingLocation(CharacterMappingFinding Finding)
    {
        public string Label => $"Página {Finding.Page} · {Finding.Font} ({Finding.Count})";
    }
    private void ClearReport()
    {
        Report.Clear();
        EncodingLocations.Visibility = Visibility.Collapsed;
        EncodingIssues.ItemsSource = null;
    }
    private void ShowEncodingIssue(object sender, RoutedEventArgs e)
    {
        if (EncodingIssues.SelectedItem is not EncodingLocation row || _session == null) return;
        Start(async () =>
        {
            var finding = row.Finding;
            string title = finding.FirstBounds.HasValue ? "Primeira ocorrência destacada" : "Conferir codificação";
            var window = new AttachmentPreviewWindow($"{title} · {finding.Font}",_session.CurrentRevisionPath,
                finding.Page - 1,highlight: finding.FirstBounds) { Owner = this };
            window.ShowDialog();
            await window.Cleanup;
            Status.Text = row.Label;
        });
    }
    private async Task ShowReport(bool untaggedOnly)
    {
        var session = _session!;
        IReadOnlyList<int>? pages = null;
        string pageRange = CheckPages.Text;
        ClearReport();
        if ((untaggedOnly || _edits.Count != 0) && !string.IsNullOrWhiteSpace(pageRange))
        {
            var path = session.CurrentRevisionPath;
            int count = await Task.Run(() => { using var pdf = new PdfiumDocumentService().Open(path); return pdf.PageCount; }, _cancel.Token);
            var parsed = PDFStudio.Core.Split.PageRangeParser.Parse(pageRange, count);
            if (parsed.HasErrors) throw new ArgumentException(parsed.Errors[0].Message);
            pages = parsed.Pages;
        }
        if (_edits.Count != 0)
        {
            int selected = Tags.SelectedIndex;
            await ApplyDraftsAsync();
            await Refresh(index: selected);
        }
        var audit = untaggedOnly ? null : await PdfAccessibilityAudit.CheckFileAsync(session.CurrentRevisionPath, null, pageRange, _cancel.Token);
        var report = audit?.Report ?? await session.FindUntaggedAsync(_cancel.Token, pages);
        if (audit?.Locations is { Count: > 0 } locations)
        {
            EncodingIssues.ItemsSource = locations.Select(f => new EncodingLocation(f)).ToArray();
            EncodingIssues.SelectedIndex = 0;
            EncodingLocations.Visibility = Visibility.Visible;
        }
        Report.Text = FormatReport(report, untaggedOnly);
        Status.Text = FormatCounts(report);
    }

    internal static string FormatCounts(System.Text.Json.Nodes.JsonObject report) =>
        $"{report["passed"]} aprovados · {report["failed"]} falhas · {report["manual"]} para revisão manual";

    internal static string FormatReport(System.Text.Json.Nodes.JsonObject report, bool untaggedOnly = false)
    {
        var text = new StringBuilder();
        foreach (var rule in report["results"]!.AsArray())
        {
            if (untaggedOnly && (string?)rule!["status"] == "skipped") continue;
            var state = (string?)rule!["status"] switch { "passed" => "Aprovado", "failed" => "Falhou", "manual" => "Revisão manual", _ => "Ignorado" };
            var name = (string?)rule["rule"] switch
            {
                "tagged-content" => "Conteúdo das páginas",
                "tagged-annotations" => "Anotações e links",
                "tagged-form-fields" => "Campos de formulário",
                "character-encoding" => "Codificação de caracteres",
                "permission-flag" => "Permissão para leitura assistiva",
                _ => (string?)rule["name"]
            };
            text.AppendLine($"{state} · {name}");
            foreach (var finding in rule["findings"]!.AsArray())
            {
                var page = finding!["page"];
                string message = (string?)finding["message"] ?? "";
                if ((string?)rule["rule"] == "character-encoding" && page != null)
                {
                    string suffix = $" on page {page} doesn't map its characters to Unicode";
                    if (message.StartsWith("Font ",StringComparison.Ordinal) && message.EndsWith(suffix,StringComparison.Ordinal))
                        message = $"Não foi possível confirmar a codificação Unicode declarada pela fonte {message[5..^suffix.Length]}.";
                }
                text.AppendLine(page != null ? $"   Página {page} · {message}" : $"   {message}");
            }
        }
        return text.ToString();
    }

    private async void SaveCopy(object sender, RoutedEventArgs e)
    {
        var picker = new SaveFileDialog { Filter = "Arquivo PDF|*.pdf", DefaultExt = ".pdf", AddExtension = true, OverwritePrompt = true,
            InitialDirectory = Path.GetDirectoryName(_document), FileName = Path.GetFileNameWithoutExtension(_document) + "-acessivel.pdf" };
        if (picker.ShowDialog(this) != true) return;
        Start(() => SaveCopyToAsync(picker.FileName));
        await _work;
        if (SavedPath is not null && IsVisible) DialogResult = true;
    }

    private async Task ApplyDraftsAsync()
    {
        if (_edits.Count == 0) return;
        var changes = new List<(TaggedPdfSession.Tag, string, string)>();
        foreach (var (id, value) in _edits)
        {
            var target = _tags.FirstOrDefault(t => t.Object == id.Object && t.Generation == id.Generation) ??
                throw new InvalidOperationException("Refaça a alteração de estrutura antes de gravar as propriedades pendentes.");
            changes.Add((target, id.Property, value));
        }
        await _session!.SetPropertiesAsync(changes, _cancel.Token);
        _edits.Clear();
        _undoneEdits = null;
        UpdateHistoryButtons();
    }

    internal async Task SaveCopyToAsync(string path)
    {
        if (_protectedPaths.Contains(Path.GetFullPath(path))) throw new IOException("Escolha um nome diferente dos documentos abertos.");
        if (_edits.Count > 0)
        {
            await ApplyDraftsAsync();
            await Refresh((Tags.SelectedItem as TaggedPdfSession.Tag)?.Object);
        }
        await _session!.SaveCopyAsync(path, _cancel.Token);
        SavedPath = path;
    }
}
