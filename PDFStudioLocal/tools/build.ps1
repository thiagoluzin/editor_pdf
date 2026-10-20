<#
.SYNOPSIS
    Build completo da solucao PDFStudioLocal.

.DESCRIPTION
    Executa `dotnet build` na solution. Por padrao tambem promove warnings a
    erros (-warnaserror), porque Directory.Build.props ja liga
    TreatWarningsAsErrors nos projetos de dominio.

    Use -NoWarnAsError quando estiver no meio de uma refatoracao e quiser ver
    todos os warnings de uma vez.

.Uso
    pwsh -File tools/build.ps1
    pwsh -File tools/build.ps1 -Configuration Debug
    pwsh -File tools/build.ps1 -NoWarnAsError
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [switch]$NoWarnAsError,

    [switch]$SkipRestore
)

$ErrorActionPreference = 'Stop'
$Dotnet = & (Join-Path $PSScriptRoot 'find-dotnet.ps1')

$RepoRoot = Split-Path -Parent $PSScriptRoot
# O SDK 10 gera .slnx por padrao; mantemos o formato novo em vez do .sln legado.
$Solution = Join-Path $RepoRoot 'PDFStudioLocal.slnx'

if (-not (Test-Path -LiteralPath $Solution)) {
    throw "Solution nao encontrada: $Solution"
}

Write-Host "==> Build $Configuration ($Solution)" -ForegroundColor Cyan

$dotnetArgs = [System.Collections.Generic.List[string]]::new()
$dotnetArgs.Add('build')
$dotnetArgs.Add($Solution)
$dotnetArgs.Add('-c')
$dotnetArgs.Add($Configuration)
$dotnetArgs.Add('--nologo')

if (-not $SkipRestore) {
    # Restore explicito: deixa a falha de NuGet separada da falha de compilacao.
    Write-Host '==> Restore' -ForegroundColor Cyan
    & $Dotnet restore $Solution --nologo
    if ($LASTEXITCODE -ne 0) { throw "Restore falhou (codigo $LASTEXITCODE)." }
}
$dotnetArgs.Add('--no-restore')

if (-not $NoWarnAsError) {
    $dotnetArgs.Add('-warnaserror')
}

& $Dotnet $dotnetArgs.ToArray()
if ($LASTEXITCODE -ne 0) {
    throw "Build falhou (codigo $LASTEXITCODE)."
}

Write-Host '==> Build concluido.' -ForegroundColor Green

$logDir = Join-Path $env:LOCALAPPDATA 'PDFStudioLocal\logs'
Write-Host "    Logs da aplicacao: $logDir"
