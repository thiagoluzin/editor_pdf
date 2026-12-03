$reviewShapes = [ordered]@{
    underline = @{find='Pagina 1 de 1'}
    strikeout = @{find='Pagina 1 de 1'}
    squiggly = @{find='Pagina 1 de 1'}
    replace = @{find='Pagina 1 de 1'}
    line = @{from=@(80,200);to=@(180,220);endings=@('Diamond','Butt');width=3}
    arrow = @{from=@(80,235);to=@(180,255);endings=@('Circle','ClosedArrow');width=3}
    rectangle = @{rect=@(80,280,160,315);fill='#55AABB'}
    oval = @{rect=@(190,280,270,315);fill='#55AABB'}
    polygon = @{points=@(@(80,340),@(170,350),@(140,389))}
    polyline = @{points=@(@(180,340),@(260,350),@(230,389))}
    ink = @{strokes=,@(@(80,450),@(90,460),@(105,448),@(120,470));width=3}
}
$createReview = @(@{tool='doc_open';args=@{path='texto.pdf'}})
foreach ($shape in $reviewShapes.Keys) {
    $createReview += @{tool='comment_add';args=(@{doc=1;page=1;type=$shape;author='Maria';contents="Revisão $shape"} + $reviewShapes[$shape])}
}
$createReview += @{tool='doc_save';args=@{doc=1;path='anotacoes-graficas.pdf'}}
$null = Run-Steps $createReview
$readReview = Run-Steps @(
    @{tool='doc_open';args=@{path='anotacoes-graficas.pdf'}}
    @{tool='comment_list';args=@{doc=1}}
)
$annotations = @($readReview[1].result[0].comments)
foreach ($shape in $reviewShapes.Keys) {
    $match = @($annotations | Where-Object { $_.contents -ceq "Revisão $shape" })
    if ($match.Count -ne 1 -or $match[0].author -cne 'Maria' -or $match[0].page -ne 1 -or $match[0].rect.Count -ne 4) {
        throw "A anotação $shape perdeu a identidade, o conteúdo ou a área da página."
    }
}
$reviewPdf = Join-Path $Folder 'anotacoes-graficas.pdf'
$reviewObjects = & $qpdf --json $reviewPdf | Out-String | ConvertFrom-Json
if ($LASTEXITCODE -ne 0) { throw 'Falha ao ler os objetos das anotações.' }
$dictionaries = @($reviewObjects.qpdf[1].PSObject.Properties.Value | ForEach-Object { $_.value } | Where-Object { $_.'/Type' -ceq '/Annot' })
foreach ($subtype in '/Underline','/StrikeOut','/Squiggly','/Line','/Square','/Circle','/Polygon','/PolyLine','/Ink') {
    $dict = @($dictionaries | Where-Object { $_.'/Subtype' -ceq $subtype })
    if ($dict.Count -lt 1 -or !$dict[0].'/AP'.'/N') { throw "A aparência da anotação $subtype não foi gravada." }
}
foreach ($mark in $dictionaries | Where-Object { $_.'/Subtype' -in '/Underline','/StrikeOut','/Squiggly' }) {
    if ($mark.'/QuadPoints'.Count -lt 8) { throw 'Marcação sem quadrilátero de texto.' }
}
$lineEnds = @($dictionaries | Where-Object { $_.'/Subtype' -ceq '/Line' } | ForEach-Object { $_.'/LE' -join ' ' })
$ink = $dictionaries | Where-Object { $_.'/Subtype' -ceq '/Ink' } | Select-Object -First 1
if ($lineEnds -notcontains '/Diamond /Butt' -or $lineEnds -notcontains '/Circle /ClosedArrow' -or $ink.'/InkList'[0].Count -ne 8) {
    throw 'A gravação perdeu o desenho à mão livre ou as extremidades das linhas.'
}
'Marcas de texto, desenhos e formas recolhidos da lista de comentários e conferidos como objetos PDF com aparências próprias'

$reviewId = ($annotations | Where-Object contents -eq 'Revisão polyline').id
$collaboration = Run-Steps @(
    @{tool='doc_open';args=@{path='anotacoes-graficas.pdf'}}
    @{tool='comment_edit';args=@{doc=1;id=$reviewId;points=@(@(115,310),@(170,370),@(255,330));contents='Linha conferida'}}
    @{tool='comment_reply';args=@{doc=1;id=$reviewId;text='Conferi a escala';author='Ana'}}
    @{tool='comment_mark';args=@{doc=1;id=$reviewId;marked=$true;author='Ana'}}
    @{tool='comment_lock';args=@{doc=1;id=$reviewId;locked=$true}}
    @{tool='comment_add';args=@{doc=1;page=1;type='note';at=@(80,120);author='Abel';contents='Nota de abertura'}}
    @{tool='doc_save';args=@{doc=1;path='parecer-revisado.pdf'}}
    @{tool='doc_open';args=@{path='parecer-revisado.pdf'}}
    @{tool='comment_list';args=@{doc=2}}
    @{tool='comments_summarize';args=@{doc=2;sort='author';out='resumo-por-autor.pdf';open=$false}}
)
$thread = $collaboration[8].result[0].comments | Where-Object id -eq $reviewId
if (!$thread.locked -or !$thread.marked -or $thread.marked_by -notcontains 'Ana' -or $thread.contents -cne 'Linha conferida' -or
    $thread.points.Count -ne 3 -or $thread.points[1][1] -ne 370 -or
    $thread.replies.Count -ne 1 -or $thread.replies[0].contents -cne 'Conferi a escala' -or $thread.replies[0].author -cne 'Ana') {
    throw 'A geometria, a conversa, a marca de conferência ou o bloqueio não foram preservados.'
}
$summary = & $Cli text (Join-Path $Folder 'resumo-por-autor.pdf') | Out-String
if ($LASTEXITCODE -ne 0 -or $summary -notmatch '(?s)Abel.*Nota de abertura.*Maria.*Linha conferida.*Ana.*Conferi a escala') {
    throw 'O resumo de revisão perdeu a ordenação por autor ou a resposta vinculada.'
}
'Conversa, autor, marca de conferência, bloqueio, edição de vértices e resumo ordenado por autor preservados na revisão local'

