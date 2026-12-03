Add-Type -AssemblyName System.Drawing
$pic = [Drawing.Bitmap]::new(640,320)
$g = [Drawing.Graphics]::FromImage($pic)
try {
    $g.Clear([Drawing.Color]::Blue)
    $g.FillRectangle([Drawing.Brushes]::Red,0,0,320,320)
    $pic.Save("$Folder/duas-cores.png",[Drawing.Imaging.ImageFormat]::Png)
} finally {
    $g.Dispose()
    $pic.Dispose()
}
$placed = Run-Steps @(
    @{tool='doc_open';args=@{path='texto.pdf'}}
    @{tool='page_add_image';args=@{doc=1;page=1;path='duas-cores.png';rect=@(100,220,260,300)}}
    @{tool='doc_save';args=@{doc=1;path='foto.pdf'}}
    @{tool='doc_open';args=@{path='foto.pdf'}}
    @{tool='page_images';args=@{doc=2;page=1}}
    @{tool='doc_audit_space';args=@{doc=2}}
    @{tool='doc_optimize';args=@{doc=2;path='reduzido.pdf';compatibility='1.7';color=@{downsample=$true;ppi=72;above_ppi=90;compression='jpeg';quality=80};object_streams=$true}}
    @{tool='doc_open';args=@{path='reduzido.pdf'}}
    @{tool='page_images';args=@{doc=3;page=1}}
)
$turned = Run-Steps @(
    @{tool='doc_open';args=@{path='foto.pdf'}}
    @{tool='image_edit';args=@{doc=1;page=1;image=1;action='flip_horizontal'}}
    @{tool='image_edit';args=@{doc=1;page=1;image=1;action='rotate_by';degrees=30}}
    @{tool='doc_save';args=@{doc=1;path='girada.pdf'}}
    @{tool='doc_open';args=@{path='girada.pdf'}}
    @{tool='page_images';args=@{doc=2;page=1}}
)
$cropSteps = Run-Steps @(
    @{tool='doc_open';args=@{path='foto.pdf'}}
    @{tool='image_edit';args=@{doc=1;page=1;image=1;action='crop';rect=@(120,230,180,280)}}
    @{tool='doc_save';args=@{doc=1;path='recortada.pdf'}}
    @{tool='doc_open';args=@{path='recortada.pdf'}}
    @{tool='page_images';args=@{doc=2;page=1}}
    @{tool='image_save';args=@{doc=2;page=1;image=1;path='extraida.png'}}
)
function Test-PhotoPixel($bitmap, [int]$x, [int]$y, [Drawing.Color]$expected) {
    $actual = $bitmap.GetPixel($x,$y)
    if ([Math]::Abs($actual.R-$expected.R) -gt 12 -or [Math]::Abs($actual.G-$expected.G) -gt 12 -or
        [Math]::Abs($actual.B-$expected.B) -gt 12) { throw "Cor incorreta no ponto ($x,$y) da imagem." }
}
$backgroundPath = Join-Path $Folder 'fundo.png'
& $Cli render (Join-Path $Folder 'texto.pdf') --page 1 --dpi 72 --out $backgroundPath | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Falha ao renderizar a página original.' }
$background = [Drawing.Bitmap]::new($backgroundPath)
try {
    foreach ($pdf in 'foto','girada','recortada','reduzido') {
        $preview = Join-Path $Folder "$pdf.png"
        & $Cli render (Join-Path $Folder "$pdf.pdf") --page 1 --dpi 72 --out $preview | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Falha ao renderizar $pdf.pdf." }
        $bitmap = [Drawing.Bitmap]::new($preview)
        try {
            switch ($pdf) {
                'girada' {
                    Test-PhotoPixel $bitmap 145 240 ([Drawing.Color]::Blue)
                    Test-PhotoPixel $bitmap 215 280 ([Drawing.Color]::Red)
                    Test-PhotoPixel $bitmap 150 200 ([Drawing.Color]::Blue)
                    Test-PhotoPixel $bitmap 120 290 ($background.GetPixel(120,290))
                }
                'recortada' {
                    Test-PhotoPixel $bitmap 145 250 ([Drawing.Color]::Red)
                    Test-PhotoPixel $bitmap 115 250 ($background.GetPixel(115,250))
                    Test-PhotoPixel $bitmap 205 250 ($background.GetPixel(205,250))
                }
                default {
                    Test-PhotoPixel $bitmap 140 250 ([Drawing.Color]::Red)
                    Test-PhotoPixel $bitmap 220 250 ([Drawing.Color]::Blue)
                }
            }
        } finally { $bitmap.Dispose() }
    }
} finally { $background.Dispose() }
$visibleImage = $cropSteps[4].result[0].images[0]
$rotatedImage = $turned[5].result[0].images[0]
if (!$visibleImage.has_editor_crop -or $visibleImage.visible_rect.Count -ne 4 -or
    $visibleImage.visible_rect[0] -ne 120 -or $visibleImage.visible_rect[1] -ne 230 -or
    $visibleImage.visible_rect[2] -ne 180 -or $visibleImage.visible_rect[3] -ne 280 -or
    [Math]::Abs($rotatedImage.rect[0] - 90.718) -gt 0.05 -or [Math]::Abs($rotatedImage.rect[3] - 334.641) -gt 0.05) {
    throw 'A caixa da imagem mudou depois de salvar o recorte ou a rotação.'
}
$extractedPhoto = [Drawing.Bitmap]::new((Join-Path $Folder 'extraida.png'))
try {
    if ($extractedPhoto.Width -ne 640 -or $extractedPhoto.Height -ne 320) { throw 'A extração perdeu a resolução original.' }
    Test-PhotoPixel $extractedPhoto 60 150 ([Drawing.Color]::Red)
    Test-PhotoPixel $extractedPhoto 500 150 ([Drawing.Color]::Blue)
} finally { $extractedPhoto.Dispose() }
'Imagem inserida, espelhada, girada em 30 graus e recortada com cores verificadas nas páginas reabertas e no PNG extraído'
$space = $placed[5].result[0].categories
$optimized = $placed[6].result[0]
$photoPath = Join-Path $Folder 'foto.pdf'
$optimizedPath = Join-Path $Folder 'reduzido.pdf'
$bytes = [Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes($optimizedPath))
if (($space | Measure-Object -Sum -Property bytes).Sum -ne (Get-Item -LiteralPath $photoPath).Length -or
    ($placed[8].result[0].images[0].pixels -join ',') -ne '160,80' -or $optimized.images_resampled -ne 1 -or
    $optimized.bytes_after -ne (Get-Item -LiteralPath $optimizedPath).Length -or $optimized.bytes_after -ge $optimized.bytes_before -or
    !$bytes.StartsWith('%PDF-1.7') -or !$bytes.Contains('/ObjStm') -or !$bytes.Contains('/DCTDecode') -or
    (& $Cli text $optimizedPath | Out-String) -notmatch 'Pagina 1 de 1') { throw 'A otimização não conservou os elementos ou o tamanho escolhido.' }
