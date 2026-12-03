$author = @(@{tool='doc_open';args=@{path='texto.pdf'}})
$definitions = @(
    @{name='Preco2';type='text'},@{name='Qtd2';type='text'},@{name='Subtotal';type='text'},@{name='Taxa';type='text'},
    @{name='Total2';type='text'},@{name='Data';type='date'},@{name='Hora';type='text'},@{name='Codigo';type='text'},
    @{name='Entrega';type='combo';options=@('Retirada','Entrega');editable=$false},
    @{name='Setores';type='list';options=@('Sul','Norte');multi_select=$true},@{name='Assinatura';type='signature'},
    @{name='Aprovacao';type='radio';export='Sim'},@{name='Aprovacao';type='radio';group='Aprovacao';export='Nao'})
for($i=0;$i -lt $definitions.Count;$i++){
   $top=210+26*$i
   $author+=@{tool='form_add_field';args=($definitions[$i]+@{doc=1;page=1;rect=@(50,$top,270,($top+20))})}
}
foreach($name in 'Preco2','Subtotal','Total2') {
    $author+=@{tool='form_set_props';args=@{doc=1;field=$name;format=@{type='number';decimals=2;currency='R$';separator=2}}}
}
$properties = @{
    Qtd2=@{required=$true;tooltip='Quantidade do pedido';appearance=@{font='courier';border='#008000';fill='#ffffcc';text_color='#222222';width=2;style='dashed'}};
    Subtotal=@{calculate=@{notation='Preco2 * Qtd2'}};
    Total2=@{calculate=@{notation='Subtotal + Subtotal * Taxa'}};
    Taxa=@{format=@{type='percent';decimals=1}};
    Data=@{format=@{type='date';pattern='dd/mm/yyyy'}};
    Hora=@{format=@{type='time';pattern='HH:MM'}};
    Codigo=@{format=@{type='mask';mask='AA-9999'}}
}
foreach($name in $properties.Keys){$author+=@{tool='form_set_props';args=($properties[$name]+@{doc=1;field=$name})}}
$author+=@{tool='form_calculation_order';args=@{doc=1;order=@('Subtotal','Total2')}}
$author+=@{tool='form_fill';args=@{doc=1;values=@{Preco2='12.5';Qtd2='4';Taxa='0.125';Data='20/11/2026';Hora='16:45';Codigo='AB-1234';Entrega='Retirada';Aprovacao='Sim'}}}
$author+=@{tool='doc_save';args=@{doc=1;path='pedido-qa.pdf'}}
$author+=@{tool='doc_open';args=@{path='pedido-qa.pdf'}}
$author+=@{tool='form_fields';args=@{doc=2}}
$author+=@{tool='form_calculation_order';args=@{doc=2}}
$invoice = Run-Steps $author
$fields = @{}
foreach ($field in $invoice[-2].result[0].fields) { $fields[$field.name] = $field }
if ($fields.Count -ne 12 -or $fields['Preco2'].display -cne 'R$12,50' -or $fields['Subtotal'].display -cne 'R$50,00' -or
    $fields['Total2'].display -cne 'R$56,25' -or $fields['Taxa'].display -cne '12.5%' -or
    $fields['Data'].format.type -ne 'date' -or $fields['Data'].display -cne '20/11/2026' -or
    $fields['Hora'].format.type -ne 'time' -or $fields['Hora'].display -cne '16:45' -or
    $fields['Codigo'].format.mask -cne 'AA-9999' -or $fields['Codigo'].display -cne 'AB-1234') {
    throw 'A moeda, percentagem, data, hora, máscara ou fórmula mudou ao reabrir o formulário.'
}
$order = $invoice[-1].result[0]
if (($order.calculation_order -join '/') -cne 'Subtotal/Total2' -or
    ($order.fields | Where-Object { $_.issues.Count -gt 0 }).Count -gt 0) { throw 'Ordem de cálculo incorreta.' }
