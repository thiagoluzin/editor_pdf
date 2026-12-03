[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$dest = Join-Path (Split-Path -Parent $PSScriptRoot) 'native/verapdf'
$jar = Join-Path $dest 'cli-1.30.4.jar'
$java = Join-Path $dest 'jdk4py/java-runtime/bin/java.exe'
$jarHash = 'F00C4D2A18DD3AF7E9450BC9AC6688726FC4ACF1A9D97D52E3E992021E84F93E'
$runtimeHash = '979626FBDFB41055E501B4B183F28248465B99DD03AECA7BBF3DF37F2F081CAF'
$stamp = Join-Path $dest '.runtime-sha256'
if ((Test-Path $jar) -and (Test-Path $java) -and (Test-Path $stamp) -and
    (Get-Content $stamp -Raw).Trim() -eq $runtimeHash -and (Get-FileHash $jar).Hash -eq $jarHash) { return }
New-Item -ItemType Directory -Force -Path $dest | Out-Null
Invoke-WebRequest 'https://repo.maven.apache.org/maven2/org/verapdf/apps/cli/1.30.4/cli-1.30.4.jar' -OutFile $jar
if ((Get-FileHash $jar).Hash -ne $jarHash) { throw 'SHA-256 do veraPDF incorreto.' }
$zip = Join-Path ([IO.Path]::GetTempPath()) ('pdfstudio-jre-' + [guid]::NewGuid().ToString('N') + '.zip')
try {
    Invoke-WebRequest 'https://files.pythonhosted.org/packages/d3/c5/4c8ef8f6a7d84b63111f372427c762d363953e05ecbdb3d6cb2d6418f815/jdk4py-25.0.5.0-py3-none-win_amd64.whl' -OutFile $zip
    if ((Get-FileHash $zip).Hash -ne $runtimeHash) { throw 'SHA-256 do Java privado incorreto.' }
    Expand-Archive -LiteralPath $zip -DestinationPath $dest -Force
    if (!(Test-Path $java)) { throw 'Runtime Java ausente.' }
    Set-Content $stamp $runtimeHash
} finally {
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip }
}
