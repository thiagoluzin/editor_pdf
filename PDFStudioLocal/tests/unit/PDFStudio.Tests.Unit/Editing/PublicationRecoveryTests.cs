using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using PDFStudio.Core.Editing;
using PDFStudio.Tests.Unit.Analysis;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Editing;

public sealed class PublicationRecoveryTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("Prepared")] [InlineData("BackupCreated")]
    [InlineData("BeforeInstall")] [InlineData("Installed")]
    public async Task KilledChildLeavesVerifiedRecoverableRevision(string checkpoint)
    {
        var f = new Fixture();
        await Interrupt(f, checkpoint);
        var record = Assert.Single(Directory.GetFiles(f.Journal, "*.json"));
        var outcome = Assert.Single(f.Recovery.RecoverAll());
        if (checkpoint == "Prepared")
        {
            Assert.Equal(PublicationRecoveryStatus.NeedsAttention, outcome.Status);
            Assert.Equal(f.Old, File.ReadAllBytes(f.Target));
            var copy = Path.Combine(f.Folder, "recovered-copy.pdf");
            f.Recovery.CopyPreservedRevision(record, copy);
            Assert.Equal(f.New, File.ReadAllBytes(copy));
            Assert.Throws<IOException>(() => f.Recovery.CopyPreservedRevision(record, copy));
            Assert.Equal(f.New, File.ReadAllBytes(copy));
            Assert.Equal(outcome.Status, Assert.Single(f.Recovery.RecoverAll()).Status);
        }
        else
        {
            Assert.Equal(checkpoint == "Installed" ? PublicationRecoveryStatus.Completed : PublicationRecoveryStatus.Recovered, outcome.Status);
            Assert.Equal(f.New, File.ReadAllBytes(f.Target));
            Assert.Empty(f.Recovery.RecoverAll());
            Assert.Empty(Directory.GetFiles(f.Folder, ".pdfstudio-*.pdf"));
        }
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(f.Target);
        Assert.Equal(checkpoint == "Prepared" ? 3 : 1, pdf.NumberOfPages);
        output.WriteLine($"{checkpoint}: {outcome.Status}; {f.Folder}");
    }

    [Fact]
    public async Task RecoveryPreservesExternalDestinationAndCopiesToNewPath()
    {
        var f = new Fixture(); await Interrupt(f, "BeforeInstall");
        var external = "external document - never replace";
        File.WriteAllText(f.Target, external);
        var result = Assert.Single(f.Recovery.RecoverAll());
        Assert.Equal(PublicationRecoveryStatus.NeedsAttention, result.Status);
        Assert.Equal(external, File.ReadAllText(f.Target));
        Assert.Equal(f.New, File.ReadAllBytes(result.PreservedRevision!));
        Assert.Equal(f.Old, File.ReadAllBytes(Assert.Single(Directory.GetFiles(f.Folder, ".pdfstudio-backup-*.pdf"))));
        Assert.Equal(result.Status, Assert.Single(f.Recovery.RecoverAll()).Status);
    }

    [Fact]
    public async Task AlteredStagedRevisionIsPreservedAndOldBackupRestored()
    {
        var f = new Fixture(); await Interrupt(f, "BackupCreated");
        var record = JsonSerializer.Deserialize<PublicationRecord>(File.ReadAllText(Assert.Single(Directory.GetFiles(f.Journal))))!;
        File.WriteAllText(record.Staged, "external staged change");
        var result = Assert.Single(f.Recovery.RecoverAll());
        Assert.Equal(PublicationRecoveryStatus.Recovered, result.Status);
        Assert.Equal(f.Old, File.ReadAllBytes(f.Target));
        Assert.Equal("external staged change", File.ReadAllText(record.Staged));
        Assert.Single(Directory.GetFiles(f.Journal, "*.json"));
    }

    [Fact]
    public async Task AlteredBackupAfterInstallIsNeverDeleted()
    {
        var f = new Fixture(); await Interrupt(f, "Installed");
        var backup = Assert.Single(Directory.GetFiles(f.Folder, ".pdfstudio-backup-*.pdf"));
        File.WriteAllText(backup, "external backup change");
        Assert.Equal(PublicationRecoveryStatus.NeedsAttention, Assert.Single(f.Recovery.RecoverAll()).Status);
        Assert.Equal("external backup change", File.ReadAllText(backup));
        Assert.Equal(f.New, File.ReadAllBytes(f.Target));
    }

    [Fact]
    public async Task OccupiedFileDefersRecoveryWithoutLosingRevisions()
    {
        var f = new Fixture(); await Interrupt(f, "BeforeInstall");
        var staged = JsonSerializer.Deserialize<PublicationRecord>(File.ReadAllText(Assert.Single(Directory.GetFiles(f.Journal))))!.Staged;
        using (var occupied = new FileStream(staged, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(PublicationRecoveryStatus.NeedsAttention, Assert.Single(f.Recovery.RecoverAll()).Status);
        Assert.Equal(f.New, File.ReadAllBytes(staged));
        Assert.Equal(PublicationRecoveryStatus.Recovered, Assert.Single(f.Recovery.RecoverAll()).Status);
        Assert.Equal(f.New, File.ReadAllBytes(f.Target));
    }

    [Fact]
    public void TruncatedOrForeignRecordNeverDeletesUserFiles()
    {
        var f = new Fixture(); Directory.CreateDirectory(f.Journal);
        var id = Guid.NewGuid().ToString("N");
        var journal = Path.Combine(f.Journal, id + ".json");
        File.WriteAllText(journal, "{\"Version\":1,");
        Assert.Equal(PublicationRecoveryStatus.NeedsAttention, Assert.Single(f.Recovery.RecoverAll()).Status);
        Assert.Equal("{\"Version\":1,", File.ReadAllText(journal));
        File.WriteAllText(journal, JsonSerializer.Serialize(new PublicationRecord(1, id, f.Target,
            f.Source, Path.Combine(f.Folder, "user-backup.pdf"), new string('A', 64), new string('B', 64))));
        Assert.Equal(PublicationRecoveryStatus.NeedsAttention, Assert.Single(f.Recovery.RecoverAll()).Status);
        Assert.Equal(f.Old, File.ReadAllBytes(f.Target));
        Assert.Equal(f.New, File.ReadAllBytes(f.Source));
        Assert.True(File.Exists(journal));
    }

    [Fact]
    public void UnwritableJournalOrReadOnlyDestinationFailsBeforeRename()
    {
        var f = new Fixture(); File.WriteAllText(f.Journal, "occupied by a file");
        Assert.Throws<IOException>(() => new DocumentSaveTransaction(f.Journal).Save(f.Source, f.Target, [], null, []));
        Assert.Equal(f.Old, File.ReadAllBytes(f.Target));
        Assert.Empty(Directory.GetFiles(f.Folder, ".pdfstudio-*.pdf"));
        File.SetAttributes(f.Target, FileAttributes.ReadOnly);
        try
        {
            Assert.Throws<DocumentConflictException>(() => new DocumentSaveTransaction(Path.Combine(f.Folder, "journal2"))
                .Save(f.Source, f.Target, [], null, []));
            Assert.Equal(f.Old, File.ReadAllBytes(f.Target));
        }
        finally { File.SetAttributes(f.Target, FileAttributes.Normal); }
    }

    private async Task Interrupt(Fixture f, string checkpoint)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var host = Path.Combine(root.FullName, "tests/tools/PDFStudio.Tests.CrashHost/bin/Release/net10.0/PDFStudio.Tests.CrashHost.dll");
        var dotnet = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "../../../dotnet.exe"));
        var start = new ProcessStartInfo(dotnet) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { host, f.Source, f.Target, f.Journal, checkpoint }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        try
        {
            Assert.Equal("READY " + checkpoint, await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)));
            Assert.Equal(PublicationRecoveryStatus.Active, Assert.Single(f.Recovery.RecoverAll()).Status);
            output.WriteLine($"Interrupting owned helper PID {process.Id} at {checkpoint}");
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            // Process exit notification can precede Windows releasing its handles.
            // Wait for the actual journal lease, never retry recovery until it passes.
            var journalPath = Assert.Single(Directory.GetFiles(f.Journal, "*.json"));
            var release = Stopwatch.StartNew();
            while (true)
            {
                try { using var lease = ProtectedPdfPublication.OpenProtected(journalPath); break; }
                catch (IOException ex) when ((ex.HResult & 0xffff) == 32 && release.Elapsed < TimeSpan.FromSeconds(10))
                { await Task.Delay(10); }
            }
            output.WriteLine($"Journal lease released after {release.ElapsedMilliseconds} ms; {f.Folder}");
        }
        finally
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
        }
    }

    private sealed class Fixture
    {
        public string Folder { get; }
        public string Source => Path.Combine(Folder, "new.pdf");
        public string Target => Path.Combine(Folder, "document.pdf");
        public string Journal => Path.Combine(Folder, "journal");
        public byte[] Old { get; }
        public byte[] New { get; }
        public PublicationRecovery Recovery => new(Journal);
        public Fixture()
        {
            var evidence = Environment.GetEnvironmentVariable("PDFSTUDIO_EVIDENCE_DIR");
            Folder = string.IsNullOrEmpty(evidence) ? Directory.CreateTempSubdirectory("publication-crash-").FullName
                : Directory.CreateDirectory(Path.Combine(evidence, "publication-" + Guid.NewGuid().ToString("N"))).FullName;
            File.Copy(AnalysisTestSupport.CorpusPath("sample-02-texto-3paginas.pdf"), Target);
            File.Copy(AnalysisTestSupport.CorpusPath("sample-01-texto-1pagina.pdf"), Source);
            Old = File.ReadAllBytes(Target); New = File.ReadAllBytes(Source);
        }
    }
}