if (!$fields['Qtd2'].required -or $fields['Qtd2'].tooltip -cne 'Quantidade do pedido' -or
    $fields['Entrega'].type -ne 'combo' -or $fields['Entrega'].value -cne 'Retirada' -or
    !$fields['Setores'].multi_select -or $fields['Assinatura'].type -ne 'signature' -or
    ($fields['Aprovacao'].options -join ',') -cne 'Sim,Nao' -or $fields['Aprovacao'].value -ne 'Sim') {
    throw 'Campo, propriedade ou opção de formulário incorreta.'
}
$recalculated = Run-Steps @(
    @{tool='doc_open';args=@{path='pedido-qa.pdf'}}
    @{tool='form_fill';args=@{doc=1;values=@{Qtd2='8';Setores=@('Norte','Sul');Aprovacao='Nao'}}}
    @{tool='doc_save';args=@{doc=1;path='pedido-recalculado.pdf'}}
    @{tool='doc_open';args=@{path='pedido-recalculado.pdf'}}
    @{tool='form_fields';args=@{doc=2}}
    @{tool='doc_flatten';args=@{doc=2;fields=$true;comments=$false}}
    @{tool='doc_save';args=@{doc=2;path='pedido-final.pdf'}}
    @{tool='doc_open';args=@{path='pedido-final.pdf'}}
    @{tool='form_fields';args=@{doc=3}}
)
$updated = @{}
foreach ($field in $recalculated[4].result[0].fields) { $updated[$field.name] = $field }
if (($updated['Setores'].value -join ',') -cne 'Norte,Sul' -or $updated['Aprovacao'].value -cne 'Nao' -or
    $updated['Total2'].value -ne '112.5' -or $recalculated[-1].result[0].count -ne 0) { throw 'O preenchimento ou achatamento falhou.' }
$flat = Join-Path $Folder 'pedido-final.pdf'
$printed = & $Cli text $flat --page 1 | Out-String
foreach ($value in 'R$12,50','R$100,00','12.5%','R$112,50','20/11/2026','16:45','AB-1234','Retirada') {
    if (!$printed.Contains($value)) { throw "O valor formatado $value desapareceu no PDF achatado." }
}
Add-Type -AssemblyName System.Drawing
$png = Join-Path $Folder 'pedido-final.png'
& $Cli render $flat --page 1 --dpi 72 --out $png | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Falha ao renderizar o formulário.' }
$bitmap = [Drawing.Bitmap]::new($png)
try {
    if ($bitmap.GetPixel(250,245).ToArgb() -ne [Drawing.Color]::FromArgb(255,255,204).ToArgb() -or
        $bitmap.GetPixel(53,237).ToArgb() -ne [Drawing.Color]::FromArgb(0,128,0).ToArgb() -or
        $bitmap.GetPixel(68,237).ToArgb() -ne $bitmap.GetPixel(250,245).ToArgb()) { throw 'Borda tracejada ou cor de fundo incorreta.' }
} finally { $bitmap.Dispose() }
'Pedido com 12 campos, cálculo encadeado, formatação monetária, percentagem, data, hora, máscara, opções e aparência conferidos depois de salvar e achatar'

$steps=@(@{tool='doc_open';args=@{path='pedido-qa.pdf'}},@{tool='comment_add';args=@{doc=1;page=1;type='note';at=@(300,50);contents='Manter observação'}})
$types=@('text','check','cross','dot','line','date','signature','initials')
for($i=0;$i -lt $types.Count;$i++){
 $additional=switch($types[$i]){'text'{@{text='Via preenchida'}} 'date'{@{format='dd/mm/yyyy'}} 'signature'{@{text='Ana Exemplo'}} 'initials'{@{text='AE'}} default{@{}}}
 $steps+=@{tool='fill_sign_add';args=(@{doc=1;page=1;type=$types[$i];at=@(320,(105+45*$i))}+$additional)}
}
$steps+=@{tool='doc_save';args=@{doc=1;path='pedido-assinado-editavel.pdf'}}
$steps+=@{tool='doc_open';args=@{path='pedido-assinado-editavel.pdf'}}
$steps+=@{tool='comment_list';args=@{doc=2;page=1}}
$steps+=@{tool='doc_save';args=@{doc=2;path='pedido-assinado-fixo.pdf';flatten_fill_sign=$true}}
$steps+=@{tool='doc_open';args=@{path='pedido-assinado-fixo.pdf'}}
$steps+=@{tool='comment_list';args=@{doc=3;page=1}}
$steps+=@{tool='form_fields';args=@{doc=3}}
$proof=Run-Steps $steps
$editable=$proof[-5].result[0]
$remaining=$proof[-2].result[0]
if($editable.count -ne 9 -or $editable.comments[1].contents -cne 'Via preenchida' -or $editable.comments[6].contents -notmatch '^\d{2}/\d{2}/\d{4}$' -or
   $remaining.count -ne 1 -or $remaining.comments[0].id -ne $editable.comments[0].id -or $remaining.comments[0].contents -cne 'Manter observação' -or
   $proof[-1].result[0].count -ne 12){throw 'A gravação seletiva alterou os campos, a nota ou as marcas editáveis.'}
