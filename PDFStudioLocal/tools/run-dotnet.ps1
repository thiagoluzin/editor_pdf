$ErrorActionPreference = 'Stop'
$taskHost = & (Join-Path $PSScriptRoot 'find-dotnet.ps1')
& $taskHost @args
exit $LASTEXITCODE
