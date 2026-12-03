$styles = @(
    @{type='caret';at=@(90,95);contents='Incluir data'}
    @{type='textbox';rect=@(95,120,220,160);contents='Revisar';border_shape='oval';opacity=0.8;text_opacity=0.45;fill_opacity=0.2;fill='#FFFF00'}
    @{type='callout';rect=@(220,180,365,229);to=@(120,235);knee=@(182,203);endings=@('ClosedArrow');contents='Ver clausula'}
    @{type='cloud';points=@(@(75,270),@(190,270),@(182,335),@(92,325));contents='Rever planta'}
    @{type='highlight';quads=,@(80,350,160,350,80,380,160,380);contents='Trecho do mapa'}
    @{type='attachment';path='recibo-revisao.txt';at=@(202,330);icon='Paperclip';contents='Comprovante'}
    @{type='stamp';at=@(135,440);stamp='sign here';contents='Assine aqui'}
    @{type='stamp';at=@(330,440);stamp='reviewed';dynamic=$true;contents='Conferido'}
    @{type='line';from=@(50,510);to=@(180,522);ortho=$true;contents='Escala horizontal'}
)
[IO.File]::WriteAllText((Join-Path $Folder 'recibo-revisao.txt'),'Comprovante QA 732')
$instructions = @(@{tool='doc_open';args=@{path='texto.pdf'}})
foreach ($item in $styles) { $instructions += @{tool='comment_add';args=(@{doc=1;page=1;author='Lia'}+$item)} }
$instructions += @{tool='doc_save';args=@{doc=1;path='parecer-visual.pdf'}}
$null=Run-Steps $instructions
$styleDoc = Run-Steps @(
    @{tool='doc_open';args=@{path='parecer-visual.pdf'}}
    @{tool='comment_list';args=@{doc=1}}
)
$comments=$styleDoc[-1].result[0].comments
$callout=$comments | Where-Object contents -ceq 'Ver clausula'
$box=$comments | Where-Object contents -ceq 'Revisar'
$cloud=$comments | Where-Object intent -ceq PolygonCloud
$line=$comments | Where-Object type -ceq Line
function Test-ReviewCoordinates($actual, [double[]] $expected) {
    if ($actual.Count -ne $expected.Count) { return $false }
    for ($i=0; $i -lt $expected.Count; $i++) {
        if ([Math]::Abs([double]$actual[$i] - $expected[$i]) -gt 0.001) { return $false }
    }
    return $true
}
if ($comments.Count -ne 9 -or $box.border_shape -cne 'oval' -or $box.opacity -ne 0.8 -or $box.text_opacity -ne 0.45 -or $box.fill_opacity -ne 0.2 -or
    $callout.intent -cne 'FreeTextCallout' -or !(Test-ReviewCoordinates $callout.points[0] @(120,235)) -or !(Test-ReviewCoordinates $callout.text_box @(220,180,365,229)) -or
    $cloud.points.Count -ne 4 -or $line.points[0][1] -ne $line.points[1][1] -or $line.points[1][0] -ne 180 -or
    !(Test-ReviewCoordinates ($comments | Where-Object type -ceq Highlight).rect @(80,350,160,380)) -or ($comments | Where-Object type -ceq Caret).contents -cne 'Incluir data') {
    throw 'A geometria ou as opacidades gravadas divergem das propriedades aplicadas.'
}
$styleFile=Join-Path $Folder 'parecer-visual.pdf'
$qdf=Join-Path $Folder 'parecer-visual.qdf'
& $qpdf --qdf --object-streams=disable --decode-level=all $styleFile $qdf
if ($LASTEXITCODE -ne 0) {throw 'Falha ao expandir o PDF de comentários.'}
$raw=[Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($qdf))
foreach($pattern in @('/Name /Paperclip','/Subtype /FileAttachment','Comprovante QA 732','/Name /PCSignHere','(SIGN HERE) Tj','/Name /PCDynReviewed','(REVIEWED) Tj','(By Lia at ','/CA 0.8','/ca 0.45','/ca 0.2','/IT /PolygonCloud','/IT /FreeTextCallout')) {
    if (!$raw.Contains($pattern)) {throw "Elemento ausente ao conferir o arquivo de revisão: $pattern"}
}
'Caixa oval com opacidades de texto, borda e fundo, chamada, nuvem, realce de área, proposta de inserção, anexo e aparência dos dois carimbos conferidos'

$popupHistory = Run-Steps @(
    @{tool='doc_open';args=@{path='parecer-visual.pdf'}}
    @{tool='comment_popup';args=@{doc=1;id=$cloud.id;open=$true;rect=@(220,270,385,355)}}
    @{tool='comment_set_status';args=@{doc=1;id=$cloud.id;author='Ana';status='Accepted'}}
    @{tool='comment_set_status';args=@{doc=1;id=$cloud.id;author='Lia';status='Completed'}}
    @{tool='doc_save';args=@{doc=1;path='parecer-historico.pdf'}}
    @{tool='doc_open';args=@{path='parecer-historico.pdf'}}
    @{tool='comment_list';args=@{doc=2}}
)
$reviewed=$popupHistory[-1].result[0].comments | Where-Object id -eq $cloud.id
if (!$reviewed.popup.open -or !(Test-ReviewCoordinates $reviewed.popup.rect @(220,270,385,355)) -or $reviewed.status -cne 'Completed' -or
    ($reviewed.statuses.author -join ',') -cne 'Ana,Lia' -or ($reviewed.statuses.status -join ',') -cne 'Accepted,Completed') {
    throw 'A posição da janela de comentário ou o histórico de revisão não sobreviveu à reabertura.'
}
'Posição da janela do comentário e sequência dos dois revisores preservadas após salvar e reabrir'