$fixedPath=Join-Path $Folder 'pedido-assinado-fixo.pdf'
$fixedText=& $Cli text $fixedPath --page 1 | Out-String
if(!$fixedText.Contains('Via preenchida')){throw 'O preenchimento fixado perdeu o texto.'}
$fixedPng=Join-Path $Folder 'pedido-assinado-fixo.png'
& $Cli render $fixedPath --page 1 --dpi 72 --out $fixedPng | Out-Null
if($LASTEXITCODE -ne 0){throw 'Falha ao renderizar as marcas fixadas.'}
$bitmap=[Drawing.Bitmap]::new($fixedPng)
try {
    foreach($mark in ($editable.comments | Select-Object -Skip 1)){
        $rect=$mark.rect
        $pixels=0
        for($y=[int][Math]::Floor($rect[1]);$y -lt [Math]::Ceiling($rect[3]);$y++){
            for($x=[int][Math]::Floor($rect[0]);$x -lt [Math]::Ceiling($rect[2]);$x++){
                if($bitmap.GetPixel($x,$y).GetBrightness() -lt .65){$pixels++}
            }
        }
        if($pixels -lt 3){throw "Marca sem tinta na posição $rect"}
    }
} finally {$bitmap.Dispose()}
'Texto, data, visto, cruz, ponto, linha, assinatura e rubrica persistiram nas posições escolhidas, preservando uma nota independente e 12 campos.'

