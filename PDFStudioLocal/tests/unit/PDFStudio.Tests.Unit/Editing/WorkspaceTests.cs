using PDFStudio.Core.Editing;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// Workspace isolado: cobre as armadilhas 6, 7, 8 e 14 do S10.
/// </summary>
public sealed class WorkspaceTests : IDisposable
{
    private readonly string _tempRoot;

    public WorkspaceTests()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(),
            "PDFStudio.WorkspaceTests." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        PDFStudio.Core.AppPaths.EnsureCreated();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // engolido: cleanup nao pode falhar o teste
        }
    }

    private string CreateSamplePdf()
    {
        var path = Path.Combine(_tempRoot, "sample.pdf");
        File.WriteAllText(path, "%PDF-1.4\nfake content for workspace test\n%%EOF");
        return path;
    }

    [Fact]
    public void Armadilha6_CopiaAtomica_NuncaDeixaWorkspacePelaMetade()
    {
        var original = CreateSamplePdf();
        var ws = Workspace.Create(original);

        Assert.True(File.Exists(ws.WorkspaceSourcePath));
        Assert.Equal(File.ReadAllBytes(original), File.ReadAllBytes(ws.WorkspaceSourcePath));

        // A assercao antiga era `File.Exists(ws.Path + ".tmp-*")`. O `*` e um
        // caractere LITERAL num caminho do Windows (e os caracteres curinga sao
        // invalidos em nome de arquivo), entao `File.Exists` devolvia `false`
        // SEMPRE: o teste nao podia falhar, e o MAPA_ESTADO declarava a
        // armadilha 6 "fechada" com base nele. O temp e IRMAO do diretorio do
        // workspace (`<raiz>/document-<guid>.tmp-<aleatorio>`), nao um sufixo
        // do caminho — por isso a prova e uma varredura do diretorio pai.
        Assert.Empty(TemporariosDoWorkspace(ws));
    }

    [Fact]
    public void Armadilha6_ControlePositivo_AVarreduraAchaTempPlantado()
    {
        // Controle positivo da assercao acima: uma varredura que nunca acha
        // nada e indistinguivel de uma varredura que nao olha. Plantando um
        // temp, o teste prova que o detector tem dente.
        var ws = Workspace.Create(CreateSamplePdf());
        var plantado = ws.Path + ".tmp-" + Path.GetRandomFileName();
        File.WriteAllText(plantado, "lixo");

        try
        {
            Assert.Contains(plantado, TemporariosDoWorkspace(ws));
        }
        finally
        {
            File.Delete(plantado);
        }
    }

    [Fact]
    public void Armadilha7_HashDoOriginalECapturadoAntesDaCopia()
    {
        var original = CreateSamplePdf();
        var before = ComputeHash(original);
        var ws = Workspace.Create(original);

        Assert.Equal(before, ws.OriginalHash);
        Assert.True(ws.SourceMatches());
    }

    [Fact]
    public void Armadilha7_SourceAlteradoDuranteSessao_ERecusadoNoRecovery()
    {
        var original = CreateSamplePdf();
        var ws = Workspace.Create(original);

        // Outro processo "modificou" o original.
        File.AppendAllText(original, "\nmutated");
        var result = Workspace.Open(ws.Path);

        Assert.Equal(WorkspaceRecoveryStatus.SourceChanged, result.Status);
        Assert.Null(result.Workspace);
    }

    [Fact]
    public void Armadilha11_ManifestComVersaoErrada_ERecusado()
    {
        var original = CreateSamplePdf();
        var ws = Workspace.Create(original);

        // Reescreve o manifesto com versao incompativel.
        var jsonPath = Path.Combine(ws.Path, "manifest.json");
        File.WriteAllText(jsonPath,
            "{\"Version\":999,\"OriginalPath\":\"x\",\"OriginalHash\":\"x\",\"CreatedAtUtc\":\"2026-01-01T00:00:00+00:00\"}");

        var result = Workspace.Open(ws.Path);

        Assert.Equal(WorkspaceRecoveryStatus.ManifestVersionMismatch, result.Status);
    }

    [Fact]
    public void Armadilha14_WorkspacePorDocumento_GuidsDiferentes()
    {
        var original = CreateSamplePdf();
        var ws1 = Workspace.Create(original);
        var ws2 = Workspace.Create(original);

        Assert.NotEqual(ws1.Path, ws2.Path);
        Assert.Contains("document-", ws1.Path);
    }

    [Fact]
    public void Armadilha14_Delete_RemoveDiretorio()
    {
        var ws = Workspace.Create(CreateSamplePdf());
        Assert.True(Directory.Exists(ws.Path));
        ws.Delete();
        Assert.False(Directory.Exists(ws.Path));
    }

    [Fact]
    public void Workspace_Open_DevolveMesmoHash()
    {
        var original = CreateSamplePdf();
        var ws = Workspace.Create(original);
        var reopened = Workspace.Open(ws.Path).Workspace;

        Assert.NotNull(reopened);
        Assert.Equal(ws.OriginalHash, reopened!.OriginalHash);
        Assert.Equal(ws.OriginalPath, reopened.OriginalPath);
    }

    [Fact]
    public void Workspace_SemManifest_DevolveNoManifest()
    {
        var dir = Path.Combine(_tempRoot, "empty");
        Directory.CreateDirectory(dir);

        var result = Workspace.Open(dir);
        Assert.Equal(WorkspaceRecoveryStatus.NoManifest, result.Status);
    }

    [Fact]
    public void Armadilha13_JournalVazio_NaoHaTrabalhoPendente()
    {
        var ws = Workspace.Create(CreateSamplePdf());

        var prompt = ws.PromptRecovery();

        Assert.False(prompt.HaTrabalhoNaoSalvo);
        Assert.Equal(0, prompt.ComandosPendentes);
    }

    [Fact]
    public void Armadilha13_ComComandosNoJournal_PadraoENaoDescartar()
    {
        // A armadilha 13: perder edicao por um Enter apressado. O default tem
        // de vir do motor como "manter", nao do que o primeiro MessageBox
        // oferecer.
        var ws = Workspace.Create(CreateSamplePdf());
        var journal = new CommandJournal(ws);
        journal.Append(new CommandRecord(CommandJournal.FormatVersion, "t1", "X", "h", "{}"));
        journal.Append(new CommandRecord(CommandJournal.FormatVersion, "t2", "X", "h", "{}"));
        journal.Close();

        var prompt = ws.PromptRecovery();

        Assert.True(prompt.HaTrabalhoNaoSalvo);
        Assert.False(prompt.PadraoDescartar);
        Assert.Equal(2, prompt.ComandosPendentes);
        Assert.Contains("2", prompt.Motivo);
    }

    [Fact]
    public void Armadilha13_JournalDeOutraVersao_TrataComoTrabalho()
    {
        // Journal que existe e nao pode ser lido: nao da para provar que esta
        // vazio, entao pergunta com default "manter".
        var ws = Workspace.Create(CreateSamplePdf());
        File.WriteAllText(
            ws.JournalPath,
            "{\"version\":99,\"timestamp\":\"t\",\"type\":\"X\",\"objectHash\":\"h\",\"payload\":\"{}\"}\n");

        var prompt = ws.PromptRecovery();

        Assert.True(prompt.HaTrabalhoNaoSalvo);
        Assert.False(prompt.PadraoDescartar);
        Assert.Equal(-1, prompt.ComandosPendentes);
    }

    /// <summary>
    /// Os irmaos do workspace que sao temp da copia atomica.
    /// </summary>
    /// <remarks>
    /// <see cref="Workspace.Create"/> copia para
    /// <c>&lt;raiz&gt;/document-&lt;guid&gt;.tmp-&lt;aleatorio&gt;</c> e renomeia
    /// para <c>&lt;workspace&gt;/source.pdf</c>. O temp e <b>irmao</b> do
    /// diretorio do workspace, nao um sufixo dele — e e no diretorio pai que
    /// ele fica quando o rename falha.
    /// </remarks>
    private static IReadOnlyList<string> TemporariosDoWorkspace(Workspace ws)
    {
        var pai = Path.GetDirectoryName(ws.Path);
        if (pai is null || !Directory.Exists(pai))
        {
            return [];
        }

        var prefixo = Path.GetFileName(ws.Path) + ".tmp-";
        return Directory.GetFileSystemEntries(pai)
            .Where(p => Path.GetFileName(p).StartsWith(prefixo, StringComparison.Ordinal))
            .ToList();
    }

    private static string ComputeHash(string path)
    {
        using var s = File.OpenRead(path);
        using var sha = System.Security.Cryptography.SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(s)).ToLowerInvariant();
    }
}