using PDFStudio.Core.Editing;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// Journal versionado: cobre as armadilhas 5 e 11 do S10.
/// </summary>
public sealed class CommandJournalTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly Workspace _workspace;

    public CommandJournalTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "PDFStudio.JournalTests." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        PDFStudio.Core.AppPaths.EnsureCreated();
        var sample = Path.Combine(_tempRoot, "sample.pdf");
        File.WriteAllText(sample, "%PDF-1.4\nfake\n%%EOF");
        _workspace = Workspace.Create(sample);
    }

    public void Dispose()
    {
        try { _workspace.Delete(); }
        catch { /* ignore */ }
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); }
        catch { /* ignore */ }
    }

    [Fact]
    public void Journal_Append_CriaArquivoEmFormatoJsonl()
    {
        var journal = new CommandJournal(_workspace);
        journal.Append(new CommandRecord(1, "2026-01-01T00:00:00Z", "X", "h1", "{}"));
        journal.Append(new CommandRecord(1, "2026-01-01T00:00:01Z", "X", "h2", "{}"));
        journal.Close();

        var lines = File.ReadAllLines(_workspace.JournalPath);
        Assert.Equal(2, lines.Length);
        Assert.Contains("\"version\":1", lines[0]);
    }

    [Fact]
    public void Journal_ReadAll_IgnoraLinhasVazias()
    {
        var journal = new CommandJournal(_workspace);
        journal.Append(new CommandRecord(1, "t", "X", "h", "{}"));
        journal.Close();

        File.AppendAllText(_workspace.JournalPath, "\n\n");
        var read = new CommandJournal(_workspace).ReadAll();

        Assert.Single(read);
    }

    [Fact]
    public void Armadilha11_VersaoFormatada_CarregaTudo()
    {
        var journal = new CommandJournal(_workspace);
        journal.Append(new CommandRecord(1, "t1", "Tipo", "h", "{\"a\":1}"));
        journal.Append(new CommandRecord(1, "t2", "Tipo", "h", "{\"a\":2}"));
        journal.Close();

        var records = new CommandJournal(_workspace).ReadAll();
        Assert.Equal(2, records.Count);
        Assert.Equal("{\"a\":1}", records[0].Payload);
        Assert.Equal("{\"a\":2}", records[1].Payload);
    }
}