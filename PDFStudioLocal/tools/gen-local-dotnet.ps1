# Diagnostic only; fail when SDK selection is incompatible.
$ErrorActionPreference = 'Stop'
$taskHost = & (Join-Path $PSScriptRoot 'find-dotnet.ps1')
foreach ($taskArgument in @('--version', '--info', '--list-sdks')) {
    & $taskHost $taskArgument
    if ($LASTEXITCODE -ne 0) { throw "dotnet $taskArgument failed ($LASTEXITCODE)." }
}
