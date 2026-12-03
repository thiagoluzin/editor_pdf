$base = Join-Path $Folder 'texto.pdf'
$page = (& $qpdf --json --json-key=pages $base | Out-String | ConvertFrom-Json).pages[0]
$art = "q 1 0 0 rg 20 30 50 40 re f 0 G 0.1 w 20 110 m 160 110 l S 4 w 20 145 m 160 145 l S Q"
$streams = @{}
$streams['obj:'+$page.contents[0]] = @{stream=@{dict=@{};data=[Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes($art))}}
$json = Join-Path $Folder 'prova-grafica.json'
[IO.File]::WriteAllText($json, (@{qpdf=@(@{jsonversion=2},$streams)} | ConvertTo-Json -Depth 12))
$path = Join-Path $Folder 'prova-grafica.pdf'
& $qpdf $base "--update-from-json=$json" $path
if ($LASTEXITCODE -ne 0) {throw 'Não foi possível preparar a prova de impressão.'}
$original = (Get-FileHash -LiteralPath $path).Hash
$prepress = Run-Steps @(
    @{tool='doc_open';args=@{path='prova-grafica.pdf'}}
    @{tool='doc_fix_hairlines';args=@{doc=1;narrower_than=0.2;width=3}}
    @{tool='doc_convert_colours';args=@{doc=1;to='gray';preserve_black=$true}}
    @{tool='doc_save';args=@{doc=1;path='prova-cinza.pdf'}}
    @{tool='doc_printer_marks';args=@{doc=1;trim=$true;bleed=$true;registration=$true;color_bars=$true;page_info=$true;make_room=32;label='Prova local';date='2026-11-21'}}
    @{tool='doc_save';args=@{doc=1;path='prova-marcas.pdf'}}
    @{tool='doc_remove_marks';args=@{doc=1;kind='printer_marks'}}
    @{tool='doc_save';args=@{doc=1;path='prova-sem-marcas.pdf'}}
)
function ExpandedPrintPdf([string]$name) {
    $file = Join-Path $Folder $name
    & $qpdf --qdf --object-streams=disable --stream-data=uncompress $file ($file+'.qdf')
    if ($LASTEXITCODE -ne 0) {throw "Prova de impressão inválida em $name."}
    [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($file+'.qdf'))
}
$marks = ExpandedPrintPdf 'prova-marcas.pdf'
$removed = ExpandedPrintPdf 'prova-sem-marcas.pdf'
if ($marks -notmatch '/Separation\s+/All\b' -or $marks -notmatch '/TrimBox\b' -or $marks -notmatch '/PCReg CS 1 SCN' -or
    $marks -notmatch 'Prova local' -or $removed -match '/PrinterMarks|Prova local|/PCReg CS 1 SCN') {throw 'As marcas de impressão não foram acrescentadas e removidas.'}
Add-Type -AssemblyName System.Drawing
foreach ($name in 'prova-grafica','prova-cinza') {
    $bitmapPath = Join-Path $Folder ($name+'.png')
    & $Cli render (Join-Path $Folder ($name+'.pdf')) --dpi 72 --page 1 --out $bitmapPath
    if ($LASTEXITCODE -ne 0) {throw "Falha ao renderizar $name."}
    $bitmap = [Drawing.Bitmap]::new($bitmapPath)
    try {
        $swatch = $bitmap.GetPixel(44,$bitmap.Height-50)
        $thin = (106..114 | ForEach-Object { 1 - $bitmap.GetPixel(72,$bitmap.Height-$_).R / 255.0 } | Measure-Object -Sum).Sum
        $thick = (140..150 | ForEach-Object { 1 - $bitmap.GetPixel(72,$bitmap.Height-$_).R / 255.0 } | Measure-Object -Sum).Sum
        if ($name -eq 'prova-grafica') {
            if ($swatch.R -lt 245 -or $swatch.G -gt 10 -or $thin -gt 1.1) {throw 'A amostra original perdeu a cor ou a linha de controle.'}
            $referenceWidth = $thick
        } elseif ($swatch.R -ne $swatch.G -or $swatch.G -ne $swatch.B -or $swatch.R -ge 240 -or $swatch.R -le 10 -or
            [Math]::Abs($thin - 3) -gt 0.1 -or $thick -ne $referenceWidth -or $thick -lt 3.9) {throw 'A conversão de cor ou a correção seletiva da espessura falhou.'}
    } finally { $bitmap.Dispose() }
}
if ((Get-FileHash -LiteralPath $path).Hash -ne $original) {throw 'A prova de impressão modificou a arte original.'}
'A prova em cinza conservou o traço grosso e engrossou o fio fino. As marcas removíveis de impressão usaram cor de registro.'