'Auditoria somou os bytes do arquivo e a otimização reduziu a imagem para 72 ppi com o texto e a posição preservados no PDF 1.7'

$references = @(@{kind='text';index=1},@{kind='added';index=1})
$transfer = Run-Steps @(
    @{tool='doc_open';args=@{path='foto.pdf'}}
    @{tool='object_copy';args=@{doc=1;page=1;objects=$references;cut=$true}}
    @{tool='object_list';args=@{doc=1;page=1}}
    @{tool='edit_undo';args=@{doc=1}}
    @{tool='object_list';args=@{doc=1;page=1}}
    @{tool='text_paragraphs';args=@{doc=1;page=1}}
    @{tool='object_copy';args=@{doc=1;page=1;objects=$references}}
    @{tool='doc_create';args=@{from='blank';width=595.276;height=841.89}}
    @{tool='object_paste';args=@{doc=2;page=1}}
    @{tool='edit_undo';args=@{doc=2}}
    @{tool='object_list';args=@{doc=2;page=1}}
    @{tool='edit_redo';args=@{doc=2}}
    @{tool='object_move';args=@{doc=2;page=1;all=$true;offset=@(17,-23)}}
    @{tool='doc_save';args=@{doc=2;path='objetos-colados.pdf'}}
    @{tool='doc_open';args=@{path='objetos-colados.pdf'}}
    @{tool='text_paragraphs';args=@{doc=3;page=1}}
    @{tool='page_images';args=@{doc=3;page=1}}
)

$originalParagraph = $transfer[5].result[0].paragraphs[0]
$pastedParagraph = $transfer[15].result[0].paragraphs[0]
$pastedImage = $transfer[16].result[0].images[0]
if ($transfer[1].result[0].copied -ne 2 -or $transfer[2].result[0].count -ne 1 -or
    $transfer[4].result[0].count -ne 3 -or $transfer[8].result[0].pasted -ne 2 -or
    $transfer[10].result[0].count -ne 0 -or $transfer[15].result[0].count -ne 1 -or
    $pastedParagraph.editor_text -cne $originalParagraph.editor_text -or $pastedParagraph.font -cne $originalParagraph.font -or
    $pastedParagraph.size -ne $originalParagraph.size -or ($pastedImage.pixels -join ',') -ne '640,320') {
    throw 'O recorte, a colagem ou o histórico perdeu texto, fonte ou resolução da imagem.'
}
for ($edge = 0; $edge -lt 4; $edge++) {
    $delta = @(17,-23)[$edge % 2]
    if ([Math]::Abs($pastedParagraph.rect[$edge] - $originalParagraph.rect[$edge] - $delta) -gt 0.02 -or
        [Math]::Abs($pastedImage.rect[$edge] - @(100,220,260,300)[$edge] - $delta) -gt 0.02) {
        throw 'Os objetos colados perderam a posição relativa ao mover o grupo.'
    }
}
$preview = Join-Path $Folder 'objetos-colados.png'
& $Cli render (Join-Path $Folder 'objetos-colados.pdf') --page 1 --dpi 72 --out $preview | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Falha ao renderizar os objetos colados.' }
$bitmap = [Drawing.Bitmap]::new($preview)
try {
    Test-PhotoPixel $bitmap 145 235 ([Drawing.Color]::Red)
    Test-PhotoPixel $bitmap 238 235 ([Drawing.Color]::Blue)
    Test-PhotoPixel $bitmap 145 292 ([Drawing.Color]::White)
} finally { $bitmap.Dispose() }
'Recortar, copiar, colar entre documentos, desfazer e mover em grupo preservaram o texto, a fonte e os pixels da imagem'
