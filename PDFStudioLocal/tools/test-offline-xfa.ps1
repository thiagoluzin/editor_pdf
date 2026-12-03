$template=Join-Path $PSScriptRoot 'dynamic-form.pdf'
if (!(Test-Path -LiteralPath $template)) { $template=Join-Path $PSScriptRoot '../tests/app/PDFStudio.Tests.App/Fixtures/dynamic-form.pdf' }
$packet=(& $qpdf --show-object=5 --filtered-stream-data $template | Out-String).Trim()
$fields='<field name="quantidade" w="100pt" h="20pt"><ui><numericEdit/></ui><value><integer>2</integer></value></field><field name="total" w="100pt" h="20pt"><ui><numericEdit/></ui><value><integer>0</integer></value><calculate><script contentType="application/x-formcalc">quantidade * 7</script></calculate></field>'
$packet=$packet.Replace('<subform name="resumo"',$fields+'<subform name="resumo"')
$utf8=[Text.Encoding]::UTF8
$patch=@{qpdf=@(@{jsonversion=2},@{'obj:5 0 R'=@{stream=@{dict=@{};data=[Convert]::ToBase64String($utf8.GetBytes($packet))}}})}
$patchPath=Join-Path $Folder 'calculo-xfa.json'
[IO.File]::WriteAllText($patchPath,($patch | ConvertTo-Json -Depth 10))
& $qpdf $template "--update-from-json=$patchPath" (Join-Path $Folder 'pedido-xfa.pdf')
if($LASTEXITCODE -ne 0){throw 'Falha ao criar o pedido XFA de teste.'}
$xfaEdits=Run-Steps @(
    @{tool='doc_open';args=@{path='pedido-xfa.pdf'}}
    @{tool='form_fields';args=@{doc=1}}
    @{tool='form_fill';args=@{doc=1;values=@{cliente='Aurora';quantidade='5'}}}
    @{tool='doc_save';args=@{doc=1;path='pedido-xfa-editado.pdf'}}
    @{tool='doc_open';args=@{path='pedido-xfa-editado.pdf'}}
    @{tool='form_fields';args=@{doc=2}}
    @{tool='doc_export_data';args=@{doc=2;path='valores-xfa.xml';what='fields'}}
    @{tool='doc_export_data';args=@{doc=2;path='pacote-xfa.xdp';what='fields'}}
)
$initialTotal=($xfaEdits[1].result[0].fields | Where-Object name -ceq total).value
$updatedTotal=($xfaEdits[5].result[0].fields | Where-Object name -ceq total).value
if ($initialTotal -ne '14' -or $updatedTotal -ne '35') {throw 'O cálculo do total XFA não acompanhou a quantidade.'}
foreach($extension in 'xml','xdp') {
    $sourceName=if ($extension -eq 'xml') {'valores-xfa.xml'} else {'pacote-xfa.xdp'}
    $document=New-Object Xml.XmlDocument
    $document.Load((Join-Path $Folder $sourceName))
    if ($document.DocumentElement.LocalName -cne $(if($extension -eq 'xml'){'pedido'}else{'xdp'})) {throw 'O arquivo de intercâmbio XFA tem outra raiz.'}
    $item=$document.SelectSingleNode("//*[local-name()='quantidade']")
    $client=$document.SelectSingleNode("//*[local-name()='cliente']")
    if ($item.InnerText -ne '5' -or $client.InnerText -cne 'Aurora') {throw 'A exportação perdeu os valores do formulário.'}
    $item.InnerText='9'
    $client.InnerText='Sol Nascente'
    $changed='revisado.'+$extension
    $document.Save((Join-Path $Folder $changed))
    $imported = Run-Steps @(
        @{tool='doc_open';args=@{path='pedido-xfa.pdf'}}
        @{tool='doc_import_data';args=@{doc=1;path=$changed}}
        @{tool='doc_save';args=@{doc=1;path="importado-$extension.pdf"}}
        @{tool='doc_open';args=@{path="importado-$extension.pdf"}}
        @{tool='form_fields';args=@{doc=2}}
    )
    $values=$imported[-1].result[0].fields
    if (($values | Where-Object name -ceq cliente).value -cne 'Sol Nascente' -or ($values | Where-Object name -ceq total).value -ne '63') {throw "O pedido importado de $extension não foi recalculado."}
}
$xfaFlatten=Run-Steps @(
    @{tool='doc_open';args=@{path='importado-xml.pdf'}}
    @{tool='doc_flatten';args=@{doc=1;comments=$false;fields=$true}}
    @{tool='doc_save';args=@{doc=1;path='pedido-xfa-incorporado.pdf'}}
    @{tool='doc_open';args=@{path='pedido-xfa-incorporado.pdf'}}
    @{tool='doc_info';args=@{doc=2}}
    @{tool='form_fields';args=@{doc=2}}
)
$summary=$xfaFlatten[4].result[0]
if ($summary.pages.Count -ne 2 -or $xfaFlatten[-1].result[0].fields.Count -ne 0) {throw 'A incorporação XFA perdeu folhas ou manteve campos editáveis.'}
$flatPath=Join-Path $Folder 'pedido-xfa-incorporado.pdf'
$flatText=& $Cli text $flatPath | Out-String
if ($LASTEXITCODE -ne 0 -or $flatText -notmatch '(?s)Sol Nascente.*9.*63.*Segunda folha') {throw 'A cópia final perdeu o cliente, o total ou a segunda folha.'}
& $qpdf --qdf --stream-data=uncompress --object-streams=disable $flatPath ($flatPath+'.qdf')
if ($LASTEXITCODE -ne 0 -or [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($flatPath+'.qdf')).Contains('/XFA')) {throw 'O pacote XFA continuou na cópia incorporada.'}
'Formulário XFA dinâmico recalculado com FormCalc, exportado e importado como XML e XDP, e incorporado em duas páginas.'

