[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$taskRepoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$taskSdkVersion = (Get-Content (Join-Path $taskRepoRoot 'global.json') -Raw | ConvertFrom-Json).sdk.version
$taskMetadata = Invoke-RestMethod 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json'
$taskSdk = $taskMetadata.releases.sdk | Where-Object version -eq $taskSdkVersion | Select-Object -First 1
$taskPackage = $taskSdk.files | Where-Object { $_.rid -eq 'win-x64' -and $_.name -like '*.zip' }
if (-not $taskPackage) { throw "Official SDK package $taskSdkVersion unavailable." }
$taskArchive = Join-Path $env:TEMP "pdfstudio-sdk-$([guid]::NewGuid().ToString('N')).zip"
$taskInstallRoot = Join-Path $env:LOCALAPPDATA 'PDFStudioLocal/dotnet'
try {
    Invoke-WebRequest $taskPackage.url -OutFile $taskArchive
    if ((Get-FileHash $taskArchive -Algorithm SHA512).Hash -ne $taskPackage.hash) { throw 'SDK SHA512 mismatch.' }
    Expand-Archive -LiteralPath $taskArchive -DestinationPath $taskInstallRoot -Force
    & (Join-Path $PSScriptRoot 'gen-local-dotnet.ps1')
} finally {
    if (Test-Path -LiteralPath $taskArchive) { Remove-Item -LiteralPath $taskArchive }
}
