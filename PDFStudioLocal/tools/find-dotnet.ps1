# Resolve the stable SDK using the unchanged global.json.
$ErrorActionPreference = 'Stop'
$taskRepoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$taskLocalHost = Join-Path $env:LOCALAPPDATA 'PDFStudioLocal/dotnet/dotnet.exe'
$taskPathHost = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
Push-Location -LiteralPath $taskRepoRoot
try {
    foreach ($taskHost in @($taskLocalHost, $taskPathHost)) {
        if ($taskHost -and (Test-Path -LiteralPath $taskHost)) {
            $taskVersion = & $taskHost --version 2>$null
            if ($LASTEXITCODE -eq 0 -and $taskVersion -match '^10\.0\.4\d\d$') { return $taskHost }
        }
    }
    throw 'Stable SDK required by global.json unavailable. Run tools/install-local-dotnet.ps1.'
} finally { Pop-Location }
