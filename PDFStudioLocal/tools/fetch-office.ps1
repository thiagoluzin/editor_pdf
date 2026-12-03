[CmdletBinding()]
param([string]$Archive)
$ErrorActionPreference = 'Stop'
$version = '26.8.3'
$hash = '0E6918C273EABBDBBD800EE0DACBBF130A14C13C2E4CEC861B06DD59E015BF94'
$dest = Join-Path (Split-Path -Parent $PSScriptRoot) 'native/libreoffice'
$stamp = Join-Path $dest '.release-sha256'
if ((Test-Path -LiteralPath $stamp) -and (Get-Content $stamp -Raw).Trim() -eq $hash -and
    (Test-Path -LiteralPath (Join-Path $dest 'program/soffice.exe'))) { return }
$image = Join-Path ([IO.Path]::GetTempPath()) ('pdfstudio-office-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $image | Out-Null
if (!$Archive) {
    $Archive = Join-Path $image "LibreOffice_${version}_Win_x86-64.msi"
    Invoke-WebRequest "https://download.documentfoundation.org/libreoffice/stable/$version/win/x86_64/LibreOffice_${version}_Win_x86-64.msi" -OutFile $Archive
}
$Archive = (Resolve-Path -LiteralPath $Archive).Path
if ((Get-FileHash -LiteralPath $Archive).Hash -ne $hash) { throw 'SHA-256 do LibreOffice incorreto.' }
$payload = Join-Path $image 'payload'
$msi = Start-Process msiexec.exe -Wait -PassThru -WindowStyle Hidden -ArgumentList @('/a', ('"{0}"' -f $Archive), ('TARGETDIR="{0}"' -f $payload), '/qn', '/norestart')
if ($msi.ExitCode -ne 0 -or !(Test-Path (Join-Path $payload 'program/soffice.exe'))) { throw "Falha ao extrair o LibreOffice. Código $($msi.ExitCode)." }
New-Item -ItemType Directory -Force -Path $dest | Out-Null
Get-ChildItem -LiteralPath $payload | Where-Object Extension -ne '.msi' | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination $dest -Recurse -Force
}
Set-Content -LiteralPath $stamp -Value $hash
if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($image)) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and
    [IO.Path]::GetFileName($image) -match '^pdfstudio-office-[a-f0-9]{32}$') {
    Remove-Item -LiteralPath $image -Recurse -Force
}
