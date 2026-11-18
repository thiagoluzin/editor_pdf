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
        bool writeOutlines = false)
    {
        var destination = Path.GetFullPath(outputPath);
        var id = Guid.NewGuid().ToString("N");
        var staged = Path.Combine(Path.GetDirectoryName(destination)!,
            $".pdfstudio-{id}.pdf");
        var journal = Path.Combine(_recovery.DirectoryPath, id + ".json");
        try
        {
            using var publication = new ProtectedPdfPublication(destination, expectedDestinationSha256);
            File.Copy(sourcePath, staged);
            var writer = new IncrementalPatchWriter();
            if (plans.Count > 0)
                GravadorComResgate.Aplicar(staged, input => writer.Apply(input, staged, plans, null, permitirPerdaDeAssinatura), null, permitirPerdaDeAssinatura);
            if ((overlayPages is { Count: > 0 } && overlayPages.Any(p => p.Annotations.Count > 0 || p.FormFields.Any(f => f.IsModified))) || writeOutlines)
                GravadorComResgate.Aplicar(staged, input => writer.ApplyPageOverlaysAndOutlines(input, staged, overlayPages ?? [], bookmarks, writeOutlines, permitirPerdaDeAssinatura), null, permitirPerdaDeAssinatura);
            // OCR and image references still refer to the ORIGINAL page order.
            // Apply before page operations, so duplicates inherit the edited content.
            if (scanned.Count > 0)
                GravadorComResgate.Aplicar(staged, input => writer.ApplyScannedEdit(input, staged, scanned, permitirPerdaDeAssinatura), null, permitirPerdaDeAssinatura);
            if (pages is { HasChanges: true })
                GravadorComResgate.Aplicar(staged, input => writer.Apply(input, staged, [], pages, permitirPerdaDeAssinatura), null, permitirPerdaDeAssinatura);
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
}
