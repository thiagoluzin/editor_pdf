[CmdletBinding()]
param([string]$PackageCache = (Join-Path ([IO.Path]::GetTempPath()) 'pdfstudio-gdal-packages'), [string]$OpenMpRuntime)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dest = Join-Path $root 'native/geospatial'
$version = '3.13.3.611'
$hashes = [ordered]@{
    'maxrev.gdal.core' = 'F08F2DB1FB1DB87F54753BBFC23E4AB77EB4BEEB464910418D781E53049A7389'
    'maxrev.gdal.windowsruntime.minimal' = 'EFBDD2FFB420097FCC3CD4AF0AD3E7E41D2F64DAFADBE398B7E6B28643742447'
    'maxrev.gdal.cli.win-x64' = '76E1705EF9029D2E76BC81A1011C960A19D400C4C94FFB0C86710869E5840429'
}
$stamp = Join-Path $dest '.release-sha256'
$ompHash = '95D4CE4A6802D1E18B5E0E1722CC30EA72CA7E033F83828F05C0B7B993FE7CBF'
$release = ($hashes.Values -join ' ') + ' ' + $ompHash
$required = @('gdalinfo.exe','gdaltransform.exe','ogrinfo.exe','gdal_translate.exe','gdal.dll',
    'vcomp140.dll','maxrev.gdal.core.libshared/proj.db','gdal-data/LICENSE.TXT','licenses/MaxRev-GDAL.txt')
if ((Test-Path $stamp) -and (Get-Content $stamp -Raw).Trim() -eq $release -and
    !($required | Where-Object { !(Test-Path (Join-Path $dest $_)) })) { return }
New-Item -ItemType Directory -Force -Path $PackageCache, $dest | Out-Null
$omp = Join-Path $dest 'vcomp140.dll'
if (!(Test-Path -LiteralPath $omp) -or (Get-FileHash -LiteralPath $omp).Hash -ne $ompHash) {
    if (!$OpenMpRuntime) {
        $OpenMpRuntime = Get-Item "$env:ProgramFiles/Microsoft Visual Studio/*/*/VC/Redist/MSVC/*/x64/Microsoft.VC*.OpenMP/vcomp140.dll" -ErrorAction SilentlyContinue |
            Where-Object { (Get-FileHash -LiteralPath $_.FullName).Hash -eq $ompHash } |
            Select-Object -First 1 -ExpandProperty FullName
    }
    if (!$OpenMpRuntime -or (Get-FileHash -LiteralPath $OpenMpRuntime).Hash -ne $ompHash) {
        throw 'Informe em -OpenMpRuntime a DLL redistribuível x64 Microsoft OpenMP 14.51.36247.0 do Visual Studio.'
    }
    Copy-Item -LiteralPath $OpenMpRuntime -Destination $omp -Force
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
foreach ($name in $hashes.Keys) {
    $archive = Join-Path $PackageCache "$name.nupkg"
    if (!(Test-Path $archive) -or (Get-FileHash $archive).Hash -ne $hashes[$name]) {
        Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/$name/$version/$name.$version.nupkg" -OutFile $archive
    }
    if ((Get-FileHash $archive).Hash -ne $hashes[$name]) { throw "SHA-256 inválido para $name." }
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        foreach ($entry in $zip.Entries) {
            if (!$entry.Name) { continue }
            if ($entry.FullName -match '^runtimes/(any|win-x64)/native/(.+)$') { $relative = $Matches[2] }
            elseif ($entry.FullName -match '^tools/win-x64/(gdalinfo|gdaltransform|gdal_translate|ogrinfo)\.exe$') { $relative = $entry.Name }
            else { continue }
            $target = [IO.Path]::GetFullPath((Join-Path $dest $relative))
            if (!$target.StartsWith($dest + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
                throw "Caminho inesperado no pacote $name."
            }
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $true)
        }
    } finally { $zip.Dispose() }
}
$notices = New-Item -ItemType Directory -Force (Join-Path $dest 'licenses')
Copy-Item -LiteralPath (Join-Path $root 'installer/licenses/MaxRev-GDAL.txt') -Destination $notices.FullName -Force
foreach ($file in $required) { if (!(Test-Path (Join-Path $dest $file))) { throw "Componente ausente: $file" } }
Set-Content -LiteralPath $stamp -Value $release
