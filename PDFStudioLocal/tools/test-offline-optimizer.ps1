$optimizerSeed = Run-Steps @(
    @{tool='doc_open';args=@{path='folha-acessivel.pdf'}}
    @{tool='bookmark_add';args=@{doc=1;page=1;title='Resumo interno'}}
    @{tool='comment_add';args=@{doc=1;page=1;type='note';at=@(38,38);author='QA';contents='Conferir total'}}
    @{tool='doc_set_info';args=@{doc=1;key='Title';value='Relatorio interno'}}
    @{tool='attachment_add';args=@{doc=1;name='registro.txt';path='registro.txt'}}
    @{tool='js_set_document_script';args=@{doc=1;name='Calculo';script='function total(a,b) { return a+b; }'}}
    @{tool='form_add_field';args=@{doc=1;page=1;name='Cliente';type='text';rect=@(40,420,190,445)}}
    @{tool='form_set_actions';args=@{doc=1;field='Cliente';actions=@(@{trigger='on_focus';reset=@('Cliente')})}}
    @{tool='page_add_image';args=@{doc=1;page=1;path='duas-cores.png';rect=@(100,220,260,300)}}
    @{tool='doc_save';args=@{doc=1;path='otimizacao-base.pdf'}}
)
function Read-OptimizerObjects([string]$name) {
    $data = & $qpdf --json --json-key=qpdf --json-key=pages (Join-Path $Folder $name) | Out-String | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0) {throw "O leitor independente não abriu $name."}
    $data
}
$base = Read-OptimizerObjects 'otimizacao-base.pdf'
$objects = $base.qpdf[1]
$rootId = 'obj:' + $objects.trailer.value.'/Root'
$pageId = 'obj:' + $base.pages[0].object
$photoEntry = $objects.PSObject.Properties | Where-Object {$_.Value.stream.dict.'/Subtype' -eq '/Image'} | Select-Object -First 1
$nextId = 1 + $base.qpdf[0].maxobjectid
$preview = "$nextId 0 R"
$objects.$rootId.value | Add-Member -NotePropertyName '/PieceInfo' -NotePropertyValue @{
    '/SearchIndex'=@{'/Private'='u:indice antigo';'/LastModified'='u:D:20260101000000Z'}
    '/Estudio'=@{'/Private'='u:controle local';'/LastModified'='u:D:20260101000000Z'}
} -Force
$objects.$rootId.value | Add-Member -NotePropertyName '/ViewerPreferences' -NotePropertyValue @{'/Duplex'='/DuplexFlipLongEdge';'/NumCopies'=3;'/DisplayDocTitle'=$true} -Force
$objects.$pageId.value | Add-Member -NotePropertyName '/Thumb' -NotePropertyValue $preview
$photoEntry.Value.stream.dict | Add-Member -NotePropertyName '/Alternates' -NotePropertyValue @(@{'/Image'=$preview;'/DefaultForPrinting'=$false})
$changes = @{}
$changes[$rootId]=$objects.$rootId
$changes[$pageId]=$objects.$pageId
$changes[$photoEntry.Name]=$photoEntry.Value
$changes["obj:$preview"]=@{stream=@{dict=@{'/Type'='/XObject';'/Subtype'='/Image';'/Width'=1;'/Height'=1;'/BitsPerComponent'=8;'/ColorSpace'='/DeviceRGB'};data='AP8A'}}
$update = Join-Path $Folder 'dados-otimizacao.json'
[IO.File]::WriteAllText($update,(ConvertTo-Json @{qpdf=@(@{jsonversion=2},$changes)} -Depth 24))
$source = Join-Path $Folder 'otimizacao-origem.pdf'
& $qpdf (Join-Path $Folder 'otimizacao-base.pdf') "--update-from-json=$update" $source
if ($LASTEXITCODE -ne 0) {throw 'Os objetos de exemplo de impressão e imagem não foram gravados.'}
$originalHash = (Get-FileHash -LiteralPath $source).Hash
$retain = @{downsample=$false;compression='retain'}
$optimize = Run-Steps @(
    @{tool='doc_open';args=@{path='otimizacao-origem.pdf'}}
    @{tool='doc_optimize';args=@{doc=1;path='otimizacao-tecnica.pdf';color=$retain;discard_search_index=$true;discard_print_settings=$true;discard_form_actions=$true;discard_thumbnails=$true;discard_alternate_images=$true}}
    @{tool='doc_optimize';args=@{doc=1;path='otimizacao-publica.pdf';color=$retain;discard_tags=$true;discard=@('metadata','attachments','comments','bookmarks','private-data','links-actions-scripts')}}
)

