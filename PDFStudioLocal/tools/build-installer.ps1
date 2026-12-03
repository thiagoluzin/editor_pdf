# Gera os instaladores executaveis reais do FolioForge (.exe nativos Windows WPF):
#   1) artifacts/installer/FolioForge-Setup.exe       (completo 100% offline com payload embutido)
#   2) artifacts/installer/FolioForge-Setup-Mini.exe  (instalador ultra-compacto <100 KB para payloads locais/ZIP)
#   3) ../FolioForge-Setup.exe                      (copia de acesso rapido na raiz)
#   4) artifacts/installer/FolioForge-Setup-Compact.zip (bundle portatil comprimido)
#
# Recursos incluidos no executavel:
#   - Interface grafica responsiva (WPF assincrona, cancelamento, barra de progresso em tempo real)
#   - Estudio de Icone Personalizavel ao vivo (temas, selo de 1-4 letras, cores Hex, exportacao .ico/.png)
#   - Instalacao por usuario (%LOCALAPPDATA%\Programs\FolioForge) sem UAC/admin e zero rede (S26)
#   - Suporte CLI (--silent, --target=..., --theme=..., --badge=..., --export-icon=..., --uninstall)
#
# Uso:
#   powershell -ExecutionPolicy Bypass -File PDFStudioLocal/tools/build-installer.ps1

param(
    [string]$PublishDirectory = "",
    [string]$OutputDirectory = "artifacts/installer",
    [string]$Theme = "AcrobatCrimson",
    [string]$Badge = "PDF",
    [ValidatePattern('^[A-Fa-f0-9]{40}$')][string]$SigningCertificateThumbprint,
    [uri]$TimestampServer,
    [switch]$ForceRepublish,
    [switch]$ReuseCompactZip,
    [switch]$CandidateOnly
)

$ErrorActionPreference = "Stop"
$signer = $null
if ($SigningCertificateThumbprint) {
    $signer = Get-ChildItem -Path Cert:\CurrentUser\My, Cert:\LocalMachine\My -CodeSigningCert |
        Where-Object { $_.Thumbprint -eq $SigningCertificateThumbprint -and $_.HasPrivateKey -and
            $_.NotBefore -le (Get-Date) -and $_.NotAfter -gt (Get-Date) } | Select-Object -First 1
    if (!$signer) { throw 'Certificado de assinatura de código válido com chave privada não encontrado nos repositórios pessoais do Windows.' }
}
if ($TimestampServer -and (!$signer -or !$TimestampServer.IsAbsoluteUri -or $TimestampServer.Scheme -notin 'http','https')) {
    throw 'O carimbo do tempo exige um certificado de assinatura e um endereço HTTP ou HTTPS.'
}

function Sign-PackageFile([string]$File) {
    if (!$signer) { return }
    $existing = Get-AuthenticodeSignature -LiteralPath $File
    if ($existing.Status -eq 'Valid' -and $existing.SignerCertificate.Thumbprint -eq $signer.Thumbprint -and
        (!$TimestampServer -or $existing.TimeStamperCertificate)) { return }
    $parent = [IO.Path]::GetDirectoryName($File)
    $stage = Join-Path $parent ('.assinatura-' + [guid]::NewGuid().ToString('N') + [IO.Path]::GetExtension($File))
    try {
        [IO.File]::Copy($File, $stage)
        $parameters = @{ LiteralPath = $stage; Certificate = $signer; HashAlgorithm = 'SHA256'; IncludeChain = 'NotRoot' }
        if ($TimestampServer) { $parameters.TimestampServer = $TimestampServer.AbsoluteUri }
        $signed = Set-AuthenticodeSignature @parameters
        if ($signed.Status -ne 'Valid') { throw "Falha ao assinar $File. $($signed.StatusMessage)" }
        $verified = Get-AuthenticodeSignature -LiteralPath $stage
        if ($verified.Status -ne 'Valid' -or $verified.SignerCertificate.Thumbprint -ne $signer.Thumbprint -or
            ($TimestampServer -and !$verified.TimeStamperCertificate)) { throw "O Windows não confirmou a assinatura de $File." }
        [IO.File]::Replace($stage, $File, [Management.Automation.Language.NullString]::Value)
    } finally { if ([IO.File]::Exists($stage)) { [IO.File]::Delete($stage) } }
}
$RepoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$WorkspaceRoot = [System.IO.Path]::GetDirectoryName($RepoRoot)
$props = [xml](Get-Content -LiteralPath (Join-Path $RepoRoot 'Directory.Build.props') -Raw)
$release = [string]$props.Project.PropertyGroup.Version
$OutFull = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($RepoRoot, $OutputDirectory))
New-Item -ItemType Directory -Force -Path $OutFull | Out-Null
$ExistingCompactZip = Join-Path $OutFull "FolioForge-Setup-Compact.zip"
$FastZipMode = $ReuseCompactZip.IsPresent -and (Test-Path -LiteralPath $ExistingCompactZip)

if ($FastZipMode) {
    Write-Host "Modo rapido (-ReuseCompactZip): reutilizando payload compacto existente em $ExistingCompactZip" -ForegroundColor Cyan
}
else {
    & (Join-Path $PSScriptRoot 'fetch-pdfcraft.ps1')
    & (Join-Path $PSScriptRoot 'fetch-office.ps1')
    & (Join-Path $PSScriptRoot 'fetch-verapdf.ps1')
    & (Join-Path $PSScriptRoot 'fetch-pdfcraft-cli.ps1')
    & (Join-Path $PSScriptRoot 'fetch-webview.ps1')
    & (Join-Path $PSScriptRoot 'fetch-ghostscript.ps1')
    & (Join-Path $PSScriptRoot 'fetch-geospatial.ps1')
    & (Join-Path $PSScriptRoot 'fetch-models.ps1')

    $RequiredPayload = @('native/pdfcraft-web-0.21.1/index.html', 'native/pdfcraft-cli/pdfcraft-cli.exe', 'native/ghostscript/bin/gswin64c.exe',
        'native/geospatial/gdalinfo.exe', 'native/geospatial/vcomp140.dll', 'native/geospatial/maxrev.gdal.core.libshared/proj.db',
        'native/pdfcraft-cli/pdfcraft.exe', 'native/pdfcraft-cli/models/text-recognition.onnx', 'native/pdfcraft-cli/portable.txt',
        'native/webview2/Microsoft.WebView2.FixedVersionRuntime.158.0.4370.33.x64/msedgewebview2.exe',
        'native/libreoffice/program/soffice.exe',
        'native/libreoffice/share/extensions/dict-pt-BR/dictionaries.xcu',
        'native/libreoffice/share/extensions/dict-pt-BR/pt_BR.aff', 'native/libreoffice/share/extensions/dict-pt-BR/pt_BR.dic',
        'native/libreoffice/share/extensions/dict-en/dictionaries.xcu',
        'native/libreoffice/share/extensions/dict-en/en_US.aff', 'native/libreoffice/share/extensions/dict-en/en_US.dic',
        'native/verapdf/cli-1.30.4.jar', 'native/verapdf/jdk4py/java-runtime/bin/java.exe')

    # 1. Resolve candidato de publicacao atualizado (>= build atual de PDFStudio.App)
    $recognitionModels = Get-Content (Join-Path $RepoRoot 'src/PDFStudio.OCR/recognition-models.json') -Encoding UTF8 -Raw | ConvertFrom-Json
    $RequiredPayload += @($recognitionModels | ForEach-Object { "models/ocr/$($_.File)" })
    if ([string]::IsNullOrWhiteSpace($PublishDirectory)) {
        $CandidateBase = Join-Path $RepoRoot "artifacts\candidates\v$release-setup"
        $NeedPublish = $ForceRepublish.IsPresent -or (-not (Test-Path (Join-Path $CandidateBase "PDFStudio.App.exe")))
        if (!$NeedPublish) {
            $NeedPublish = ($RequiredPayload | Where-Object { !(Test-Path (Join-Path $CandidateBase $_)) } | Select-Object -First 1) -as [bool]
        }
        if (-not $NeedPublish) {
            $AppBuildDll = Join-Path $RepoRoot "src\PDFStudio.App\bin\Release\net10.0-windows\PDFStudio.App.dll"
            $CandDll = Join-Path $CandidateBase "PDFStudio.App.dll"
            if ((Test-Path $AppBuildDll) -and ((-not (Test-Path $CandDll)) -or ((Get-Item $CandDll).LastWriteTimeUtc -lt (Get-Item $AppBuildDll).LastWriteTimeUtc))) {
                $NeedPublish = $true
            }
        }
        if ($NeedPublish) {
            $CandidateStamp = Join-Path $RepoRoot ("artifacts\candidates\v$release-" + (Get-Date -Format "yyyyMMdd-HHmmss"))
            Write-Host "Publicando build Release $release autossuficiente para o instalador em: $CandidateStamp" -ForegroundColor Cyan
            $Dotnet = & (Join-Path $PSScriptRoot "find-dotnet.ps1")
            New-Item -ItemType Directory -Force -Path $CandidateStamp | Out-Null
            & $Dotnet publish (Join-Path $RepoRoot "src\PDFStudio.App\PDFStudio.App.csproj") `
                -c Release -r win-x64 --self-contained true -warnaserror -p:PublishSingleFile=false -o $CandidateStamp
            if ($LASTEXITCODE -ne 0) {
                throw "dotnet publish falhou com codigo $LASTEXITCODE"
            }
            $PublishFull = $CandidateStamp
        }
        else {
            $PublishFull = $CandidateBase
        }
    }
    else {
        $PublishFull = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($RepoRoot, $PublishDirectory))
        if ($ForceRepublish.IsPresent -or -not (Test-Path (Join-Path $PublishFull "PDFStudio.App.exe"))) {
            $Dotnet = & (Join-Path $PSScriptRoot "find-dotnet.ps1")
            New-Item -ItemType Directory -Force -Path $PublishFull | Out-Null
            & $Dotnet publish (Join-Path $RepoRoot "src\PDFStudio.App\PDFStudio.App.csproj") `
                -c Release -r win-x64 --self-contained true -warnaserror -p:PublishSingleFile=false -o $PublishFull
            if ($LASTEXITCODE -ne 0) {
                throw "dotnet publish falhou com codigo $LASTEXITCODE"
            }
        }
    }

    foreach ($dir in @("native", "models")) {
        $from = Join-Path $RepoRoot $dir
        $to = Join-Path $PublishFull $dir
        & robocopy.exe $from $to /E /XD PdfCraftData /XJ /MT:8 /R:2 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "Falha ao copiar $dir para o instalador ($LASTEXITCODE)." }
    }
    foreach ($runtime in @("msvcp140.dll", "msvcp140_1.dll", "vcruntime140.dll", "vcruntime140_1.dll")) {
        Copy-Item -LiteralPath (Join-Path $RepoRoot "native\qpdf\$runtime") -Destination (Join-Path $PublishFull $runtime) -Force
    }

    if (Test-Path (Join-Path $PublishFull 'native/pdfcraft-cli/PdfCraftData')) { throw 'A publicação inclui um perfil de usuário. Gere um pacote limpo.' }
    foreach ($required in $RequiredPayload) {
        if (!(Test-Path (Join-Path $PublishFull $required))) { throw "Componente ausente no instalador. Execute com -ForceRepublish. $required" }
    }
    & (Join-Path $PSScriptRoot 'copy-native-runtimes.ps1') -Payload $PublishFull
    if ($signer) {
        Sign-PackageFile (Join-Path $PublishFull 'PDFStudio.App.exe')
        foreach ($library in Get-ChildItem -LiteralPath $PublishFull -Filter 'PDFStudio.*.dll' -File) { Sign-PackageFile $library.FullName }
    }

    $minimumRuntime = [version]$props.Project.PropertyGroup.PdfStudioRuntimeVersion
    $cryptoPath = Join-Path $PublishFull 'System.Security.Cryptography.Pkcs.dll'
    $cryptoVersion = [version]((Get-Item -LiteralPath $cryptoPath).VersionInfo.ProductVersion.Split('+')[0])
    if ($cryptoVersion -lt $minimumRuntime) { throw "A publicação incluiu a biblioteca criptográfica $cryptoVersion. Esperado $minimumRuntime ou superior." }
    Write-Host "Usando payload de: $PublishFull" -ForegroundColor DarkCyan
}

