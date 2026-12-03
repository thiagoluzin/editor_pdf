namespace PDFStudio.Core.Editing;

internal enum PublicationCheckpoint { Prepared, BackupCreated, BeforeInstall, Installed }

/// <summary>Stages all edits in source-page order and publishes exactly once.</summary>
public sealed class DocumentSaveTransaction
{
    internal Action? BeforeInstallForTest;
    internal Action<PublicationCheckpoint>? CheckpointForTest;
    private readonly PublicationRecovery _recovery;

    public DocumentSaveTransaction(string? recoveryDirectory = null) => _recovery = new PublicationRecovery(recoveryDirectory);
    public void Save(string sourcePath, string outputPath,
        IReadOnlyList<TextEditPlan> plans, PageSequence? pages,
        IReadOnlyList<ScannedEditPatch> scanned, Action<string>? validate = null,
        string? expectedDestinationSha256 = null,
        bool permitirPerdaDeAssinatura = false,
        IReadOnlyList<PDFStudio.DocumentModel.PageModel>? overlayPages = null,
        IReadOnlyList<PDFStudio.DocumentModel.PdfBookmarkNode>? bookmarks = null,
        bool writeOutlines = false,
        Action<string, IReadOnlyList<string>>? publishRedactions = null,
        Action<string>? transformRevision = null)
    {
        var destination = Path.GetFullPath(outputPath);
        var id = Guid.NewGuid().ToString("N");
        var staged = Path.Combine(Path.GetDirectoryName(destination)!,
            $".pdfstudio-{id}.pdf");
        var journal = Path.Combine(_recovery.DirectoryPath, id + ".json");
        try
        {
            using var publication = new ProtectedPdfPublication(destination, expectedDestinationSha256);
            ApplyToCopy(staged, plans, pages, scanned, permitirPerdaDeAssinatura, overlayPages, bookmarks, writeOutlines, publishRedactions, sourcePath);
            transformRevision?.Invoke(staged);
            validate?.Invoke(staged);
            // Same-directory rename: no partial result is ever published.
            publication.Publish(staged, id, _recovery, BeforeInstallForTest, CheckpointForTest);
        }
        finally
        {
            // A durable intent owns the staged revision until recovery resolves it.
            if (!File.Exists(journal) && File.Exists(staged)) File.Delete(staged);
        }
    }

    internal static void ApplyToCopy(string staged, IReadOnlyList<TextEditPlan> plans, PageSequence? pages,
        IReadOnlyList<ScannedEditPatch> scanned, bool permitirPerdaDeAssinatura,
        IReadOnlyList<PDFStudio.DocumentModel.PageModel>? overlayPages,
        IReadOnlyList<PDFStudio.DocumentModel.PdfBookmarkNode>? bookmarks, bool writeOutlines,
        Action<string, IReadOnlyList<string>>? publishRedactions, string? initialSource = null)
    {
        var writer = new IncrementalPatchWriter();
        string source = initialSource ?? staged;
        void Write(Action<string> operation)
        {
            GravadorComResgate.Aplicar(source, operation, null, permitirPerdaDeAssinatura);
            source = staged;
        }
        if (plans.Count > 0)
            Write(input => writer.Apply(input, staged, plans, null, permitirPerdaDeAssinatura));
        if ((overlayPages is { Count: > 0 } && overlayPages.Any(p => p.HasOverlayChanges)) || writeOutlines)
            Write(input => writer.ApplyPageOverlaysAndOutlines(input, staged, overlayPages ?? [], bookmarks, writeOutlines, permitirPerdaDeAssinatura));
        // OCR and image references still refer to the ORIGINAL page order.
        // Apply before page operations, so duplicates inherit the edited content.
        if (scanned.Count > 0)
            Write(input => writer.ApplyScannedEdit(input, staged, scanned, permitirPerdaDeAssinatura));
        if (pages is { HasChanges: true })
            Write(input => writer.Apply(input, staged, [], pages, permitirPerdaDeAssinatura));
        if (source != staged) File.Copy(source, staged);
        RewriteMarkedRevision(staged, overlayPages, publishRedactions);
    }

    internal static void RewriteMarkedRevision(string path, IReadOnlyList<PDFStudio.DocumentModel.PageModel>? pages,
        Action<string, IReadOnlyList<string>>? rewrite)
    {
        var marks = pages?.SelectMany(p => p.Annotations)
            .Where(a => a.Kind == PDFStudio.DocumentModel.PdfAnnotationKind.Redaction).ToList();
        if (marks is not { Count: > 0 }) return;
        if (rewrite is null || marks.Any(a => a.RedactedTerms.Count == 0))
            throw new InvalidOperationException("Publicação cancelada. A remoção dos termos precisa ser verificada.");
        rewrite(path, marks.SelectMany(a => a.RedactedTerms).Distinct().ToArray());
    }
}