$technical = $optimize[1].result[0]
if ($technical.alternate_images -ne 1 -or $technical.thumbnails -ne 1 -or $technical.search_indexes -ne 1 -or
    $technical.print_settings -ne 2 -or $technical.form_actions -ne 1 -or !$optimize[2].result[0].tags_removed) {throw 'Os contadores de otimização divergem dos objetos preparados.'}
foreach ($name in 'origem','tecnica','publica') {
    $data = Read-OptimizerObjects "otimizacao-$name.pdf"
    $entries = $data.qpdf[1]
    $root = $entries.('obj:' + $entries.trailer.value.'/Root').value
    $page = $entries.('obj:' + $data.pages[0].object).value
    $dictionaries = $entries.PSObject.Properties.Value.value
    $picture = @($entries.PSObject.Properties.Value.stream.dict | Where-Object {$_.'/Width' -eq 640 -and $_.'/Height' -eq 320})
    $field = @($dictionaries | Where-Object {$_.'/T' -ceq 'u:Cliente'})
    $withPrivate = $name -ne 'publica'
    $withIndex = $name -eq 'origem'
    if ($field.Count -ne 1 -or $picture.Count -ne 1 -or [bool]$root.'/StructTreeRoot' -ne $withPrivate -or
        [bool]$root.'/Outlines' -ne $withPrivate -or [bool]$root.'/Names'.'/EmbeddedFiles' -ne $withPrivate -or
        [bool]$root.'/Names'.'/JavaScript' -ne $withPrivate -or [bool]$root.'/PieceInfo'.'/Estudio' -ne $withPrivate -or
        [bool]$root.'/PieceInfo'.'/SearchIndex' -ne $withIndex -or [bool]$page.'/Thumb' -ne $withIndex -or
        [bool]$field[0].'/AA'.'/Fo' -ne $withIndex -or [bool]$picture[0].'/Alternates' -ne $withIndex -or
        [bool]($dictionaries | Where-Object { $_.'/Contents' -ceq 'u:Conferir total' }) -ne $withPrivate -or
        [bool]($dictionaries | Where-Object { $_.'/Title' -ceq 'u:Relatorio interno' }) -ne $withPrivate -or
        !$root.'/ViewerPreferences'.'/DisplayDocTitle' -or
        [bool]$root.'/ViewerPreferences'.'/Duplex' -ne ($name -ne 'tecnica')) {
        throw "Os dicionários PDF da cópia $name perderam conteúdo conservado ou retiveram um objeto descartado."
    }
    $text = & $Cli text (Join-Path $Folder "otimizacao-$name.pdf") --page 1 | Out-String
    if ($LASTEXITCODE -ne 0 -or !$text.Contains('Pagina 1 de 1')) {throw "O texto da página sumiu durante a otimização $name."}
}
$hashes = @()
foreach ($name in 'origem','tecnica') {
    $png = Join-Path $Folder "otimizacao-$name.png"
    & $Cli render (Join-Path $Folder "otimizacao-$name.pdf") --page 1 --dpi 72 --out $png | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'A página otimizada não pôde ser renderizada.' }
    $hashes += (Get-FileHash -LiteralPath $png).Hash
}
if ($hashes[0] -ne $hashes[1] -or (Get-FileHash -LiteralPath $source).Hash -ne $originalHash) {throw 'A otimização técnica mudou a página visível ou substituiu a origem.'}
'O otimizador retirou miniatura, imagem alternativa, índice, preferências de impressão e ação de formulário sem mudar os pixels. A cópia pública removeu também tags, marcador, nota, metadados, anexo, script e dados privados.'
