using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Representa a sessão viva de um documento PDF aberto no editor.
/// Mantém o arquivo base de cada segmento de salvamento, materializa revisões
/// temporárias de trabalho para prévia ao vivo no canvas sem tocar no original
/// e preserva <see cref="CommandStack"/> entre múltiplos salvamentos para que
/// <c>Ctrl+Z</c> e <c>Ctrl+Y</c> funcionem continuamente antes e depois de salvar.
/// </summary>
public sealed class PdfDocumentSession : IDisposable
{
    private readonly object _revisionLock = new();
    private readonly string _sessionDir;
    private readonly List<SessionSegment> _pastSegments = [];
    private readonly Stack<SessionSegment> _redoSegments = [];

    private long _nextFileSeq;
    private long _nextSegmentId;
    private long _diskSavedSegmentId;
    private string? _lastPreviewFile;
    private bool _disposed;

    public PdfDocumentSession(string editableSourcePath, string displayFilePath, CommandStack? initialStack = null, bool immutableSource = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(editableSourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayFilePath);

        _sessionDir = Path.Combine(Path.GetTempPath(), "PDFStudioLocal", "sessions", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_sessionDir);

        DisplayFilePath = displayFilePath;
        var initialBaseline = CopyToSessionBaseline(editableSourcePath, immutableSource);
        ActiveSegment = new SessionSegment(
            _nextSegmentId++,
            initialBaseline,
            initialStack ?? new CommandStack());
        _diskSavedSegmentId = ActiveSegment.SegmentId;
    }

    /// <summary>Identificador estável desta sessão viva (para journal de recuperação).</summary>
    public string SessionId { get; } = Guid.NewGuid().ToString("N");

    /// <summary>Caminho de exibição/destino atual do documento.</summary>
    public string DisplayFilePath { get; private set; }

    /// <summary>Segmento ativo no momento (entre o último checkpoint e o próximo).</summary>
    public SessionSegment ActiveSegment { get; private set; }

    /// <summary>Pilha de comandos do segmento ativo.</summary>
    public CommandStack ActiveStack => ActiveSegment.Stack;

    /// <summary>Caminho do PDF base do segmento ativo (nunca é o arquivo do usuário em uso).</summary>
    public string ActiveBaselinePath => ActiveSegment.BaselinePdfPath;

    /// <summary>
    /// Verdadeiro quando o estado atual difere do arquivo atualmente gravado em disco
    /// (seja por edições no segmento atual ou por ter desfeito além do último salvamento).
    /// </summary>
    public bool IsDirtyRelativeToDisk =>
        ActiveSegment.SegmentId != _diskSavedSegmentId || ActiveSegment.Stack.IsDirtySinceSave;

    /// <summary>Verdadeiro quando existe comando para desfazer (no segmento atual ou em anteriores).</summary>
    public bool CanUndo =>
        ActiveSegment.Stack.UndoCount > 0 || ActiveSegment.EntryEdit is not null ||
        _pastSegments.Any(static s => s.Stack.UndoCount > 0 || s.EntryEdit is not null);

    /// <summary>Verdadeiro quando existe comando para refazer (no segmento atual ou em posteriores).</summary>
    public bool CanRedo =>
        ActiveSegment.Stack.RedoCount > 0 || _redoSegments.Count > 0;

    /// <summary>Descrição legível do próximo comando de Desfazer, inclusive através de um salvamento.</summary>
    public string? NextUndoDescription
    {
        get
        {
            if (ActiveSegment.Stack.UndoCount > 0)
            {
                return ActiveSegment.Stack.NextUndoDescription;
            }

            if (ActiveSegment.EntryEdit is { } edit) return edit;
            for (var i = _pastSegments.Count - 1; i >= 0; i--)
            {
                if (_pastSegments[i].Stack.UndoCount > 0)
                {
                    return _pastSegments[i].Stack.NextUndoDescription;
                }
                if (_pastSegments[i].EntryEdit is { } previous) return previous;
            }

            return null;
        }
    }

    /// <summary>Descrição legível do próximo comando de Refazer.</summary>
    public string? NextRedoDescription
    {
        get
        {
            if (ActiveSegment.Stack.RedoCount > 0)
            {
                return ActiveSegment.Stack.NextRedoDescription;
            }

            foreach (var next in _redoSegments)
                if ((next.EntryEdit ?? next.Stack.NextRedoDescription) is { } description) return description;
            return null;
        }
    }

