# Local Windows x64 candidate. Refuses to reuse an existing destination.
[CmdletBinding()]
param([string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$Dotnet = & (Join-Path $PSScriptRoot 'find-dotnet.ps1')
$Root = Split-Path -Parent $PSScriptRoot
& (Join-Path $PSScriptRoot 'fetch-pdfcraft.ps1')
& (Join-Path $PSScriptRoot 'fetch-office.ps1')
& (Join-Path $PSScriptRoot 'fetch-verapdf.ps1')
& (Join-Path $PSScriptRoot 'fetch-pdfcraft-cli.ps1')
& (Join-Path $PSScriptRoot 'fetch-webview.ps1')
& (Join-Path $PSScriptRoot 'fetch-ghostscript.ps1')
& (Join-Path $PSScriptRoot 'fetch-geospatial.ps1')
& (Join-Path $PSScriptRoot 'fetch-models.ps1')
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $Root ('artifacts/candidates/' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
$Out = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $Out) { throw "Destination already exists: $Out. Choose a new candidate directory." }
$VcRuntimeFiles = @('msvcp140.dll', 'msvcp140_1.dll', 'vcruntime140.dll', 'vcruntime140_1.dll')
foreach ($runtime in $VcRuntimeFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $Root "native/qpdf/$runtime"))) { throw "Missing bundled C++ runtime: $runtime" }
}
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
    & robocopy.exe $from $to /E /XD PdfCraftData /XJ /MT:8 /R:2 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Falha ao copiar $dir para a publicação ($LASTEXITCODE)." }
}
# ONNX Runtime loads next to the application. Its C++ dependencies must be in
# that directory too; DLLs beside the qpdf subprocess are not searched by ORT.
# Reuse the unmodified redistributable files already bundled with qpdf.
& (Join-Path $PSScriptRoot 'copy-native-runtimes.ps1') -Payload $Out
foreach ($runtime in $VcRuntimeFiles) {
    $target = Join-Path $Out $runtime
    if (Test-Path -LiteralPath $target) { throw "Unexpected app-local runtime: $target" }
    Copy-Item -LiteralPath (Join-Path $Root "native/qpdf/$runtime") -Destination $target
}
foreach ($forbidden in @('logs','workspace','cache','publication-recovery','preferences.json')) {
    if (Test-Path -LiteralPath (Join-Path $Out $forbidden)) { throw "Unexpected user data in candidate: $forbidden" }
}
# Match the runtime files distributed by Inno and the portable ZIP. Developer
# symbols and static libraries may exist in the publish tree but are excluded
# from both distributions, so their absence must not invalidate the manifest.
Get-ChildItem -LiteralPath $Out -File -Recurse | Where-Object { $_.Extension -notin @('.pdb', '.lib') } | ForEach-Object {
    [pscustomobject]@{ Path = [IO.Path]::GetRelativePath($Out, $_.FullName); Bytes = $_.Length;
        SHA256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
} | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $Out 'manifest-sha256.json') -Encoding utf8
Write-Host "Candidate ready: $Out"
