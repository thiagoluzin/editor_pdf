using System.Security.Cryptography;
using System.Text;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Diretorio isolado onde um documento aberto vive para edicao.
/// </summary>
/// <remarks>
/// <para>
/// <b>S10 — contrato da fase 3.</b> O PDF original do usuario <b>nunca</b> e
/// tocado enquanto ha edicao em andamento. A copia e feita de forma atomica
/// para um diretorio proprio (armadilha 6) com GUID no nome (armadilha 14).
/// </para>
/// <para>
/// <b>Armadilha 7.</b> O hash SHA-256 do original e capturado <b>antes</b> da
/// copia e gravado no <c>manifest.json</c> junto com o caminho. Se o source
/// mudar durante a sessao (outro processo sobrescreveu), a recuperacao
/// recusa abrir o workspace e exige decisao explicita do usuario.
/// </para>
/// <para>
/// <b>Armadilha 14.</b> Workspace e por documento. Ao salvar com sucesso ou
/// descartar, o diretorio e removido. Se o usuario pediu para manter
/// <c>.bak</c>, isso acontece antes — e a remocao preserva o backup no
/// diretorio original, nao no workspace.
/// </para>
/// </remarks>
public sealed class Workspace
{
    /// <summary>Versao do manifesto. Mudou? Bump + migracao (armadilha 11).</summary>
    public const int ManifestVersion = 1;

    /// <summary>Caminho do workspace criado.</summary>
    public string Path { get; }

    /// <summary>Caminho do PDF original (que NAO sera modificado ate o salvamento).</summary>
    public string OriginalPath { get; }

    /// <summary>SHA-256 do PDF original, capturado antes da copia.</summary>
    public string OriginalHash { get; }

    /// <summary>Caminho do arquivo <c>source.pdf</c> dentro do workspace.</summary>
    public string WorkspaceSourcePath => System.IO.Path.Combine(Path, "source.pdf");

    /// <summary>Caminho do journal (<c>edits.jsonl</c>) dentro do workspace.</summary>
    public string JournalPath => System.IO.Path.Combine(Path, "edits.jsonl");

    /// <summary>Caminho do manifesto (<c>manifest.json</c>) com hash do original e metadados.</summary>
    public string ManifestPath => System.IO.Path.Combine(Path, "manifest.json");

    private Workspace(string path, string originalPath, string originalHash)
    {
        Path = path;
        OriginalPath = originalPath;
        OriginalHash = originalHash;
    }

    /// <summary>
    /// Cria um workspace novo: calcula hash, copia atomicamente e grava manifesto.
    /// </summary>
    /// <remarks>
    /// <b>Armadilha 6.</b> Copia para <c>source.pdf.tmp</c> e renomeia — nunca
    /// sobrescreve o destino. Se o rename falhar (lock, antivirus), o temp e
    /// removido e a excecao sobe.
    /// </remarks>
    public static Workspace Create(string originalPath)
    {
        var hash = ComputeSha256(originalPath);
        var guid = Guid.NewGuid().ToString("N");
        var workspacePath = System.IO.Path.Combine(
            PDFStudio.Core.AppPaths.WorkspaceRoot,
            $"document-{guid}");
        Directory.CreateDirectory(workspacePath);

        var tempPath = workspacePath + ".tmp-" + System.IO.Path.GetRandomFileName();
        try
        {
            File.Copy(originalPath, tempPath, overwrite: false);
            File.Move(tempPath, System.IO.Path.Combine(workspacePath, "source.pdf"));
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // engolido: a excecao original e' mais informativa
            }
            throw;
        }

        var manifest = new Manifest(ManifestVersion, originalPath, hash, DateTimeOffset.UtcNow);
        File.WriteAllText(
            System.IO.Path.Combine(workspacePath, "manifest.json"),
            System.Text.Json.JsonSerializer.Serialize(manifest));

