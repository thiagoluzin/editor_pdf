<#
.SYNOPSIS
    Gera as amostras SINTETICAS DIFICEIS do corpus (as que a S07 precisa).

.DESCRIPTION
    Os quatro sample-*.pdf provam o basico (abrir, contar paginas, renderizar).
    Eles NAO exercitam nada do que derruba um PdfAnalyzer de verdade. Este
    script escreve, byte a byte e sem dependencia externa, dez PDFs construidos
    para bater exatamente nas armadilhas listadas em SESSOES/S07_PdfAnalyzer.md:

      hard-01-form-xobject.pdf            texto dentro de Form XObject (Do)
      hard-02-contents-array.pdf          /Contents como array de streams
      hard-03-type3.pdf                   fonte Type3 (glifos por procedimento)
      hard-04-identity-h-sem-tounicode.pdf  CID Identity-H sem /ToUnicode
      hard-05-tr3-tr7.pdf                 Tr 3 (invisivel) e Tr 7 (clipping)
      hard-06-tabela-tj-kerning.pdf       TJ com kerning + Tz + Ts + Tc + Tw
      hard-07-recursos-herdados.pdf       /Resources herdado de /Pages
      hard-08-imagens-inline-xobject.pdf  BI/ID/EI + XObject /Image
      hard-09-fontes-std14-subset.pdf     Standard-14 nao embutida + subset
      hard-10-rotacionado-misto.pdf       /Rotate 90 + Tm rotacionado + XObject

    E as cinco que a S08 (classificacao de pagina) precisa — uma por classe:

      hard-11-scan-com-camada-ocr.pdf     imagem 91,6% + camada Tr 3 + rodape visivel
      hard-12-vetorial-sem-texto.pdf      40 retangulos + 8 linhas, nenhum texto
      hard-13-formulario-widgets.pdf      /AcroForm com 2 widgets /Tx
      hard-14-tabela-grade.pdf            9 blocos de texto em grade 3x3
      hard-15-misto-imagem-texto.pdf      imagem 60,7% + 5 blocos de texto visivel

    E as que a S09 (overlay/hit-test/inspetor) precisa:

      hard-16-texto-diagonal.pdf          texto a 30 graus + vizinho dentro do AABB
      hard-17-cor-nao-resolvida.pdf       /Pattern (tiling + degrade) contra RGB e /Separation

    Regras de construcao (para quem for mexer aqui):

    - Todo texto e ASCII puro. Nada de acento: o objetivo e medir geometria,
      matriz e encoding -- bytes multi-byte aqui so adicionariam ruido.
    - MediaBox fixo em 595 x 842 (A4 truncado de proposito: conta redonda).
    - Nenhum dos PDFs e criptografado nem linearizado: a S12 precisa de
      amostras "limpas" antes de incremental update.
    - Deterministico: mesmo script, mesmos bytes, em qualquer maquina.

    IMPORTANTE: eles NAO substituem PDFs reais. Word, Excel e Chrome produzem
    Form XObjects com uma combinacao de recursos que nenhum sintetico replica
    fielmente. Veja tests/corpus/pdf/README.md.

    Uso:
      powershell -ExecutionPolicy Bypass -File tools/make-hard-samples.ps1
#>
[CmdletBinding()]
param(
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Latin-1 (28591) mapeia 1 char -> 1 byte sem perda para 0x00..0xFF. E o que
# permite escrever streams de imagem com bytes arbitrarios ao lado de texto.
$script:Enc = [System.Text.Encoding]::GetEncoding(28591)

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path (Split-Path -Parent $PSScriptRoot) 'tests/corpus/pdf'
}

if (-not [System.IO.Directory]::Exists($OutputDirectory)) {
    [System.IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null
}

# ---------------------------------------------------------------------------
# Construtor minimo de PDF: lista de objetos + xref tabular
# ---------------------------------------------------------------------------

function New-ObjectList {
    # A virgula e obrigatoria: sem ela o PowerShell "desenrola" a lista vazia
    # pelo pipeline e o chamador recebe $null em vez da lista.
    return ,([System.Collections.Generic.List[object]]::new())
}

function Add-DictObject {
    param(
        [Parameter(Mandatory)]$List,
        [Parameter(Mandatory)][string]$Dict
    )

    $List.Add([pscustomobject]@{ Body = $script:Enc.GetBytes($Dict) })
    return $List.Count
}

function Add-StreamObject {
    param(
        [Parameter(Mandatory)]$List,
        [Parameter(Mandatory)][string]$Dict,
        [Parameter(Mandatory)][byte[]]$Data
    )

    if (-not $Dict.StartsWith('<<')) {
        throw "Dicionario de stream precisa comecar com '<<': $Dict"
    }

    # /Length entra logo depois de '<<' e mede so os dados do stream.
    $withLength = $Dict.Insert(2, "/Length $($Data.Length) ")

    $body = [System.Collections.Generic.List[byte]]::new()
    $body.AddRange($script:Enc.GetBytes("$withLength`nstream`n"))
    $body.AddRange($Data)
    $body.AddRange($script:Enc.GetBytes("`nendstream"))

    $List.Add([pscustomobject]@{ Body = $body.ToArray() })
    return $List.Count
}

function Add-Bytes {
    param(
        [Parameter(Mandatory)]$Target,
        [Parameter(Mandatory)]$Value
    )

    if ($Value -is [byte[]]) {
        $Target.AddRange([byte[]]$Value)
    }
    else {
        $Target.AddRange($script:Enc.GetBytes([string]$Value))
    }
}

function Save-Pdf {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)]$List,
        [int]$Root = 1
    )

    $all = [System.Collections.Generic.List[byte]]::new()
    $all.AddRange($script:Enc.GetBytes("%PDF-1.7`n"))
    # Comentario binario: avisa leitores de que o arquivo tem bytes > 0x7F.
    $all.AddRange([byte[]](0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A))

    $offsets = [System.Collections.Generic.List[int]]::new()

    for ($i = 0; $i -lt $List.Count; $i++) {
        $offsets.Add($all.Count)
        $all.AddRange($script:Enc.GetBytes("$($i + 1) 0 obj`n"))
        $all.AddRange([byte[]]$List[$i].Body)
        $all.AddRange($script:Enc.GetBytes("`nendobj`n"))
    }

    $xrefOffset = $all.Count

    $all.AddRange($script:Enc.GetBytes("xref`n0 $($List.Count + 1)`n"))
    $all.AddRange($script:Enc.GetBytes("0000000000 65535 f `n"))
    foreach ($offset in $offsets) {
        # Entrada de xref tem exatamente 20 bytes: 10 + esp + 5 + esp + n + EOL.
        $all.AddRange($script:Enc.GetBytes(('{0:D10} 00000 n ' -f $offset) + "`n"))
    }

    $all.AddRange($script:Enc.GetBytes(
        "trailer`n<</Size $($List.Count + 1)/Root $Root 0 R>>`nstartxref`n$xrefOffset`n%%EOF`n"))

    [System.IO.File]::WriteAllBytes($Path, $all.ToArray())

    $name = Split-Path -Leaf $Path
    Write-Host ("    {0,-42} {1,6} bytes  {2} obj" -f $name, $all.Count, $List.Count)
}

