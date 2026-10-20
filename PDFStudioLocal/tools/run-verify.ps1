[CmdletBinding()]
param([switch]$IncludePublish)
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'verify.ps1') -IncludePublish:$IncludePublish
