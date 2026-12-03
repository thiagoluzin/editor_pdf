[CmdletBinding()]
param([string]$Archive)
$ErrorActionPreference = 'Stop'
$dest = Join-Path (Split-Path -Parent $PSScriptRoot) 'native/webview2'
$hash = '835DA387DF67797F710881F553BB6934D98F24D08E370456F48D38ED4E072B62'
$exe = Join-Path $dest 'Microsoft.WebView2.FixedVersionRuntime.158.0.4370.33.x64/msedgewebview2.exe'
$stamp = Join-Path $dest '.release-sha256'
if ((Test-Path $stamp) -and (Get-Content $stamp -Raw).Trim() -eq $hash -and
    (Test-Path $exe)) { return }
$download = !$Archive
if ($download) { $Archive = Join-Path ([IO.Path]::GetTempPath()) ('pdfstudio-webview-' + [guid]::NewGuid() + '.cab') }
try {
    if ($download) {
        Invoke-WebRequest 'https://msedge.sf.dl.delivery.mp.microsoft.com/filestreamingservice/files/ecc2761e-1380-46ee-9552-995b039e4e47/Microsoft.WebView2.FixedVersionRuntime.158.0.4370.33.x64.cab' -OutFile $Archive
    }
    if ((Get-FileHash $Archive).Hash -ne $hash) { throw 'SHA-256 do WebView2 incorreto.' }
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    & expand.exe $Archive '-F:*' $dest | Out-Null
    if ($LASTEXITCODE -ne 0 -or !(Test-Path $exe)) { throw 'Falha ao extrair o WebView2 privado.' }
    Set-Content $stamp $hash
} finally {
    if ($download -and (Test-Path $Archive)) { Remove-Item -LiteralPath $Archive }
}
