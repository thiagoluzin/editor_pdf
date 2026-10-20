namespace PDFStudio.Core;

/// <summary>
/// Caminhos locais do aplicativo. Tudo under %LOCALAPPDATA% — o editor e local
/// e pessoal: nada de nuvem, nada de upload, nada de telemetria.
/// </summary>
public static class AppPaths
{
    /// <summary>Raiz de todos os dados do aplicativo nesta maquina.</summary>
    public static string LocalAppDataRoot { get; } = Path.GetFullPath(
        Environment.GetEnvironmentVariable("PDFSTUDIO_DATA_ROOT") ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PDFStudioLocal"));

    /// <summary>Logs (Serilog), somente em arquivo.</summary>
    public static string LogsDirectory => Path.Combine(LocalAppDataRoot, "logs");

    /// <summary>
    /// Workspace de edicao. Cada documento aberto ganha uma pasta
    /// <c>document-{GUID}</c> com o PDF original intocado (contrato §2).
    /// </summary>
    public static string WorkspaceRoot => Path.Combine(LocalAppDataRoot, "workspace");

    /// <summary>Preferencias do usuario.</summary>
    public static string PreferencesFile => Path.Combine(LocalAppDataRoot, "preferences.json");

    /// <summary>
    /// Cache derivado (pode ser apagado sem perda de dados): miniaturas da S05
    /// e, adiante, indices de busca.
    /// </summary>
    public static string CacheDirectory => Path.Combine(LocalAppDataRoot, "cache");

    /// <summary>Miniaturas de pagina em disco (uma pasta por documento).</summary>
    public static string ThumbnailsDirectory => Path.Combine(CacheDirectory, "thumbs");

    /// <summary>Indices de busca FTS5 (um SQLite por documento).</summary>
    public static string SearchIndexDirectory => Path.Combine(CacheDirectory, "search");

    /// <summary>Modelos de OCR/IA baixados localmente.</summary>
    public static string ModelsDirectory => Path.Combine(LocalAppDataRoot, "models");

    /// <summary>Cria as pastas base, se ainda nao existirem.</summary>
    public static void EnsureCreated()
    {
        Directory.CreateDirectory(LocalAppDataRoot);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(WorkspaceRoot);
        Directory.CreateDirectory(ModelsDirectory);
        Directory.CreateDirectory(CacheDirectory);
        Directory.CreateDirectory(ThumbnailsDirectory);
        Directory.CreateDirectory(SearchIndexDirectory);
    }
}
