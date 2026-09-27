namespace PDFStudio.Core.Editing;

/// <summary>Stages all edits in source-page order and publishes exactly once.</summary>
public sealed class DocumentSaveTransaction
{
    public void Save(string sourcePath, string outputPath,
        IReadOnlyList<TextEditPlan> plans, PageSequence? pages,
        IReadOnlyList<ScannedEditPatch> scanned, Action<string>? validate = null)
    {
        var destination = Path.GetFullPath(outputPath);
        var staged = Path.Combine(Path.GetDirectoryName(destination)!,
            $".pdfstudio-{Guid.NewGuid():N}.pdf");
        try
        {
            File.Copy(sourcePath, staged);
            var writer = new IncrementalPatchWriter();
            if (plans.Count > 0)
                GravadorComResgate.Aplicar(staged, input => writer.Apply(input, staged, plans));
            // OCR and image references still refer to the ORIGINAL page order.
            // Apply before page operations, so duplicates inherit the edited content.
            if (scanned.Count > 0)
                GravadorComResgate.Aplicar(staged, input => writer.ApplyScannedEdit(input, staged, scanned));
            if (pages is { HasChanges: true })
                GravadorComResgate.Aplicar(staged, input => writer.Apply(input, staged, [], pages));
            validate?.Invoke(staged);
            // Same-directory rename: no partial result is ever published.
            File.Move(staged, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(staged)) File.Delete(staged);
        }
    }
}