Add-Type -AssemblyName System.Drawing
$seal=[Drawing.Bitmap]::new(40,40)
try {
    $canvas=[Drawing.Graphics]::FromImage($seal)
    try { $canvas.Clear([Drawing.Color]::Magenta) } finally { $canvas.Dispose() }
    $seal.Save((Join-Path $Folder 'selo-local.png'),[Drawing.Imaging.ImageFormat]::Png)
} finally { $seal.Dispose() }
$customStamps=Run-Steps @(
    @{tool='doc_open';args=@{path='texto.pdf'}}
    @{tool='stamp_custom';args=@{doc=1;page=1;path='selo-local.png';rect=@(100,150,140,190);name='Selo violeta';author='Lia'}}
    @{tool='stamp_custom';args=@{doc=1;page=1;path='texto.pdf';file_page=1;rect=@(250,280,400,490);name='Folha vetorial';author='Lia';line='Conferido por {name}'}}
    @{tool='doc_save';args=@{doc=1;path='selos-personalizados.pdf'}}
    @{tool='doc_open';args=@{path='selos-personalizados.pdf'}}
    @{tool='comment_list';args=@{doc=2}}
    @{tool='doc_flatten';args=@{doc=2;comments=$true;fields=$false}}
    @{tool='doc_save';args=@{doc=2;path='selos-incorporados.pdf'}}
    @{tool='doc_open';args=@{path='selos-incorporados.pdf'}}
    @{tool='comment_list';args=@{doc=3}}
)
if (@($customStamps[5].result[0].comments | Where-Object type -ceq Stamp).Count -ne 2 -or $customStamps[-1].result[0].comments.Count -ne 0) { throw 'Os dois carimbos não acompanharam a incorporação à página.' }
foreach($base in 'texto','selos-personalizados','selos-incorporados'){
    $bitmapPath=Join-Path $Folder ($base+'.png')
    & $Cli render (Join-Path $Folder ($base+'.pdf')) --page 1 --dpi 72 --out $bitmapPath
    if ($LASTEXITCODE -ne 0){throw "Falha ao desenhar $base."}
    $raster=[Drawing.Bitmap]::FromFile($bitmapPath)
    try {
        $pixel=$raster.GetPixel(120,170)
        if ($base -eq 'texto') {
            if ($pixel.G -lt 160 -or $pixel.R -gt 225){throw 'A área de controle do PDF de origem difere da amostra.'}
        } elseif ($pixel.R -lt 240 -or $pixel.G -gt 10 -or $pixel.B -lt 240) {throw "A imagem do carimbo desapareceu em $base."}
    } finally { $raster.Dispose() }
}
$before=[Drawing.Bitmap]::FromFile((Join-Path $Folder 'texto.png'))
$stamped=[Drawing.Bitmap]::FromFile((Join-Path $Folder 'selos-personalizados.png'))
$flattened=[Drawing.Bitmap]::FromFile((Join-Path $Folder 'selos-incorporados.png'))
try {
    $painted=0; $matching=0
    for ($y=280; $y -lt 490; $y+=2) {
        for ($x=250; $x -lt 400; $x+=2) {
            $appearance=$stamped.GetPixel($x,$y).ToArgb()
            if ($before.GetPixel($x,$y).ToArgb() -ne $appearance) {
                $painted++
                if ($flattened.GetPixel($x,$y).ToArgb() -eq $appearance) { $matching++ }
            }
        }
    }
    if ($painted -lt 150 -or $matching -lt $painted*0.98) {throw "O carimbo vetorial mudou ao incorporar ($matching de $painted amostras)."}
} finally { $before.Dispose(); $stamped.Dispose(); $flattened.Dispose() }
$flatQdf=Join-Path $Folder 'selos-incorporados.qdf'
& $qpdf --qdf --object-streams=disable --decode-level=all (Join-Path $Folder 'selos-incorporados.pdf') $flatQdf
if ($LASTEXITCODE -ne 0){throw 'Falha ao expandir a página após a incorporação.'}
$flatBytes=[Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($flatQdf))
if ($flatBytes -match '/Subtype /Stamp' -or !$flatBytes.Contains('Conferido por Lia') -or !$flatBytes.Contains('/Subtype /Form')) {throw 'O texto ou o formulário vetorial do carimbo não acompanhou a página.'}
'Carimbos feitos de imagem e página PDF mantiveram o desenho e a identificação ao incorporar as aparências na folha'
