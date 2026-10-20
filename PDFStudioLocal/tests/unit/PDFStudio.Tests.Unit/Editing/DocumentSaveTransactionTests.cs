using PDFStudio.Core.Editing;
using PDFStudio.Rendering;
using PDFStudio.Analysis;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Analysis;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.Unit.Editing;

public sealed class DocumentSaveTransactionTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("pdfstudio-save-tests-").FullName;
    private string Target => Path.Combine(_folder, "output.pdf");
    private static string Source => AnalysisTestSupport.CorpusPath("sample-02-texto-3paginas.pdf");
    private static ScannedEditPatch[] Patches(int page = 0) =>
        [new(page, [], [new SearchableTextLine(30, 30, 150, 12, "AUDIT_PAGE_ZERO")])];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OcrSaveAsAlwaysUsesTheSource(bool existing)
    {
        if (existing) File.Copy(AnalysisTestSupport.CorpusPath("sample-01-texto-1pagina.pdf"), Target);
        var original = File.ReadAllBytes(Source);
        new DocumentSaveTransaction().Save(Source, Target, [], null, Patches());
        using var result = PdfDocument.Open(Target);
        Assert.Equal(3, result.NumberOfPages);
        Assert.Contains("AUDIT_PAGE_ZERO", result.GetPage(1).Text);
        Assert.Equal(original, File.ReadAllBytes(Source));
    }

    [Fact]
    public void OcrFollowsOriginalPageWhenReordered()
    {
        var pages = new PageSequence(3);
        pages.ApplyMove(1, 2);
        new DocumentSaveTransaction().Save(Source, Target, [], pages, Patches());
        using var result = PdfDocument.Open(Target);
        Assert.Contains("AUDIT_PAGE_ZERO", result.GetPage(3).Text);
        Assert.DoesNotContain("AUDIT_PAGE_ZERO", result.GetPage(1).Text);
    }

    [Fact]
    public void DuplicateInheritsOcrAndDeletedPageDoesNotLeak()
    {
        var pages = new PageSequence(3);
        pages.ApplyDuplicate(1);
        pages.ApplyDelete([3]);
        new DocumentSaveTransaction().Save(Source, Target, [], pages, Patches());
        using var result = PdfDocument.Open(Target);
        Assert.Equal(3, result.NumberOfPages);
        Assert.Contains("AUDIT_PAGE_ZERO", result.GetPage(1).Text);
        Assert.Contains("AUDIT_PAGE_ZERO", result.GetPage(2).Text);
        Assert.DoesNotContain("AUDIT_PAGE_ZERO", result.GetPage(3).Text);
    }

    [Fact]
    public void FailingFinalStagePreservesExistingDestination()
    {
        File.Copy(Source, Target);
        var original = File.ReadAllBytes(Target);
        var pages = new PageSequence(3);
        pages.ApplyMove(1, 2);
        Assert.Throws<IOException>(() => new DocumentSaveTransaction().Save(
            Target, Target, [], pages, Patches(), _ => throw new IOException("injected validation failure")));
        Assert.Equal(original, File.ReadAllBytes(Target));
        Assert.Empty(Directory.GetFiles(_folder, ".pdfstudio-*.pdf"));
    }

    [Fact]
    public void InvalidOcrDoesNotPublishAnyResult()
    {
        Assert.Throws<InvalidDataException>(() => new DocumentSaveTransaction().Save(Source, Target, [], null, Patches(9)));
        Assert.False(File.Exists(Target));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void TextOcrAndPageChangesSurviveTogetherAndSubsequentSave()
    {
        var model = new PdfAnalyzer().Analyze(Source);
        var engine = new TextEngine();
        var text = model.Pages[0].TextObjects.First(t => t.IsReliable
            && t.EditCapability == EditCapability.Native && engine.Edit(t, "FIXED").CanApply);
        text.CurrentText = "FIXED";
        var plans = EditPlanBuilder.CollectDirtyPlans(model.Pages, engine);
        Assert.NotEmpty(plans);
        var pages = new PageSequence(3);
        pages.ApplyMove(1, 2);
        var transaction = new DocumentSaveTransaction();
        transaction.Save(Source, Target, plans, pages, Patches());
        using (var result = PdfDocument.Open(Target))
        {
            Assert.Contains("FIXED", result.GetPage(3).Text);
            Assert.Contains("AUDIT_PAGE_ZERO", result.GetPage(3).Text);
        }
        var second = new PageSequence(3);
        second.ApplyRotate([1], 1);
        transaction.Save(Target, Target, [], second, []);
        using var savedAgain = PdfDocument.Open(Target);
        Assert.Contains("FIXED", savedAgain.GetPage(3).Text);
        Assert.Contains("AUDIT_PAGE_ZERO", savedAgain.GetPage(3).Text);
    }

    [Fact]
    public void SnapshotRemainsRenderableDuringReplacementOfOriginal()
    {
        File.Copy(Source, Target);
        using var live = new PdfiumDocumentService().OpenSnapshot(Target);
        Assert.Equal(Target, live.FilePath);
        new DocumentSaveTransaction().Save(Target, Target, [], null, Patches());
        using var bitmap = live.RenderPage(0, 0.2);
        Assert.True(bitmap.Width > 0);
        using var result = PdfDocument.Open(Target);
        Assert.Contains("AUDIT_PAGE_ZERO", result.GetPage(1).Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExternalReplacementIsPreservedAndSaveAsUsesOpenedRevision(bool sameSizeAndTimestamp)
    {
        File.Copy(Source, Target);
        using var live = new PdfiumDocumentService().OpenSnapshot(Target);
        var time = File.GetLastWriteTimeUtc(Target);
        var replacement = File.ReadAllBytes(Target);
        if (sameSizeAndTimestamp) replacement[10] ^= 1;
        else replacement = File.ReadAllBytes(AnalysisTestSupport.CorpusPath("sample-01-texto-1pagina.pdf"));
        File.WriteAllBytes(Target, replacement);
        File.SetLastWriteTimeUtc(Target, time);
        Assert.Throws<DocumentConflictException>(() => new DocumentSaveTransaction().Save(
            live.SourcePath, Target, [], null, Patches(), expectedDestinationSha256: live.SourceSha256));
        Assert.Equal(replacement, File.ReadAllBytes(Target));
        var copy = Path.Combine(_folder, "copy.pdf");
        new DocumentSaveTransaction().Save(live.SourcePath, copy, [], null, Patches());
        using var result = PdfDocument.Open(copy);
        Assert.Equal(3, result.NumberOfPages);
        Assert.Contains("AUDIT_PAGE_ZERO", result.GetPage(1).Text);
        using var bitmap = live.RenderPage(0, .2);
        Assert.True(bitmap.Width > 0);
    }

    [Fact]
    public void DestinationProtectionFailurePreservesBothFiles()
    {
        File.Copy(Source, Target);
        using var live = new PdfiumDocumentService().OpenSnapshot(Target);
        var before = File.ReadAllBytes(Target);
        using var busy = new FileStream(Target, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        Assert.Throws<DocumentConflictException>(() => new DocumentSaveTransaction().Save(
            live.SourcePath, Target, [], null, Patches(), expectedDestinationSha256: live.SourceSha256));
        busy.Dispose();
        Assert.Equal(before, File.ReadAllBytes(Target));
    }

    [Fact]
    public void ValidationAndPublicationKeepDestinationProtected()
    {
        File.Copy(Source, Target);
        using var live = new PdfiumDocumentService().OpenSnapshot(Target);
        new DocumentSaveTransaction().Save(live.SourcePath, Target, [], null, Patches(), _ =>
        {
            Assert.Throws<IOException>(() => File.WriteAllText(Target, "external"));
            Assert.Throws<IOException>(() => File.Move(Target, Path.Combine(_folder, "stolen.pdf")));
        }, live.SourceSha256);
        using var result = PdfDocument.Open(Target);
        Assert.Contains("AUDIT_PAGE_ZERO", result.GetPage(1).Text);
        Assert.Empty(Directory.GetFiles(_folder, ".pdfstudio-*.pdf"));
    }

    [Fact]
    public void CompetingCreationDuringRenameIsNeverOverwritten()
    {
        File.Copy(Source, Target);
        var original = File.ReadAllBytes(Target);
        using var live = new PdfiumDocumentService().OpenSnapshot(Target);
        var transaction = new DocumentSaveTransaction { BeforeInstallForTest = () => File.WriteAllText(Target, "external winner") };
        var failure = Assert.Throws<DocumentConflictException>(() => transaction.Save(
            live.SourcePath, Target, [], null, Patches(), expectedDestinationSha256: live.SourceSha256));
        Assert.Equal("external winner", File.ReadAllText(Target));
        var backup = Assert.Single(Directory.GetFiles(_folder, ".pdfstudio-backup-*.pdf"));
        Assert.Equal(original, File.ReadAllBytes(backup));
        Assert.Contains(backup, failure.Message);
    }

    [Fact]
    public void FailedInstallRestoresProtectedOriginal()
    {
        File.Copy(Source, Target);
        var original = File.ReadAllBytes(Target);
        using var live = new PdfiumDocumentService().OpenSnapshot(Target);
        var transaction = new DocumentSaveTransaction { BeforeInstallForTest = () => throw new IOException("injected rename failure") };
        Assert.Throws<IOException>(() => transaction.Save(live.SourcePath, Target, [], null, Patches(), expectedDestinationSha256: live.SourceSha256));
        Assert.Equal(original, File.ReadAllBytes(Target));
        Assert.Empty(Directory.GetFiles(_folder, ".pdfstudio-*.pdf"));
    }

    public void Dispose() => Directory.Delete(_folder, true);
}