# Fontes reaproveitadas. Nenhuma embutida: o ponto aqui e exercitar resolucao
# de fonte, nao parsing de FontFile.
$script:FontHelvetica = '<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>'

function New-CatalogAndPages {
    param(
        [Parameter(Mandatory)]$List,
        [string]$ExtraPages = ''
    )

    $null = Add-DictObject -List $List -Dict '<</Type/Catalog/Pages 2 0 R>>'
    $null = Add-DictObject -List $List -Dict "<</Type/Pages/Kids[3 0 R]/Count 1$ExtraPages>>"
}

function New-Helvetica {
    param([Parameter(Mandatory)]$List)

    return (Add-DictObject -List $List -Dict $script:FontHelvetica)
}

# ---------------------------------------------------------------------------
# hard-01 — Form XObject
# ---------------------------------------------------------------------------
function New-FormXObjectSample {
    param([Parameter(Mandatory)][string]$Path)

    $o = New-ObjectList
    New-CatalogAndPages -List $o

    # 3: pagina (recursos com /F1 e com o Form XObject /Fm1)
    $null = Add-DictObject -List $o -Dict (
        '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]' +
        '/Resources<</Font<</F1 6 0 R>>/XObject<</Fm1 5 0 R>>>>/Contents 4 0 R>>')

    # 4: content stream da pagina — o texto de verdade mora no XObject
    $pageContent = @(
        'q 1 0 0 1 40 40 cm /Fm1 Do Q'
        'BT /F1 18 Tf 40 780 Td (Texto direto na pagina) Tj ET'
    ) -join "`n"
    $null = Add-StreamObject -List $o -Dict '<<>>' -Data $script:Enc.GetBytes($pageContent)

    # 5: Form XObject com /Resources proprio (fonte /FX, nao /F1)
    $formContent = @(
        '0.85 0.90 0.98 rg 0 0 400 200 re f'
        '0.20 0.30 0.55 RG 2 w 0 0 400 200 re S'
        # rg define a cor de PREENCHIMENTO, que tambem e a cor do texto em
        # modo de render 0. Sem voltar para preto, o texto sai azul-claro
        # sobre fundo azul-claro (invisivel) — nao e bug de renderizador.
        '0 0 0 rg'
        'BT /FX 22 Tf 20 150 Td (Dentro do Form XObject) Tj ET'
        'BT /FX 12 Tf 20 100 Td (Recurso proprio do XObject) Tj ET'
    ) -join "`n"
    $null = Add-StreamObject -List $o -Dict (
        '<</Type/XObject/Subtype/Form/FormType 1/BBox[0 0 400 200]/Matrix[1 0 0 1 0 0]' +
        '/Resources<</Font<</FX 6 0 R>>>>>>') -Data $script:Enc.GetBytes($formContent)

    $null = New-Helvetica -List $o

    Save-Pdf -Path $Path -List $o
}

# ---------------------------------------------------------------------------
# hard-02 — /Contents em array
# ---------------------------------------------------------------------------
function New-ContentsArraySample {
    param([Parameter(Mandatory)][string]$Path)

    $o = New-ObjectList
    New-CatalogAndPages -List $o

    $null = Add-DictObject -List $o -Dict (
        '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]' +
        '/Resources<</Font<</F1 6 0 R>>>>/Contents[4 0 R 5 0 R]>>')

    $first = @(
        '0.95 0.95 0.80 rg 40 720 515 80 re f'
        # Ver hard-01: sem voltar o preenchimento para preto, o texto fica
        # amarelo-claro sobre fundo amarelo-claro.
        '0 0 0 rg'
        'BT /F1 20 Tf 60 780 Td (Parte A - primeiro stream) Tj ET'
        'BT /F1 12 Tf 60 745 Td (Este texto so existe no stream 4.) Tj ET'
    ) -join "`n"
    $null = Add-StreamObject -List $o -Dict '<<>>' -Data $script:Enc.GetBytes($first)

    $second = @(
        'BT /F1 20 Tf 60 680 Td (Parte B - segundo stream) Tj ET'
        'BT /F1 12 Tf 60 645 Td (Este texto so existe no stream 5.) Tj ET'
    ) -join "`n"
    $null = Add-StreamObject -List $o -Dict '<<>>' -Data $script:Enc.GetBytes($second)

    $null = New-Helvetica -List $o

    Save-Pdf -Path $Path -List $o
}

