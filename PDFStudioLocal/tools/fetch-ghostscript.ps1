[CmdletBinding()]
param([string]$Archive)
$ErrorActionPreference = 'Stop'
$dest = Join-Path (Split-Path -Parent $PSScriptRoot) 'native/ghostscript'
$source = Join-Path $dest 'source/ghostscript-10.08.0.tar.xz'
$base = 'https://github.com/ArtifexSoftware/ghostpdl-downloads/releases/download/gs10080'
$binaryHash = '52A91B8BF09298788D7A57B9206127026C23EACD75405F0A131E26DC381DCE50'
$sourceHash = 'C20492BC8EBB96C87FA2E52A0926E1CDA8CDE95D66145E018AC713FED5DA38CF'
$stamp = Join-Path $dest '.release-sha256'
if ((Test-Path $stamp) -and (Get-Content $stamp -Raw).Trim() -eq $binaryHash -and (Test-Path $source) -and
    (Test-Path (Join-Path $dest 'bin/gswin64c.exe'))) { return }
$seven = Get-Command 7z.exe -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
if (!$seven) { $seven = Join-Path $env:ProgramFiles '7-Zip/7z.exe' }
if (!(Test-Path $seven)) { throw 'O empacotamento do Ghostscript requer 7-Zip.' }
New-Item -ItemType Directory -Force -Path (Split-Path $source) | Out-Null
$download = !$Archive
if ($download) { $Archive = Join-Path ([IO.Path]::GetTempPath()) ('pdfstudio-gs-' + [guid]::NewGuid() + '.exe') }
try {
    if ($download) { Invoke-WebRequest "$base/gs10080w64.exe" -OutFile $Archive }
    if ((Get-FileHash $Archive).Hash -ne $binaryHash) { throw 'SHA-256 do Ghostscript incorreto.' }
    & $seven x -y "-o$dest" $Archive 'bin/gswin64c.exe' 'bin/gsdll64.dll' 'Resource/*' 'iccprofiles/*' 'lib/*' 'doc/COPYING' | Out-Null
    if ($LASTEXITCODE -ne 0 -or !(Test-Path (Join-Path $dest 'bin/gsdll64.dll'))) { throw 'Falha ao extrair o Ghostscript.' }
    Invoke-WebRequest "$base/ghostscript-10.08.0.tar.xz" -OutFile $source
    if ((Get-FileHash $source).Hash -ne $sourceHash) { throw 'SHA-256 do código-fonte incorreto.' }
    Set-Content $stamp $binaryHash
} finally {
    if ($download -and (Test-Path $Archive)) { Remove-Item -LiteralPath $Archive }
}
