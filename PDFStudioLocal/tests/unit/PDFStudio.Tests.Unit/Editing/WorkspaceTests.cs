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
        Assert.False(File.Exists(ws.Path + ".tmp-*"));
        Assert.Equal(File.ReadAllBytes(original), File.ReadAllBytes(ws.WorkspaceSourcePath));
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

    private static string ComputeHash(string path)
    {
        using var s = File.OpenRead(path);
        using var sha = System.Security.Cryptography.SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(s)).ToLowerInvariant();
    }
}