# ---------------------------------------------------------------------------
# hard-03 — fonte Type3
# ---------------------------------------------------------------------------
function New-Type3Sample {
    param([Parameter(Mandatory)][string]$Path)

    $o = New-ObjectList
    New-CatalogAndPages -List $o

    # 5 = Type3, 6/7 = CharProcs, 8 = Helvetica
    $null = Add-DictObject -List $o -Dict (
        '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]' +
        '/Resources<</Font<</F3 5 0 R/F1 8 0 R>>>>/Contents 4 0 R>>')

    $pageContent = @(
        'BT /F3 40 Tf 60 700 Td (AB) Tj ET'
        'BT /F1 14 Tf 60 620 Td (Texto WinAnsi ao lado do Type3) Tj ET'
    ) -join "`n"
    $null = Add-StreamObject -List $o -Dict '<<>>' -Data $script:Enc.GetBytes($pageContent)

    $null = Add-DictObject -List $o -Dict (
        '<</Type/Font/Subtype/Type3/FontBBox[0 0 600 700]/FontMatrix[0.001 0 0 0.001 0 0]' +
        '/CharProcs<</A 6 0 R/B 7 0 R>>' +
        '/Encoding<</Type/Encoding/Differences[65/A 66/B]>>' +
        '/FirstChar 65/LastChar 66/Widths[600 600]>>')

    $glyphA = @(
        '600 0 0 0 600 700 d1'
        '0.10 0.40 0.80 rg 50 50 450 550 re f'
        '0 0 0 RG 3 w 50 50 450 550 re S'
    ) -join "`n"
    $null = Add-StreamObject -List $o -Dict '<<>>' -Data $script:Enc.GetBytes($glyphA)

    $glyphB = @(
        '600 0 0 0 600 700 d1'
        '0.85 0.30 0.20 rg 50 50 m 300 650 l 550 50 l h f'
    ) -join "`n"
    $null = Add-StreamObject -List $o -Dict '<<>>' -Data $script:Enc.GetBytes($glyphB)

    $null = New-Helvetica -List $o

    Save-Pdf -Path $Path -List $o
}

# ---------------------------------------------------------------------------
# hard-04 — Identity-H sem /ToUnicode
# ---------------------------------------------------------------------------
function New-IdentityHSample {
    param([Parameter(Mandatory)][string]$Path)

    $o = New-ObjectList
    New-CatalogAndPages -List $o

    # 5 = Type0, 6 = CIDFontType2, 7 = FontDescriptor, 8 = Helvetica
    $null = Add-DictObject -List $o -Dict (
        '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]' +
        '/Resources<</Font<</F0 5 0 R/F1 8 0 R>>>>/Contents 4 0 R>>')

    $pageContent = @(
        'BT /F0 24 Tf 60 700 Td <0001000200030004> Tj ET'
        'BT /F1 14 Tf 60 620 Td (Controle WinAnsi - nao confundir com o CID) Tj ET'
    ) -join "`n"
    $null = Add-StreamObject -List $o -Dict '<<>>' -Data $script:Enc.GetBytes($pageContent)

    # Sem /ToUnicode de proposito: o analyzer tem que marcar baixa confianca
    # em vez de devolver os bytes crus como se fossem texto.
    $null = Add-DictObject -List $o -Dict (
        '<</Type/Font/Subtype/Type0/BaseFont/ABCDEF+SourceHanSans/Encoding/Identity-H' +
        '/DescendantFonts[6 0 R]>>')

    $null = Add-DictObject -List $o -Dict (
        '<</Type/Font/Subtype/CIDFontType2/BaseFont/ABCDEF+SourceHanSans' +
        '/CIDSystemInfo<</Registry(Adobe)/Ordering(Identity)/Supplement 0>>' +
        '/FontDescriptor 7 0 R/DW 1000>>')

    $null = Add-DictObject -List $o -Dict (
        '<</Type/FontDescriptor/FontName/ABCDEF+SourceHanSans/Flags 4' +
        '/FontBBox[0 -200 1000 900]/ItalicAngle 0/Ascent 880/Descent -120' +
        '/CapHeight 700/StemV 80>>')

    $null = New-Helvetica -List $o

    Save-Pdf -Path $Path -List $o
}

# ---------------------------------------------------------------------------
# hard-05 — Tr 3 (invisivel) e Tr 7 (clipping)
# ---------------------------------------------------------------------------
function New-TextRenderModeSample {
    param([Parameter(Mandatory)][string]$Path)

    $o = New-ObjectList
    New-CatalogAndPages -List $o

    $null = Add-DictObject -List $o -Dict (
        '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]' +
        '/Resources<</Font<</F1 5 0 R>>>>/Contents 4 0 R>>')

    # O retangulo vermelho so fica confinado aos glifos se o Tr 7 for honrado.
    # Se o render ignorar o clip, a faixa inteira fica vermelha: falha visivel.
    $pageContent = @(
        'BT /F1 24 Tf 0 Tr 60 780 Td (Texto visivel Tr0) Tj ET'
        'BT /F1 24 Tf 3 Tr 60 730 Td (Texto invisivel Tr3) Tj ET'
        'q'
        'BT /F1 72 Tf 7 Tr 60 500 Td (CLIP) Tj ET'
        '0.85 0.25 0.25 rg 40 460 500 140 re f'
        'Q'
        'BT /F1 14 Tf 0 Tr 60 380 Td (Depois do clipping) Tj ET'
    ) -join "`n"
    $null = Add-StreamObject -List $o -Dict '<<>>' -Data $script:Enc.GetBytes($pageContent)

    $null = New-Helvetica -List $o

    Save-Pdf -Path $Path -List $o
}

