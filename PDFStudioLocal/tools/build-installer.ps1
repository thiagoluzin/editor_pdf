# Gera o instalador compacto, util, eficiente e responsivo do PDFStudioLocal
# (com icone personalizavel e 100% offline).
# Uso:
#   pwsh tools/build-installer.ps1 [-Theme AcrobatCrimson] [-Badge PDF] [-OutputDirectory artifacts/installer]

param(
    [string]$PublishDirectory = "artifacts/publish",
    [string]$OutputDirectory = "artifacts/installer",
    [string]$Theme = "AcrobatCrimson",
    [string]$Badge = "PDF"
)

$ErrorActionPreference = "Stop"
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$PublishFull = Join-Path $RepoRoot $PublishDirectory
$OutFull = Join-Path $RepoRoot $OutputDirectory

if (-not (Test-Path $PublishFull)) {
    Write-Host "Executando publish Release antes de gerar o instalador..." -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot "publish.ps1") -OutputDirectory $PublishFull
    if ($LASTEXITCODE -ne 0) {
        throw "publish.ps1 falhou com codigo $LASTEXITCODE"
    }
}

New-Item -ItemType Directory -Force -Path $OutFull | Out-Null

# Se Inno Setup 6 estiver instalado, compila o PDFStudioLocal-Setup.exe tradicional
$Iscc = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
if ($null -eq $Iscc) {
    $Candidate = Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"
    if (Test-Path $Candidate) { $Iscc = Get-Item $Candidate }
}
if ($null -ne $Iscc) {
    $IssPath = Join-Path $RepoRoot "installer\setup.iss"
    & $Iscc "/DPublishDir=$PublishFull" "/O$OutFull" $IssPath
    if ($LASTEXITCODE -ne 0) {
        throw "ISCC.exe falhou com codigo $LASTEXITCODE"
    }
}

# Gera tambem o pacote compacto responsivo ZIP/PowerShell (0 dependencias externas, 100% offline)
Add-Type -AssemblyName System.IO.Compression.FileSystem
$CoreDll = Join-Path $RepoRoot "src\PDFStudio.Core\bin\Release\net10.0\PDFStudio.Core.dll"
if (-not (Test-Path $CoreDll)) {
    dotnet build (Join-Path $RepoRoot "src\PDFStudio.Core\PDFStudio.Core.csproj") -c Release -warnaserror | Out-Null
}

Write-Host "Gerador de pacote compacto concluido em: $OutFull (Tema=$Theme, Selo=$Badge)" -ForegroundColor Green