$null=Run-Steps @(
    @{tool='doc_open';args=@{path='texto.pdf'}}
    @{tool='form_add_field';args=@{doc=1;type='text';name='pedido.cliente';page=1;rect=@(45,200,245,226)}}
    @{tool='doc_save';args=@{doc=1;path='modelo-estatico.pdf'}}
)
$base=Join-Path $Folder 'modelo-estatico.pdf'
$index=(& $qpdf --json --json-key=qpdf $base|Out-String|ConvertFrom-Json).qpdf
$objects=$index[1]
$catKey='obj:'+$objects.trailer.value.'/Root'
$catalog=$objects.$catKey.value
$acro=$catalog.'/AcroForm'
if ($acro -is [string]) { $key='obj:'+$acro; $form=$objects.$key.value; $updated=$form } else { $key=$catKey; $form=$acro; $updated=$catalog }
$newId=$index[0].maxobjectid+1
$ref="$newId 0 R"
$xfa='<xdp:xdp xmlns:xdp="http://ns.adobe.com/xdp/"><template xmlns="http://www.xfa.org/schema/xfa-template/3.3/"><subform name="pedido"><field name="cliente"><ui><textEdit/></ui></field></subform></template><xfa:datasets xmlns:xfa="http://www.xfa.org/schema/xfa-data/1.0/"><xfa:data><pedido><cliente>Aurora</cliente></pedido></xfa:data></xfa:datasets></xdp:xdp>'
$form | Add-Member -NotePropertyName '/XFA' -NotePropertyValue $ref
$patchObjects=@{}
$patchObjects[$key]=@{value=$updated}
$patchObjects["obj:$ref"]=@{stream=@{dict=@{};data=[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($xfa))}}
$patchFile=Join-Path $Folder 'formulario-estatico.json'
[IO.File]::WriteAllText($patchFile,(@{qpdf=@(@{jsonversion=2},$patchObjects)} | ConvertTo-Json -Depth 20))
$source=Join-Path $Folder 'xfa-estatico.pdf'
& $qpdf $base "--update-from-json=$patchFile" $source
if($LASTEXITCODE -ne 0){throw 'Falha ao preparar o formulário estático de teste.'}
$statInfo=& $Cli info $source|Out-String|ConvertFrom-Json
if($LASTEXITCODE -ne 0 -or $statInfo.xfa -cne 'static' -or $statInfo.pages -ne 1){throw 'O arquivo de controle não é um XFA estático de uma página.'}
$staticFields=Run-Steps @(
    @{tool='doc_open';args=@{path='xfa-estatico.pdf'}}
    @{tool='form_fill';args=@{doc=1;values=@{'pedido.cliente'='Cliente confirmado'}}}
    @{tool='doc_save';args=@{doc=1;path='xfa-estatico-revisado.pdf'}}
    @{tool='doc_open';args=@{path='xfa-estatico-revisado.pdf'}}
    @{tool='form_fields';args=@{doc=2}}
)
$field=$staticFields[-1].result[0].fields | Where-Object name -ceq 'pedido.cliente'
if($field.value -cne 'Cliente confirmado'){throw 'O XFA estático perdeu o valor ao reabrir.'}
$out=Join-Path $Folder 'xfa-estatico-revisado.pdf'
& $qpdf --qdf --stream-data=uncompress --object-streams=disable $out ($out+'.qdf')
if($LASTEXITCODE -ne 0){ throw 'Falha ao conferir os pacotes do formulário estático.' }
$raw=[Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($out+'.qdf'))
if (!$raw.Contains('<pedido><cliente>Cliente confirmado</cliente></pedido>') -or !$raw.Contains('/V (Cliente confirmado)') -or !$raw.Contains('(Cliente confirmado) Tj')) {throw 'O pacote XFA e o campo AcroForm ficaram com valores diferentes.'}
'O formulário XFA estático manteve o valor na aparência, no campo e nos dados XML.'
