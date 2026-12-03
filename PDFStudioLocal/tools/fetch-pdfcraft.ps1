[CmdletBinding()]
param([string]$Archive)
$ErrorActionPreference = 'Stop'
$version = '0.21.1'
$digest = 'FE9708D46AF191AEBB56F70EB32CF8B112B0B9452D17AE6BA3A8C4A8665FE748'
$native = Join-Path (Split-Path -Parent $PSScriptRoot) 'native'
$dest = Join-Path $native "pdfcraft-web-$version"
if (Test-Path -LiteralPath (Join-Path $dest '.release-sha256')) {
    if ((Get-Content (Join-Path $dest '.release-sha256') -Raw).Trim() -eq $digest) { return }
}
$stage = Join-Path ([IO.Path]::GetTempPath()) ("pdfstudio-craft-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    if (!$Archive) {
        $Archive = Join-Path $stage 'release.zip'
        Invoke-WebRequest "https://github.com/storytold/pdfcraft/releases/download/v$version/pdfcraft-web-$version.zip" -OutFile $Archive
    }
    if ((Get-FileHash -LiteralPath $Archive -Algorithm SHA256).Hash -ne $digest) { throw 'SHA-256 do PdfCraft incorreto.' }
    Expand-Archive -LiteralPath $Archive -DestinationPath $stage
    New-Item -ItemType Directory -Path $native -Force | Out-Null
    if (Test-Path -LiteralPath $dest) { throw "Distribuição incompleta já existe em $dest." }
    Copy-Item -LiteralPath (Join-Path $stage "pdfcraft-web-$version") -Destination $dest -Recurse
    Set-Content -LiteralPath (Join-Path $dest '.release-sha256') -Value $digest
} finally {
    $stagePath = [IO.Path]::GetFullPath($stage)
    if ([IO.Path]::GetDirectoryName($stagePath) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and
        [IO.Path]::GetFileName($stagePath) -match '^pdfstudio-craft-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $stagePath -Recurse -Force
    }
}