# ---------------------------------------------------------------------------
# hard-06 — tabela com TJ, kerning, Tz, Ts, Tc, Tw
# ---------------------------------------------------------------------------
function New-TableKerningSample {
    param([Parameter(Mandatory)][string]$Path)

    $o = New-ObjectList
    New-CatalogAndPages -List $o

    $null = Add-DictObject -List $o -Dict (
        '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]' +
        '/Resources<</Font<</F1 5 0 R>>>>/Contents 4 0 R>>')

    # Cada linha usa um parametro diferente de medida. Quem medir largura por
    # "tamanho da fonte x numero de caracteres" erra todas.
    $pageContent = @(
        '0.94 0.94 0.94 rg 50 650 495 170 re f'
        '0.40 0.40 0.40 RG 1 w 50 650 495 170 re S'
        # Ver hard-01: as 5 linhas da tabela saem cinza-claro sobre
        # cinza-claro se o preenchimento nao voltar para preto.
        '0 0 0 rg'
        'BT /F1 13 Tf 60 790 Td [(Codigo)-280(Descricao)-280(Quantidade)-280(Preco)] TJ ET'
        'BT /F1 12 Tf 60 760 Td [(001)-320(Parafuso sextavado M8)-320(120)-320(R$ 4,50)] TJ ET'
        'BT /F1 12 Tf 90 Tz 60 730 Td [(002)-300( Arruela lisa M8)] TJ ET'
        'BT /F1 12 Tf 100 Tz 3 Ts 60 700 Td [(003)-300( Porca M8 zincada)] TJ ET'
        'BT /F1 12 Tf 100 Tz 0 Ts 2 Tc 4 Tw 60 670 Td [(Subtotal com Tc e Tw)] TJ ET'
        'BT /F1 12 Tf 0 Tc 0 Tw 100 Tz 0 Ts 60 600 Td (Linha fora da tabela, limpa) Tj ET'
    ) -join "`n"
    $null = Add-StreamObject -List $o -Dict '<<>>' -Data $script:Enc.GetBytes($pageContent)

    $null = New-Helvetica -List $o

    Save-Pdf -Path $Path -List $o
}

# ---------------------------------------------------------------------------
# hard-07 — /Resources herdado de /Pages
# ---------------------------------------------------------------------------
function New-InheritedResourcesSample {
    param([Parameter(Mandatory)][string]$Path)

    $o = New-ObjectList

    $null = Add-DictObject -List $o -Dict '<</Type/Catalog/Pages 2 0 R>>'
    # A fonte vive em /Pages. A pagina nao declara /Resources nenhum.
    $null = Add-DictObject -List $o -Dict (
        '<</Type/Pages/Kids[3 0 R]/Count 1/Resources<</Font<</F1 5 0 R>>>>>>')

    $null = Add-DictObject -List $o -Dict (
        '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents 4 0 R>>')

    $pageContent = @(
        'BT /F1 20 Tf 60 780 Td (Fonte herdada de Pages) Tj ET'
        'BT /F1 12 Tf 60 745 Td (A pagina nao tem /Resources proprio.) Tj ET'
    ) -join "`n"
    $null = Add-StreamObject -List $o -Dict '<<>>' -Data $script:Enc.GetBytes($pageContent)

    $null = New-Helvetica -List $o

    Save-Pdf -Path $Path -List $o
}

# ---------------------------------------------------------------------------
# hard-08 — imagem inline (BI/ID/EI) + XObject /Image
# ---------------------------------------------------------------------------
function New-ImagesSample {
    param([Parameter(Mandatory)][string]$Path)

    $o = New-ObjectList
    New-CatalogAndPages -List $o

    # 5 = imagem XObject, 6 = Helvetica
    $null = Add-DictObject -List $o -Dict (
        '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]' +
        '/Resources<</XObject<</Im1 5 0 R>>/Font<</F1 6 0 R>>>>/Contents 4 0 R>>')

    # O stream de conteudo tem bytes binarios no meio (dados da imagem inline),
    # entao ele e montado byte a byte em vez de como string.
    $content = [System.Collections.Generic.List[byte]]::new()
    Add-Bytes -Target $content -Value 'q 200 0 0 80 60 700 cm /Im1 Do Q'
    Add-Bytes -Target $content -Value "`n"
    Add-Bytes -Target $content -Value 'q 200 0 0 80 60 560 cm'
    Add-Bytes -Target $content -Value "`n"
    Add-Bytes -Target $content -Value 'BI /W 2 /H 2 /BPC 8 /CS /G ID'
    Add-Bytes -Target $content -Value "`n"
    # 2x2 cinza: branco, preto, branco, preto.
    Add-Bytes -Target $content -Value ([byte[]](0xFF, 0x00, 0xFF, 0x00))
    Add-Bytes -Target $content -Value "`n"
    Add-Bytes -Target $content -Value 'EI'
    Add-Bytes -Target $content -Value "`n"
    Add-Bytes -Target $content -Value 'Q'
    Add-Bytes -Target $content -Value "`n"
    Add-Bytes -Target $content -Value 'BT /F1 12 Tf 60 500 Td (XObject acima, inline no meio) Tj ET'
    $null = Add-StreamObject -List $o -Dict '<<>>' -Data $content.ToArray()

    # Imagem RGB 2x2 sem filtro: 4 pixels de 3 bytes.
    $null = Add-StreamObject -List $o -Dict (
        '<</Type/XObject/Subtype/Image/Width 2/Height 2/ColorSpace/DeviceRGB/BitsPerComponent 8>>'
    ) -Data ([byte[]](
        0xFF, 0x00, 0x00,  0x00, 0xFF, 0x00,
        0x00, 0x00, 0xFF,  0xFF, 0xFF, 0xFF))

    $null = New-Helvetica -List $o

    Save-Pdf -Path $Path -List $o
}

