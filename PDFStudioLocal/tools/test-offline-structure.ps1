# Duas árvores semânticas para a mesma página impressa.
function New-StructureSample([bool]$correct, [string]$name) {
    $objects = @{}
    $state = @{next=8;line=0;parents=[Collections.ArrayList]::new();paint=[Collections.ArrayList]::new()}
    function Add-Element([string]$role, [string]$parent, [string]$label) {
        $number = $state.next
        $state.next++
        $id = "$number 0 R"
        $node = @{'/Type'='/StructElem';'/S'="/$role";'/P'=$parent;'/Pg'='3 0 R'}
        if ($label) {
            $mcid = $state.parents.Add($id)
            $node['/K'] = $mcid
            # A marca de pintura é a mesma nas duas variantes. Só muda a classificação na árvore.
            [void]$state.paint.Add("/Span <</MCID $mcid>> BDC BT /F1 10 Tf 24 $(744 - 18*$state.line) Td ($label) Tj ET EMC")
            $state.line++
        } else { $node['/K'] = [Collections.ArrayList]::new() }
        $objects["obj:$id"] = @{value=$node}
        if ($parent -ne '5 0 R') { [void]$objects["obj:$parent"].value['/K'].Add($id) }
        return $id
    }
    $doc = Add-Element 'Document' '5 0 R' ''
    [void](Add-Element 'H1' $doc 'Relatorio de vendas')
    $heading = if ($correct) { 'H2' } else { 'H4' }
    [void](Add-Element $heading $doc 'Resumo por mes')
    $table = Add-Element 'Table' $doc ''
    if ($correct) { $objects["obj:$table"].value['/A'] = @{'/O'='/Table';'/Summary'='u:Mes e unidades vendidas'} }
    $row = Add-Element 'TR' $table ''
    $headingCell = if ($correct) { 'TH' } else { 'TD' }
    foreach ($label in 'Mes','Unidades') {
        $cell = Add-Element $headingCell $row $label
        if ($correct) { $objects["obj:$cell"].value['/A'] = @{'/O'='/Table';'/Scope'='/Column'} }
    }
    $body = Add-Element 'TR' $table ''
    [void](Add-Element 'TD' $body 'Janeiro')
    if ($correct) { [void](Add-Element 'TD' $body '24') } else { [void](Add-Element 'P' $body '24') }
    $extraParent = if ($correct) { $doc } else { $table }
    [void](Add-Element 'P' $extraParent 'Valores em unidades')
    $list = Add-Element 'L' $doc ''
    $item = Add-Element 'LI' $list ''
    [void](Add-Element 'Lbl' $item '1.')
    $listBody = if ($correct) { 'LBody' } else { 'P' }
    [void](Add-Element $listBody $item 'Conferir valores')
    $afterList = if ($correct) { $doc } else { $list }
    [void](Add-Element 'P' $afterList 'Fim')
    foreach ($orphan in 'TR','TD','LI','Lbl','LBody') {
        $role = if ($correct) { 'P' } else { $orphan }
        [void](Add-Element $role $doc "Nota sobre $orphan")
    }
    $figure = Add-Element 'Figure' $doc 'Grafico'
    $paintIndex = $state.paint.Count - 1
    $state.paint[$paintIndex] = "/Figure <</MCID $paintIndex>> BDC q 0.2 0.3 0.8 rg 32 90 70 18 re f Q EMC"
    if ($correct) { $objects["obj:$figure"].value['/Alt'] = 'u:Barra azul com 24 vendas' }
    $section = Add-Element 'Sect' $doc ''
    $child = Add-Element 'Span' $section 'Observacao final'
    $objects["obj:$child"].value['/Alt'] = 'u:Observacao sobre as vendas'
    if (!$correct) { $objects["obj:$section"].value['/Alt'] = 'u:Texto repetido' }
    $unused = Add-Element 'Span' $doc ''
    if (!$correct) { $objects["obj:$unused"].value['/Alt'] = 'u:Sem nenhum conteudo associado' }
    $formula = Add-Element 'Formula' $doc '2 x 12 = 24'
    if ($correct) { $objects["obj:$formula"].value['/Alt'] = 'u:Duas vezes doze e igual a vinte e quatro' }
    $container = Add-Element 'P' $doc ''
    $linkTag = Add-Element 'Link' $container 'Consultar tabela'
    $annotation = "$($state.next) 0 R"
    $state.next++
    $link = @{'/Type'='/Annot';'/Subtype'='/Link';'/Rect'=@(20,390,150,410);'/Border'=@(0,0,0);'/A'=@{'/S'='/URI';'/URI'='u:https://example.invalid/tabela'}}
    $linkNode = $objects["obj:$linkTag"].value
    $linkNode['/K'] = @($linkNode['/K'],@{'/Type'='/OBJR';'/Pg'='3 0 R';'/Obj'=$annotation})
    if ($correct) { $link['/StructParent']=1 } else { $objects["obj:$container"].value['/Alt']='u:Paragrafo com um link' }
    $objects["obj:$annotation"]=@{value=$link}
    $data = [Text.Encoding]::ASCII.GetBytes(($state.paint -join "`n"))
    $objects['obj:1 0 R'] = @{value=@{'/Type'='/Catalog';'/Pages'='2 0 R';'/StructTreeRoot'='5 0 R';'/Lang'='u:pt-BR';'/ViewerPreferences'=@{'/DisplayDocTitle'=$true};'/MarkInfo'=@{'/Marked'=$true}}}
    $objects['obj:2 0 R'] = @{value=@{'/Type'='/Pages';'/Kids'=@('3 0 R');'/Count'=1}}
    $objects['obj:3 0 R'] = @{value=@{'/Type'='/Page';'/Parent'='2 0 R';'/MediaBox'=@(0,0,595,800);'/StructParents'=0;'/Annots'=@($annotation);'/Tabs'='/S';'/Resources'=@{'/Font'=@{'/F1'='7 0 R'}};'/Contents'='4 0 R'}}
    $objects['obj:4 0 R'] = @{stream=@{dict=@{};data=[Convert]::ToBase64String($data)}}
    $objects['obj:5 0 R'] = @{value=@{'/Type'='/StructTreeRoot';'/K'=$doc;'/ParentTree'='6 0 R';'/ParentTreeNextKey'=2}}
    $objects['obj:6 0 R'] = @{value=@{'/Nums'=@(0,$state.parents)}}
    if ($correct) { $objects['obj:6 0 R'].value['/Nums'] = @(0,$state.parents,1,$linkTag) }
    $mediaTag = Add-Element 'Annot' $doc ''
    $mediaRef = "$($state.next) 0 R"
    $state.next++
    $objects["obj:$mediaTag"].value['/K'] = @{'/Type'='/OBJR';'/Pg'='3 0 R';'/Obj'=$mediaRef}
    $screen = @{'/Type'='/Annot';'/Subtype'='/Screen';'/Rect'=@(30,250,180,320);'/Contents'='u:Apresentacao'}
    if ($correct) {
        $screen['/StructParent'] = 2
        $objects['obj:6 0 R'].value['/Nums'] += @(2,$mediaTag)
        $objects['obj:5 0 R'].value['/ParentTreeNextKey'] = 3
    }
    $objects["obj:$mediaRef"] = @{value=$screen}
    $objects['obj:3 0 R'].value['/Annots'] += $mediaRef
    $objects['obj:7 0 R'] = @{value=@{'/Type'='/Font';'/Subtype'='/Type1';'/BaseFont'='/Helvetica';'/Encoding'='/WinAnsiEncoding'}}
    $info = "$($state.next) 0 R"
    $state.next++
    $objects["obj:$info"] = @{value=@{'/Title'='u:Relatorio de vendas'}}
    $objects['trailer'] = @{value=@{'/Root'='1 0 R';'/Info'=$info;'/Size'=$state.next}}
    $json = @{qpdf=@(@{jsonversion=2;pdfversion='1.7'},$objects)}
    $inputJson = Join-Path $Folder "$name.json"
    [IO.File]::WriteAllText($inputJson, (ConvertTo-Json $json -Depth 20))
    & $qpdf --json-input $inputJson (Join-Path $Folder "$name.pdf")
    if ($LASTEXITCODE -ne 0) {throw "Não foi possível montar a amostra $name."}
}
New-StructureSample $false 'estrutura-inicial'
New-StructureSample $true 'estrutura-corrigida'
$semanticAudit = Run-Steps @(
    @{tool='doc_open';args=@{path='estrutura-inicial.pdf'}}
    @{tool='accessibility_check';args=@{doc=1;all=$true}}
    @{tool='doc_open';args=@{path='estrutura-corrigida.pdf'}}
    @{tool='accessibility_check';args=@{doc=2;all=$true}}
    @{tool='accessibility_review_record';args=@{before=1;after=2;all=$true;path='revisao-estrutura.json'}}
)
$before = $semanticAudit[1].result[0].results
$after = $semanticAudit[3].result[0].results
$semanticRecord = $semanticAudit[4].result[0].record
$semanticRules = @('tagged-annotations','tagged-multimedia','figures-alt-text','nested-alt-text','alt-text-associated','alt-text-hides-annotation',
    'other-elements-alt-text','table-rows','table-cells','table-headers','table-regularity','table-summary','list-items','lbl-lbody','heading-nesting')
foreach ($rule in $semanticRules) {
    if (($before | Where-Object rule -eq $rule).status -ne 'failed' -or ($after | Where-Object rule -eq $rule).status -ne 'passed' -or
        $semanticRecord.changed -notcontains $rule) { throw "A verificação de $rule não diferenciou as duas estruturas." }
}
if (@($after | Where-Object status -eq 'failed').Count) { throw 'A página corrigida ainda apresenta uma falha automática.' }
$renderHash = @()
foreach ($name in 'estrutura-inicial','estrutura-corrigida') {
    $render = Join-Path $Folder "$name.png"
    & $Cli render (Join-Path $Folder "$name.pdf") --page 1 --dpi 72 --out $render | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'A página do relatório não pôde ser renderizada.' }
    $renderHash += (Get-FileHash -LiteralPath $render).Hash
}
if ($renderHash[0] -ne $renderHash[1] -or $semanticRecord.before.sha256 -eq $semanticRecord.after.sha256) {
    throw 'A correção das tags deve modificar a estrutura e preservar os pixels.'
}
'Quinze regras distinguiram as tags de multimídia, tabela, lista, títulos, figura, fórmula e link. A página corrigida conservou a imagem da original.'
