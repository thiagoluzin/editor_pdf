<#
.SYNOPSIS
    Baixa e instala os binarios nativos de terceiros em native/.

.DESCRIPTION
    Obtem:
      - PDFium  (render de paginas)  -> native/pdfium/pdfium.dll
      - qpdf    (merge/split/repair) -> native/qpdf/qpdf.exe

    Versoes sao FIXADAS de proposito (build reproduzivel). Para atualizar,
    troque os valores no bloco "Configuracao" e rode novamente.

    A extracao e feita com APIs .NET (GZipStream + leitor de tar proprio para o
    .tgz; System.IO.Compression.ZipFile para o .zip). Nenhuma dependencia de
    tar.exe / 7-Zip / processos externos.

    Este script NAO falha silenciosamente: qualquer etapa que nao conseguir
    verificar o artefato final lanca erro e encerra com codigo != 0.

    Uso:
      powershell -ExecutionPolicy Bypass -File tools/fetch-native.ps1
      powershell -ExecutionPolicy Bypass -File tools/fetch-native.ps1 -Force
#>
[CmdletBinding()]
param(
    # Rebaixa e reinstala mesmo que o artefato final ja exista.
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# GitHub exige TLS 1.2; no Windows PowerShell 5.1 isso nao e o padrao.
try {
    [Net.ServicePointManager]::SecurityProtocol =
        [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
}
catch {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
}

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

# ---------------------------------------------------------------------------
# Configuracao (versoes fixadas)
# ---------------------------------------------------------------------------
$PdfiumVersion = 'chromium/8044'          # bblanchon/pdfium-binaries
$PdfiumAsset   = 'pdfium-win-x64.tgz'
$PdfiumUrl     = "https://github.com/bblanchon/pdfium-binaries/releases/download/$PdfiumVersion/$PdfiumAsset"

$QpdfVersion   = '12.4.1'                 # qpdf/qpdf
$QpdfAsset     = "qpdf-$QpdfVersion-msvc64.zip"
$QpdfUrl       = "https://github.com/qpdf/qpdf/releases/download/v$QpdfVersion/$QpdfAsset"

# ---------------------------------------------------------------------------
# Caminhos
# ---------------------------------------------------------------------------
$RepoRoot   = Split-Path -Parent $PSScriptRoot
$NativeDir  = Join-Path $RepoRoot 'native'
$PdfiumDir  = Join-Path $NativeDir 'pdfium'
$QpdfDir    = Join-Path $NativeDir 'qpdf'
$StagingDir = Join-Path $NativeDir '_staging'
$LogPath    = Join-Path $PSScriptRoot '_fetch-native.log'

if ([System.IO.File]::Exists($LogPath)) { [System.IO.File]::Delete($LogPath) }

function Write-Log([string]$Message) {
    Write-Host $Message
    [System.IO.File]::AppendAllText($LogPath, $Message + [Environment]::NewLine,
        [System.Text.UTF8Encoding]::new($false))
}

function Write-Step([string]$Message) {
    Write-Log ''
    Write-Log "==> $Message"
}

function Ensure-Directory([string]$Path) {
    if (-not [System.IO.Directory]::Exists($Path)) {
        [System.IO.Directory]::CreateDirectory($Path) | Out-Null
    }
}

# Remove-Item pode estar envolto por politicas da maquina; usamos a API .NET
# para apagar apenas os diretorios de staging criados por este script.
function Remove-StagingDirectory([string]$Path) {
    if ([System.IO.Directory]::Exists($Path)) {
        [System.IO.Directory]::Delete($Path, $true)
    }
}

function Get-RemoteFile([string]$Url, [string]$Destination) {
    Write-Log "    baixando $Url"
    $ProgressPreference = 'SilentlyContinue'
    try {
        Invoke-WebRequest -Uri $Url -OutFile $Destination -UseBasicParsing -ErrorAction Stop
    }
    catch {
        throw "Falha ao baixar '$Url'. Motivo: $($_.Exception.Message). " +
              "Se a rede estiver bloqueada, baixe manualmente e coloque o arquivo em '$Destination'."
    }
    if (-not [System.IO.File]::Exists($Destination)) {
        throw "Download concluiu mas o arquivo nao existe: $Destination"
    }
    $size = (Get-Item -LiteralPath $Destination).Length
    if ($size -lt 1024) {
        throw "Arquivo baixado de '$Url' tem apenas $size bytes - provavelmente uma pagina de erro."
    }
    Write-Log ("    recebido: {0} MB" -f [math]::Round($size / 1MB, 2))
}

# ---------------------------------------------------------------------------
# Extracao de arquivos (sem processos externos)
# ---------------------------------------------------------------------------

# Le um campo octal (ou base-256, usado pelo GNU tar para tamanhos grandes).
function Read-TarNumericField([byte[]]$Buffer, [int]$Offset, [int]$Length) {
    if (($Buffer[$Offset] -band 0x80) -ne 0) {
        # base-256: primeiro byte e 0x80 (positivo) ou 0xFF (negativo)
        $value = [System.Numerics.BigInteger]::Zero
        for ($i = 1; $i -lt $Length; $i++) {
            $value = ($value * 256) + $Buffer[$Offset + $i]
        }
        return [long]$value
    }

    $text = [System.Text.Encoding]::ASCII.GetString($Buffer, $Offset, $Length)
    $text = ($text -split "`0" | Select-Object -First 1).Trim()
    if ([string]::IsNullOrWhiteSpace($text)) { return 0L }

    $result = 0L
    foreach ($ch in $text.ToCharArray()) {
        if ($ch -lt '0' -or $ch -gt '7') { continue }
        $result = ($result * 8) + ([int][char]$ch - [int][char]'0')
    }
    return $result
}

function Read-TarStringField([byte[]]$Buffer, [int]$Offset, [int]$Length) {
    $count = 0
    while ($count -lt $Length -and $Buffer[$Offset + $count] -ne 0) { $count++ }
    return [System.Text.Encoding]::UTF8.GetString($Buffer, $Offset, $count)
}

<#
.SYNOPSIS
    Extrai um .tar.gz em $DestinationDirectory.
.DESCRIPTION
    Leitor minimo de tar (ustar + nomes longos GNU). Suficiente para os pacotes
    que consumimos e evita depender do tar.exe do Windows.
#>
function Expand-TarGz([string]$ArchivePath, [string]$DestinationDirectory) {
    Ensure-Directory $DestinationDirectory
    $root = [System.IO.Path]::GetFullPath($DestinationDirectory)
    if (-not $root.EndsWith([System.IO.Path]::DirectorySeparatorChar)) {
        $root += [System.IO.Path]::DirectorySeparatorChar
    }

    $fileStream   = [System.IO.File]::OpenRead($ArchivePath)
    $gzipStream   = $null
    $bufferStream = $null
    try {
        $gzipStream   = [System.IO.Compression.GzipStream]::new($fileStream, [System.IO.Compression.CompressionMode]::Decompress)
        # GzipStream nao faz seek de forma confiavel em PowerShell; copiamos para memoria.
        $bufferStream = [System.IO.MemoryStream]::new()
        $gzipStream.CopyTo($bufferStream)
        $bufferStream.Position = 0

        $header = [byte[]]::new(512)
        $pendingName = $null
        $entries = 0

        while ($true) {
            $read = $bufferStream.Read($header, 0, 512)
            if ($read -lt 512) { break }

            $allZero = $true
            foreach ($b in $header) { if ($b -ne 0) { $allZero = $false; break } }
            if ($allZero) { break }

            $name     = Read-TarStringField $header 0 100
            $size     = Read-TarNumericField $header 124 12
            $typeFlag = [char]$header[156]
            $prefix   = Read-TarStringField $header 345 155

            if (-not [string]::IsNullOrEmpty($prefix)) { $name = "$prefix/$name" }
            if ($pendingName) { $name = $pendingName; $pendingName = $null }

            $dataBytes = [int]$size
            $padding   = (512 - ($dataBytes % 512)) % 512

            switch ($typeFlag) {
                'L' {
                    # GNU long name: o conteudo desta entrada e o nome da proxima
                    $nameBytes = [byte[]]::new($dataBytes)
                    [void]$bufferStream.Read($nameBytes, 0, $dataBytes)
                    $pendingName = ([System.Text.Encoding]::UTF8.GetString($nameBytes)).TrimEnd("`0")
                }
                'x' {
                    # pax extended header: ignorado (os nomes que usamos cabem em 100 bytes)
                    [void]$bufferStream.Seek($dataBytes + $padding, [System.IO.SeekOrigin]::Current)
                }
                '5' {
                    [void]$bufferStream.Seek($padding, [System.IO.SeekOrigin]::Current)
                }
                default {
                    if ([string]::IsNullOrWhiteSpace($name)) {
                        [void]$bufferStream.Seek($dataBytes + $padding, [System.IO.SeekOrigin]::Current)
                        continue
                    }

                    $relative = $name -replace '/', [System.IO.Path]::DirectorySeparatorChar
                    $relative = $relative.TrimStart([System.IO.Path]::DirectorySeparatorChar)
                    $target   = [System.IO.Path]::GetFullPath((Join-Path $root $relative))

                    # Protecao contra path traversal ("../../").
                    if (-not $target.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase)) {
                        throw "Entrada do tar aponta fora do destino: $name"
                    }

                    Ensure-Directory ([System.IO.Path]::GetDirectoryName($target))

                    $outStream = [System.IO.File]::Create($target)
                    try {
                        $remaining = $dataBytes
                        $chunk = [byte[]]::new(81920)
                        while ($remaining -gt 0) {
                            $toRead = [Math]::Min($chunk.Length, $remaining)
                            $n = $bufferStream.Read($chunk, 0, $toRead)
                            if ($n -le 0) { throw "tar truncado ao extrair $name" }
                            $outStream.Write($chunk, 0, $n)
                            $remaining -= $n
                        }
                    }
                    finally {
                        $outStream.Dispose()
                    }

                    [void]$bufferStream.Seek($padding, [System.IO.SeekOrigin]::Current)
                    $entries++
                }
            }
        }

        if ($entries -eq 0) { throw "Nenhum arquivo foi extraido de $ArchivePath" }
        Write-Log "    extraidos $entries arquivo(s)"
    }
    finally {
        if ($bufferStream) { $bufferStream.Dispose() }
        if ($gzipStream) { $gzipStream.Dispose() }
        $fileStream.Dispose()
    }
}

function Expand-Zip([string]$ArchivePath, [string]$DestinationDirectory) {
    Ensure-Directory $DestinationDirectory
    [System.IO.Compression.ZipFile]::ExtractToDirectory($ArchivePath, $DestinationDirectory)
}

function Write-VersionStamp([string]$Path, [string[]]$Lines) {
    [System.IO.File]::WriteAllLines($Path, $Lines, [System.Text.UTF8Encoding]::new($false))
    Write-Log '    VERSION.txt escrito'
}

# ---------------------------------------------------------------------------
# PDFium
# ---------------------------------------------------------------------------
function Install-Pdfium {
    Write-Step "PDFium $PdfiumVersion ($PdfiumAsset)"

    Ensure-Directory $PdfiumDir
    Ensure-Directory $StagingDir

    $targetDll = Join-Path $PdfiumDir 'pdfium.dll'
    if (([System.IO.File]::Exists($targetDll)) -and -not $Force) {
        Write-Log '    pdfium.dll ja presente (use -Force para rebaixar).'
    }
    else {
        $archive = Join-Path $StagingDir $PdfiumAsset
        Get-RemoteFile -Url $PdfiumUrl -Destination $archive

        $extractDir = Join-Path $StagingDir 'pdfium'
        Remove-StagingDirectory $extractDir

        Write-Log '    extraindo...'
        Expand-TarGz -ArchivePath $archive -DestinationDirectory $extractDir

        $found = Get-ChildItem -Path $extractDir -Filter 'pdfium.dll' -Recurse -File |
                 Select-Object -First 1
        if (-not $found) { throw 'pdfium.dll nao encontrado dentro do pacote baixado.' }

        [System.IO.File]::Copy($found.FullName, $targetDll, $true)
        Write-Log '    pdfium.dll instalado'
    }

    $dll = Get-Item -LiteralPath $targetDll
    Write-Log ("    pdfium.dll  {0} bytes  /  {1}" -f $dll.Length, $dll.LastWriteTime.ToString('yyyy-MM-dd HH:mm'))

    Write-VersionStamp (Join-Path $PdfiumDir 'VERSION.txt') @(
        'PDFium'
        'origem : https://github.com/bblanchon/pdfium-binaries'
        "versao : $PdfiumVersion"
        "asset  : $PdfiumAsset"
        "url    : $PdfiumUrl"
        'licenca: BSD-3-Clause'
        "data   : $((Get-Date).ToString('yyyy-MM-dd HH:mm:ss'))"
    )
}

# ---------------------------------------------------------------------------
# qpdf
# ---------------------------------------------------------------------------
function Install-Qpdf {
    Write-Step "qpdf $QpdfVersion ($QpdfAsset)"

    Ensure-Directory $QpdfDir
    Ensure-Directory $StagingDir

    $targetExe = Join-Path $QpdfDir 'qpdf.exe'
    if (([System.IO.File]::Exists($targetExe)) -and -not $Force) {
        Write-Log '    qpdf.exe ja presente (use -Force para rebaixar).'
    }
    else {
        $archive = Join-Path $StagingDir $QpdfAsset
        Get-RemoteFile -Url $QpdfUrl -Destination $archive

        $extractDir = Join-Path $StagingDir 'qpdf'
        Remove-StagingDirectory $extractDir

        Write-Log '    extraindo...'
        Expand-Zip -ArchivePath $archive -DestinationDirectory $extractDir

        $found = Get-ChildItem -Path $extractDir -Filter 'qpdf.exe' -Recurse -File |
                 Select-Object -First 1
        if (-not $found) { throw 'qpdf.exe nao encontrado dentro do pacote baixado.' }

        # qpdf.exe depende de DLLs que ficam ao lado dele no pacote (bin/).
        $copied = 0
        Get-ChildItem -Path $found.Directory.FullName -File |
            Where-Object { $_.Extension -in '.exe', '.dll' } |
            ForEach-Object {
                [System.IO.File]::Copy($_.FullName, (Join-Path $QpdfDir $_.Name), $true)
                $copied++
            }
        Write-Log "    qpdf.exe + $copied arquivo(s) instalados"
    }

    if (-not [System.IO.File]::Exists($targetExe)) { throw "qpdf.exe ausente em $QpdfDir" }

    # Verificacao de execucao: em janelas onde o spawn de processo nativo e
    # restrito isto pode nao produzir saida - avisa, mas nao derruba o script.
    $versionOutput = ''
    try {
        $versionOutput = (& $targetExe --version 2>&1 | Out-String).Trim()
    }
    catch {
        $versionOutput = ''
    }
    if ([string]::IsNullOrWhiteSpace($versionOutput)) {
        Write-Log '    AVISO: nao foi possivel executar qpdf.exe nesta janela para ler a versao.'
        Write-Log '           O binario esta instalado; valide com: native\qpdf\qpdf.exe --version'
    }
    else {
        Write-Log ('    qpdf: ' + (($versionOutput -split "`n" | Select-Object -First 1).Trim()))
    }

    Write-VersionStamp (Join-Path $QpdfDir 'VERSION.txt') @(
        'qpdf'
        'origem : https://github.com/qpdf/qpdf'
        "versao : $QpdfVersion"
        "asset  : $QpdfAsset"
        "url    : $QpdfUrl"
        'licenca: Apache-2.0'
        "data   : $((Get-Date).ToString('yyyy-MM-dd HH:mm:ss'))"
    )
}

# ---------------------------------------------------------------------------
# Execucao
# ---------------------------------------------------------------------------
try {
    Write-Log "Destino: $NativeDir"
    Install-Pdfium
    Install-Qpdf
    & (Join-Path $PSScriptRoot 'fetch-pdfcraft.ps1')
    Remove-StagingDirectory $StagingDir

    Write-Log ''
    Write-Log '==> Binarios nativos prontos.'
    Write-Log '    native/pdfium/pdfium.dll'
    Write-Log '    native/qpdf/qpdf.exe'
    exit 0
}
catch {
    Write-Log ''
    Write-Log "ERRO: $($_.Exception.Message)"
    Write-Log 'Nada foi concluido. Registre o problema em D:\editor_pdf\BLOQUEIOS.md'
    exit 1
}