# ---------------------------------------------------------------------------
# hard-09 — Standard-14 nao embutida + subset
# ---------------------------------------------------------------------------
function New-FontsSample {
    param([Parameter(Mandatory)][string]$Path)

    $o = New-ObjectList
    New-CatalogAndPages -List $o

    # 5 = Helvetica (Standard-14), 6 = subset ABCDEE+ArialMT, 7 = Times com
    # /Encoding por Differences, 8 = Courier (Standard-14)
    $null = Add-DictObject -List $o -Dict (
        '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]' +
        '/Resources<</Font<</F1 5 0 R/F2 6 0 R/F3 7 0 R/F4 8 0 R>>>>/Contents 4 0 R>>')

    $pageContent = @(
        'BT /F1 20 Tf 60 780 Td (Helvetica Standard-14 nao embutida) Tj ET'
        'BT /F2 20 Tf 60 740 Td (ArialMT com prefixo de subset ABCDEE+) Tj ET'
        'BT /F3 20 Tf 60 700 Td (Times-Roman com Differences no encoding) Tj ET'
        'BT /F4 16 Tf 60 660 Td (Courier monoespacada) Tj ET'
    ) -join "`n"
    $null = Add-StreamObject -List $o -Dict '<<>>' -Data $script:Enc.GetBytes($pageContent)

    $null = Add-DictObject -List $o -Dict $script:FontHelvetica

    $null = Add-DictObject -List $o -Dict (
        '<</Type/Font/Subtype/Type1/BaseFont/ABCDEE+ArialMT/Encoding/WinAnsiEncoding' +
        '/FirstChar 32/LastChar 126>>')

    # /Differences num codigo que o conteudo nao usa: exercita o parser de
    # encoding sem corromper a extracao de texto das outras linhas.
    $null = Add-DictObject -List $o -Dict (
        '<</Type/Font/Subtype/Type1/BaseFont/Times-Roman' +
        '/Encoding<</Type/Encoding/BaseEncoding/WinAnsiEncoding/Differences[200/Euro]>>>>')

    $null = Add-DictObject -List $o -Dict (
        '<</Type/Font/Subtype/Type1/BaseFont/Courier/Encoding/WinAnsiEncoding>>')

    Save-Pdf -Path $Path -List $o
}

# ---------------------------------------------------------------------------
# hard-10 — /Rotate 90 + Tm rotacionado + Form XObject + recursos herdados
# ---------------------------------------------------------------------------
function New-RotatedMixedSample {
    param([Parameter(Mandatory)][string]$Path)

    $o = New-ObjectList

    $null = Add-DictObject -List $o -Dict '<</Type/Catalog/Pages 2 0 R>>'
    $null = Add-DictObject -List $o -Dict (
        '<</Type/Pages/Kids[3 0 R]/Count 1' +
        '/Resources<</Font<</F1 6 0 R>>/XObject<</Fm1 5 0 R>>>>>>')

    $null = Add-DictObject -List $o -Dict (
        '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Rotate 90/Contents 4 0 R>>')

    # Tm gira 90 graus e a pagina gira mais 90: somados, 180.
    $pageContent = @(
        'q 1 0 0 1 60 60 cm /Fm1 Do Q'
        'BT /F1 18 Tf 0 1 -1 0 300 400 Tm (Texto girado por Tm) Tj ET'
        'BT /F1 14 Tf 60 300 Td (Texto normal em pagina Rotate 90) Tj ET'
    ) -join "`n"
    $null = Add-StreamObject -List $o -Dict '<<>>' -Data $script:Enc.GetBytes($pageContent)

    $formContent = @(
        '0.90 0.95 0.90 rg 0 0 380 120 re f'
        # Ver hard-01.
        '0 0 0 rg'
        'BT /FX 16 Tf 12 70 Td (XObject em pagina rotacionada) Tj ET'
    ) -join "`n"
    $null = Add-StreamObject -List $o -Dict (
        '<</Type/XObject/Subtype/Form/FormType 1/BBox[0 0 380 120]/Matrix[1 0 0 1 0 0]' +
        '/Resources<</Font<</FX 6 0 R>>>>>>') -Data $script:Enc.GetBytes($formContent)

    $null = New-Helvetica -List $o

    Save-Pdf -Path $Path -List $o
}

# ---------------------------------------------------------------------------
# hard-11 — scan com camada OCR (imagem de pagina inteira + texto Tr 3)
# ---------------------------------------------------------------------------
function New-ScannedWithOcrLayerSample {
    param([Parameter(Mandatory)][string]$Path)

    $o = New-ObjectList
    New-CatalogAndPages -List $o

    # 5 = imagem XObject, 6 = Helvetica
    $null = Add-DictObject -List $o -Dict (
        '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]' +
        '/Resources<</XObject<</Im1 5 0 R>>/Font<</F1 6 0 R>>>>/Contents 4 0 R>>')

    # A imagem cobre 565 x 812 de uma pagina 595 x 842 = 91,6% da area. E o caso
    # MAIS COMUM do mundo real: o scanner produziu a imagem e o OCR deixou uma
    # camada de texto invisivel por cima. Contar "tem texto -> DIGITAL" erra
    # exatamente aqui. O rodape visivel imita o carimbo do driver: texto real,
    # porem minusculo — a cobertura de imagem tem que dominar (armadilha nº 12).
    $pageContent = @(
        'q 565 0 0 812 15 15 cm /Im1 Do Q'
        'BT /F1 12 Tf 3 Tr 60 780 Td (Camada OCR invisivel - texto reconhecido) Tj ET'
        'BT /F1 12 Tf 3 Tr 60 740 Td (Segundo bloco invisivel do OCR) Tj ET'
        'BT /F1 8 Tf 0 Tr 420 14 Td (Digitalizado em 14/09/2026) Tj ET'
    ) -join "`n"
    $null = Add-StreamObject -List $o -Dict '<<>>' -Data $script:Enc.GetBytes($pageContent)

    # 8x8 cinza (64 bytes): pequena de proposito — a cobertura vem da CTM, nao
    # do numero de pixels. Gerar uma imagem grande aqui so engordaria o arquivo.
    $pixels = [System.Collections.Generic.List[byte]]::new()
    for ($i = 0; $i -lt 64; $i++) {
        # Padrao deterministico de "papel com ruido leve".
        $pixels.Add([byte](0xE0 + (($i * 7) % 0x20)))
    }

    $null = Add-StreamObject -List $o -Dict (
        '<</Type/XObject/Subtype/Image/Width 8/Height 8/ColorSpace/DeviceGray/BitsPerComponent 8>>'
    ) -Data $pixels.ToArray()

    $null = New-Helvetica -List $o

    Save-Pdf -Path $Path -List $o
}

