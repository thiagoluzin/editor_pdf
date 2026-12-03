[CmdletBinding()]
param([Parameter(Mandatory)][string]$Payload)
$ErrorActionPreference = 'Stop'

# Each subprocess must resolve its runtime from its own application directory
# on a clean Windows installation. Keep the vendor's DLLs private to the tool.
$gs = Join-Path $Payload 'native/ghostscript/bin'
foreach ($dll in 'vcruntime140.dll','vcruntime140_1.dll','msvcp140.dll') {
    Copy-Item -LiteralPath (Join-Path $Payload "native/qpdf/$dll") -Destination (Join-Path $gs $dll) -Force
}
$office = Join-Path $Payload 'native/libreoffice'
$officeDlls = @('concrt140.dll','msvcp140.dll','msvcp140_1.dll','msvcp140_2.dll',
    'msvcp140_atomic_wait.dll','msvcp140_codecvt_ids.dll','vcruntime140.dll',
    'vcruntime140_1.dll','vcruntime140_threads.dll')
foreach ($dll in $officeDlls) {
    Copy-Item -LiteralPath (Join-Path $office "System64/$dll") -Destination (Join-Path $office "program/$dll") -Force
}
