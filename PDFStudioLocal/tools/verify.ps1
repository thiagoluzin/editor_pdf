[CmdletBinding()]
param(
    [switch]
    $IncludePublish,
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent $PSScriptRoot
$Solution = Join-Path $RepoRoot 'PDFStudioLocal.slnx'
$AppTests = Join-Path $RepoRoot 'tests/app/PDFStudio.Tests.App/PDFStudio.Tests.App.csproj'
$UnitTests = Join-Path $RepoRoot 'tests/unit/PDFStudio.Tests.Unit/PDFStudio.Tests.Unit.csproj'
$App = Join-Path $RepoRoot 'src/PDFStudio.App/PDFStudio.App.csproj'
$Dotnet = & (Join-Path $PSScriptRoot 'find-dotnet.ps1')

if (-not (Test-Path -LiteralPath $Solution)) { throw "Solution not found: $Solution" }
if (-not (Test-Path -LiteralPath $AppTests)) { throw "APP tests not found: $AppTests" }
if (-not (Test-Path -LiteralPath $UnitTests)) { throw "Unit tests not found: $UnitTests" }
if (-not (Test-Path -LiteralPath $App)) { throw "App not found: $App" }

Write-Host '==> Restore' -ForegroundColor Cyan
& $Dotnet restore $Solution --nologo
if ($LASTEXITCODE -ne 0) { throw "Restore failed (code $LASTEXITCODE)." }

Write-Host '==> Build Release' -ForegroundColor Cyan
& $Dotnet build $Solution -c Release --nologo --no-restore -warnaserror
if ($LASTEXITCODE -ne 0) { throw "Build failed (code $LASTEXITCODE)." }

Write-Host '==> Unit tests' -ForegroundColor Cyan
& $Dotnet test $UnitTests -c Release --no-build --logger trx --verbosity minimal
if ($LASTEXITCODE -ne 0) { throw "Unit tests failed (code $LASTEXITCODE)." }

Write-Host '==> APP tests' -ForegroundColor Cyan
& $Dotnet test $AppTests -c Release --no-build --logger trx --verbosity minimal
if ($LASTEXITCODE -ne 0) { throw "APP tests failed (code $LASTEXITCODE)." }

if ($IncludePublish) {
    Write-Host '==> Publish' -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot 'publish.ps1') -OutputDirectory $OutputDirectory
    Write-Host '==> Publish done.' -ForegroundColor Green
}

Write-Host '==> Done.' -ForegroundColor Green