# ---------------------------------------------------------------------------
# hard-12 — vetorial: muitos paths, nenhum texto
# ---------------------------------------------------------------------------
function New-VectorOnlySample {
    param([Parameter(Mandatory)][string]$Path)

    $o = New-ObjectList
    New-CatalogAndPages -List $o

    $null = Add-DictObject -List $o -Dict (
        '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]' +
        '/Resources<</Font<</F1 5 0 R>>>>/Contents 4 0 R>>')

    # 40 retangulos e 8 linhas: passa do limiar de VECTOR (20) com folga. Nenhum
    # texto — uma pagina de grafico/planta, onde nao ha nada para editar.
    $lines = [System.Collections.Generic.List[string]]::new()
    for ($i = 0; $i -lt 40; $i++) {
        $x = 30 + (($i % 8) * 66)
        $y = 60 + ([math]::Floor($i / 8) * 150)
        $r = (($i * 37) % 100) / 100.0
        $g = (($i * 61) % 100) / 100.0
        $b = (($i * 23) % 100) / 100.0
        $lines.Add(("{0:0.00} {1:0.00} {2:0.00} rg {3} {4} 56 120 re f" -f $r, $g, $b, $x, $y))
        $lines.Add(("0.20 0.20 0.20 RG 1 w {0} {1} 56 120 re S" -f $x, $y))
    }
    for ($i = 0; $i -lt 8; $i++) {
        $y = 50 + ($i * 95)
        $lines.Add(("0.10 0.10 0.10 RG 2 w 20 {0} m 575 {0} l S" -f $y))
    }

    $pageContent = ($lines -join "`n")
    $null = Add-StreamObject -List $o -Dict '<<>>' -Data $script:Enc.GetBytes($pageContent)

    $null = New-Helvetica -List $o

    Save-Pdf -Path $Path -List $o
}

# ---------------------------------------------------------------------------
# hard-13 — formulario com widgets (e o caso negativo do /AcroForm vazio)
# ---------------------------------------------------------------------------
function New-FormWidgetsSample {
    param([Parameter(Mandatory)][string]$Path)

    $o = New-ObjectList

    # 1 = Catalog COM /AcroForm; 2 = Pages; 3 = Page com /Annots
    $null = Add-DictObject -List $o -Dict (
        '<</Type/Catalog/Pages 2 0 R/AcroForm<</Fields[5 0 R 6 0 R]/DA(/Helv 0 Tf 0 g)>>>>')
    $null = Add-DictObject -List $o -Dict '<</Type/Pages/Kids[3 0 R]/Count 1>>'
    $null = Add-DictObject -List $o -Dict (
        '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]' +
        '/Resources<</Font<</F1 7 0 R>>>>/Contents 4 0 R/Annots[5 0 R 6 0 R]>>')

    $pageContent = @(
        'BT /F1 14 Tf 60 780 Td (Formulario de cadastro) Tj ET'
        'BT /F1 11 Tf 60 730 Td (Nome:) Tj ET'
        'BT /F1 11 Tf 60 690 Td (E-mail:) Tj ET'
    ) -join "`n"
    $null = Add-StreamObject -List $o -Dict '<<>>' -Data $script:Enc.GetBytes($pageContent)

    # Dois widgets de verdade. E a presenca de WIDGET que faz a pagina ser FORM:
    # /AcroForm com /Fields vazio nao conta (varias bibliotecas deixam o
    # dicionario la sem nenhum campo).
    $null = Add-DictObject -List $o -Dict (
        '<</Type/Annot/Subtype/Widget/FT/Tx/T(nome)/Rect[130 722 420 742]' +
        '/P 3 0 R/F 4/V()/DA(/Helv 10 Tf 0 g)>>')
    $null = Add-DictObject -List $o -Dict (
        '<</Type/Annot/Subtype/Widget/FT/Tx/T(email)/Rect[130 682 420 702]' +
        '/P 3 0 R/F 4/V()/DA(/Helv 10 Tf 0 g)>>')

    $null = New-Helvetica -List $o

    Save-Pdf -Path $Path -List $o
}

# ---------------------------------------------------------------------------
# hard-14 — grade 3x3 de blocos de texto (indicio de tabela)
# ---------------------------------------------------------------------------
function New-TableGridSample {
    param([Parameter(Mandatory)][string]$Path)

    $o = New-ObjectList
    New-CatalogAndPages -List $o

    $null = Add-DictObject -List $o -Dict (
        '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]' +
        '/Resources<</Font<</F1 5 0 R>>>>/Contents 4 0 R>>')

    # 9 blocos em 3 linhas x 3 colunas. Duas colunas de texto tambem "alinham",
    # por isso a exigencia e de >= 3 nas duas direcoes — e o resultado e INDICIO,
    # nao diagnostico (quem confirma tabela e a S22).
    $cells = @(
        'Codigo', 'Descricao', 'Preco',
        '001', 'Parafuso M8', 'R$ 4,50',
        '002', 'Arruela lisa', 'R$ 1,20'
    )
    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add('0 0 0 rg')
    for ($row = 0; $row -lt 3; $row++) {
        $y = 720 - ($row * 40)
        for ($col = 0; $col -lt 3; $col++) {
            $x = 60 + ($col * 170)
            $cell = $cells[($row * 3) + $col]
            $lines.Add(("BT /F1 12 Tf {0} {1} Td ({2}) Tj ET" -f $x, $y, $cell))
        }
    }

    $pageContent = ($lines -join "`n")
    $null = Add-StreamObject -List $o -Dict '<<>>' -Data $script:Enc.GetBytes($pageContent)

    $null = New-Helvetica -List $o

    Save-Pdf -Path $Path -List $o
}

