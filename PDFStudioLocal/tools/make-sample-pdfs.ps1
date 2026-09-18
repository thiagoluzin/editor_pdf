<#
.SYNOPSIS
    Gera os PDFs minimos e deterministicos do corpus de teste.

.DESCRIPTION
    Escreve em tests/corpus/pdf tres PDFs construidos a mao (sem dependencia
    externa e sem processo nativo), sempre identicos byte a byte:

      sample-01-texto-1pagina.pdf    1 pagina de texto
      sample-02-texto-3paginas.pdf   3 paginas de texto
      sample-03-rotacionado-90.pdf   1 pagina com /Rotate 90

    Eles existem para provar o basico do render: contagem de paginas, texto
    legivel e orientacao correta.

    IMPORTANTE: eles NAO substituem PDFs reais. Veja tests/corpus/pdf/README.md
    — o corpus precisa tambem de Word, Excel, Chrome, ERP, scanner, foto,
    tabela, subset de fonte, assinado, PDF/A e danificado.

    Uso:
      powershell -ExecutionPolicy Bypass -File tools/make-sample-pdfs.ps1
#>
[CmdletBinding()]
param(
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path (Split-Path -Parent $PSScriptRoot) 'tests/corpus/pdf'
}

if (-not [System.IO.Directory]::Exists($OutputDirectory)) {
    [System.IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null
}

# ---------------------------------------------------------------------------
# Montagem de um PDF minimo com xref correto
# ---------------------------------------------------------------------------
function New-MinimalPdf {
    param(
        [Parameter(Mandatory)][int]$PageCount,
        [int]$Rotate = 0,
        [Parameter(Mandatory)][string]$Title
    )

    # A4 em pontos. Formato invariante: em cultura pt-BR o separador decimal
    # e virgula, o que geraria um MediaBox invalido.
    $inv = [System.Globalization.CultureInfo]::InvariantCulture
    $width  = (595.276).ToString($inv)
    $height = (841.89).ToString($inv)

    # Objetos (numerados a partir de 1, na ordem em que serao escritos).
    $objects = New-Object System.Collections.Generic.List[string]

    # 1: Catalog
    $objects.Add("<</Type/Catalog/Pages 2 0 R>>")

    # 2: Pages
    $kids = (3..(2 + $PageCount) | ForEach-Object { "$_ 0 R" }) -join ' '
    $objects.Add("<</Type/Pages/Kids[$kids]/Count $PageCount>>")

    # 3..(2+N): paginas
    for ($i = 0; $i -lt $PageCount; $i++) {
        $pageObj   = 3 + $i
        $contentObj = 3 + $PageCount + $i
        $rotateEntry = if ($Rotate -ne 0) { "/Rotate $Rotate" } else { '' }
        $objects.Add(
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 $width $height]$rotateEntry" +
            "/Resources<</Font<</F1 $(3 + (2 * $PageCount)) 0 R>>>>/Contents $contentObj 0 R>>")
    }

    # (3+N)..(2+2N): content streams
    for ($i = 0; $i -lt $PageCount; $i++) {
        $pageLabel = "Pagina $($i + 1) de $PageCount"
        $rotateNote = if ($Rotate -ne 0) { " / rotacao $Rotate graus" } else { '' }

        # Moldura visivel + textos: permite conferir orientacao no PNG.
        $content = @(
            '0.75 0.85 0.95 rg 60 60 475 722 re f'
            '0.20 0.35 0.60 RG 3 w 60 60 475 722 re S'
            '0.10 0.10 0.10 rg 80 740 200 40 re f'
            'BT /F1 24 Tf 90 700 Td (' + $Title + ') Tj ET'
            'BT /F1 14 Tf 90 660 Td (' + $pageLabel + $rotateNote + ') Tj ET'
            'BT /F1 11 Tf 90 120 Td (Amostra deterministica do corpus do PDF Studio Local.) Tj ET'
            'BT /F1 11 Tf 90 104 Td (Gerada por tools/make-sample-pdfs.ps1.) Tj ET'
        ) -join "`n"

        $bytes = [System.Text.Encoding]::ASCII.GetBytes($content)
        $objects.Add("<</Length $($bytes.Length)>>`nstream`n$content`nendstream")
    }

    # Ultimo objeto: fonte
    $objects.Add('<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>')

    return $objects
}

function Write-Pdf {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][int]$PageCount,
        [int]$Rotate = 0,
        [Parameter(Mandatory)][string]$Title
    )

    $objects = New-MinimalPdf -PageCount $PageCount -Rotate $Rotate -Title $Title

    $sb = New-Object System.Text.StringBuilder
    [void]$sb.Append("%PDF-1.4`n")

    $offsets = New-Object System.Collections.Generic.List[int]
    for ($i = 0; $i -lt $objects.Count; $i++) {
        $offsets.Add($sb.ToString().Length)
        [void]$sb.Append("$($i + 1) 0 obj`n$($objects[$i])`nendobj`n")
    }

    $xrefOffset = $sb.ToString().Length
    [void]$sb.Append("xref`n0 $($objects.Count + 1)`n")
    [void]$sb.Append("0000000000 65535 f `n")
    foreach ($offset in $offsets) {
        [void]$sb.Append(('{0:D10} 00000 n ' -f $offset) + "`n")
    }
    [void]$sb.Append("trailer`n<</Size $($objects.Count + 1)/Root 1 0 R>>`nstartxref`n$xrefOffset`n%%EOF`n")

    [System.IO.File]::WriteAllBytes($Path, [System.Text.Encoding]::ASCII.GetBytes($sb.ToString()))
    Write-Host ("    {0}  ({1} bytes)" -f (Split-Path -Leaf $Path), (Get-Item -LiteralPath $Path).Length)
}

# ---------------------------------------------------------------------------
Write-Host "Gerando amostras em $OutputDirectory"

Write-Pdf -Path (Join-Path $OutputDirectory 'sample-01-texto-1pagina.pdf') `
          -PageCount 1 -Rotate 0 -Title 'Amostra 01 - uma pagina'

Write-Pdf -Path (Join-Path $OutputDirectory 'sample-02-texto-3paginas.pdf') `
          -PageCount 3 -Rotate 0 -Title 'Amostra 02 - tres paginas'

Write-Pdf -Path (Join-Path $OutputDirectory 'sample-03-rotacionado-90.pdf') `
          -PageCount 1 -Rotate 90 -Title 'Amostra 03 - rotacao 90'

Write-Host ''
Write-Host 'Amostras prontas. Falta o corpus real: veja tests/corpus/pdf/README.md.'
