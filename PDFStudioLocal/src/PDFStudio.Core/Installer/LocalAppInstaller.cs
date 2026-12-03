using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PDFStudio.Core.Branding;

namespace PDFStudio.Core.Installer;

public sealed record InstallerProgress(
    int Percentage,
    string Stage,
    int FilesProcessed,
    int TotalFiles);

public sealed record LocalInstallOptions(
    string SourceDirectory,
    string TargetDirectory,
    CustomIconOptions IconOptions,
    bool CreateDesktopShortcut = false,
    bool CreateStartMenuShortcut = false,
    string AppExecutableName = "PDFStudio.App.exe");

public sealed record LocalInstallReport(
    bool Success,
    string TargetDirectory,
    string ExecutablePath,
    string CustomIconPath,
    string ManifestPath,
    int InstalledFileCount,
    long TotalBytes,
    TimeSpan Elapsed,
    string Summary);

public sealed record InstalledFileEntry(
    string RelativePath,
    long SizeBytes,
    string Sha256);

public sealed record LocalInstallManifest(
    string AppName,
    string Version,
    DateTimeOffset InstalledAtUtc,
    string ThemeName,
    string BadgeText,
    IReadOnlyList<InstalledFileEntry> Files);

/// <summary>
/// Motor local de instalação rápida, eficiente e responsiva (zero rede, zero admin obrigatório),
/// com geração e aplicação automática de ícone personalizável (.ico / .png).
/// </summary>
public static class LocalAppInstaller
{
    public const string AppVersion = "2.0.0";
    public const string ManifestFileName = "install-manifest.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    private static readonly string[] IgnoredDirectories =
    [
        "logs",
        ".git",
        ".vs",
        "tmp",
        "temp",
        "PdfCraftData",
    ];

