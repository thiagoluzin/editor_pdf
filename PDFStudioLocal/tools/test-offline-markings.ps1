$batesFiles = @(@{input='caderno.pdf';output='lote-a.pdf'},@{input='texto.pdf';output='lote-b.pdf'})
$batesOptions = @{files=$batesFiles;digits=4;prefix='CASO-';start_number=98}
$previewBates = Run-Steps @(@{tool='doc_bates_multi';args=($batesOptions + @{dry_run=$true})})
if ((Test-Path (Join-Path $Folder 'lote-a.pdf')) -or (Test-Path (Join-Path $Folder 'lote-b.pdf'))) {
    throw 'A prévia da numeração gravou arquivos.'
}
$bates = Run-Steps @(@{tool='doc_bates_multi';args=$batesOptions})
$headerSteps = Run-Steps @(
    @{tool='doc_open';args=@{path='caderno.pdf'}}
    @{tool='doc_header_footer';args=@{doc=1;pages=@(2,3);start_number=2;header_left='FOLHA <<1/n>>';footer_right='<<yyyy-mm-dd>>';shrink=$true}}
    @{tool='doc_watermark';args=@{doc=1;pages=@(2);text='RASCUNHO';opacity=0.4;rotation=30}}
    @{tool='doc_save';args=@{doc=1;path='cabecalho.pdf'}}
    @{tool='doc_open';args=@{path='cabecalho.pdf'}}
    @{tool='doc_header_footer';args=@{doc=2;header_left='VISTO <<1>>';pages=@(1,2,3);replace=$true}}
    @{tool='doc_watermark';args=@{doc=2;text='REVISTO';pages=@(1,2,3);replace=$true}}
    @{tool='doc_save';args=@{doc=2;path='atualizado.pdf'}}
    @{tool='doc_open';args=@{path='atualizado.pdf'}}
    @{tool='doc_remove_marks';args=@{doc=3;kind='watermark'}}
    @{tool='doc_remove_marks';args=@{doc=3;kind='header_footer'}}
    @{tool='doc_save';args=@{doc=3;path='sem-marcas.pdf'}}
)
$allocation = $previewBates[0].result[0].files
if ($allocation.Count -ne 2 -or $allocation[0].first -ne 98 -or $allocation[0].last -ne 100 -or $allocation[1].first -ne 101) {
    throw 'Prévia incorreta da sequência de Bates.'
}
foreach ($n in 0..3) {
    $pdf = if ($n -lt 3) { 'lote-a.pdf' } else { 'lote-b.pdf' }
    $page = if ($n -lt 3) { $n + 1 } else { 1 }
    $number = 'CASO-{0:D4}' -f (98 + $n)
    $pageText = & $Cli text (Join-Path $Folder $pdf) --page $page | Out-String
    if ($LASTEXITCODE -ne 0 -or [regex]::Matches($pageText, 'CASO-\d{4}').Count -ne 1 -or !$pageText.Contains($number)) {
        throw 'Numeração Bates fora de sequência ao reabrir os arquivos.'
    }
}
'Numeração Bates de 0098 a 0101 verificada em quatro páginas de dois PDFs, incluindo a prévia sem gravação'
foreach ($page in 1..3) {
    $first = & $Cli text (Join-Path $Folder 'cabecalho.pdf') --page $page | Out-String
    $updated = & $Cli text (Join-Path $Folder 'atualizado.pdf') --page $page | Out-String
    $plain = & $Cli text (Join-Path $Folder 'sem-marcas.pdf') --page $page | Out-String
    $original = & $Cli text (Join-Path $Folder 'caderno.pdf') --page $page | Out-String
    if (($page -gt 1) -ne $first.Contains("FOLHA $page/3") -or
        (($first -match '\d{4}-\d{2}-\d{2}') -ne ($page -gt 1)) -or
        $first.Contains('RASCUNHO') -ne ($page -eq 2) -or !$updated.Contains("VISTO $page") -or
        !$updated.Contains('REVISTO') -or $updated -cmatch 'RASCUNHO|FOLHA \d+/' -or $plain -cne $original) {
        throw 'O cabeçalho, a marca de água ou o conteúdo da página mudou ao reabrir o PDF.'
    }
}
'Cabeçalho com data e intervalo de páginas e marca de água atualizados e removidos, com recuperação do texto original de cada página'

