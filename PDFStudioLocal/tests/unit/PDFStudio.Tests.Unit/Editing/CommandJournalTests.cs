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

    [Fact]
    public void Armadilha11_RegistroComVersaoErrada_ERecusado()
    {
        var journal = new CommandJournal(_workspace);
        journal.Append(new CommandRecord(CommandJournal.FormatVersion, "t1", "Tipo", "h", "{}"));
        journal.Append(new CommandRecord(CommandJournal.FormatVersion + 1, "t2", "Tipo", "h", "{}"));
        journal.Close();

        // Antes da S10a o campo `Version` nao era lido: um journal de outra
        // versao carregava em silencio e o replay rodaria comandos de um
        // formato que o codigo nao entende.
        var ex = Assert.Throws<JournalVersionException>(
            () => new CommandJournal(_workspace).ReadAll());

        Assert.Equal(CommandJournal.FormatVersion + 1, ex.Encontrada);
        Assert.Equal(CommandJournal.FormatVersion, ex.Esperada);

        // A linha vai na mensagem: o journal e append-only e pode ter milhares
        // de registros.
        Assert.Equal(2, ex.Linha);
        Assert.Contains("versao 2", ex.Message);
        Assert.Contains("versao 1", ex.Message);
    }

    [Fact]
    public void Armadilha11_RegistroNaVersaoAtual_Carrega()
    {
        // Controle positivo no MESMO ponto do teste de recusa: sem ele, uma
        // recusa que recusa sempre passaria por "versao validada".
        var journal = new CommandJournal(_workspace);
        journal.Append(new CommandRecord(CommandJournal.FormatVersion, "t1", "Tipo", "h", "{}"));
        journal.Append(new CommandRecord(CommandJournal.FormatVersion, "t2", "Tipo", "h", "{}"));
        journal.Close();

        Assert.Equal(2, new CommandJournal(_workspace).ReadAll().Count);
    }

    [Fact]
    public void ReadAll_UltimaLinhaTruncada_DescartaEAindaDevolveOResto()
    {
        // R6: o append e sincrono, entao um crash so pode truncar a ULTIMA
        // linha. O comando nao foi confirmado; o recovery tem de continuar
        // oferecendo a sessao com o que foi confirmado.
        File.WriteAllText(
            _workspace.JournalPath,
            "{\"version\":1,\"timestamp\":\"t1\",\"type\":\"X\",\"objectHash\":\"h\",\"payload\":\"{}\"}\n" +
            "{\"version\":1,\"timestamp\":\"t2\",\"type\":\"X\",\"objec");

        var records = new CommandJournal(_workspace).ReadAll();

        Assert.Single(records);
        Assert.Equal("t1", records[0].Timestamp);
    }

    [Fact]
    public void ReadAll_LinhaDoMeioIlegivel_LancaEmVezDeIgnorar()
    {
        // O controle da tolerancia: so a ULTIMA linha pode estar truncada. Uma
        // linha do meio ilegivel e corrupcao real, e engoli-la devolveria um
        // replay furado que parece replay completo.
        File.WriteAllText(
            _workspace.JournalPath,
            "{\"version\":1,\"timestamp\":\"t1\",\"type\":\"X\",\"objectHash\":\"h\",\"payload\":\"{}\"}\n" +
            "ISTO-NAO-E-JSON\n" +
            "{\"version\":1,\"timestamp\":\"t2\",\"type\":\"X\",\"objectHash\":\"h\",\"payload\":\"{}\"}\n");

        Assert.Throws<System.Text.Json.JsonException>(
            () => new CommandJournal(_workspace).ReadAll());
    }
}