# ---------------------------------------------------------------------------
# hard-15 — misto: imagem grande COM texto visivel por cima
# ---------------------------------------------------------------------------
function New-MixedImageTextSample {
    param([Parameter(Mandatory)][string]$Path)

    $o = New-ObjectList
    New-CatalogAndPages -List $o

    # 5 = imagem, 6 = Helvetica
    $null = Add-DictObject -List $o -Dict (
        '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]' +
        '/Resources<</XObject<</Im1 5 0 R>>/Font<</F1 6 0 R>>>>/Contents 4 0 R>>')

    # Imagem de 400 x 760 (60,7% da pagina): grande, mas abaixo do limiar de
    # scan, e com texto visivel de conteudo por cima. E o "misto" de verdade.
    $pageContent = @(
        'q 400 0 0 760 20 40 cm /Im1 Do Q'
        'BT /F1 18 Tf 60 720 Td (Relatorio com imagem de fundo) Tj ET'
        'BT /F1 12 Tf 60 680 Td (O texto esta sobre a imagem.) Tj ET'
        'BT /F1 12 Tf 60 650 Td (Nao e digitalizacao: o texto e vetorial.) Tj ET'
        'BT /F1 12 Tf 60 620 Td (A imagem e fundo, nao a pagina.) Tj ET'
        'BT /F1 12 Tf 60 590 Td (Quatro blocos de conteudo.) Tj ET'
    ) -join "`n"
    $null = Add-StreamObject -List $o -Dict '<<>>' -Data $script:Enc.GetBytes($pageContent)

    $pixels = [System.Collections.Generic.List[byte]]::new()
    for ($i = 0; $i -lt 48; $i++) {
        $pixels.Add([byte](0x40 + (($i * 11) % 0x40)))
    }

    $null = Add-StreamObject -List $o -Dict (
        '<</Type/XObject/Subtype/Image/Width 4/Height 4/ColorSpace/DeviceRGB/BitsPerComponent 8>>'
    ) -Data ([byte[]](
        0xC0, 0xD0, 0xE0,  0xB0, 0xC0, 0xD0,  0xA0, 0xB0, 0xC0,  0x90, 0xA0, 0xB0,
        0xC0, 0xD0, 0xE0,  0xB0, 0xC0, 0xD0,  0xA0, 0xB0, 0xC0,  0x90, 0xA0, 0xB0,
        0xC0, 0xD0, 0xE0,  0xB0, 0xC0, 0xD0,  0xA0, 0xB0, 0xC0,  0x90, 0xA0, 0xB0,
        0xC0, 0xD0, 0xE0,  0xB0, 0xC0, 0xD0,  0xA0, 0xB0, 0xC0,  0x90, 0xA0, 0xB0))

    $null = New-Helvetica -List $o

    Save-Pdf -Path $Path -List $o
}

# ---------------------------------------------------------------------------
# hard-16 — texto em diagonal (S09): o AABB diverge do quadrilatero de verdade
# ---------------------------------------------------------------------------
function New-DiagonalTextSample {
    param([Parameter(Mandatory)][string]$Path)

    $o = New-ObjectList
    New-CatalogAndPages -List $o

    # 5 = Helvetica
    $null = Add-DictObject -List $o -Dict (
        '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]' +
        '/Resources<</Font<</F1 5 0 R>>>>/Contents 4 0 R>>')

    # Em 0/90/180/270 o AABB coincide com o quadrilatero (medido: razao 1,000 em
    # todas as sequencias do hard-10). A divergencia da armadilha n. 2 da S09 so
    # aparece em angulo quebrado: 30 graus, u=(0,866;0,5), v=(-0,5;0,866).
    #
    # Bloco A: 30 graus, de (100,400) a ~(273,500). AABB x[90,273] y[400,517].
    # Bloco B: horizontal, DENTRO do AABB de A e FORA do quadrilatero de A —
    # e o "vizinho" que um hit-test por AABB selecionaria por engano.
    $pageContent = @(
        '0 0 0 rg'
        'BT /F1 20 Tf 0.8660254 0.5 -0.5 0.8660254 100 400 Tm (Diagonal trinta graus) Tj ET'
        'BT /F1 12 Tf 200 405 Td (Vizinho) Tj ET'
    ) -join "`n"
    $null = Add-StreamObject -List $o -Dict '<<>>' -Data $script:Enc.GetBytes($pageContent)

    $null = New-Helvetica -List $o

    Save-Pdf -Path $Path -List $o
}