$backgroundSteps = Run-Steps @(
    @{tool='doc_open';args=@{path='caderno.pdf'}}
    @{tool='doc_background';args=@{doc=1;pages=@(2);color='#66cc99'}}
    @{tool='doc_save';args=@{doc=1;path='fundo-cor.pdf'}}
    @{tool='doc_open';args=@{path='fundo-cor.pdf'}}
    @{tool='doc_background';args=@{doc=2;pages=@(2);file='duas-cores.png';replace=$true}}
    @{tool='doc_save';args=@{doc=2;path='fundo-arquivo.pdf'}}
    @{tool='doc_open';args=@{path='fundo-arquivo.pdf'}}
    @{tool='doc_remove_marks';args=@{doc=3;kind='background'}}
    @{tool='doc_save';args=@{doc=3;path='fundo-removido.pdf'}}
)
Add-Type -AssemblyName System.Drawing
foreach ($page in 1..3) {
    $hashes = @{}
    $originalText = & $Cli text (Join-Path $Folder 'caderno.pdf') --page $page | Out-String
    foreach ($name in 'caderno','fundo-cor','fundo-arquivo','fundo-removido') {
        $pdf = Join-Path $Folder "$name.pdf"
        $png = Join-Path $Folder "$name-pagina-$page.png"
        & $Cli render $pdf --page $page --dpi 72 --out $png | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Falha ao renderizar $name, página $page." }
        $hashes[$name] = (Get-FileHash -LiteralPath $png).Hash
        $text = & $Cli text $pdf --page $page | Out-String
        if ($text -cne $originalText) { throw "O plano de fundo alterou o texto de $name, página $page." }
        if ($page -eq 2 -and $name -in 'fundo-cor','fundo-arquivo') {
            $bitmap = [Drawing.Bitmap]::new($png)
            try {
                $left = $bitmap.GetPixel(70,120).ToArgb()
                $right = $bitmap.GetPixel(290,120).ToArgb()
                $green = [Drawing.Color]::FromArgb(102,204,153).ToArgb()
                if (($name -eq 'fundo-cor' -and ($left -ne $green -or $right -ne $green)) -or
                    ($name -eq 'fundo-arquivo' -and ($left -ne [Drawing.Color]::Red.ToArgb() -or $right -ne [Drawing.Color]::Blue.ToArgb()))) {
                    throw "A cor do fundo da página está incorreta em $name."
                }
            } finally { $bitmap.Dispose() }
        }
    }
    if ($hashes['fundo-removido'] -ne $hashes['caderno'] -or
        ($page -ne 2 -and ($hashes.Values | Select-Object -Unique).Count -gt 1)) {
        throw "O fundo modificou uma página fora da seleção ou deixou vestígios na página $page."
    }
}
'Plano de fundo aplicado por página, atualizado de cor para imagem e removido, com comparação do texto e dos pixels'

$paragraphText = 'Uma linha com palavras para alinhar na margem da coluna'
foreach ($alignment in 'left','center','right','justify') {
    $pdf = "alinhado-$alignment.pdf"
    $response = Run-Steps @(
        @{tool='doc_open';args=@{path='texto.pdf'}}
        @{tool='text_lines';args=@{doc=1;page=1}}
        @{tool='text_paragraphs';args=@{doc=1;page=1}}
        @{tool='text_edit';args=@{doc=1;page=1;paragraph=1;text=$paragraphText;font='courier';size=13;color='#2266cc';width=185;align=$alignment}}
        @{tool='doc_save';args=@{doc=1;path=$pdf}}
        @{tool='doc_open';args=@{path=$pdf}}
        @{tool='text_lines';args=@{doc=2;page=1}}
    )
    $original = $response[1].result[0].lines
    $lines = $response[6].result[0].lines
    if ($lines.Count -ne 5 -or ($lines[0..2].text -join ' ') -cne $paragraphText) { throw "Texto perdido ao alinhar em $alignment." }
    for ($i = 0; $i -lt 3; $i++) {
        $line = $lines[$i]
        $left = $line.rect[0]
        $right = $line.rect[2]
        $valid = switch ($alignment) {
            'left' { [Math]::Abs($left - 90) -lt .03 }
            'center' { [Math]::Abs(($left + $right) / 2 - 182.5) -lt .03 }
            'right' { [Math]::Abs($right - 275) -lt .03 }
            'justify' { [Math]::Abs($left - 90) -lt .03 -and (($i -lt 2 -and [Math]::Abs($right - 275) -lt .03) -or ($i -eq 2 -and $right -lt 200)) }
        }
        if (!$valid -or $line.font -cne 'Courier' -or $line.size -ne 13) { throw "Fonte, corpo ou bordas incorretas em $alignment." }
    }
    foreach ($i in 3..4) {
        if ($lines[$i].text -cne $original[$i-1].text -or ($lines[$i].rect -join '/') -ne ($original[$i-1].rect -join '/') -or
            $lines[$i].font -cne $original[$i-1].font -or $lines[$i].size -ne $original[$i-1].size) { throw 'O parágrafo vizinho mudou.' }
    }
    $png = Join-Path $Folder "alinhado-$alignment.png"
    & $Cli render (Join-Path $Folder $pdf) --page 1 --dpi 72 --out $png | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Falha ao renderizar $pdf." }
    $bitmap = [Drawing.Bitmap]::new($png)
    try {
        $bluePixels = 0
        for ($y=130; $y -lt 188; $y++) {
            for ($x=90; $x -lt 275; $x++) {
                $color = $bitmap.GetPixel($x,$y)
                if ($color.R -lt 60 -and $color.G -ge 100 -and $color.G -le 120 -and $color.B -ge 200 -and $color.B -le 215) { $bluePixels++ }
            }
        }
        if ($bluePixels -lt 15) { throw 'A cor escolhida não apareceu nas letras renderizadas.' }
    } finally { $bitmap.Dispose() }
}
'Fonte, corpo, cor e quatro alinhamentos do parágrafo verificados em PDFs reabertos, incluindo a última linha justificada e o parágrafo vizinho'