    /// <summary>Limpa qualquer redo futuro quando uma nova edição acontece após cruzar um salvamento.</summary>
    public void InvalidateFutureCheckpoints() => _redoSegments.Clear();

    public IReadOnlyList<string> UndoHistory()
    {
        var descriptions = new List<string>();
        void AddSegment(SessionSegment segment)
        {
            descriptions.AddRange(segment.Stack.UndoDescriptions);
            if (segment.EntryEdit is { } edit) descriptions.Add(edit);
        }
        AddSegment(ActiveSegment);
        for (int i = _pastSegments.Count - 1; i >= 0; i--) AddSegment(_pastSegments[i]);
        return descriptions;
    }

    /// <summary>
    /// Materializa uma revisão temporária de prévia com os planos sujos sobre
    /// <see cref="ActiveBaselinePath"/>, sem alterar o arquivo original em disco.
    /// Quando <paramref name="plans"/> está vazio, devolve o próprio arquivo base.
    /// </summary>
    public string MaterializeWorkingRevision(
        IReadOnlyList<TextEditPlan> plans,
        bool allowSignatureLoss = true,
        IReadOnlyList<PageModel>? overlayPages = null,
        PageSequence? pageSequence = null,
        Action<string, IReadOnlyList<string>>? publishRedactions = null,
        IReadOnlyList<ScannedEditPatch>? scanned = null, IReadOnlyList<PdfBookmarkNode>? bookmarks = null)
    {
        ArgumentNullException.ThrowIfNull(plans);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var hasOverlays = overlayPages is { Count: > 0 } && overlayPages.Any(p => p.HasOverlayChanges);
        var hasPageChanges = pageSequence is { HasChanges: true };

        lock (_revisionLock)
        {
            if (plans.Count == 0 && !hasOverlays && !hasPageChanges && scanned is not { Count: > 0 } && bookmarks is null)
            {
                TryDeleteFile(_lastPreviewFile);
                _lastPreviewFile = null;
                return ActiveSegment.BaselinePdfPath;
            }

            var previewPath = Path.Combine(_sessionDir, $"preview_{Interlocked.Increment(ref _nextFileSeq)}.pdf");
            try
            {
                DocumentSaveTransaction.ApplyToCopy(previewPath, plans, pageSequence, scanned ?? [], allowSignatureLoss,
                    overlayPages, bookmarks, bookmarks is not null, publishRedactions, ActiveSegment.BaselinePdfPath);
            }
            catch
            {
                TryDeleteFile(previewPath);
                throw;
            }
            TryDeleteFile(_lastPreviewFile);
            _lastPreviewFile = previewPath;
            return previewPath;
        }
    }

    /// <summary>
    /// Consolida um salvamento bem-sucedido preservando o segmento anterior no histórico
    /// de Desfazer e abrindo um novo segmento limpo alinhado ao arquivo salvo.
    /// </summary>
    public SessionSegment CommitSaveCheckpoint(
        string savedEditableSourcePath,
        string newDisplayFilePath,
        PdfDocumentModel? preSaveModel,
        PageSequence? preSavePages,
        CommandStack? nextStack = null, bool immutableSource = false, bool published = true, string? entryEdit = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(savedEditableSourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(newDisplayFilePath);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var nextBaseline = CopyToSessionBaseline(savedEditableSourcePath, immutableSource);

        ActiveSegment.Model = preSaveModel ?? ActiveSegment.Model;
        ActiveSegment.Pages = preSavePages ?? ActiveSegment.Pages;
        if (published) ActiveSegment.Stack.MarkSaved();

        _pastSegments.Add(ActiveSegment);
        _redoSegments.Clear();

        DisplayFilePath = newDisplayFilePath;
        ActiveSegment = new SessionSegment(
            _nextSegmentId++,
            nextBaseline,
            nextStack ?? new CommandStack()) { EntryEdit = entryEdit };
        if (published) _diskSavedSegmentId = ActiveSegment.SegmentId;

        lock (_revisionLock)
        {
            TryDeleteFile(_lastPreviewFile);
            _lastPreviewFile = null;
        }

        return ActiveSegment;
    }

    /// <summary>
    /// Executa um passo de Desfazer, cruzando automaticamente para o segmento
    /// pré-salvamento anterior quando a pilha atual já chegou ao início.
    /// </summary>
    public SessionStepResult Undo()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (ActiveSegment.Stack.UndoCount > 0)
        {
            ActiveSegment.Stack.Undo();
            return new SessionStepResult(Executed: true, SwitchedSegment: false, ActiveSegment);
        }

        while (_pastSegments.Count > 0)
        {
            var previous = _pastSegments[^1];
            _pastSegments.RemoveAt(_pastSegments.Count - 1);

            bool undoEntry = ActiveSegment.EntryEdit != null;
            _redoSegments.Push(ActiveSegment);
            ActiveSegment = previous;
            if (undoEntry) return new(true, true, ActiveSegment);
            if (previous.Stack.UndoCount == 0) continue;
            ActiveSegment.Stack.Undo();
            return new SessionStepResult(Executed: true, SwitchedSegment: true, ActiveSegment);
        }

        return new SessionStepResult(Executed: false, SwitchedSegment: false, ActiveSegment);
    }