$scriptedForm = @(
    @{tool='doc_open';args=@{path='texto.pdf'}}
    @{tool='form_add_field';args=@{doc=1;page=1;name='Unidades';type='text';rect=@(65,400,280,426)}}
    @{tool='form_add_field';args=@{doc=1;page=1;name='Duplo';type='text';rect=@(65,445,280,471)}}
    @{tool='js_set_document_script';args=@{doc=1;name='Valores';script='function dobro(v) { return Number(v) * 2; }'}}
    @{tool='form_set_script';args=@{doc=1;field='Unidades';event='keystroke';script='if (event.willCommit) { event.rc = Number(event.value) > 0; }'}}
    @{tool='form_set_script';args=@{doc=1;field='Unidades';event='validate';script='event.rc = Number(event.value) <= 8;'}}
    @{tool='form_set_script';args=@{doc=1;field='Duplo';event='calculate';script='event.value = dobro(this.getField("Unidades").value);'}}
    @{tool='form_set_script';args=@{doc=1;field='Duplo';event='format';script='event.value = util.printf("%0.1f", event.value) + " unidades";'}}
    @{tool='doc_save';args=@{doc=1;path='com-eventos.pdf'}}
    @{tool='doc_open';args=@{path='com-eventos.pdf'}}
    @{tool='js_document_scripts';args=@{doc=2}}
    @{tool='form_fill';args=@{doc=2;values=@{Unidades='7'}}}
    @{tool='form_fields';args=@{doc=2}}
    @{tool='doc_save';args=@{doc=2;path='eventos-preenchidos.pdf'}}
    @{tool='doc_flatten';args=@{doc=2;fields=$true;comments=$false}}
    @{tool='doc_save';args=@{doc=2;path='eventos-impressos.pdf'}}
)
$events = Run-Steps $scriptedForm
$values = $events[12].result[0].fields
$scriptText = $events[10].result | ConvertTo-Json -Depth 5
$appearance = & $Cli text (Join-Path $Folder 'eventos-impressos.pdf') | Out-String
if ($scriptText -notmatch 'function dobro' -or ($values | Where-Object name -eq 'Duplo').value -cne '14' -or $appearance -notmatch '14\.0 unidades') {
    throw 'O cálculo ou a apresentação do valor calculado diferiu do script salvo no documento.'
}
$validHash = (Get-FileHash -LiteralPath (Join-Path $Folder 'eventos-preenchidos.pdf')).Hash
foreach ($invalid in @(@{value='0';reason='format'},@{value='9';reason='not valid'})) {
    $steps = @(@{tool='doc_open';args=@{path='eventos-preenchidos.pdf'}},
        @{tool='form_fill';args=@{doc=1;values=@{Unidades=$invalid.value}}},@{tool='doc_save';args=@{doc=1}})
    $file = Join-Path $Folder 'entrada-invalida.json'
    [IO.File]::WriteAllText($file, (ConvertTo-Json -InputObject $steps -Depth 8))
    try {
        $ErrorActionPreference = 'Continue'
        $replyData = & $Cli run --script $file --root $Folder --report 2>$null | Out-String
        $failure = $LASTEXITCODE
    } finally { $ErrorActionPreference = 'Stop' }
    $reply = $replyData | ConvertFrom-Json
    if ($failure -eq 0 -or $reply.ok -or $reply.steps[1].error -notmatch $invalid.reason -or
        (Get-FileHash -LiteralPath (Join-Path $Folder 'eventos-preenchidos.pdf')).Hash -ne $validHash) {
        throw "O valor $($invalid.value) passou pela etapa incorreta ou alterou o PDF."
    }
}
'JavaScript do documento e dos campos conferido após reabrir, incluindo rejeições de digitação e validação, cálculo e formatação para impressão'
$scriptSwitch = Run-Steps @(
    @{tool='doc_open';args=@{path='eventos-preenchidos.pdf'}}
    @{tool='js_enabled';args=@{enabled=$false}}
    @{tool='form_fill';args=@{doc=1;values=@{Unidades='2'}}}
    @{tool='form_fields';args=@{doc=1}}
    @{tool='js_enabled';args=@{enabled=$true}}
    @{tool='form_fill';args=@{doc=1;values=@{Unidades='3'}}}
    @{tool='js_run';args=@{doc=1;script="console.println('Total calculado: ' + this.getField('Duplo').value);"}}
    @{tool='form_fields';args=@{doc=1}}
    @{tool='doc_save';args=@{doc=1;path='apos-reativar.pdf'}}
    @{tool='doc_open';args=@{path='apos-reativar.pdf'}}
    @{tool='form_fields';args=@{doc=2}}
)
$manualEntry = $scriptSwitch[6].result[0]
$disabledValues = $scriptSwitch[3].result[0].fields
if ($scriptSwitch[1].result[0].enabled -or !$scriptSwitch[4].result[0].enabled -or
    ($disabledValues | Where-Object name -eq 'Unidades').value -cne '2' -or
    ($disabledValues | Where-Object name -eq 'Duplo').value -cne '14' -or
    $manualEntry.console.Count -ne 1 -or $manualEntry.console[0] -cne 'Total calculado: 6' -or
    $manualEntry.error -or $manualEntry.requests.Count -ne 0) { throw 'O estado de execução e o resultado apresentado no console divergem.' }
foreach ($i in 7,10) {
    $fields = $scriptSwitch[$i].result[0].fields
    if (($fields | Where-Object name -eq 'Unidades').value -cne '3' -or
        ($fields | Where-Object name -eq 'Duplo').value -cne '6') { throw 'O cálculo reativado não persistiu no formulário.' }
}
if ((Get-FileHash -LiteralPath (Join-Path $Folder 'eventos-preenchidos.pdf')).Hash -ne $validHash) {throw 'A origem foi alterada durante o teste.'}
'Com JavaScript desativado o campo conservou 14. Depois de reativar, o cálculo gerou 6 no campo, no console e na cópia reaberta.'
