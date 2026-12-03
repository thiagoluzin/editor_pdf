[CmdletBinding()]
param([string]$Archive)
$ErrorActionPreference = 'Stop'
$version = '0.21.1'
$hash = 'DCBCC2DDC019D85CCA90A8242D5E4DC380F1FF6BFB6B951A89152D1DBAE14CB4'
$dest = Join-Path (Split-Path -Parent $PSScriptRoot) 'native/pdfcraft-cli'
$required = @('pdfcraft-cli.exe','pdfcraft.exe','portable.txt','models/text-recognition.onnx','models/text-detection.onnx',
    'models/text-recognition.onnx.LICENCE.txt','models/text-detection.onnx.LICENCE.txt','models/ATTRIBUTION.txt')
if (!($required | Where-Object { !(Test-Path (Join-Path $dest $_)) }) -and (Test-Path (Join-Path $dest '.release-sha256')) -and
    (Get-Content (Join-Path $dest '.release-sha256') -Raw).Trim() -eq $hash) { return }
$download = !$Archive
if ($download) { $Archive = Join-Path ([IO.Path]::GetTempPath()) ('pdfstudio-cli-' + [guid]::NewGuid() + '.zip') }
try {
    if ($download) {
        Invoke-WebRequest "https://github.com/storytold/pdfcraft/releases/download/v$version/pdfcraft-$version-windows-x64-portable.zip" -OutFile $Archive
    }
    if ((Get-FileHash $Archive).Hash -ne $hash) { throw 'SHA-256 do PdfCraft CLI incorreto.' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($Archive)
    try {
        New-Item -ItemType Directory -Force -Path $dest | Out-Null
        foreach ($entry in $zip.Entries) {
            if (!$entry.Name -or !$entry.FullName.StartsWith("pdfcraft-$version-windows-x64-portable/")) { continue }
            $relative = $entry.FullName.Substring("pdfcraft-$version-windows-x64-portable/".Length)
            $target = [IO.Path]::GetFullPath((Join-Path $dest $relative))
            if (!$target.StartsWith($dest + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Caminho inválido no pacote PdfCraft.' }
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $true)
        }
    } finally { $zip.Dispose() }
    foreach ($file in $required) { if (!(Test-Path (Join-Path $dest $file))) { throw "Componente ausente: $file" } }
    Set-Content (Join-Path $dest '.release-sha256') $hash
} finally {
    if ($download -and (Test-Path $Archive)) { Remove-Item -LiteralPath $Archive }
}