    /// <summary>
    /// Executa um passo de Refazer, cruzando de volta para o segmento pós-salvamento
    /// quando todas as alterações do segmento anterior foram refeitas.
    /// </summary>
    public SessionStepResult Redo()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (ActiveSegment.Stack.RedoCount > 0)
        {
            ActiveSegment.Stack.Redo();

            var switched = false;
            if (ActiveSegment.Stack.RedoCount == 0
                && !ActiveSegment.Stack.IsDirtySinceSave
                && _redoSegments.Count > 0 && _redoSegments.Peek().EntryEdit is null)
            {
                _pastSegments.Add(ActiveSegment);
                ActiveSegment = _redoSegments.Pop();
                switched = true;
            }

            return new SessionStepResult(Executed: true, SwitchedSegment: switched, ActiveSegment);
        }

        while (_redoSegments.Count > 0)
        {
            _pastSegments.Add(ActiveSegment);
            ActiveSegment = _redoSegments.Pop();
            if (ActiveSegment.EntryEdit is not null)
            {
                // A save immediately after a paste represents the same visible revision.
                while (ActiveSegment.Stack.RedoCount == 0 && _redoSegments.TryPeek(out var saved) && saved.EntryEdit is null)
                {
                    _pastSegments.Add(ActiveSegment);
                    ActiveSegment = _redoSegments.Pop();
                }
                return new(true, true, ActiveSegment);
            }
            if (ActiveSegment.Stack.RedoCount > 0)
            {
                ActiveSegment.Stack.Redo();
            }
            else if (_redoSegments.Count > 0) continue;

            return new SessionStepResult(Executed: true, SwitchedSegment: true, ActiveSegment);
        }

        return new SessionStepResult(Executed: false, SwitchedSegment: false, ActiveSegment);
    }

    private string CopyToSessionBaseline(string sourcePath, bool immutableSource)
    {
        var path = Path.Combine(_sessionDir, $"rev_{Interlocked.Increment(ref _nextFileSeq)}.pdf");
        if (!immutableSource || !ImmutableRevisionFile.TryLink(sourcePath, path)) File.Copy(sourcePath, path);
        return path;
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            if (Directory.Exists(_sessionDir))
            {
                Directory.Delete(_sessionDir, recursive: true);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Segmento de estado do documento entre dois salvamentos consecutivos.</summary>
public sealed class SessionSegment
{
    public SessionSegment(long segmentId, string baselinePdfPath, CommandStack stack)
    {
        SegmentId = segmentId;
        BaselinePdfPath = baselinePdfPath;
        Stack = stack;
    }

    public long SegmentId { get; }
    public string BaselinePdfPath { get; }
    internal string? EntryEdit { get; init; }
    public CommandStack Stack { get; }
    public PdfDocumentModel? Model { get; set; }
    public PageSequence? Pages { get; set; }
    public int BaselinePageCount { get; set; }
    public IReadOnlyList<Pdf.PdfSize> BaselinePageSizes { get; set; } = [];
    public IReadOnlyDictionary<int, string> BaselinePageLabels { get; set; } = new Dictionary<int, string>();
    public IReadOnlyList<PdfBookmarkNode> OriginalBookmarks { get; set; } = [];
    public IReadOnlyList<PdfBookmarkNode>? EditedBookmarks { get; internal set; }
}

/// <summary>Resultado de um passo de <see cref="PdfDocumentSession.Undo"/> ou <see cref="PdfDocumentSession.Redo"/>.</summary>
public readonly record struct SessionStepResult(bool Executed, bool SwitchedSegment, SessionSegment ActiveSegment);