        return new Workspace(workspacePath, originalPath, hash);
    }

    /// <summary>
    /// Le um workspace existente (recovery) e valida o hash do source.
    /// </summary>
    /// <remarks>
    /// <b>Armadilha 7.</b> Se o source mudou, devolve
    /// <see cref="WorkspaceRecoveryStatus.SourceChanged"/> com o hash novo para
    /// a UI decidir o que fazer.
    /// </remarks>
    public static WorkspaceRecoveryResult Open(string workspacePath)
    {
        if (!File.Exists(System.IO.Path.Combine(workspacePath, "manifest.json")))
        {
            return new WorkspaceRecoveryResult(
                WorkspaceRecoveryStatus.NoManifest, null, null, null);
        }

        var manifest = ReadManifest(workspacePath);

        if (manifest.Version != ManifestVersion)
        {
            return new WorkspaceRecoveryResult(
                WorkspaceRecoveryStatus.ManifestVersionMismatch,
                null, manifest.Version, ManifestVersion);
        }

        if (!File.Exists(manifest.OriginalPath))
        {
            return new WorkspaceRecoveryResult(
                WorkspaceRecoveryStatus.SourceMissing,
                null, manifest.OriginalPath, manifest.OriginalHash);
        }

        var currentHash = ComputeSha256(manifest.OriginalPath);
        if (!string.Equals(currentHash, manifest.OriginalHash, StringComparison.OrdinalIgnoreCase))
        {
            return new WorkspaceRecoveryResult(
                WorkspaceRecoveryStatus.SourceChanged,
                null, manifest.OriginalPath, currentHash);
        }

        var ws = new Workspace(workspacePath, manifest.OriginalPath, manifest.OriginalHash);
        return new WorkspaceRecoveryResult(WorkspaceRecoveryStatus.Ok, ws, null, null);
    }

    /// <summary>
    /// Apaga o diretorio do workspace. Use apos salvar com sucesso ou apos o
    /// usuario descartar as alteracoes.
    /// </summary>
    public void Delete()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }

    /// <summary>
    /// O que perguntar antes de descartar este workspace (armadilha 13).
    /// </summary>
    /// <remarks>
    /// A decisao mora aqui, e nao na UI, por dois motivos: a UI
    /// (<c>net10.0-windows</c>) nao e alcancada pela suite de teste
    /// (<c>net10.0</c>), e "qual e o default" e uma regra de produto — nao
    /// uma preferencia de janela.
    /// </remarks>
    public RecoveryPrompt PromptRecovery()
    {
        if (!File.Exists(JournalPath))
        {
            return RecoveryPrompt.SemTrabalho();
        }

        try
        {
            return RecoveryPrompt.ComTrabalho(new CommandJournal(this).ReadAll().Count);
        }
        catch (Exception ex) when (ex is JournalVersionException or System.Text.Json.JsonException)
        {
            // Journal de outra versao, ou corrompido no meio: nao da para
            // provar que esta vazio. Perguntar com default "manter" e o unico
            // lado seguro — o custo do erro e apagar o que o usuario digitou.
            return RecoveryPrompt.JournalIlegivel(ex);
        }
    }

    /// <summary>Verifica se o source original ainda bate com o hash capturado.</summary>
    public bool SourceMatches() =>
        File.Exists(OriginalPath)
        && string.Equals(
            ComputeSha256(OriginalPath),
            OriginalHash,
            StringComparison.OrdinalIgnoreCase);

    private static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        using var sha = SHA256.Create();
        var bytes = sha.ComputeHash(stream);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static Manifest ReadManifest(string workspacePath)
    {
        var json = File.ReadAllText(System.IO.Path.Combine(workspacePath, "manifest.json"));
        return System.Text.Json.JsonSerializer.Deserialize<Manifest>(json)
            ?? throw new InvalidDataException("manifest.json vazio ou invalido");
    }

    private sealed record Manifest(
        int Version,
        string OriginalPath,
        string OriginalHash,
        DateTimeOffset CreatedAtUtc);
}

/// <summary>Status possiveis ao tentar abrir um workspace existente.</summary>
public enum WorkspaceRecoveryStatus
{
    Ok,
    NoManifest,
    ManifestVersionMismatch,
    SourceMissing,
    SourceChanged,
}

/// <summary>Resultado da tentativa de recuperar um workspace.</summary>
public sealed record WorkspaceRecoveryResult(
    WorkspaceRecoveryStatus Status,
    Workspace? Workspace,
    object? ConflictDetail,
    object? ExpectedDetail);