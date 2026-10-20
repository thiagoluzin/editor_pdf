# Local Windows x64 candidate. Refuses to reuse an existing destination.
[CmdletBinding()]
param([string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$Dotnet = & (Join-Path $PSScriptRoot 'find-dotnet.ps1')
$Root = Split-Path -Parent $PSScriptRoot
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $Root ('artifacts/candidates/' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
$Out = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $Out) { throw "Destination already exists: $Out. Choose a new candidate directory." }
foreach ($required in @('native/pdfium/pdfium.dll','native/qpdf/qpdf.exe','models/ocr/latin_dict.txt',
    'models/ocr/ch_PP-OCRv4_det_mobile.onnx','models/ocr/ch_ppocr_mobile_v2.0_cls_mobile.onnx','models/ocr/latin_PP-OCRv3_rec_mobile.onnx')) {
    if (-not (Test-Path -LiteralPath (Join-Path $Root $required))) { throw "Missing dependency: $required" }
}
New-Item -ItemType Directory -Path $Out | Out-Null
& $Dotnet publish (Join-Path $Root 'src/PDFStudio.App/PDFStudio.App.csproj') `
    -c Release -r win-x64 --self-contained true -warnaserror -p:PublishSingleFile=false -o $Out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE); partial candidate retained at $Out" }
foreach ($dir in @('native','models')) {
    $from = Join-Path $Root $dir
    $to = Join-Path $Out $dir
    if (Test-Path -LiteralPath $to) { throw "Unexpected publish content: $to" }
    Copy-Item -LiteralPath $from -Destination $to -Recurse
}
foreach ($forbidden in @('logs','workspace','cache','publication-recovery','preferences.json')) {
    if (Test-Path -LiteralPath (Join-Path $Out $forbidden)) { throw "Unexpected user data in candidate: $forbidden" }
}
Get-ChildItem -LiteralPath $Out -File -Recurse | ForEach-Object {
    [pscustomobject]@{ Path = [IO.Path]::GetRelativePath($Out, $_.FullName); Bytes = $_.Length;
        SHA256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
} | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $Out 'manifest-sha256.json') -Encoding utf8
Write-Host "Candidate ready: $Out"