# ---------------------------------------------------------------------------
# hard-17 — cor nao resolvivel (armadilha nº 10 da S09)
# ---------------------------------------------------------------------------
function New-UnresolvedColorSample {
    param([Parameter(Mandatory)][string]$Path)

    $o = New-ObjectList
    New-CatalogAndPages -List $o

    # 3: pagina. /P1 e /P2 sao padroes (nao tem RGB unico); /CS1 e um espaco
    # separado, que o PdfPig RESOLVE pelo tint transform. O contraste entre os
    # dois e o ponto da amostra: so o padrao e "cor nao resolvida".
    $null = Add-DictObject -List $o -Dict (
        '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]' +
        '/Resources<</Font<</F1 11 0 R>>' +
        '/Pattern<</P1 5 0 R/P2 6 0 R>>' +
        '/ColorSpace<</CS1 9 0 R>>>>/Contents 4 0 R>>')

    # 4: content stream.
    #
    # O `q`/`Q` em volta do primeiro bloco existe de proposito: cor e espaco de
    # cor SAO estado grafico (ISO 32000-1 Tabela 52), entao depois do `Q` o
    # preenchimento tem que voltar ao DeviceGray inicial. O `rg` seguinte usa
    # `0.20` (com zero a direita) para que o teste consiga provar que o operador
    # mostrado no painel e o do ARQUIVO: o NumericToken do PdfPig normalizaria
    # para `0.2` se o texto fosse reconstruido a partir dos tokens.
    $pageContent = @(
        'q'
        '/Pattern cs /P1 scn'
        'BT /F1 20 Tf 60 720 Td (Padrao de tiling: cor nao resolvida) Tj ET'
        'Q'
        '0.20 0.35 0.90 rg'
        'BT /F1 20 Tf 60 680 Td (Depois do Q volta ao RGB, 0.20 preservado) Tj ET'
        'q'
        '/Pattern cs /P2 scn'
        'BT /F1 20 Tf 60 640 Td (Padrao de degrade: cor nao resolvida) Tj ET'
        'Q'
        '/CS1 cs 0.65 sc'
        'BT /F1 20 Tf 60 600 Td (Separacao resolvida pelo tint transform) Tj ET'
        '0 0 0 rg'
        'BT /F1 20 Tf 60 560 Td (Preto de controle, cor resolvida) Tj ET'
        # Retangulo preenchido pelo MESMO padrao: exercita o outro chamador de
        # ToModelColor (BuildVectorPaths). Sem a guarda, a excecao do padrao
        # derrubava a pagina inteira por causa de um retangulo decorativo.
        '/Pattern cs /P1 scn'
        '320 500 140 90 re f'
        '0 0 0 rg'
    ) -join "`n"
    $null = Add-StreamObject -List $o -Dict '<<>>' -Data $script:Enc.GetBytes($pageContent)

    # 5: padrao de tiling (PatternType 1) — o PdfPig devolve TilingPatternColor
    #    e o ToRGBValues() dele LANCA excecao.
    $tiling = @(
        '0.90 0.90 0.90 rg'
        '0 0 20 20 re f'
        '0.20 0.20 0.80 rg'
        '0 0 10 10 re f'
        '10 10 10 10 re f'
    ) -join "`n"
    $null = Add-StreamObject -List $o -Dict (
        '<</Type/Pattern/PatternType 1/PaintType 1/TilingType 1' +
        '/BBox[0 0 20 20]/XStep 20/YStep 20/Resources<<>>>>') -Data $script:Enc.GetBytes($tiling)

    # 6: padrao de sombreamento (PatternType 2) — o PdfPig devolve
    #    ShadingPatternColor, que tambem lanca.
    $null = Add-DictObject -List $o -Dict '<</Type/Pattern/PatternType 2/Shading 7 0 R>>'

    # 7: o sombreamento axial (degrade horizontal)
    $null = Add-DictObject -List $o -Dict (
        '<</ShadingType 2/ColorSpace/DeviceRGB/Coords[0 0 400 0]' +
        '/Function 8 0 R/Extend[true true]>>')

    # 8: funcao do degrade
    $null = Add-DictObject -List $o -Dict (
        '<</FunctionType 2/Domain[0 1]/C0[0.90 0.95 1.00]/C1[0.15 0.20 0.60]/N 1>>')

    # 9: /Separation — 1 componente, com tint transform para DeviceRGB.
    #    Este o PdfPig resolve; e o CONTROLE da amostra.
    $null = Add-DictObject -List $o -Dict '[/Separation/Tinta/DeviceRGB 10 0 R]'

    # 10: a funcao de tint transform
    $null = Add-DictObject -List $o -Dict (
        '<</FunctionType 2/Domain[0 1]/C0[1 1 1]/C1[0 0 0]/N 1>>')

    $null = New-Helvetica -List $o

    Save-Pdf -Path $Path -List $o
}

# ---------------------------------------------------------------------------
Write-Host "Gerando amostras difices em $OutputDirectory"
Write-Host ''

New-FormXObjectSample      -Path (Join-Path $OutputDirectory 'hard-01-form-xobject.pdf')
New-ContentsArraySample    -Path (Join-Path $OutputDirectory 'hard-02-contents-array.pdf')
New-Type3Sample            -Path (Join-Path $OutputDirectory 'hard-03-type3.pdf')
New-IdentityHSample        -Path (Join-Path $OutputDirectory 'hard-04-identity-h-sem-tounicode.pdf')
New-TextRenderModeSample   -Path (Join-Path $OutputDirectory 'hard-05-tr3-tr7.pdf')
New-TableKerningSample     -Path (Join-Path $OutputDirectory 'hard-06-tabela-tj-kerning.pdf')
New-InheritedResourcesSample -Path (Join-Path $OutputDirectory 'hard-07-recursos-herdados.pdf')
New-ImagesSample           -Path (Join-Path $OutputDirectory 'hard-08-imagens-inline-xobject.pdf')
New-FontsSample            -Path (Join-Path $OutputDirectory 'hard-09-fontes-std14-subset.pdf')
New-RotatedMixedSample     -Path (Join-Path $OutputDirectory 'hard-10-rotacionado-misto.pdf')

# S08 — amostras que faltavam para a classificacao de pagina ter um caso por classe.
New-ScannedWithOcrLayerSample -Path (Join-Path $OutputDirectory 'hard-11-scan-com-camada-ocr.pdf')
New-VectorOnlySample          -Path (Join-Path $OutputDirectory 'hard-12-vetorial-sem-texto.pdf')
New-FormWidgetsSample         -Path (Join-Path $OutputDirectory 'hard-13-formulario-widgets.pdf')
New-TableGridSample           -Path (Join-Path $OutputDirectory 'hard-14-tabela-grade.pdf')
New-MixedImageTextSample      -Path (Join-Path $OutputDirectory 'hard-15-misto-imagem-texto.pdf')

# S09 — o unico caso em que o AABB e o quadrilatero divergem de verdade.
New-DiagonalTextSample        -Path (Join-Path $OutputDirectory 'hard-16-texto-diagonal.pdf')

# S09 — a unica cor que o PdfPig nao consegue resolver (padrao) contra dois
# controles que ele resolve (RGB e /Separation).
New-UnresolvedColorSample     -Path (Join-Path $OutputDirectory 'hard-17-cor-nao-resolvida.pdf')

Write-Host ''
Write-Host 'Valide com:  native\qpdf\qpdf.exe --check <arquivo>'
Write-Host 'Lembrete: estas amostras NAO substituem PDFs reais (Word/Excel/Chrome).'
