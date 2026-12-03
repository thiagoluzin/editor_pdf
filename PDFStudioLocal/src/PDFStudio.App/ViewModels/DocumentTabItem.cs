using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.OCR;
using PDFStudio.Rendering;
using PDFStudio.Security;
using PDFStudio.Storage;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App.ViewModels;

internal sealed record PublishedRevisionState(string Destination, string RecoveryPath, FileStream Protection,
    bool PreserveHistory = true);

/// <summary>
/// Representa uma aba aberta no editor, encapsulando seu viewer, sessão de
/// edição contínua (<see cref="PdfDocumentSession"/>), índice de busca e metadados.
/// </summary>
public sealed class DocumentTabItem : ObservableObject
{
    private string _title = "Sem título";
    private string _filePath = string.Empty;
    private bool _isDirty;

    public DocumentTabItem(string filePath)
    {
        TabId = Guid.NewGuid().ToString("N");
        SyncMetadata(filePath, isDirty: false);
    }

    public string TabId { get; }
    internal System.Runtime.CompilerServices.ConditionalWeakTable<SessionSegment, DocumentOpenReport> SegmentReports { get; } = new();
    internal string? SearchRevision { get; set; }

    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    public string FilePath
    {
        get => _filePath;
        private set => SetProperty(ref _filePath, value);
    }

    public bool IsDirty
    {
        get => _isDirty;
        private set => SetProperty(ref _isDirty, value);
    }

    public PdfViewerViewModel? Viewer { get; internal set; }
    internal (long Length, DateTime ModifiedUtc)? LastFileStamp { get; set; }
    private string _diskChangeNotice = string.Empty;
    public bool HasDiskChange => DiskChangeNotice.Length > 0;
    public string DiskChangeNotice
    {
        get => _diskChangeNotice;
        internal set { if (SetProperty(ref _diskChangeNotice, value)) OnPropertyChanged(nameof(HasDiskChange)); }
    }
    internal string? JournaledText { get; set; }
    internal CancellationTokenSource? PreviewCancellation { get; set; }

    internal ThumbnailsViewModel? Thumbnails { get; set; }
    internal IPdfDocument? OcrDocument { get; set; }
    internal PdfDocumentSession? Session { get; set; }
    internal CommandStack? Stack { get; set; }
    internal PageSequence? Pages { get; set; }
    internal DocumentOpenReport? OpenReport { get; set; }
    internal SignatureInfo? Assinatura { get; set; }
    internal bool AssinaturaConfirmada { get; set; }
    internal string? AvisoCopiaEditavel { get; set; }
    internal string? LastKnownDiskSha256 { get; set; }
    internal DocumentSearchService? Search { get; set; }
    internal CancellationTokenSource? IndexCancellation { get; set; }
    internal Task IndexTask { get; set; } = Task.CompletedTask;
    internal Task ClassificationTask { get; set; } = Task.CompletedTask;
    internal CancellationTokenSource? ClassificationCancellation { get; set; }
    internal CancellationTokenSource? TriagemCancellation { get; set; }
    internal PageTriageDecision? TriagemAtual { get; set; }
    internal CancellationTokenSource? OcrCancellation { get; set; }
    internal PageClassification? CurrentPageClassification { get; set; }
    internal OcrAvailability? OcrDisponibilidade { get; set; }
    internal PublishedRevisionState? PublishedRevision { get; set; }
    internal MainViewModel.SaveOutcome LastSaveOutcome { get; set; }
    internal string SearchText { get; set; } = string.Empty;
    internal int? TargetPage { get; set; }
    internal bool IsDiagnosticsVisible { get; set; }
    internal bool IsClassifying { get; set; }
    internal bool IsIndexing { get; set; }
    internal string IndexProgress { get; set; } = string.Empty;
    internal IReadOnlyList<PDFStudio.ScannedEdit.ScannedPageEditState> ScannedStates { get; set; } = [];

    public void SyncMetadata(string? filePath, bool isDirty)
    {
        var path = filePath ?? string.Empty;
        FilePath = path;
        Title = string.IsNullOrWhiteSpace(path) ? "Sem título" : Path.GetFileName(path);
        IsDirty = isDirty;
    }
}
