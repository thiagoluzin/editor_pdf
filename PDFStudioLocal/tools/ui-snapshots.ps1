param([string]$Out = "$env:TEMP\pdfstudio-snaps", [string]$Pdf = "D:\editor_pdf\PDFStudioLocal\artifacts\laudo\MODELO_Laudo_Caracterizador.pdf", [switch]$NoBuild)
$env:PDFSTUDIO_UI_SNAPSHOT_DIR = $Out
$env:PDFSTUDIO_UI_SNAPSHOT_PDF = $Pdf
if (Test-Path $Out) { Remove-Item "$Out\*.png" -Force -ErrorAction SilentlyContinue }
$proj = Join-Path $PSScriptRoot "..\tests\app\PDFStudio.Tests.App\PDFStudio.Tests.App.csproj"
if ($NoBuild) { dotnet test $proj -c Release --no-build --filter "FullyQualifiedName~UiSnapshotHarnessTests" -v q }
else { dotnet test $proj -c Release --filter "FullyQualifiedName~UiSnapshotHarnessTests" -v q }
Get-ChildItem $Out -Filter *.png | Select-Object Name, Length