$exchange = Run-Steps @(
    @{tool='doc_open';args=@{path='parecer-revisado.pdf'}}
    @{tool='doc_export_data';args=@{doc=1;path='parecer.xfdf';what='comments'}}
    @{tool='doc_export_data';args=@{doc=1;path='parecer.fdf';what='comments'}}
    @{tool='comments_copy';args=@{doc=1;comments=,@(1,[int]$thread.index)}}
)
foreach ($format in 'xfdf','fdf','pdf') {
    $dataFile = if ($format -eq 'pdf') { 'parecer-revisado.pdf' } else { "parecer.$format" }
    $imported = Run-Steps @(
        @{tool='doc_open';args=@{path='texto.pdf'}}
        @{tool='doc_import_data';args=@{doc=1;path=$dataFile}}
        @{tool='doc_save';args=@{doc=1;path="importado-$format.pdf"}}
        @{tool='doc_open';args=@{path="importado-$format.pdf"}}
        @{tool='comment_list';args=@{doc=2}}
    )
    $all = @($imported[-1].result[0].comments)
    $parent = @($all | Where-Object contents -ceq 'Linha conferida')
    if ($all.Count -ne 12 -or $parent.Count -ne 1 -or $parent[0].author -cne 'Maria' -or
        !$parent[0].marked -or $parent[0].replies[0].contents -cne 'Conferi a escala') {
        throw "A importação de $format perdeu comentários, autoria ou respostas."
    }
}
$selection = $exchange[-1].result[0].xfdf
$copies = Run-Steps @(
    @{tool='doc_open';args=@{path='texto.pdf'}}
    @{tool='page_insert_blank';args=@{doc=1;at=2;width=360;height=300}}
    @{tool='comments_paste';args=@{doc=1;page=2;xfdf=$selection;at=@(100,120)}}
    @{tool='comments_paste';args=@{doc=1;page=2;xfdf=$selection;at=@(200,210)}}
    @{tool='doc_save';args=@{doc=1;path='copias-parecer.pdf'}}
    @{tool='doc_open';args=@{path='copias-parecer.pdf'}}
    @{tool='comment_list';args=@{doc=2}}
)
$placed = @($copies[-1].result[0].comments)
if ($placed.Count -ne 2 -or $placed[0].id -ceq $placed[1].id -or $placed[0].replies[0].id -ceq $placed[1].replies[0].id) {
    throw 'As cópias não ficaram independentes.'
}
for ($i=0;$i -lt 2;$i++) {
    $c=$placed[$i]
    if ($c.page -ne 2 -or $c.contents -cne 'Linha conferida' -or $c.replies.Count -ne 1 -or $c.replies[0].author -cne 'Ana' -or
        [math]::Abs(($c.rect[0]+$c.rect[2])/2-(100+100*$i)) -gt 0.01 -or
        [math]::Abs(($c.rect[1]+$c.rect[3])/2-(120+90*$i)) -gt 0.01) { throw 'A cópia perdeu a posição ou a resposta.' }
}
'Comentários importados de FDF, XFDF e PDF, com duas cópias independentes de uma conversa em posições escolhidas'

$triangle = @(@(40,100),@(100,100),@(100,180))
$drawings = Run-Steps @(
    @{tool='doc_open';args=@{path='texto.pdf'}}
    @{tool='measure_scale';args=@{doc=1;page=1;units_per_point=0.5;unit='cm';precision=2}}
    @{tool='measure_perimeter';args=@{doc=1;page=1;points=$triangle;label='Contorno';author='Ana'}}
    @{tool='measure_area';args=@{doc=1;page=1;points=$triangle;label='Triangulo';author='Ana'}}
    @{tool='measure_info';args=@{doc=1;page=1;type='area';points=$triangle}}
    @{tool='doc_save';args=@{doc=1;path='medidas-triangulo.pdf'}}
    @{tool='doc_open';args=@{path='medidas-triangulo.pdf'}}
    @{tool='measure_list';args=@{doc=2}}
    @{tool='measure_export';args=@{doc=2;out='medidas-triangulo.csv'}}
)
$measurements = @($drawings[7].result[0].measurements)
$table = @(Import-Csv -LiteralPath (Join-Path $Folder 'medidas-triangulo.csv') -Encoding UTF8)
if ($drawings[4].result[0].reading.value -ne 600 -or $drawings[4].result[0].reading.length -ne 120 -or
    $measurements.Count -ne 2 -or $measurements[0].reading.value -ne 70 -or $measurements[1].reading.unit -cne 'cm^2' -or
    $table.Count -ne 2 -or $table[0].Value -ne '70' -or $table[1].Value -ne '600' -or $table[1].Unit -cne 'cm^2' -or
    $table[1].Author -cne 'Ana' -or $table[0].Label -cne 'Contorno' -or $table[1].Label -cne 'Triangulo') {
    throw 'O PDF, o painel de medidas e a planilha exportada divergem das dimensões do triângulo.'
}
'Percurso aberto de 70 cm, área triangular de 600 cm² e contorno fechado de 120 cm conferidos no painel e no CSV'