# 2. Localizar compilador C# (.NET Framework 4.x pre-instalado no Windows)
$FxDir = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319"
$CscExe = Join-Path $FxDir "csc.exe"
if (-not (Test-Path $CscExe)) {
    throw "Compilador C# nao encontrado em $CscExe"
}

$WpfDir = Join-Path $FxDir "WPF"
$TempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("pdfstudio-setup-build-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $TempDir | Out-Null

try {
    $SetupCsPath = Join-Path $TempDir "PDFStudioSetup.cs"
    $RegistrationSource = Join-Path $PSScriptRoot 'WindowsRegistration.cs'
    $SetupSource = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using SD = System.Drawing;
using SD2D = System.Drawing.Drawing2D;
using SDI = System.Drawing.Imaging;

[assembly: AssemblyTitle("FolioForge v__PACKAGE_VERSION__ - Instalador")]
[assembly: AssemblyProduct("FolioForge")]
[assembly: AssemblyVersion("__PACKAGE_VERSION__.0")]
[assembly: AssemblyFileVersion("__PACKAGE_VERSION__.0")]

namespace PDFStudioSetup
{
    public sealed class IconPreset
    {
        public string Key { get; private set; }
        public string Name { get; private set; }
        public string PrimaryHex { get; private set; }
        public string AccentHex { get; private set; }
        public string DefaultBadge { get; private set; }

        public IconPreset(string key, string name, string primaryHex, string accentHex, string defaultBadge)
        {
            Key = key;
            Name = name;
            PrimaryHex = primaryHex;
            AccentHex = accentHex;
            DefaultBadge = defaultBadge;
        }

        public override string ToString()
        {
            return Name;
        }
    }

    public sealed class IconOptions
    {
        public string ThemeKey;
        public string BadgeText;
        public bool ShowPen;
        public string PrimaryHex;
        public string AccentHex;

        public IconOptions()
        {
            ThemeKey = "AcrobatCrimson";
            BadgeText = "PDF";
            ShowPen = true;
            PrimaryHex = "#E1251B";
            AccentHex = "#9E140E";
        }
    }

    public static class IconFactory
    {
        public static readonly IconPreset[] Presets = new IconPreset[]
        {
            new IconPreset("AcrobatCrimson", "Acrobat Red", "#E1251B", "#9E140E", "PDF"),
            new IconPreset("FolioForgeSlate", "FolioForge Slate", "#1E293B", "#E11D48", "PDF"),
            new IconPreset("IndigoPro", "Indigo Studio", "#4F46E5", "#312E81", "PRO"),
            new IconPreset("EmeraldLegal", "Emerald Juridico", "#0B875B", "#064E3B", "DOC"),
            new IconPreset("ObsidianDark", "Obsidian Dark", "#1E1F22", "#1473E6", "PDF"),
            new IconPreset("RoyalAmber", "Royal Gold", "#D97706", "#92400E", "VIP")
        };

        private static readonly int[] IcoSizes = new int[] { 16, 24, 32, 48, 64, 128, 256 };

        public static IconPreset FindPreset(string key)
        {
            if (!string.IsNullOrEmpty(key))
            {
                for (int i = 0; i < Presets.Length; i++)
                {
                    if (string.Equals(Presets[i].Key, key, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(Presets[i].Name, key, StringComparison.OrdinalIgnoreCase))
                    {
                        return Presets[i];
                    }
                }
            }
            return Presets[0];
        }

        public static string NormalizeBadge(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return "PDF";
            }
            string t = text.Trim().ToUpperInvariant();
            return t.Length <= 4 ? t : t.Substring(0, 4);
        }

        public static SD.Color ParseHex(string hex, SD.Color fallback)
        {
            if (string.IsNullOrWhiteSpace(hex))
            {
                return fallback;
            }
            string raw = hex.Trim().TrimStart('#');
            byte r, g, b;
            if (raw.Length == 6 &&
                byte.TryParse(raw.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r) &&
                byte.TryParse(raw.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g) &&
                byte.TryParse(raw.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b))
            {
                return SD.Color.FromArgb(255, r, g, b);
            }
            return fallback;
        }

        public static byte[] RenderPngBytes(IconOptions opt, int size)
        {
            IconPreset preset = FindPreset(opt.ThemeKey);
            SD.Color primary = ParseHex(opt.PrimaryHex, ParseHex(preset.PrimaryHex, SD.Color.FromArgb(0xE1, 0x25, 0x1B)));
            SD.Color accent = ParseHex(opt.AccentHex, ParseHex(preset.AccentHex, SD.Color.FromArgb(0x9E, 0x14, 0x0E)));
            string badge = NormalizeBadge(opt.BadgeText);

            using (var bmp = new SD.Bitmap(size, size, SDI.PixelFormat.Format32bppArgb))
            {
                using (var g = SD.Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SD2D.SmoothingMode.AntiAlias;
                    g.InterpolationMode = SD2D.InterpolationMode.HighQualityBicubic;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    g.Clear(SD.Color.Transparent);

                    float margin = size * 0.055f;
                    float cardW = size - margin * 2f;
                    float radius = size * 0.22f;

                    using (var cardPath = CreateRoundedRect(margin, margin, cardW, cardW, radius))
                    {
                        using (var bgBrush = new SD2D.LinearGradientBrush(
                            new SD.PointF(0, margin),
                            new SD.PointF(0, size - margin),
                            primary,
                            accent))
                        {
                            g.FillPath(bgBrush, cardPath);
                        }
                        using (var borderPen = new SD.Pen(SD.Color.FromArgb(210, accent), Math.Max(1f, size * 0.025f)))
                        {
                            g.DrawPath(borderPen, cardPath);
                        }
                    }

                    // Folha clara dobrada
                    float docL = size * 0.21f;
                    float docT = size * 0.145f;
                    float docR = size * 0.77f;
                    float docB = size * 0.855f;
                    float fold = size * 0.16f;

                    SD.PointF[] docPts = new SD.PointF[]
                    {
                        new SD.PointF(docL, docT),
                        new SD.PointF(docR - fold, docT),
                        new SD.PointF(docR, docT + fold),
                        new SD.PointF(docR, docB),
                        new SD.PointF(docL, docB)
                    };

                    using (var docBrush = new SD.SolidBrush(SD.Color.FromArgb(250, 247, 240)))
                    {
                        g.FillPolygon(docBrush, docPts);
                    }

                    SD.PointF[] foldPts = new SD.PointF[]
                    {
                        new SD.PointF(docR - fold, docT),
                        new SD.PointF(docR - fold, docT + fold),
                        new SD.PointF(docR, docT + fold)
                    };
                    using (var foldBrush = new SD.SolidBrush(SD.Color.FromArgb(216, 210, 198)))
                    {
                        g.FillPolygon(foldBrush, foldPts);
                    }

                    if (size >= 24)
                    {
                        using (var linePen = new SD.Pen(SD.Color.FromArgb(182, 188, 198), Math.Max(1.2f, size * 0.035f)))
                        {
                            linePen.StartCap = SD2D.LineCap.Round;
                            linePen.EndCap = SD2D.LineCap.Round;
                            float lx = docL + size * 0.075f;
                            g.DrawLine(linePen, lx, size * 0.295f, docR - fold - size * 0.03f, size * 0.295f);
                            g.DrawLine(linePen, lx, size * 0.395f, docR - size * 0.085f, size * 0.395f);
                            g.DrawLine(linePen, lx, size * 0.495f, docR - size * 0.14f, size * 0.495f);
                        }
                    }

                    // Selo inferior
                    float bx = size * 0.145f;
                    float by = size * 0.59f;
                    float bw = size * 0.71f;
                    float bh = size * 0.23f;
                    using (var badgePath = CreateRoundedRect(bx, by, bw, bh, size * 0.065f))
                    {
                        using (var badgeBrush = new SD.SolidBrush(accent))
                        {
                            g.FillPath(badgeBrush, badgePath);
                        }
                        using (var badgeBorder = new SD.Pen(SD.Color.FromArgb(200, 255, 255, 255), Math.Max(1f, size * 0.016f)))
                        {
                            g.DrawPath(badgeBorder, badgePath);
                        }
                    }

                    float fontRatio = badge.Length <= 2 ? 0.165f : (badge.Length == 3 ? 0.135f : 0.11f);
                    float fontSize = Math.Max(6.5f, size * fontRatio);
                    using (var font = new SD.Font("Segoe UI", fontSize, SD.FontStyle.Bold, SD.GraphicsUnit.Pixel))
                    using (var txtBrush = new SD.SolidBrush(SD.Color.White))
                    using (var sf = new SD.StringFormat())
                    {
                        sf.Alignment = SD.StringAlignment.Center;
                        sf.LineAlignment = SD.StringAlignment.Center;
                        g.DrawString(badge, font, txtBrush, new SD.RectangleF(bx, by, bw, bh), sf);
                    }

                    // Caneta opcional
                    if (opt.ShowPen && size >= 24)
                    {
                        SD2D.GraphicsState st = g.Save();
                        g.TranslateTransform(size * 0.73f, size * 0.42f);
                        g.RotateTransform(42f);

                        float penW = Math.Max(3f, size * 0.092f);
                        float penH = size * 0.33f;
                        using (var barrelPath = CreateRoundedRect(-penW / 2f, -penH / 2f, penW, penH, penW * 0.3f))
                        using (var barrelBrush = new SD.SolidBrush(SD.Color.FromArgb(30, 36, 46)))
                        {
                            g.FillPath(barrelBrush, barrelPath);
                        }

                        SD.PointF[] nibPts = new SD.PointF[]
                        {
                            new SD.PointF(-penW / 2f, penH / 2f),
                            new SD.PointF(penW / 2f, penH / 2f),
                            new SD.PointF(0f, penH / 2f + penW * 0.85f)
                        };
                        using (var nibBrush = new SD.SolidBrush(SD.Color.FromArgb(245, 184, 46)))
                        {
                            g.FillPolygon(nibBrush, nibPts);
                        }
                        g.Restore(st);
                    }
                }

                using (var ms = new MemoryStream())
                {
                    bmp.Save(ms, SDI.ImageFormat.Png);
                    return ms.ToArray();
                }
            }
        }

        public static byte[] BuildIcoBytes(IconOptions opt)
        {
            var frames = new List<KeyValuePair<int, byte[]>>(IcoSizes.Length);
            for (int i = 0; i < IcoSizes.Length; i++)
            {
                int sz = IcoSizes[i];
                frames.Add(new KeyValuePair<int, byte[]>(sz, RenderPngBytes(opt, sz)));
            }

            int count = frames.Count;
            int headerSize = 6 + (16 * count);
            int total = headerSize;
            for (int i = 0; i < count; i++)
            {
                total += frames[i].Value.Length;
            }

            byte[] buf = new byte[total];
            using (var ms = new MemoryStream(buf))
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write((ushort)0);
                bw.Write((ushort)1);
                bw.Write((ushort)count);

                int offset = headerSize;
                for (int i = 0; i < count; i++)
                {
                    int sz = frames[i].Key;
                    byte[] png = frames[i].Value;
                    bw.Write((byte)(sz >= 256 ? 0 : sz));
                    bw.Write((byte)(sz >= 256 ? 0 : sz));
                    bw.Write((byte)0);
                    bw.Write((byte)0);
                    bw.Write((ushort)1);
                    bw.Write((ushort)32);
                    bw.Write((uint)png.Length);
                    bw.Write((uint)offset);
                    offset += png.Length;
                }

                for (int i = 0; i < count; i++)
                {
                    bw.Write(frames[i].Value);
                }
            }
            return buf;
        }

        public static void SaveIconFiles(string icoPath, string pngPath, IconOptions opt)
        {
            string icoDir = Path.GetDirectoryName(Path.GetFullPath(icoPath));
            if (!string.IsNullOrEmpty(icoDir))
            {
                Directory.CreateDirectory(icoDir);
            }
            File.WriteAllBytes(icoPath, BuildIcoBytes(opt));

            if (!string.IsNullOrEmpty(pngPath))
            {
                string pngDir = Path.GetDirectoryName(Path.GetFullPath(pngPath));
                if (!string.IsNullOrEmpty(pngDir))
                {
                    Directory.CreateDirectory(pngDir);
                }
                File.WriteAllBytes(pngPath, RenderPngBytes(opt, 512));
            }
        }

        private static SD2D.GraphicsPath CreateRoundedRect(float x, float y, float w, float h, float r)
        {
            var path = new SD2D.GraphicsPath();
            float d = r * 2f;
            if (d > w) d = w;
            if (d > h) d = h;
            if (d <= 0.5f)
            {
                path.AddRectangle(new SD.RectangleF(x, y, w, h));
                return path;
            }
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            path.AddArc(x, y + h - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    public sealed class InstallResult
    {
        public bool Success;
        public string Summary;
        public string ExecutablePath;
        public string IconPath;
        public int FileCount;
        public long TotalBytes;
    }

    public static class InstallEngine
    {
        public const string EmbeddedResourceName = "PDFStudioSetup.payload.zip";
        public const string ManifestFileName = "install-manifest.json";

        public static string GetDefaultTargetDir()
        {
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localApp, "Programs", "FolioForge");
        }

        public static bool HasEmbeddedPayload()
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceInfo(EmbeddedResourceName) != null;
        }

        public static string ResolveExternalSource()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] zipCandidates = new string[]
            {
                Path.Combine(baseDir, "FolioForge-Setup-Compact.zip"),
                Path.Combine(baseDir, "PDFStudioLocal-Setup-Compact.zip"),
                Path.Combine(baseDir, "payload.zip")
            };
            for (int i = 0; i < zipCandidates.Length; i++)
            {
                if (File.Exists(zipCandidates[i])) return zipCandidates[i];
            }

            string[] dirCandidates = new string[]
            {
                Path.Combine(baseDir, "app"),
                Path.Combine(baseDir, "publish"),
                Path.GetFullPath(Path.Combine(baseDir, "..", "publish")),
                Path.GetFullPath(Path.Combine(baseDir, "..", "..", "artifacts", "publish")),
                Path.GetFullPath(Path.Combine(baseDir, "PDFStudioLocal", "artifacts", "publish"))
            };
            for (int i = 0; i < dirCandidates.Length; i++)
            {
                if (Directory.Exists(dirCandidates[i]) &&
                    File.Exists(Path.Combine(dirCandidates[i], "PDFStudio.App.exe")))
                {
                    return dirCandidates[i];
                }
            }
            return null;
        }

        public static InstallResult Install(
            string targetDir,
            string explicitSource,
            IconOptions iconOpt,
            bool desktopShortcut,
            bool startMenuShortcut,
            Action<int, string> onProgress,
            CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(targetDir))
            {
                throw new InvalidOperationException("Informe uma pasta de destino valida.");
            }

            string destRoot = Path.GetFullPath(targetDir.Trim());
            Directory.CreateDirectory(destRoot);
            Stopwatch sw = Stopwatch.StartNew();

            var manifestEntries = new List<string>();
            long totalBytes = 0;
            int fileCount = 0;

            Stream embedded = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedResourceName);
            if (string.IsNullOrWhiteSpace(explicitSource) && embedded != null)
            {
                using (embedded)
                using (var archive = new ZipArchive(embedded, ZipArchiveMode.Read))
                {
                    var fileEntries = new List<ZipArchiveEntry>();
                    for (int i = 0; i < archive.Entries.Count; i++)
                    {
                        ZipArchiveEntry e = archive.Entries[i];
                        if (!string.IsNullOrEmpty(e.Name))
                        {
                            fileEntries.Add(e);
                        }
                    }

                    int total = Math.Max(1, fileEntries.Count);
                    byte[] buffer = new byte[65536];
                    for (int i = 0; i < fileEntries.Count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        ZipArchiveEntry entry = fileEntries[i];
                        string rel = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                        if (rel.StartsWith("app" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        {
                            rel = rel.Substring(4);
                        }
                        if (string.IsNullOrWhiteSpace(rel)) continue;

                        string outPath = Path.GetFullPath(Path.Combine(destRoot, rel));
                        if (!IsPackagePath(destRoot, outPath)) throw new InvalidDataException("Caminho inválido no pacote.");

                        string outDir = Path.GetDirectoryName(outPath);
                        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

                        long copied = 0;
                        string sha;
                        using (var hasher = SHA256.Create())
                        using (Stream src = entry.Open())
                        using (var dst = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                        {
                            int read;
                            while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                token.ThrowIfCancellationRequested();
                                hasher.TransformBlock(buffer, 0, read, null, 0);
                                dst.Write(buffer, 0, read);
                                copied += read;
                            }
                            hasher.TransformFinalBlock(new byte[0], 0, 0);
                            sha = BitConverter.ToString(hasher.Hash).Replace("-", string.Empty);
                        }

                        totalBytes += copied;
                        fileCount++;
                        manifestEntries.Add(FormatManifestEntry(rel.Replace('\\', '/'), copied, sha));

                        if (onProgress != null && ((i % 4 == 0) || i == fileEntries.Count - 1))
                        {
                            int pct = 5 + (int)Math.Round(((i + 1) * 80.0) / total);
                            onProgress(Math.Min(85, pct), string.Format("Extraindo ({0}/{1}): {2}", i + 1, total, Path.GetFileName(rel)));
                        }
                    }
                }
            }
            else
            {
                string source = !string.IsNullOrWhiteSpace(explicitSource) ? explicitSource : ResolveExternalSource();
                if (string.IsNullOrEmpty(source))
                {
                    throw new InvalidOperationException("Nenhuma origem de instalacao encontrada (payload embutido ou pasta local).");
                }

                if (File.Exists(source) && string.Equals(Path.GetExtension(source), ".zip", StringComparison.OrdinalIgnoreCase))
                {
                    using (var fs = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (var archive = new ZipArchive(fs, ZipArchiveMode.Read))
                    {
                        var fileEntries = new List<ZipArchiveEntry>();
                        for (int i = 0; i < archive.Entries.Count; i++)
                        {
                            if (!string.IsNullOrEmpty(archive.Entries[i].Name)) fileEntries.Add(archive.Entries[i]);
                        }
                        int total = Math.Max(1, fileEntries.Count);
                        byte[] buffer = new byte[65536];
                        for (int i = 0; i < fileEntries.Count; i++)
                        {
                            token.ThrowIfCancellationRequested();
                            ZipArchiveEntry entry = fileEntries[i];
                            string rel = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                            if (rel.StartsWith("app" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) rel = rel.Substring(4);
                            string outPath = Path.GetFullPath(Path.Combine(destRoot, rel));
                            if (!IsPackagePath(destRoot, outPath)) throw new InvalidDataException("Caminho inválido no pacote.");
                            string outDir = Path.GetDirectoryName(outPath);
                            if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

                            long copied = 0;
                            string sha;
                            using (var hasher = SHA256.Create())
                            using (Stream src = entry.Open())
                            using (var dst = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                            {
                                int read;
                                while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
                                {
                                    token.ThrowIfCancellationRequested();
                                    hasher.TransformBlock(buffer, 0, read, null, 0);
                                    dst.Write(buffer, 0, read);
                                    copied += read;
                                }
                                hasher.TransformFinalBlock(new byte[0], 0, 0);
                                sha = BitConverter.ToString(hasher.Hash).Replace("-", string.Empty);
                            }
                            totalBytes += copied;
                            fileCount++;
                            manifestEntries.Add(FormatManifestEntry(rel.Replace('\\', '/'), copied, sha));
                            if (onProgress != null && ((i % 4 == 0) || i == fileEntries.Count - 1))
                            {
                                int pct = 5 + (int)Math.Round(((i + 1) * 80.0) / total);
                                onProgress(Math.Min(85, pct), string.Format("Extraindo ({0}/{1}): {2}", i + 1, total, Path.GetFileName(rel)));
                            }
                        }
                    }
                }
                else if (Directory.Exists(source))
                {
                    string srcRoot = Path.GetFullPath(source);
                    if (string.Equals(srcRoot.TrimEnd('\\', '/'), destRoot.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("Destino nao pode ser igual a pasta de origem.");
                    }
                    string[] files = Directory.GetFiles(srcRoot, "*", SearchOption.AllDirectories);
                    var filtered = new List<string>();
                    for (int i = 0; i < files.Length; i++)
                    {
                        string ext = Path.GetExtension(files[i]);
                        if (!string.Equals(ext, ".pdb", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(ext, ".lib", StringComparison.OrdinalIgnoreCase))
                        {
                            filtered.Add(files[i]);
                        }
                    }

                    int total = Math.Max(1, filtered.Count);
                    byte[] buffer = new byte[65536];
                    for (int i = 0; i < filtered.Count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        string srcFile = filtered[i];
                        string rel = srcFile.Substring(srcRoot.Length).TrimStart('\\', '/');
                        string outPath = Path.Combine(destRoot, rel);
                        if (!IsPackagePath(destRoot, outPath)) throw new InvalidDataException("Caminho inválido na instalação.");
                        string outDir = Path.GetDirectoryName(outPath);
                        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

                        long copied = 0;
                        string sha;
                        using (var hasher = SHA256.Create())
                        using (var src = new FileStream(srcFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536))
                        using (var dst = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                        {
                            int read;
                            while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                token.ThrowIfCancellationRequested();
                                hasher.TransformBlock(buffer, 0, read, null, 0);
                                dst.Write(buffer, 0, read);
                                copied += read;
                            }
                            hasher.TransformFinalBlock(new byte[0], 0, 0);
                            sha = BitConverter.ToString(hasher.Hash).Replace("-", string.Empty);
                        }
                        totalBytes += copied;
                        fileCount++;
                        manifestEntries.Add(FormatManifestEntry(rel.Replace('\\', '/'), copied, sha));
                        if (onProgress != null && ((i % 4 == 0) || i == filtered.Count - 1))
                        {
                            int pct = 5 + (int)Math.Round(((i + 1) * 80.0) / total);
                            onProgress(Math.Min(85, pct), string.Format("Copiando ({0}/{1}): {2}", i + 1, total, Path.GetFileName(rel)));
                        }
                    }
                }
                else
                {
                    throw new DirectoryNotFoundException("Origem de instalacao nao encontrada: " + source);
                }
            }

            token.ThrowIfCancellationRequested();
            if (onProgress != null) onProgress(88, "Gerando icone multi-resolucao personalizado...");
            string icoPath = Path.Combine(destRoot, "appicon.ico");
            string pngPath = Path.Combine(destRoot, "appicon.png");
            IconFactory.SaveIconFiles(icoPath, pngPath, iconOpt);

            if (onProgress != null) onProgress(94, "Gravando manifesto SHA-256 local...");
            string manifestPath = Path.Combine(destRoot, ManifestFileName);
            IconPreset preset = IconFactory.FindPreset(iconOpt.ThemeKey);
            string badge = IconFactory.NormalizeBadge(iconOpt.BadgeText);
            var json = new StringBuilder();
            json.AppendLine("{");
            json.AppendLine("  \"AppName\": \"FolioForge\",");
            json.AppendLine("  \"Version\": \"__PACKAGE_VERSION__\",");
            json.AppendFormat("  \"InstalledAtUtc\": \"{0}\",\r\n", DateTimeOffset.UtcNow.ToString("O"));
            json.AppendFormat("  \"ThemeName\": \"{0}\",\r\n", EscapeJson(preset.Name));
            json.AppendFormat("  \"BadgeText\": \"{0}\",\r\n", EscapeJson(badge));
            json.AppendLine("  \"Files\": [");
            for (int i = 0; i < manifestEntries.Count; i++)
            {
                json.Append("    ");
                json.Append(manifestEntries[i]);
                json.AppendLine(i < manifestEntries.Count - 1 ? "," : string.Empty);
            }
            json.AppendLine("  ]");
            json.AppendLine("}");
            File.WriteAllText(manifestPath, json.ToString(), new UTF8Encoding(false));

            string exePath = Path.Combine(destRoot, "PDFStudio.App.exe");
            string uninstaller = Path.Combine(destRoot, "Desinstalar.exe");
            if (!File.Exists(uninstaller) && !HasEmbeddedPayload())
            {
                if (!IsPackagePath(destRoot, uninstaller)) throw new IOException("Destino de manutenção inválido.");
                File.Copy(Assembly.GetExecutingAssembly().Location, uninstaller);
            }
            if (!File.Exists(uninstaller)) throw new IOException("O pacote não contém o desinstalador.");
            WindowsRegistration.Install(destRoot, "__PACKAGE_VERSION__");
            if (desktopShortcut || startMenuShortcut)
            {
                if (onProgress != null) onProgress(97, "Criando atalhos com icone personalizado...");
                CreateShortcuts(exePath, icoPath, destRoot, desktopShortcut, startMenuShortcut);
            }

            sw.Stop();
            double mb = totalBytes / (1024.0 * 1024.0);
            double mbPerSec = sw.Elapsed.TotalSeconds > 0.01 ? (mb / sw.Elapsed.TotalSeconds) : mb;
            string summary = string.Format(
                "Instalado em {0} ({1} arquivos, {2:0.##} MB em {3:0.00}s, {4:0.0} MB/s).",
                destRoot, fileCount, mb, sw.Elapsed.TotalSeconds, mbPerSec);
            if (onProgress != null) onProgress(100, summary);

            var res = new InstallResult();
            res.Success = true;
            res.Summary = summary;
            res.ExecutablePath = exePath;
            res.IconPath = icoPath;
            res.FileCount = fileCount;
            res.TotalBytes = totalBytes;
            return res;
        }

        public static bool Uninstall(string targetDir, Action<int, string> onProgress)
        {
            if (string.IsNullOrWhiteSpace(targetDir) || !Directory.Exists(targetDir))
            {
                return false;
            }

            string destRoot = Path.GetFullPath(targetDir.Trim());
            string manifestPath = Path.Combine(destRoot, ManifestFileName);
            if (!IsPackagePath(destRoot, manifestPath) || !File.Exists(manifestPath)) return false;
            string application = Path.Combine(destRoot, "PDFStudio.App.exe");
            foreach (Process process in Process.GetProcessesByName("PDFStudio.App"))
            {
                using (process)
                {
                    string running;
                    try { running = process.MainModule.FileName; }
                    catch (InvalidOperationException) { continue; }
                    catch (System.ComponentModel.Win32Exception) { continue; }
                    if (string.Equals(running, application, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Salve os documentos e feche o FolioForge antes de desinstalar.");
                }
            }
            var packageDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool failed = false;
            if (File.Exists(manifestPath))
            {
                string json = File.ReadAllText(manifestPath, Encoding.UTF8);
                MatchCollection matches = Regex.Matches(json, "\"RelativePath\"\\s*:\\s*\"([^\"]+)\"");
                int total = Math.Max(1, matches.Count);
                for (int i = 0; i < matches.Count; i++)
                {
                    string rel = UnescapeJson(matches[i].Groups[1].Value).Replace('/', Path.DirectorySeparatorChar);
                    if (string.Equals(rel, "Desinstalar.exe", StringComparison.OrdinalIgnoreCase)) continue;
                    string candidate = Path.GetFullPath(Path.Combine(destRoot, rel));
                    if (IsPackagePath(destRoot, candidate) && File.Exists(candidate))
                    {
                        try
                        {
                            File.Delete(candidate);
                            for (string dir = Path.GetDirectoryName(candidate); IsPackagePath(destRoot, dir); dir = Path.GetDirectoryName(dir))
                                packageDirs.Add(dir);
                        }
                        catch (IOException) { failed = true; }
                        catch (UnauthorizedAccessException) { failed = true; }
                    }
                    if (onProgress != null && ((i % 10 == 0) || i == matches.Count - 1))
                    {
                        onProgress((int)Math.Round(((i + 1) * 90.0) / total), string.Format("Removendo ({0}/{1})...", i + 1, total));
                    }
                }
            }

            if (failed) throw new IOException("Feche os arquivos do programa em uso e execute a desinstalação novamente.");
            string[] extras = new string[]
            {
                Path.Combine(destRoot, "appicon.ico"),
                Path.Combine(destRoot, "appicon.png"),
                Path.Combine(destRoot, "Desinstalar.exe"),
                manifestPath
            };
            for (int i = 0; i < extras.Length; i++)
            {
                if (IsPackagePath(destRoot, extras[i]) && File.Exists(extras[i])) File.Delete(extras[i]);
            }

            if (WindowsRegistration.Remove(destRoot)) RemoveShortcuts();
            var dirs = new List<string>(packageDirs);
            dirs.Sort(delegate(string a, string b) { return b.Length.CompareTo(a.Length); });
            foreach (string dir in dirs)
                if (Directory.Exists(dir) && IsPackagePath(destRoot, dir) && Directory.GetFileSystemEntries(dir).Length == 0)
                    Directory.Delete(dir, false);
            try
            {
                if (Directory.Exists(destRoot) && Directory.GetFileSystemEntries(destRoot).Length == 0)
                {
                    Directory.Delete(destRoot, false);
                }
            }
            catch { }

            if (onProgress != null) onProgress(100, "Desinstalacao concluida. Documentos do usuario foram preservados.");
            return true;
        }

        private static bool IsPackagePath(string root, string path)
        {
            string prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            for (string current = path; current != null && current.Length >= prefix.Length; current = Path.GetDirectoryName(current))
            {
                if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    return false;
            }
            return true;
        }

        private static string FormatManifestEntry(string relPath, long size, string sha)
        {
            return string.Format(
                "{{ \"RelativePath\": \"{0}\", \"SizeBytes\": {1}, \"Sha256\": \"{2}\" }}",
                EscapeJson(relPath), size, sha);
        }

        private static string EscapeJson(string s)
        {
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static string UnescapeJson(string s)
        {
            return s.Replace("\\\"", "\"").Replace("\\\\", "\\");
        }

        private static void CreateShortcuts(string exePath, string icoPath, string workDir, bool desktop, bool startMenu)
        {
            try
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                if (t == null) return;
                object shell = Activator.CreateInstance(t);
                try
                {
                    if (desktop)
                    {
                        string desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                        if (!string.IsNullOrEmpty(desk) && Directory.Exists(desk))
                        {
                            WriteShortcut(t, shell, Path.Combine(desk, "FolioForge.lnk"), exePath, icoPath, workDir);
                        }
                    }
                    if (startMenu)
                    {
                        string sm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "FolioForge");
                        Directory.CreateDirectory(sm);
                        WriteShortcut(t, shell, Path.Combine(sm, "FolioForge.lnk"), exePath, icoPath, workDir);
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
            }
        }

        private static void WriteShortcut(Type shellType, object shell, string lnkPath, string exePath, string icoPath, string workDir)
        {
            object sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
            Type scType = sc.GetType();
            scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { exePath });
            scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { workDir });
            scType.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { "FolioForge - Editor PDF Privado" });
            if (File.Exists(icoPath))
            {
                scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { icoPath + ",0" });
            }
            scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
        }

        private static void RemoveShortcuts()
        {
            try
            {
                string desk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "FolioForge.lnk");
                if (File.Exists(desk)) File.Delete(desk);
                string sm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "FolioForge");
                string shortcut = Path.Combine(sm, "FolioForge.lnk");
                if (File.Exists(shortcut)) File.Delete(shortcut);
                if (Directory.Exists(sm) && Directory.GetFileSystemEntries(sm).Length == 0) Directory.Delete(sm, false);
            }
            catch { }
        }

    }

    public sealed class SetupWindow : Window
    {
        private readonly ComboBox _cmbTheme;
        private readonly TextBox _txtBadge;
        private readonly TextBox _txtPrimaryHex;
        private readonly TextBox _txtAccentHex;
        private readonly CheckBox _chkPen;
        private readonly System.Windows.Controls.Image _imgPreview;
        private readonly System.Windows.Controls.Image _heroIcon;
        private readonly TextBlock _lblInstallState;
        private readonly TextBlock _lblDiskInfo;
        private readonly TextBox _txtTarget;
        private readonly CheckBox _chkDesktop;
        private readonly CheckBox _chkStartMenu;
        private readonly CheckBox _chkLaunchAfter;
        private readonly ProgressBar _progressBar;
        private readonly TextBlock _lblStatus;
        private readonly TextBlock _lblPercent;
        private readonly Button _btnInstall;
        private readonly Button _btnCancel;
        private readonly Button _btnUninstall;
        private readonly Button _btnLaunch;

        private CancellationTokenSource _cts;
        private string _lastInstalledExe;
        private bool _updatingInputs;

        public SetupWindow(IconOptions initialOpt, string initialTarget)
        {
            Title = "FolioForge v__PACKAGE_VERSION__ — Instalador";
            FontFamily = new FontFamily("Segoe UI");
            Width = 680;
            SizeToContent = SizeToContent.Height;
            MinHeight = 460;
            MaxHeight = 760;
            ResizeMode = ResizeMode.CanMinimize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new SolidColorBrush(Color.FromRgb(0xF8, 0xFA, 0xFC));

            var root = new DockPanel();

            // Hero Header moderno (gradiente Slate)
            var header = new Border();
            var grad = new LinearGradientBrush();
            grad.StartPoint = new System.Windows.Point(0, 0);
            grad.EndPoint = new System.Windows.Point(1, 1);
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(0x0F, 0x17, 0x2A), 0.0));
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(0x1E, 0x29, 0x3B), 1.0));
            header.Background = grad;
            header.Padding = new Thickness(24, 20, 24, 18);
            DockPanel.SetDock(header, Dock.Top);

            var headerContent = new StackPanel();
            var heroRow = new StackPanel();
            heroRow.Orientation = Orientation.Horizontal;

            var iconPlate = new Border();
            iconPlate.Background = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
            iconPlate.CornerRadius = new CornerRadius(12);
            iconPlate.Padding = new Thickness(6);
            iconPlate.Margin = new Thickness(0, 0, 16, 0);
            iconPlate.VerticalAlignment = VerticalAlignment.Center;
            _heroIcon = new System.Windows.Controls.Image();
            _heroIcon.Width = 52;
            _heroIcon.Height = 52;
            iconPlate.Child = _heroIcon;
            heroRow.Children.Add(iconPlate);

            var titleStack = new StackPanel();
            titleStack.VerticalAlignment = VerticalAlignment.Center;
            var titleTop = new StackPanel();
            titleTop.Orientation = Orientation.Horizontal;

            var lblTitle = new TextBlock();
            lblTitle.Text = "FolioForge";
            lblTitle.Foreground = Brushes.White;
            lblTitle.FontSize = 22;
            lblTitle.FontWeight = FontWeights.Bold;
            lblTitle.Margin = new Thickness(0, 0, 10, 0);
            titleTop.Children.Add(lblTitle);

            var versionPill = new Border();
            versionPill.Background = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB));
            versionPill.CornerRadius = new CornerRadius(10);
            versionPill.Padding = new Thickness(9, 2, 9, 3);
            versionPill.VerticalAlignment = VerticalAlignment.Center;
            var lblPill = new TextBlock();
            lblPill.Text = "v__PACKAGE_VERSION__  •  100% Offline  •  Sem UAC";
            lblPill.Foreground = Brushes.White;
            lblPill.FontSize = 11;
            lblPill.FontWeight = FontWeights.SemiBold;
            versionPill.Child = lblPill;
            titleTop.Children.Add(versionPill);
            titleStack.Children.Add(titleTop);

            var lblSub = new TextBlock();
            lblSub.Text = "Suíte completa de PDF para Windows — 830 recursos locais, zero nuvem";
            lblSub.Foreground = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));
            lblSub.FontSize = 12.5;
            lblSub.Margin = new Thickness(0, 4, 0, 0);
            titleStack.Children.Add(lblSub);
            heroRow.Children.Add(titleStack);
            headerContent.Children.Add(heroRow);

            var highlightsRow = new WrapPanel();
            highlightsRow.Margin = new Thickness(0, 14, 0, 0);
            highlightsRow.Children.Add(MakeHighlightPill("100% Offline e Privado"));
            highlightsRow.Children.Add(MakeHighlightPill("Instalação em 1 clique"));
            highlightsRow.Children.Add(MakeHighlightPill("Sem Administrador (UAC)"));
            headerContent.Children.Add(highlightsRow);

            header.Child = headerContent;
            root.Children.Add(header);

            // Rodape moderno com progresso e botoes arredondados
            var footer = new Border();
            footer.Background = Brushes.White;
            footer.BorderBrush = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
            footer.BorderThickness = new Thickness(0, 1, 0, 0);
            footer.Padding = new Thickness(24, 14, 24, 16);
            DockPanel.SetDock(footer, Dock.Bottom);

            var footerStack = new StackPanel();
            var progressGrid = new Grid();
            progressGrid.Margin = new Thickness(0, 0, 0, 6);
            var pCol0 = new ColumnDefinition();
            pCol0.Width = new GridLength(1, GridUnitType.Star);
            var pCol1 = new ColumnDefinition();
            pCol1.Width = GridLength.Auto;
            progressGrid.ColumnDefinitions.Add(pCol0);
            progressGrid.ColumnDefinitions.Add(pCol1);

            _progressBar = new ProgressBar();
            _progressBar.Minimum = 0;
            _progressBar.Maximum = 100;
            _progressBar.Height = 10;
            _progressBar.Value = 0;
            _progressBar.Background = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
            _progressBar.Foreground = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB));
            _progressBar.BorderThickness = new Thickness(0);
            _progressBar.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(_progressBar, 0);
            progressGrid.Children.Add(_progressBar);

            _lblPercent = new TextBlock();
            _lblPercent.Text = "0%";
            _lblPercent.FontSize = 11.5;
            _lblPercent.FontWeight = FontWeights.SemiBold;
            _lblPercent.Foreground = new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69));
            _lblPercent.Margin = new Thickness(10, 0, 0, 0);
            _lblPercent.MinWidth = 34;
            _lblPercent.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(_lblPercent, 1);
            progressGrid.Children.Add(_lblPercent);
            footerStack.Children.Add(progressGrid);

            _lblStatus = new TextBlock();
            _lblStatus.Text = "Pronto para instalar com 1 clique na sua pasta pessoal.";
            _lblStatus.FontSize = 12;
            _lblStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69));
            _lblStatus.Margin = new Thickness(0, 0, 0, 12);
            _lblStatus.TextTrimming = TextTrimming.CharacterEllipsis;
            footerStack.Children.Add(_lblStatus);

            var btnRow = new DockPanel();
            var leftBtns = new StackPanel();
            leftBtns.Orientation = Orientation.Horizontal;
            DockPanel.SetDock(leftBtns, Dock.Left);

            _btnUninstall = new Button();
            _btnUninstall.Content = "Desinstalar";
            _btnUninstall.Margin = new Thickness(0, 0, 8, 0);
            StyleButton(_btnUninstall, Color.FromRgb(0xF1, 0xF5, 0xF9), Color.FromRgb(0xE2, 0xE8, 0xF0), Color.FromRgb(0x33, 0x41, 0x55), false);
            _btnUninstall.Click += OnUninstallClick;
            leftBtns.Children.Add(_btnUninstall);

            _btnCancel = new Button();
            _btnCancel.Content = "Cancelar";
            StyleButton(_btnCancel, Color.FromRgb(0xF1, 0xF5, 0xF9), Color.FromRgb(0xE2, 0xE8, 0xF0), Color.FromRgb(0x33, 0x41, 0x55), false);
            _btnCancel.IsEnabled = false;
            _btnCancel.Click += OnCancelClick;
            leftBtns.Children.Add(_btnCancel);
            btnRow.Children.Add(leftBtns);

            var rightBtns = new StackPanel();
            rightBtns.Orientation = Orientation.Horizontal;
            rightBtns.HorizontalAlignment = HorizontalAlignment.Right;

            _btnLaunch = new Button();
            _btnLaunch.Content = "Abrir FolioForge";
            _btnLaunch.Margin = new Thickness(0, 0, 8, 0);
            StyleButton(_btnLaunch, Color.FromRgb(0xF1, 0xF5, 0xF9), Color.FromRgb(0xE2, 0xE8, 0xF0), Color.FromRgb(0x0F, 0x17, 0x2A), false);
            _btnLaunch.IsEnabled = false;
            _btnLaunch.Click += OnLaunchClick;
            rightBtns.Children.Add(_btnLaunch);

            _btnInstall = new Button();
            _btnInstall.Content = "Instalar FolioForge";
            StyleButton(_btnInstall, Color.FromRgb(0x25, 0x63, 0xEB), Color.FromRgb(0x1D, 0x4E, 0xD8), Brushes.White.Color, true);
            _btnInstall.Click += OnInstallClick;
            rightBtns.Children.Add(_btnInstall);
            btnRow.Children.Add(rightBtns);
            footerStack.Children.Add(btnRow);
            footer.Child = footerStack;
            root.Children.Add(footer);

            // Corpo principal enxuto
            var body = new StackPanel();
            body.Margin = new Thickness(24, 18, 24, 18);

            // Card 1: Instalacao Pratica em 1 Clique
            var destCard = new Border();
            destCard.Background = Brushes.White;
            destCard.BorderBrush = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
            destCard.BorderThickness = new Thickness(1);
            destCard.CornerRadius = new CornerRadius(10);
            destCard.Padding = new Thickness(18, 16, 18, 16);
            destCard.Margin = new Thickness(0, 0, 0, 12);

            var destStack = new StackPanel();

            var topInfoRow = new DockPanel();
            topInfoRow.Margin = new Thickness(0, 0, 0, 8);
            _lblDiskInfo = new TextBlock();
            _lblDiskInfo.FontSize = 11.5;
            _lblDiskInfo.Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B));
            _lblDiskInfo.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(_lblDiskInfo, Dock.Right);
            topInfoRow.Children.Add(_lblDiskInfo);

            _lblInstallState = new TextBlock();
            _lblInstallState.FontWeight = FontWeights.SemiBold;
            _lblInstallState.FontSize = 13;
            _lblInstallState.Foreground = new SolidColorBrush(Color.FromRgb(0x0F, 0x17, 0x2A));
            topInfoRow.Children.Add(_lblInstallState);
            destStack.Children.Add(topInfoRow);

            var destSub = new TextBlock();
            destSub.Text = InstallEngine.HasEmbeddedPayload()
                ? "Pasta de instalação local (não exige administrador):"
                : "Pasta de instalação local (usando pacote compacto offline):";
            destSub.FontSize = 12;
            destSub.Foreground = new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69));
            destSub.Margin = new Thickness(0, 0, 0, 6);
            destStack.Children.Add(destSub);

            var destRow = new DockPanel();
            var btnBrowse = new Button();
            btnBrowse.Content = "Alterar pasta…";
            btnBrowse.Margin = new Thickness(8, 0, 0, 0);
            StyleButton(btnBrowse, Color.FromRgb(0xF1, 0xF5, 0xF9), Color.FromRgb(0xE2, 0xE8, 0xF0), Color.FromRgb(0x33, 0x41, 0x55), false);
            DockPanel.SetDock(btnBrowse, Dock.Right);
            btnBrowse.Click += OnBrowseTargetClick;
            destRow.Children.Add(btnBrowse);

            _txtTarget = new TextBox();
            _txtTarget.Text = initialTarget;
            _txtTarget.Padding = new Thickness(10, 7, 10, 7);
            _txtTarget.FontSize = 12.5;
            _txtTarget.BorderBrush = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));
            _txtTarget.BorderThickness = new Thickness(1);
            _txtTarget.VerticalContentAlignment = VerticalAlignment.Center;
            _txtTarget.TextChanged += OnTargetTextChanged;
            destRow.Children.Add(_txtTarget);
            destStack.Children.Add(destRow);

            var scPanel = new WrapPanel();
            scPanel.Margin = new Thickness(0, 12, 0, 0);
            _chkDesktop = new CheckBox();
            _chkDesktop.Content = "Atalho na Área de Trabalho";
            _chkDesktop.IsChecked = true;
            _chkDesktop.FontSize = 12.5;
            _chkDesktop.Margin = new Thickness(0, 0, 18, 4);
            _chkStartMenu = new CheckBox();
            _chkStartMenu.Content = "Menu Iniciar";
            _chkStartMenu.IsChecked = true;
            _chkStartMenu.FontSize = 12.5;
            _chkStartMenu.Margin = new Thickness(0, 0, 18, 4);
            _chkLaunchAfter = new CheckBox();
            _chkLaunchAfter.Content = "Abrir o FolioForge ao concluir";
            _chkLaunchAfter.IsChecked = true;
            _chkLaunchAfter.FontSize = 12.5;
            _chkLaunchAfter.Margin = new Thickness(0, 0, 0, 4);
            scPanel.Children.Add(_chkDesktop);
            scPanel.Children.Add(_chkStartMenu);
            scPanel.Children.Add(_chkLaunchAfter);
            destStack.Children.Add(scPanel);

            destCard.Child = destStack;
            body.Children.Add(destCard);

            // Card 2: Estudio de Icone Recolhivel (Expander)
            var expCard = new Border();
            expCard.Background = Brushes.White;
            expCard.BorderBrush = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
            expCard.BorderThickness = new Thickness(1);
            expCard.CornerRadius = new CornerRadius(10);
            expCard.Padding = new Thickness(14, 10, 14, 10);

            var exp = new Expander();
            exp.IsExpanded = false;
            var expHeader = new TextBlock();
            expHeader.Text = "Personalizar ícone do aplicativo e opções avançadas";
            expHeader.FontWeight = FontWeights.SemiBold;
            expHeader.FontSize = 12.5;
            expHeader.Foreground = new SolidColorBrush(Color.FromRgb(0x1E, 0x29, 0x3B));
            exp.Header = expHeader;

            var iconGrid = new Grid();
            iconGrid.Margin = new Thickness(0, 12, 0, 4);
            var col0 = new ColumnDefinition();
            col0.Width = new GridLength(116);
            var col1 = new ColumnDefinition();
            col1.Width = new GridLength(1, GridUnitType.Star);
            iconGrid.ColumnDefinitions.Add(col0);
            iconGrid.ColumnDefinitions.Add(col1);

            var previewPanel = new StackPanel();
            previewPanel.VerticalAlignment = VerticalAlignment.Center;
            _imgPreview = new System.Windows.Controls.Image();
            _imgPreview.Width = 88;
            _imgPreview.Height = 88;
            previewPanel.Children.Add(_imgPreview);
            var btnExportIcon = new Button();
            btnExportIcon.Content = "Salvar .ICO…";
            btnExportIcon.Margin = new Thickness(0, 8, 0, 0);
            StyleButton(btnExportIcon, Color.FromRgb(0xF1, 0xF5, 0xF9), Color.FromRgb(0xE2, 0xE8, 0xF0), Color.FromRgb(0x33, 0x41, 0x55), false);
            btnExportIcon.FontSize = 11.5;
            btnExportIcon.Click += OnExportIconClick;
            previewPanel.Children.Add(btnExportIcon);
            Grid.SetColumn(previewPanel, 0);
            iconGrid.Children.Add(previewPanel);

            var iconControls = new StackPanel();
            iconControls.Margin = new Thickness(14, 0, 0, 0);
            iconControls.VerticalAlignment = VerticalAlignment.Center;

            var row1 = new WrapPanel();
            row1.Margin = new Thickness(0, 0, 0, 10);
            row1.Children.Add(MakeLabel("Tema:"));
            _cmbTheme = new ComboBox();
            _cmbTheme.Width = 170;
            _cmbTheme.Margin = new Thickness(6, 0, 14, 0);
            for (int i = 0; i < IconFactory.Presets.Length; i++)
            {
                _cmbTheme.Items.Add(IconFactory.Presets[i]);
            }
            _cmbTheme.SelectedItem = IconFactory.FindPreset(initialOpt.ThemeKey);
            _cmbTheme.SelectionChanged += OnThemeChanged;
            row1.Children.Add(_cmbTheme);

            row1.Children.Add(MakeLabel("Selo (1-4):"));
            _txtBadge = new TextBox();
            _txtBadge.Width = 64;
            _txtBadge.MaxLength = 4;
            _txtBadge.Text = initialOpt.BadgeText;
            _txtBadge.Padding = new Thickness(6, 4, 6, 4);
            _txtBadge.Margin = new Thickness(6, 0, 0, 0);
            _txtBadge.TextChanged += OnBadgeOrColorChanged;
            row1.Children.Add(_txtBadge);
            iconControls.Children.Add(row1);

            var row2 = new WrapPanel();
            row2.Margin = new Thickness(0, 0, 0, 8);
            row2.Children.Add(MakeLabel("Cor Primária:"));
            _txtPrimaryHex = new TextBox();
            _txtPrimaryHex.Width = 82;
            _txtPrimaryHex.Text = initialOpt.PrimaryHex;
            _txtPrimaryHex.Padding = new Thickness(6, 4, 6, 4);
            _txtPrimaryHex.Margin = new Thickness(6, 0, 14, 0);
            _txtPrimaryHex.TextChanged += OnBadgeOrColorChanged;
            row2.Children.Add(_txtPrimaryHex);

            row2.Children.Add(MakeLabel("Destaque:"));
            _txtAccentHex = new TextBox();
            _txtAccentHex.Width = 82;
            _txtAccentHex.Text = initialOpt.AccentHex;
            _txtAccentHex.Padding = new Thickness(6, 4, 6, 4);
            _txtAccentHex.Margin = new Thickness(6, 0, 0, 0);
            _txtAccentHex.TextChanged += OnBadgeOrColorChanged;
            row2.Children.Add(_txtAccentHex);
            iconControls.Children.Add(row2);

            _chkPen = new CheckBox();
            _chkPen.Content = "Incluir caneta de edição no ícone";
            _chkPen.IsChecked = initialOpt.ShowPen;
            _chkPen.FontSize = 12;
            _chkPen.Checked += OnPenChanged;
            _chkPen.Unchecked += OnPenChanged;
            iconControls.Children.Add(_chkPen);

            Grid.SetColumn(iconControls, 1);
            iconGrid.Children.Add(iconControls);
            exp.Content = iconGrid;
            expCard.Child = exp;
            body.Children.Add(expCard);

            root.Children.Add(body);
            Content = root;

            RefreshIconPreview();
            RefreshTargetState();
        }

        private static Border MakeHighlightPill(string text)
        {
            var b = new Border();
            b.Background = new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
            b.CornerRadius = new CornerRadius(12);
            b.Padding = new Thickness(10, 4, 10, 4);
            b.Margin = new Thickness(0, 0, 8, 4);
            var tb = new TextBlock();
            tb.Text = text;
            tb.Foreground = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
            tb.FontSize = 11.5;
            tb.FontWeight = FontWeights.Medium;
            b.Child = tb;
            return b;
        }

        private static void StyleButton(Button btn, Color normalBg, Color hoverBg, Color fg, bool isPrimary)
        {
            btn.Foreground = new SolidColorBrush(fg);
            btn.Background = new SolidColorBrush(normalBg);
            btn.FontSize = isPrimary ? 13 : 12.5;
            btn.FontWeight = isPrimary ? FontWeights.SemiBold : FontWeights.Medium;
            btn.Padding = isPrimary ? new Thickness(20, 9, 20, 9) : new Thickness(13, 8, 13, 8);
            btn.BorderThickness = new Thickness(isPrimary ? 0 : 1);
            btn.BorderBrush = new SolidColorBrush(isPrimary ? normalBg : Color.FromRgb(0xCB, 0xD5, 0xE1));
            btn.Cursor = System.Windows.Input.Cursors.Hand;

            var borderFactory = new FrameworkElementFactory(typeof(Border), "bd");
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
            borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            borderFactory.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
            borderFactory.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
            borderFactory.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));

            var cpFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            cpFactory.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cpFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.AppendChild(cpFactory);

            var tpl = new ControlTemplate(typeof(Button));
            tpl.VisualTree = borderFactory;

            var hoverTrig = new Trigger();
            hoverTrig.Property = UIElement.IsMouseOverProperty;
            hoverTrig.Value = true;
            hoverTrig.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(hoverBg), "bd"));
            tpl.Triggers.Add(hoverTrig);

            var disTrig = new Trigger();
            disTrig.Property = UIElement.IsEnabledProperty;
            disTrig.Value = false;
            disTrig.Setters.Add(new Setter(UIElement.OpacityProperty, 0.55));
            tpl.Triggers.Add(disTrig);

            btn.Template = tpl;
        }

        private static TextBlock MakeLabel(string text)
        {
            var tb = new TextBlock();
            tb.Text = text;
            tb.VerticalAlignment = VerticalAlignment.Center;
            tb.FontSize = 12;
            tb.Foreground = new SolidColorBrush(Color.FromRgb(0x33, 0x41, 0x55));
            return tb;
        }

        private IconOptions ReadOptions()
        {
            IconPreset p = _cmbTheme.SelectedItem as IconPreset;
            var opt = new IconOptions();
            opt.ThemeKey = p != null ? p.Key : "AcrobatCrimson";
            opt.BadgeText = IconFactory.NormalizeBadge(_txtBadge.Text);
            opt.PrimaryHex = _txtPrimaryHex.Text;
            opt.AccentHex = _txtAccentHex.Text;
            opt.ShowPen = _chkPen.IsChecked == true;
            return opt;
        }

        private void RefreshIconPreview()
        {
            try
            {
                IconOptions opt = ReadOptions();
                byte[] png = IconFactory.RenderPngBytes(opt, 256);
                using (var ms = new MemoryStream(png))
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                    _imgPreview.Source = bmp;
                    _heroIcon.Source = bmp;
                    Icon = bmp;
                }
            }
            catch { }
        }

        private void RefreshTargetState()
        {
            if (_txtTarget == null || _lblInstallState == null || _lblDiskInfo == null || _btnInstall == null)
            {
                return;
            }
            try
            {
                string raw = _txtTarget.Text != null ? _txtTarget.Text.Trim() : string.Empty;
                bool installed = false;
                if (!string.IsNullOrEmpty(raw))
                {
                    string exe = Path.Combine(raw, "PDFStudio.App.exe");
                    string man = Path.Combine(raw, InstallEngine.ManifestFileName);
                    installed = File.Exists(exe) && File.Exists(man);
                }

                _lblInstallState.Text = installed
                    ? "Instalação existente detectada — atualização direta pronta"
                    : "Instalação nova (recomendado)";
                _btnInstall.Content = installed ? "Atualizar FolioForge" : "Instalar FolioForge";

                if (!string.IsNullOrEmpty(raw))
                {
                    string root = Path.GetPathRoot(Path.GetFullPath(raw));
                    if (!string.IsNullOrEmpty(root))
                    {
                        var di = new DriveInfo(root);
                        if (di.IsReady)
                        {
                            double freeGb = di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                            _lblDiskInfo.Text = string.Format(
                                CultureInfo.CurrentCulture,
                                "~3,4 GB necessários  •  {0:0.0} GB livres em {1}",
                                freeGb,
                                di.Name.TrimEnd('\\'));
                            return;
                        }
                    }
                }
                _lblDiskInfo.Text = "~3,4 GB necessários em disco";
            }
            catch
            {
                _lblDiskInfo.Text = "~3,4 GB necessários em disco";
            }
        }

        private void OnTargetTextChanged(object sender, TextChangedEventArgs e)
        {
            RefreshTargetState();
        }

        private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
        {
            IconPreset p = _cmbTheme.SelectedItem as IconPreset;
            if (p == null) return;
            _updatingInputs = true;
            _txtBadge.Text = p.DefaultBadge;
            _txtPrimaryHex.Text = p.PrimaryHex;
            _txtAccentHex.Text = p.AccentHex;
            _updatingInputs = false;
            RefreshIconPreview();
        }

        private void OnBadgeOrColorChanged(object sender, TextChangedEventArgs e)
        {
            if (!_updatingInputs) RefreshIconPreview();
        }

        private void OnPenChanged(object sender, RoutedEventArgs e)
        {
            RefreshIconPreview();
        }

        private void OnBrowseTargetClick(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog();
            dlg.Title = "Escolha a pasta de destino para instalação";
            dlg.FileName = "FolioForge";
            dlg.CheckFileExists = false;
            dlg.CheckPathExists = true;
            dlg.ValidateNames = false;
            try
            {
                if (!string.IsNullOrWhiteSpace(_txtTarget.Text))
                {
                    string parent = Path.GetDirectoryName(_txtTarget.Text.Trim());
                    if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                    {
                        dlg.InitialDirectory = parent;
                    }
                }
            }
            catch { }
            if (dlg.ShowDialog() == true)
            {
                string dir = Path.GetDirectoryName(dlg.FileName);
                if (!string.IsNullOrEmpty(dir))
                {
                    _txtTarget.Text = Path.Combine(dir, "FolioForge");
                }
            }
        }

        private void OnExportIconClick(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog();
            dlg.Title = "Exportar Ícone Personalizado (.ICO)";
            dlg.Filter = "Ícone Windows (*.ico)|*.ico";
            dlg.FileName = "folioforge-custom.ico";
            if (dlg.ShowDialog() == true)
            {
                IconOptions opt = ReadOptions();
                string icoPath = dlg.FileName;
                string pngPath = Path.ChangeExtension(icoPath, ".png");
                IconFactory.SaveIconFiles(icoPath, pngPath, opt);
                _lblStatus.Text = "Ícone salvo em " + icoPath;
            }
        }

        private void SetBusy(bool busy)
        {
            _btnInstall.IsEnabled = !busy;
            _btnUninstall.IsEnabled = !busy;
            _btnCancel.IsEnabled = busy;
            _cmbTheme.IsEnabled = !busy;
            _txtBadge.IsEnabled = !busy;
            _txtTarget.IsEnabled = !busy;
        }

        private void OnInstallClick(object sender, RoutedEventArgs e)
        {
            string target = _txtTarget.Text;
            IconOptions opt = ReadOptions();
            bool desk = _chkDesktop.IsChecked == true;
            bool menu = _chkStartMenu.IsChecked == true;
            bool launchAfter = _chkLaunchAfter.IsChecked == true;

            _cts = new CancellationTokenSource();
            SetBusy(true);
            _btnLaunch.IsEnabled = false;
            _progressBar.Foreground = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB));
            _progressBar.Value = 2;
            _lblPercent.Text = "2%";
            _lblStatus.Text = "Preparando instalação...";

            CancellationToken token = _cts.Token;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    InstallResult res = InstallEngine.Install(
                        target,
                        null,
                        opt,
                        desk,
                        menu,
                        delegate(int pct, string msg)
                        {
                            Dispatcher.BeginInvoke(new Action(delegate
                            {
                                _progressBar.Value = pct;
                                _lblPercent.Text = string.Format(CultureInfo.InvariantCulture, "{0}%", pct);
                                _lblStatus.Text = msg;
                            }));
                        },
                        token);

                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _lastInstalledExe = res.ExecutablePath;
                        _progressBar.Value = 100;
                        _progressBar.Foreground = new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A));
                        _lblPercent.Text = "100%";
                        _lblStatus.Text = res.Summary;
                        _btnLaunch.IsEnabled = File.Exists(res.ExecutablePath);
                        SetBusy(false);
                        RefreshTargetState();
                        if (launchAfter && File.Exists(res.ExecutablePath))
                        {
                            Process.Start(new ProcessStartInfo(res.ExecutablePath) { UseShellExecute = true });
                            Close();
                        }
                    }));
                }
                catch (OperationCanceledException)
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _progressBar.Value = 0;
                        _lblPercent.Text = "0%";
                        _lblStatus.Text = "Instalação cancelada pelo usuário.";
                        SetBusy(false);
                    }));
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _progressBar.Value = 0;
                        _lblPercent.Text = "0%";
                        _lblStatus.Text = "Erro: " + ex.Message;
                        SetBusy(false);
                        MessageBox.Show(ex.Message, "FolioForge Setup", MessageBoxButton.OK, MessageBoxImage.Error);
                    }));
                }
            });
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            if (_cts != null)
            {
                _cts.Cancel();
            }
        }

        private void OnUninstallClick(object sender, RoutedEventArgs e)
        {
            string target = _txtTarget.Text;
            SetBusy(true);
            _btnLaunch.IsEnabled = false;
            _progressBar.Foreground = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB));
            _progressBar.Value = 10;
            _lblPercent.Text = "10%";
            _lblStatus.Text = "Desinstalando arquivos...";

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    bool removed = InstallEngine.Uninstall(target, delegate(int pct, string msg)
                    {
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            _progressBar.Value = pct;
                            _lblPercent.Text = string.Format(CultureInfo.InvariantCulture, "{0}%", pct);
                            _lblStatus.Text = msg;
                        }));
                    });
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _progressBar.Value = removed ? 100 : 0;
                        _lblPercent.Text = removed ? "100%" : "0%";
                        if (removed) _progressBar.Foreground = new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A));
                        _lblStatus.Text = removed
                            ? "Desinstalado com sucesso."
                            : "Nenhuma instalação encontrada na pasta selecionada.";
                        SetBusy(false);
                        RefreshTargetState();
                    }));
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _lblPercent.Text = "0%";
                        _lblStatus.Text = "Falha ao desinstalar: " + ex.Message;
                        SetBusy(false);
                    }));
                }
            });
        }

        private void OnLaunchClick(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_lastInstalledExe) && File.Exists(_lastInstalledExe))
            {
                Process.Start(new ProcessStartInfo(_lastInstalledExe) { UseShellExecute = true });
                Close();
            }
        }
    }

    internal static class Program
    {
        [STAThread]
        internal static int Main(string[] args)
        {
            bool silent = false;
            bool uninstall = false;
            bool showErrors = false;
            int waitFor = 0;
            bool desk = false;
            bool menu = false;
            string target = InstallEngine.GetDefaultTargetDir();
            string source = null;
            string exportIcon = null;
            var opt = new IconOptions();

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.Equals(a, "--silent", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a, "/S", StringComparison.OrdinalIgnoreCase))
                {
                    silent = true;
                }
                else if (string.Equals(a, "--uninstall", StringComparison.OrdinalIgnoreCase))
                {
                    uninstall = true;
                }
                else if (a.StartsWith("--wait-for=", StringComparison.OrdinalIgnoreCase))
                    int.TryParse(a.Substring("--wait-for=".Length), out waitFor);
                else if (a == "--show-errors") showErrors = true;
                else if (string.Equals(a, "--desktop-shortcut", StringComparison.OrdinalIgnoreCase))
                {
                    desk = true;
                }
                else if (string.Equals(a, "--startmenu-shortcut", StringComparison.OrdinalIgnoreCase))
                {
                    menu = true;
                }
                else if (string.Equals(a, "--no-pen", StringComparison.OrdinalIgnoreCase))
                {
                    opt.ShowPen = false;
                }
                else if (a.StartsWith("--target=", StringComparison.OrdinalIgnoreCase))
                {
                    target = a.Substring("--target=".Length).Trim('"');
                }
                else if (a.StartsWith("--source=", StringComparison.OrdinalIgnoreCase))
                {
                    source = a.Substring("--source=".Length).Trim('"');
                }
                else if (a.StartsWith("--theme=", StringComparison.OrdinalIgnoreCase))
                {
                    opt.ThemeKey = a.Substring("--theme=".Length).Trim('"');
                    IconPreset p = IconFactory.FindPreset(opt.ThemeKey);
                    opt.PrimaryHex = p.PrimaryHex;
                    opt.AccentHex = p.AccentHex;
                }
                else if (a.StartsWith("--badge=", StringComparison.OrdinalIgnoreCase))
                {
                    opt.BadgeText = a.Substring("--badge=".Length).Trim('"');
                }
                else if (a.StartsWith("--primary=", StringComparison.OrdinalIgnoreCase))
                {
                    opt.PrimaryHex = a.Substring("--primary=".Length).Trim('"');
                }
                else if (a.StartsWith("--accent=", StringComparison.OrdinalIgnoreCase))
                {
                    opt.AccentHex = a.Substring("--accent=".Length).Trim('"');
                }
                else if (a.StartsWith("--export-icon=", StringComparison.OrdinalIgnoreCase))
                {
                    exportIcon = a.Substring("--export-icon=".Length).Trim('"');
                }
            }

            string self = Assembly.GetExecutingAssembly().Location;
            if (string.Equals(Path.GetFileName(self), "Desinstalar.exe", StringComparison.OrdinalIgnoreCase))
            {
                string root = Path.GetDirectoryName(self);
                if (!silent && MessageBox.Show("Desinstalar o FolioForge de " + root + "?\nSeus documentos serão preservados.",
                    "FolioForge", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                    return 0;
                string temporary = Path.Combine(Path.GetTempPath(), "pdfstudio-uninstall-" + Guid.NewGuid().ToString("N") + ".exe");
                try
                {
                    File.Copy(self, temporary);
                    var start = new ProcessStartInfo(temporary, "--silent --uninstall --wait-for=" + Process.GetCurrentProcess().Id +
                        " --target=\"" + root + "\"" + (silent ? "" : " --show-errors"));
                    start.UseShellExecute = false;
                    start.CreateNoWindow = true;
                    using (Process worker = Process.Start(start)) { }
                    return 0;
                }
                catch (Exception ex)
                {
                    if (!silent) MessageBox.Show(ex.Message, "Desinstalar FolioForge");
                    return 2;
                }
            }
            if (waitFor > 0)
            {
                try { using (Process parent = Process.GetProcessById(waitFor)) parent.WaitForExit(10000); }
                catch (ArgumentException) { } // Parent already exited.
            }
            if (!string.IsNullOrWhiteSpace(exportIcon))
            {
                IconFactory.SaveIconFiles(exportIcon, Path.ChangeExtension(exportIcon, ".png"), opt);
                if (silent || (!uninstall && args.Length == 1))
                {
                    return 0;
                }
            }

            if (silent)
            {
                try
                {
                    if (uninstall)
                    {
                        return InstallEngine.Uninstall(target, null) ? 0 : 1;
                    }
                    InstallEngine.Install(target, source, opt, desk, menu, null, CancellationToken.None);
                    return 0;
                }
                catch (Exception ex)
                {
                    if (showErrors) MessageBox.Show(ex.Message, "Desinstalar FolioForge");
                    return 2;
                }
            }

            var app = new Application();
            var win = new SetupWindow(opt, target);
            app.Run(win);
            return 0;
        }
    }
}
'@

    $SetupSource = $SetupSource.Replace("__PACKAGE_VERSION__", $release)
    Set-Content -LiteralPath $SetupCsPath -Value $SetupSource -Encoding UTF8

    $Refs = @(
        "/reference:$FxDir\System.dll"
        "/reference:$FxDir\System.Core.dll"
        "/reference:$FxDir\System.Drawing.dll"
        "/reference:$FxDir\System.IO.Compression.dll"
        "/reference:$FxDir\System.IO.Compression.FileSystem.dll"
        "/reference:$FxDir\System.Xaml.dll"
        "/reference:$WpfDir\PresentationCore.dll"
        "/reference:$WpfDir\PresentationFramework.dll"
        "/reference:$WpfDir\WindowsBase.dll"
    )

    # 3. Compilar primeiro versao Mini (<100 KB) e usa-la para gerar o icone personalizado default Acrobat Red
    $MiniExe = Join-Path $OutFull "FolioForge-Setup-Mini.exe"
    $FallbackIcon = Join-Path $RepoRoot "src\PDFStudio.App\appicon.ico"
    & $CscExe /nologo /target:winexe /platform:anycpu /optimize+ "/win32icon:$FallbackIcon" "/out:$MiniExe" @Refs $SetupCsPath $RegistrationSource
    if ($LASTEXITCODE -ne 0) {
        throw "Falha ao compilar FolioForge-Setup-Mini.exe ($LASTEXITCODE)"
    }

    $GeneratedIco = Join-Path $OutFull "appicon-custom.ico"
    Sign-PackageFile $MiniExe
    & $MiniExe "--theme=$Theme" "--badge=$Badge" "--export-icon=$GeneratedIco" --silent | Out-Null
    $SetupIconToEmbed = if (Test-Path $GeneratedIco) { $GeneratedIco } else { $FallbackIcon }

    # Recompilar Mini com o novo icone multi-resolucao Acrobat/Personalizado
    & $CscExe /nologo /target:winexe /platform:anycpu /optimize+ "/win32icon:$SetupIconToEmbed" "/out:$MiniExe" @Refs $SetupCsPath $RegistrationSource
    if ($LASTEXITCODE -ne 0) {
        throw "Falha ao recompilar FolioForge-Setup-Mini.exe com icone ($LASTEXITCODE)"
    }

    # 4. Montar payload compacto (exclui simbolos .pdb/.lib e satelites de idiomas nao usados) ou atualizar zip existente
    Sign-PackageFile $MiniExe
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $PayloadZipPath = Join-Path $TempDir "payload.zip"
    $CompactBundlePath = Join-Path $OutFull "FolioForge-Setup-Compact.zip"
    if ($FastZipMode) {
        Write-Host "Atualizando Desinstalar.exe dentro do pacote compacto existente..." -ForegroundColor Cyan
        Copy-Item -LiteralPath $ExistingCompactZip -Destination $PayloadZipPath -Force
        $archive = [IO.Compression.ZipFile]::Open($PayloadZipPath, [IO.Compression.ZipArchiveMode]::Update)
        try {
            $oldUninst = $archive.GetEntry("Desinstalar.exe")
            if ($null -ne $oldUninst) { $oldUninst.Delete() }
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $MiniExe, "Desinstalar.exe",
                [IO.Compression.CompressionLevel]::Optimal) | Out-Null
        } finally { $archive.Dispose() }
        Move-Item -LiteralPath $PayloadZipPath -Destination $CompactBundlePath -Force
    }
    else {
        $ExcludedCultures = @("cs", "de", "es", "fr", "it", "ja", "ko", "pl", "ru", "tr", "zh-Hans", "zh-Hant")
        $archive = [IO.Compression.ZipFile]::Open($PayloadZipPath, [IO.Compression.ZipArchiveMode]::Create)
        try {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $MiniExe, "Desinstalar.exe") | Out-Null
            foreach ($file in [IO.Directory]::EnumerateFiles($PublishFull, '*', [IO.SearchOption]::AllDirectories)) {
                if ([IO.Path]::GetExtension($file) -in @('.pdb', '.lib')) { continue }
                $rel = $file.Substring($PublishFull.Length + 1).Replace('\', '/')
                if ($ExcludedCultures -contains $rel.Split('/')[0]) { continue }
                [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file, $rel,
                    [IO.Compression.CompressionLevel]::Optimal) | Out-Null
            }
        } finally { $archive.Dispose() }

        Move-Item -LiteralPath $PayloadZipPath -Destination $CompactBundlePath -Force
    }

    # 5. Compilar o instalador executavel unico completo (FolioForge-Setup.exe) com payload embutido
    $SetupExe = Join-Path $OutFull "FolioForge-Setup.exe"
    & $CscExe /nologo /target:winexe /platform:anycpu /optimize+ `
        "/win32icon:$SetupIconToEmbed" `
        "/resource:$CompactBundlePath,PDFStudioSetup.payload.zip" `
        "/out:$SetupExe" @Refs $SetupCsPath $RegistrationSource
    if ($LASTEXITCODE -ne 0) {
        throw "Falha ao compilar FolioForge-Setup.exe ($LASTEXITCODE)"
    }

    # Copia tambem na raiz do repositorio para acesso imediato
    Sign-PackageFile $SetupExe
    if (!$CandidateOnly) {
        $RootExeCopy = Join-Path $WorkspaceRoot "FolioForge-Setup.exe"
        $ready = Join-Path $WorkspaceRoot ("FolioForge-" + [guid]::NewGuid().ToString('N') + ".tmp")
        try {
            [IO.File]::Copy($SetupExe, $ready)
            if ([IO.File]::Exists($RootExeCopy)) { [IO.File]::Replace($ready, $RootExeCopy, [System.Management.Automation.Language.NullString]::Value) }
            else { [IO.File]::Move($ready, $RootExeCopy) }
        } finally {
            if ([IO.File]::Exists($ready)) { [IO.File]::Delete($ready) }
        }

    }

    # Opcional: se Inno Setup estiver disponivel, gera tambem a variante Inno
    $Iscc = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
    if ($null -ne $Iscc) {
        & $Iscc "/DMyAppVersion=$release" "/DPublishDir=$PublishFull" "/O$OutFull" '/FFolioForge-Setup-Inno' (Join-Path $RepoRoot "installer\setup.iss")
        if ($LASTEXITCODE -ne 0) { throw "Falha ao compilar a variante Inno Setup ($LASTEXITCODE)." }
        Sign-PackageFile (Join-Path $OutFull 'FolioForge-Setup-Inno.exe')
    }

    $SetupMb = [Math]::Round(((Get-Item $SetupExe).Length / 1MB), 2)
    $MiniKb = [Math]::Round(((Get-Item $MiniExe).Length / 1KB), 1)
    Write-Host "Instaladores gerados com sucesso:" -ForegroundColor Green
    Write-Host "  - $SetupExe ($SetupMb MB, autossuficiente offline + icone personalizavel)" -ForegroundColor Green
    Write-Host "  - $MiniExe ($MiniKb KB, mini instalador GUI + estudio de icone)" -ForegroundColor Green
    if (!$CandidateOnly) { Write-Host "  - $RootExeCopy ($SetupMb MB)" -ForegroundColor Green }
}
finally {
    try { Remove-Item -LiteralPath $TempDir -Recurse -Force -ErrorAction SilentlyContinue } catch { }
}
