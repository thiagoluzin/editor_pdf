using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using PDFStudio.Core.Branding;
using PDFStudio.Core.Installer;
using SkiaSharp;
using Xunit;

namespace PDFStudio.Tests.Unit.Branding;

public sealed class CustomIconAndInstallerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pdfstudio-branding-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void BuildIcoBytes_ProducesValidMultiResolutionWindowsIconHeaderAndPngPayloads()
    {
        var options = new CustomIconOptions(
            Theme: CustomIconThemeKind.IndigoPro,
            BadgeText: "PRO",
            ShowPen: true);

        var icoBytes = CustomIconGenerator.BuildIcoBytes(options);

        Assert.True(icoBytes.Length > 2000);
        // ICONDIR: reserved=0, type=1, count=7
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(0, 2)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(2, 2)));
        var count = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(4, 2));
        Assert.Equal(CustomIconGenerator.DefaultIcoSizes.Length, count);

        // Valida que cada entrada aponta para um payload PNG válido
        for (var i = 0; i < count; i++)
        {
            var entryOffset = 6 + (i * 16);
            var sizeInRes = (int)BinaryPrimitives.ReadUInt32LittleEndian(icoBytes.AsSpan(entryOffset + 8, 4));
            var imageOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(icoBytes.AsSpan(entryOffset + 12, 4));
            Assert.True(sizeInRes > 64);
            Assert.True(imageOffset + sizeInRes <= icoBytes.Length);
            // Assinatura PNG: 89 50 4E 47
            Assert.Equal((byte)0x89, icoBytes[imageOffset]);
            Assert.Equal((byte)'P', icoBytes[imageOffset + 1]);
            Assert.Equal((byte)'N', icoBytes[imageOffset + 2]);
            Assert.Equal((byte)'G', icoBytes[imageOffset + 3]);
        }

        // Entrada 256px deve gravar width=0, height=0 pela especificação .ICO
        var lastEntry = 6 + ((count - 1) * 16);
        Assert.Equal(0, icoBytes[lastEntry]);
        Assert.Equal(0, icoBytes[lastEntry + 1]);
    }

    [Fact]
    public void RenderIconBitmap_AppliesDifferentColorsPerThemeAndNormalizesBadge()
    {
        var redPng = CustomIconGenerator.BuildPngBytes(
            new CustomIconOptions(CustomIconThemeKind.AcrobatCrimson, "pdf"), size: 128);
        var greenPng = CustomIconGenerator.BuildPngBytes(
            new CustomIconOptions(CustomIconThemeKind.EmeraldLegal, " juridico "), size: 128);

        Assert.NotEqual(redPng, greenPng);

        using var greenBitmap = SKBitmap.Decode(greenPng);
        Assert.NotNull(greenBitmap);
        var samplePixel = greenBitmap.GetPixel(14, 14);
        Assert.True(samplePixel.Green > samplePixel.Red);
        Assert.Equal("JURI", CustomIconGenerator.NormalizeBadgeText(" juridico "));
    }

    [Fact]
    public async Task LocalAppInstaller_InstallsAsyncWithProgressManifestCustomIconAndCleanUninstall()
    {
        var sourceDir = Path.Combine(_root, "source");
        var targetDir = Path.Combine(_root, "installed");
        Directory.CreateDirectory(Path.Combine(sourceDir, "models"));
        await File.WriteAllTextAsync(Path.Combine(sourceDir, "PDFStudio.App.exe"), "stub-exe-payload");
        await File.WriteAllTextAsync(Path.Combine(sourceDir, "PDFStudio.Core.dll"), "stub-dll-payload");
        await File.WriteAllTextAsync(Path.Combine(sourceDir, "models", "ocr.onnx"), "stub-onnx-payload");

        var reports = new List<InstallerProgress>();
        var progress = new Progress<InstallerProgress>(p =>
        {
            lock (reports)
            {
                reports.Add(p);
            }
        });

        var report = await LocalAppInstaller.InstallAsync(
            new LocalInstallOptions(
                SourceDirectory: sourceDir,
                TargetDirectory: targetDir,
                IconOptions: new CustomIconOptions(CustomIconThemeKind.RoyalAmber, "VIP"),
                CreateDesktopShortcut: false,
                CreateStartMenuShortcut: false),
            progress);

        Assert.True(report.Success);
        Assert.Equal(3, report.InstalledFileCount);
        Assert.True(File.Exists(report.ExecutablePath));
        Assert.True(File.Exists(report.CustomIconPath));
        Assert.True(File.Exists(Path.Combine(targetDir, "appicon.png")));
        Assert.True(File.Exists(report.ManifestPath));

        var manifestJson = await File.ReadAllTextAsync(report.ManifestPath);
        var manifest = JsonSerializer.Deserialize<LocalInstallManifest>(manifestJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(manifest);
        Assert.Equal("VIP", manifest.BadgeText);
        Assert.Equal(3, manifest.Files.Count);

        // Permite propagação de callbacks síncronos/assíncronos de IProgress
        await Task.Delay(30);
        Assert.Contains(reports, r => r.Percentage == 100);

        // Documento pessoal colocado na pasta instalada deve ser preservado na desinstalação
        var userDoc = Path.Combine(targetDir, "meu-documento.pdf");
        await File.WriteAllTextAsync(userDoc, "%PDF-1.7");

        var uninstalled = await LocalAppInstaller.UninstallAsync(targetDir);
        Assert.True(uninstalled);
        Assert.False(File.Exists(report.ExecutablePath));
        Assert.False(File.Exists(report.CustomIconPath));
        Assert.False(File.Exists(report.ManifestPath));
        Assert.True(File.Exists(userDoc));
    }

    [Fact]
    public async Task LocalAppInstaller_BuildCompactInstallerBundle_ProducesSelfContainedZipWithLauncherAndCustomIcon()
    {
        var sourceDir = Path.Combine(_root, "publish-stub");
        var outDir = Path.Combine(_root, "out-setup");
        Directory.CreateDirectory(sourceDir);
        await File.WriteAllTextAsync(Path.Combine(sourceDir, "PDFStudio.App.exe"), "app-binary");
        await File.WriteAllTextAsync(Path.Combine(sourceDir, "pdfium.dll"), "pdfium-binary");

        var zipPath = await LocalAppInstaller.BuildCompactInstallerBundleAsync(
            sourceDir,
            outDir,
            new CustomIconOptions(CustomIconThemeKind.ObsidianDark, "PRO"));

        Assert.True(File.Exists(zipPath));
        using var zip = ZipFile.OpenRead(zipPath);
        var entryNames = zip.Entries.Select(e => e.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Instalar-PDFStudioLocal.ps1", entryNames);
        Assert.Contains("Instalar-PDFStudioLocal.cmd", entryNames);
        Assert.Contains("appicon.ico", entryNames);
        Assert.Contains("appicon.png", entryNames);
        Assert.Contains("app/PDFStudio.App.exe", entryNames);
    }

    [Fact]
    public async Task LocalAppInstaller_HonorsCancellationToken()
    {
        var sourceDir = Path.Combine(_root, "src-cancel");
        var targetDir = Path.Combine(_root, "dst-cancel");
        Directory.CreateDirectory(sourceDir);
        await File.WriteAllTextAsync(Path.Combine(sourceDir, "a.bin"), "123");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            LocalAppInstaller.InstallAsync(
                new LocalInstallOptions(sourceDir, targetDir, new CustomIconOptions()),
                cancellationToken: cts.Token));
    }
}