    public static string GetDefaultInstallDirectory()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            localAppData = Path.GetTempPath();
        }

        return Path.Combine(localAppData, "Programs", "PDFStudioLocal");
    }

    public static async Task<LocalInstallReport> InstallAsync(
        LocalInstallOptions options,
        IProgress<InstallerProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.SourceDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.TargetDirectory);

        var sw = Stopwatch.StartNew();
        var sourceRoot = Path.GetFullPath(options.SourceDirectory);
        var targetRoot = Path.GetFullPath(options.TargetDirectory);

        if (!Directory.Exists(sourceRoot))
        {
            throw new DirectoryNotFoundException($"Diretório de origem não encontrado: {sourceRoot}");
        }

        if (string.Equals(
            sourceRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            targetRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("O diretório de destino não pode ser igual ao diretório de origem.");
        }

        progress?.Report(new InstallerProgress(2, "Analisando arquivos de origem...", 0, 0));

        var sourceFiles = EnumerateInstallableFiles(sourceRoot);
        if (sourceFiles.Count == 0)
        {
            throw new InvalidOperationException("Nenhum arquivo instalável encontrado no diretório de origem.");
        }

        Directory.CreateDirectory(targetRoot);

        var installedEntries = new List<InstalledFileEntry>(sourceFiles.Count);
        long totalBytes = 0;

        for (var i = 0; i < sourceFiles.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var sourceFile = sourceFiles[i];
            var relativePath = Path.GetRelativePath(sourceRoot, sourceFile);
            var destFile = GetPackagePath(targetRoot, relativePath);
            var destDir = Path.GetDirectoryName(destFile);
            if (!string.IsNullOrEmpty(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            var (bytesCopied, sha256) = await CopyAndHashAsync(sourceFile, destFile, cancellationToken)
                .ConfigureAwait(false);
            totalBytes += bytesCopied;
            installedEntries.Add(new InstalledFileEntry(relativePath.Replace('\\', '/'), bytesCopied, sha256));

            var pct = 5 + (int)Math.Round(((i + 1) * 78.0) / sourceFiles.Count);
            progress?.Report(new InstallerProgress(
                Math.Clamp(pct, 5, 83),
                $"Copiando {Path.GetFileName(relativePath)}...",
                i + 1,
                sourceFiles.Count));
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Gerar e gravar appicon.ico e appicon.png personalizados
        progress?.Report(new InstallerProgress(86, "Gerando ícone personalizado...", sourceFiles.Count, sourceFiles.Count));
        var iconPath = Path.Combine(targetRoot, "appicon.ico");
        var iconPngPath = Path.Combine(targetRoot, "appicon.png");
        CustomIconGenerator.SaveIconFiles(iconPath, iconPngPath, options.IconOptions);

        // Registrar manifesto de integridade
        progress?.Report(new InstallerProgress(92, "Gravando manifesto local...", sourceFiles.Count, sourceFiles.Count));
        var manifestPath = Path.Combine(targetRoot, ManifestFileName);
        var preset = CustomIconGenerator.BuiltInPresets.FirstOrDefault(p => p.Kind == options.IconOptions.Theme);
        var manifest = new LocalInstallManifest(
            AppName: "PDF Studio Local",
            Version: AppVersion,
            InstalledAtUtc: DateTimeOffset.UtcNow,
            ThemeName: preset?.Name ?? options.IconOptions.Theme.ToString(),
            BadgeText: CustomIconGenerator.NormalizeBadgeText(options.IconOptions.BadgeText),
            Files: installedEntries);

        var manifestJson = JsonSerializer.Serialize(manifest, JsonOptions);
        await File.WriteAllTextAsync(manifestPath, manifestJson, Encoding.UTF8, cancellationToken).ConfigureAwait(false);

        var executablePath = Path.Combine(targetRoot, options.AppExecutableName);
        if (OperatingSystem.IsWindows() && (options.CreateDesktopShortcut || options.CreateStartMenuShortcut))
        {
            progress?.Report(new InstallerProgress(96, "Criando atalhos personalizados...", sourceFiles.Count, sourceFiles.Count));
            CreateWindowsShortcuts(executablePath, iconPath, targetRoot, options.CreateDesktopShortcut, options.CreateStartMenuShortcut);
        }

        sw.Stop();
        progress?.Report(new InstallerProgress(100, "Instalação concluída.", sourceFiles.Count, sourceFiles.Count));

        var sizeMb = totalBytes / (1024.0 * 1024.0);
        var summary = $"PDF Studio Local v{AppVersion} instalado em {targetRoot} ({installedEntries.Count} arquivo(s), {sizeMb:0.##} MB, {sw.Elapsed.TotalSeconds:0.00}s).";
        return new LocalInstallReport(
            Success: true,
            TargetDirectory: targetRoot,
            ExecutablePath: executablePath,
            CustomIconPath: iconPath,
            ManifestPath: manifestPath,
            InstalledFileCount: installedEntries.Count,
            TotalBytes: totalBytes,
            Elapsed: sw.Elapsed,
            Summary: summary);
    }

    public static async Task<bool> UninstallAsync(
        string targetDirectory,
        IProgress<InstallerProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDirectory);
        var targetRoot = Path.GetFullPath(targetDirectory);
        if (!Directory.Exists(targetRoot))
        {
            return false;
        }

        var manifestPath = Path.Combine(targetRoot, ManifestFileName);
        if (File.Exists(manifestPath))
        {
            var json = await File.ReadAllTextAsync(manifestPath, cancellationToken).ConfigureAwait(false);
            var manifest = JsonSerializer.Deserialize<LocalInstallManifest>(json, JsonOptions);
            if (manifest?.Files is { Count: > 0 })
            {
                for (var i = 0; i < manifest.Files.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var rel = manifest.Files[i].RelativePath.Replace('/', Path.DirectorySeparatorChar);
                    var candidate = GetPackagePath(targetRoot, rel);
                    TryDeleteFile(candidate);

                    var pct = (int)Math.Round(((i + 1) * 85.0) / manifest.Files.Count);
                    progress?.Report(new InstallerProgress(pct, $"Removendo {Path.GetFileName(rel)}...", i + 1, manifest.Files.Count));
                }
            }
        }

        TryDeleteFile(Path.Combine(targetRoot, "appicon.ico"));
        TryDeleteFile(Path.Combine(targetRoot, "appicon.png"));
        TryDeleteFile(manifestPath);

        RemoveEmptySubdirectories(targetRoot);
        if (Directory.Exists(targetRoot) && !Directory.EnumerateFileSystemEntries(targetRoot).Any())
        {
            Directory.Delete(targetRoot, recursive: false);
        }

        progress?.Report(new InstallerProgress(100, "Desinstalação concluída.", 1, 1));
        return true;
    }

    public static async Task<string> BuildCompactInstallerBundleAsync(
        string sourceDirectory,
        string outputDirectory,
        CustomIconOptions iconOptions,
        IProgress<InstallerProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(iconOptions);

        var sourceRoot = Path.GetFullPath(sourceDirectory);
        if (!Directory.Exists(sourceRoot))
        {
            throw new DirectoryNotFoundException($"Diretório de origem não encontrado: {sourceRoot}");
        }

        Directory.CreateDirectory(outputDirectory);
        var staging = Directory.CreateTempSubdirectory("pdfstudio-compact-setup-");
        try
        {
            progress?.Report(new InstallerProgress(5, "Preparando payload compacto...", 0, 0));

            var payloadDir = Path.Combine(staging.FullName, "app");
            var files = EnumerateInstallableFiles(sourceRoot);
            for (var i = 0; i < files.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var rel = Path.GetRelativePath(sourceRoot, files[i]);
                var dest = Path.Combine(payloadDir, rel);
                var destDir = Path.GetDirectoryName(dest);
                if (!string.IsNullOrEmpty(destDir))
                {
                    Directory.CreateDirectory(destDir);
                }

                await CopyAndHashAsync(files[i], dest, cancellationToken).ConfigureAwait(false);
                var pct = 10 + (int)Math.Round(((i + 1) * 50.0) / Math.Max(1, files.Count));
                progress?.Report(new InstallerProgress(pct, $"Empacotando {Path.GetFileName(rel)}...", i + 1, files.Count));
            }

            CustomIconGenerator.SaveIconFiles(
                Path.Combine(staging.FullName, "appicon.ico"),
                Path.Combine(staging.FullName, "appicon.png"),
                iconOptions);

            var psInstallerPath = Path.Combine(staging.FullName, "Instalar-PDFStudioLocal.ps1");
            await File.WriteAllTextAsync(psInstallerPath, BuildResponsivePowerShellInstallerScript(iconOptions), new UTF8Encoding(true), cancellationToken)
                .ConfigureAwait(false);

            var cmdLauncherPath = Path.Combine(staging.FullName, "Instalar-PDFStudioLocal.cmd");
            var cmdContent = "@echo off\r\npowershell -NoProfile -ExecutionPolicy Bypass -File \"%~dp0Instalar-PDFStudioLocal.ps1\" %*\r\n";
            await File.WriteAllTextAsync(cmdLauncherPath, cmdContent, Encoding.ASCII, cancellationToken).ConfigureAwait(false);

            var bundleZipPath = Path.Combine(outputDirectory, "PDFStudioLocal-Setup-Compact.zip");
            if (File.Exists(bundleZipPath))
            {
                File.Delete(bundleZipPath);
            }

            progress?.Report(new InstallerProgress(75, "Comprimindo instalador (CompressionLevel.SmallestSize)...", files.Count, files.Count));
            await Task.Run(() => ZipFile.CreateFromDirectory(
                staging.FullName,
                bundleZipPath,
                CompressionLevel.SmallestSize,
                includeBaseDirectory: false), cancellationToken).ConfigureAwait(false);

            progress?.Report(new InstallerProgress(100, "Instalador compacto criado.", files.Count, files.Count));
            return bundleZipPath;
        }
        finally
        {
            try { staging.Delete(recursive: true); } catch (IOException) { }
        }
    }

    private static string GetPackagePath(string root, string relativePath)
    {
        var path = Path.GetFullPath(Path.Combine(root, relativePath));
        var prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        if (Path.IsPathRooted(relativePath) || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("O manifesto contém um caminho fora da pasta de instalação.");
        for (string? current = path; current?.Length >= prefix.Length; current = Path.GetDirectoryName(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) && File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("O caminho de instalação contém um link: " + current);
        }
        return path;
    }

    private static List<string> EnumerateInstallableFiles(string sourceRoot)
    {
        var result = new List<string>();
        foreach (var file in Directory.EnumerateFiles(sourceRoot, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            var rel = Path.GetRelativePath(sourceRoot, file);
            var segments = rel.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            if (segments.Any(seg => IgnoredDirectories.Contains(seg, StringComparer.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (string.Equals(Path.GetExtension(file), ".pdb", StringComparison.OrdinalIgnoreCase) &&
                rel.Contains("obj", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(file);
        }

        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    private static async Task<(long Bytes, string Sha256)> CopyAndHashAsync(
        string sourceFile,
        string destFile,
        CancellationToken cancellationToken)
    {
        const int bufferSize = 65536;
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[bufferSize];
        long total = 0;

        await using var src = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize, useAsync: true);
        await using var dst = new FileStream(destFile, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize, useAsync: true);

        int read;
        while ((read = await src.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            hasher.AppendData(buffer.AsSpan(0, read));
            await dst.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            total += read;
        }

        return (total, Convert.ToHexString(hasher.GetHashAndReset()));
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void CreateWindowsShortcuts(
        string executablePath,
        string iconPath,
        string workingDirectory,
        bool desktopShortcut,
        bool startMenuShortcut)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
            {
                return;
            }

            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell is null)
            {
                return;
            }

            try
            {
                if (desktopShortcut)
                {
                    var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    if (!string.IsNullOrEmpty(desktop) && Directory.Exists(desktop))
                    {
                        SaveShortcut(shell, Path.Combine(desktop, "PDF Studio Local.lnk"), executablePath, iconPath, workingDirectory);
                    }
                }

                if (startMenuShortcut)
                {
                    var startMenu = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                        "PDF Studio Local");
                    Directory.CreateDirectory(startMenu);
                    SaveShortcut(shell, Path.Combine(startMenu, "PDF Studio Local.lnk"), executablePath, iconPath, workingDirectory);
                }
            }
            finally
            {
                if (System.Runtime.InteropServices.Marshal.IsComObject(shell))
                {
                    System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
                }
            }
        }
        catch
        {
            // Em ambientes headless/sandbox sem Desktop COM, a instalação de arquivos permanece válida.
        }
    }

    private static void SaveShortcut(
        dynamic shell,
        string lnkPath,
        string executablePath,
        string iconPath,
        string workingDirectory)
    {
        dynamic shortcut = shell.CreateShortcut(lnkPath);
        shortcut.TargetPath = executablePath;
        shortcut.WorkingDirectory = workingDirectory;
        shortcut.Description = "PDF Studio Local - Editor PDF Privado";
        if (File.Exists(iconPath))
        {
            shortcut.IconLocation = $"{iconPath},0";
        }
        shortcut.Save();
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void RemoveEmptySubdirectories(string root)
    {
        foreach (var dir in Directory.EnumerateDirectories(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
                     .OrderByDescending(d => d.Length))
        {
            try
            {
                if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    Directory.Delete(dir, recursive: false);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static string BuildResponsivePowerShellInstallerScript(CustomIconOptions defaultOptions)
    {
        var defaultBadge = CustomIconGenerator.NormalizeBadgeText(defaultOptions.BadgeText);
        var defaultTheme = defaultOptions.Theme.ToString();

        return $$"""
param(
    [string]$TargetDir = (Join-Path $env:LOCALAPPDATA "Programs\PDFStudioLocal"),
    [string]$BadgeText = "{{defaultBadge}}",
    [string]$Theme = "{{defaultTheme}}",
    [switch]$Silent,
    [switch]$CreateDesktopShortcut = $true,
    [switch]$CreateStartMenuShortcut = $true,
    [switch]$Uninstall
)

$ErrorActionPreference = "Stop"
$BundleRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$PayloadDir = Join-Path $BundleRoot "app"
$IconFile = Join-Path $BundleRoot "appicon.ico"

function New-ShortcutFile {
    param([string]$LnkPath, [string]$ExePath, [string]$IcoPath, [string]$WorkDir)
    $ws = New-Object -ComObject WScript.Shell
    $sc = $ws.CreateShortcut($LnkPath)
    $sc.TargetPath = $ExePath
    $sc.WorkingDirectory = $WorkDir
    $sc.Description = "PDF Studio Local"
    if (Test-Path $IcoPath) { $sc.IconLocation = "$IcoPath,0" }
    $sc.Save()
}

function Invoke-LocalInstall {
    param([string]$DestDir, [bool]$Desk, [bool]$Menu, [scriptblock]$OnProgress)
    if (-not (Test-Path $PayloadDir)) { throw "Payload 'app' nao encontrado em $BundleRoot" }
    $root = [IO.Path]::GetFullPath($DestDir).TrimEnd('\','/')
    if ($root.Length -le [IO.Path]::GetPathRoot($root).TrimEnd('\','/').Length) { throw 'Escolha uma pasta para o programa.' }
    $files = @(Get-ChildItem -LiteralPath $PayloadDir -File -Recurse)
    if ($Uninstall) {
        foreach ($source in $files) {
            $rel = $source.FullName.Substring($PayloadDir.Length).TrimStart('\','/')
            $item = [IO.Path]::GetFullPath((Join-Path $root $rel))
            if (!$item.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Caminho inválido no pacote.' }
            for ($part = $item; $part.Length -gt $root.Length; $part = [IO.Path]::GetDirectoryName($part)) {
                if ((Test-Path -LiteralPath $part) -and ((Get-Item -LiteralPath $part -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'O destino contém um link.' }
            }
            if ([IO.File]::Exists($item)) { [IO.File]::Delete($item) }
            for ($folder = [IO.Path]::GetDirectoryName($item); $folder.Length -gt $root.Length; $folder = [IO.Path]::GetDirectoryName($folder)) {
                if (![IO.Directory]::Exists($folder) -or [IO.Directory]::GetFileSystemEntries($folder).Length) { break }
                [IO.Directory]::Delete($folder)
            }
        }
        [IO.File]::Delete((Join-Path $root 'appicon.ico'))
        if ([IO.Directory]::Exists($root) -and ![IO.Directory]::GetFileSystemEntries($root).Length) { [IO.Directory]::Delete($root) }
        return
    }
    New-Item -ItemType Directory -Force -Path $DestDir | Out-Null
    $total = [Math]::Max(1, $files.Count)
    $idx = 0
    foreach ($f in $files) {
        $idx++
        $rel = $f.FullName.Substring($PayloadDir.Length).TrimStart('\', '/')
        $out = Join-Path $DestDir $rel
        $outDir = Split-Path -Parent $out
        if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Force -Path $outDir | Out-Null }
        Copy-Item -Path $f.FullName -Destination $out -Force
        if ($OnProgress) {
            & $OnProgress ([int](($idx * 90) / $total)) "Instalando $rel ($idx/$total)..."
        }
    }
    $destIco = Join-Path $DestDir "appicon.ico"
    if (Test-Path $IconFile) { Copy-Item -Path $IconFile -Destination $destIco -Force }
    $exe = Join-Path $DestDir "PDFStudio.App.exe"
    if ($Desk) {
        $d = [Environment]::GetFolderPath("Desktop")
        if (Test-Path $d) { New-ShortcutFile (Join-Path $d "PDF Studio Local.lnk") $exe $destIco $DestDir }
    }
    if ($Menu) {
        $m = Join-Path ([Environment]::GetFolderPath("Programs")) "PDF Studio Local"
        New-Item -ItemType Directory -Force -Path $m | Out-Null
        New-ShortcutFile (Join-Path $m "PDF Studio Local.lnk") $exe $destIco $DestDir
    }
    if ($OnProgress) { & $OnProgress 100 "Instalacao concluida em $DestDir!" }
}

if ($Silent -or (-not [Environment]::UserInteractive)) {
    Invoke-LocalInstall -DestDir $TargetDir -Desk $CreateDesktopShortcut.IsPresent -Menu $CreateStartMenuShortcut.IsPresent -OnProgress {
        param($pct, $msg)
        Write-Progress -Activity "PDF Studio Local Setup" -Status $msg -PercentComplete $pct
    }
    Write-Output "OK: $TargetDir"
    exit 0
}

Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase
[xml]$xaml = @"
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        Title="Instalador Rápido - PDF Studio Local v2.0"
        Width="480" Height="320" ResizeMode="CanMinimize" WindowStartupLocation="CenterScreen"
        Background="#F4F4F6">
    <StackPanel Margin="20">
        <StackPanel Orientation="Horizontal" Margin="0,0,0,12">
            <Border Background="#E1251B" CornerRadius="4" Padding="10,6" Margin="0,0,12,0">
                <TextBlock Text="$BadgeText" Foreground="White" FontWeight="Bold" FontSize="15"/>
            </Border>
            <StackPanel VerticalAlignment="Center">
                <TextBlock Text="PDF Studio Local v2.0" FontSize="18" FontWeight="Bold"/>
                <TextBlock Text="Instalador pequeno, rápido e 100% offline ($Theme)" FontSize="12" Foreground="#555"/>
            </StackPanel>
        </StackPanel>
        <TextBlock Text="Pasta de instalação (sem administrador):" FontWeight="SemiBold" Margin="0,4,0,4"/>
        <TextBox Name="TxtDest" Text="$TargetDir" Padding="6,4" Margin="0,0,0,10"/>
        <StackPanel Orientation="Horizontal" Margin="0,0,0,12">
            <CheckBox Name="ChkDesk" Content="Atalho na Área de Trabalho" IsChecked="True" Margin="0,0,16,0"/>
            <CheckBox Name="ChkMenu" Content="Menu Iniciar" IsChecked="True"/>
        </StackPanel>
        <ProgressBar Name="Bar" Height="18" Minimum="0" Maximum="100" Value="0" Margin="0,4,0,6"/>
        <TextBlock Name="LblStatus" Text="Pronto para instalar." FontSize="12" Foreground="#333" Margin="0,0,0,12"/>
        <StackPanel Orientation="Horizontal" HorizontalAlignment="Right">
            <Button Name="BtnInstall" Content="Instalar Agora" Background="#1473E6" Foreground="White" Padding="16,8" FontWeight="Bold" BorderThickness="0"/>
        </StackPanel>
    </StackPanel>
</Window>
"@
$reader = New-Object System.Xml.XmlNodeReader $xaml
$win = [Windows.Markup.XamlReader]::Load($reader)
$txtDest = $win.FindName("TxtDest")
$chkDesk = $win.FindName("ChkDesk")
$chkMenu = $win.FindName("ChkMenu")
$bar = $win.FindName("Bar")
$lbl = $win.FindName("LblStatus")
$btn = $win.FindName("BtnInstall")

$btn.Add_Click({
    $btn.IsEnabled = $false
    $dest = $txtDest.Text
    $desk = $chkDesk.IsChecked
    $menu = $chkMenu.IsChecked
    [System.Threading.Tasks.Task]::Run([Action]{
        try {
            Invoke-LocalInstall -DestDir $dest -Desk $desk -Menu $menu -OnProgress {
                param($pct, $msg)
                $win.Dispatcher.Invoke([Action]{
                    $bar.Value = $pct
                    $lbl.Text = $msg
                })
            }
            $win.Dispatcher.Invoke([Action]{
                [System.Windows.MessageBox]::Show("PDF Studio Local instalado com sucesso!", "Instalador", "OK", "Information")
                $win.Close()
            })
        } catch {
            $err = $_.Exception.Message
            $win.Dispatcher.Invoke([Action]{
                $lbl.Text = "Erro: $err"
                $btn.IsEnabled = $true
            })
        }
    }) | Out-Null
})
[void]$win.ShowDialog()
""";
    }
}
