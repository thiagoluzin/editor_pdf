# A mesma página é examinada antes e depois, inclusive após salvar e reabrir.
$audit = Run-Steps @(
    @{tool='doc_open';args=@{path='texto.pdf'}}
    @{tool='accessibility_check';args=@{doc=1;all=$true}}
    @{tool='accessibility_autotag_preview';args=@{doc=1;page=1}}
    @{tool='accessibility_autotag_apply';args=@{doc=1}}
    @{tool='doc_initial_view';args=@{doc=1;language='pt-BR';display_title=$true}}
    @{tool='doc_set_info';args=@{doc=1;key='Title';value='Folha acessível'}}
    @{tool='doc_save';args=@{doc=1;path='folha-acessivel.pdf'}}
    @{tool='doc_open';args=@{path='folha-acessivel.pdf'}}
    @{tool='accessibility_tags';args=@{doc=2}}
    @{tool='accessibility_check';args=@{doc=2;all=$true}}
    @{tool='accessibility_report';args=@{doc=2;all=$true;path='acessibilidade.html'}}
    @{tool='doc_open';args=@{path='texto.pdf'}}
    @{tool='accessibility_review_record';args=@{before=3;after=2;path='comparativo.json'}}
    @{tool='accessibility_review_save';args=@{doc=2;path='decisoes.json';decisions=@(
        @{rule='logical-reading-order';page=1;decision='accepted';note='Ordem conferida na página'}
    )}}
    @{tool='accessibility_review_load';args=@{doc=2;path='decisoes.json'}}
)
$checksBefore = $audit[1].result[0].results
$checksAfter = $audit[9].result[0].results
$comparison = Get-Content -Raw -Encoding utf8 -LiteralPath (Join-Path $Folder 'comparativo.json') | ConvertFrom-Json
foreach ($rule in @('tagged-pdf','tagged-content','primary-language','title')) {
    if (($checksBefore | Where-Object rule -eq $rule).status -ne 'failed' -or
        ($checksAfter | Where-Object rule -eq $rule).status -ne 'passed' -or $comparison.changed -notcontains $rule) {
        throw "O relatório de acessibilidade não confirmou a correção de $rule."
    }
}
if (($audit[2].result[0].candidates.text -join ' ') -notmatch 'Amostra 01' -or
    $audit[8].result[0].tags.type -notcontains 'P') { throw 'A página perdeu seus parágrafos marcados.' }
'Quatro falhas de acessibilidade identificadas e corrigidas na cópia reaberta, com parágrafos, idioma e título'
$decision = $audit[14].result[0].review
$html = Get-Content -Raw -Encoding utf8 -LiteralPath (Join-Path $Folder 'acessibilidade.html')
$hash = (Get-FileHash -LiteralPath (Join-Path $Folder 'folha-acessivel.pdf')).Hash
if ($decision.sha256 -ne $hash -or $comparison.after.sha256 -ne $hash -or
    $decision.decisions[0].note -cne 'Ordem conferida na página' -or $decision.decisions[0].decision -ne 'accepted' -or
    $decision.decisions[0].page -ne 1 -or ($checksAfter | Where-Object rule -eq 'logical-reading-order').status -ne 'manual' -or
    $html -notmatch 'Logical Reading Order') { throw 'A decisão de revisão não corresponde à página e à versão do PDF.' }
'Relatório HTML e decisão manual de ordem de leitura conferidos pelo conteúdo e pelo hash da cópia local'
$manualReview = [ordered]@{
    'logical-reading-order' = 'O título precede o texto da página.'
    'color-contrast' = 'Texto preto sobre fundo branco.'
    'screen-flicker' = 'A página permanece estática durante a leitura.'
    'scripts' = 'O documento de amostra abre e fecha sem executar ações.'
    'timed-responses' = 'A leitura dispensa interação com tempo limitado.'
    'navigation-links' = 'O documento de uma página não exige saltos de navegação.'
}
$notes = @($manualReview.Keys | ForEach-Object { @{rule=$_;page=1;decision='accepted';note=$manualReview[$_]} })
$reviewed = Run-Steps @(
    @{tool='doc_open';args=@{path='folha-acessivel.pdf'}}
    @{tool='accessibility_review_save';args=@{doc=1;path='revisao-manual.json';decisions=$notes}}
    @{tool='doc_close';args=@{doc=1}}
    @{tool='doc_open';args=@{path='folha-acessivel.pdf'}}
    @{tool='accessibility_review_load';args=@{doc=2;path='revisao-manual.json'}}
    @{tool='accessibility_check';args=@{doc=2;all=$true}}
)
$reopenedReview = $reviewed[4].result[0].review
if ($reopenedReview.sha256 -ne $hash -or $reopenedReview.decisions.Count -ne $notes.Count) {
    throw 'As decisões de revisão não ficaram associadas à versão examinada.'
}
foreach ($rule in $manualReview.Keys) {
    $entry = @($reopenedReview.decisions | Where-Object rule -eq $rule)
    $reported = @($reviewed[5].result[0].results | Where-Object rule -eq $rule)
    if ($entry.Count -ne 1 -or $entry[0].page -ne 1 -or $entry[0].decision -ne 'accepted' -or
        $entry[0].note -cne $manualReview[$rule] -or $reported.Count -ne 1 -or $reported[0].status -ne 'manual') {
        throw "A revisão da regra $rule perdeu a observação ou deixou de indicar que requer julgamento humano."
    }
}
'Seis decisões manuais de acessibilidade reabertas com a regra, a página, a justificativa e a versão do documento'
$fieldAudit = Run-Steps @(
    @{tool='doc_open';args=@{path='texto.pdf'}}
    @{tool='form_add_field';args=@{doc=1;page=1;name='Cliente';type='text';rect=@(20,400,220,430)}}
    @{tool='doc_save';args=@{doc=1;path='campo-original.pdf'}}
    @{tool='doc_open';args=@{path='campo-original.pdf'}}
    @{tool='accessibility_check';args=@{doc=2;all=$true}}
    @{tool='accessibility_fix';args=@{doc=2;rule='primary-language';value='pt-BR'}}
    @{tool='accessibility_fix';args=@{doc=2;rule='title';value='Cadastro local'}}
    @{tool='accessibility_fix';args=@{doc=2;rule='tab-order'}}
    @{tool='form_set_props';args=@{doc=2;field='Cliente';tooltip='Nome completo do cliente'}}
    @{tool='doc_save';args=@{doc=2;path='campo-corrigido.pdf'}}
    @{tool='doc_open';args=@{path='campo-corrigido.pdf'}}
    @{tool='accessibility_check';args=@{doc=3;all=$true}}
    @{tool='doc_open';args=@{path='campo-original.pdf'}}
    @{tool='accessibility_review_record';args=@{before=4;after=3;all=$true;path='correcoes-campo.json'}}
)
$record = $fieldAudit[13].result[0].record
foreach ($rule in 'primary-language','title','tab-order','field-descriptions') {
    if (($fieldAudit[4].result[0].results | Where-Object rule -eq $rule).status -ne 'failed' -or
        ($fieldAudit[11].result[0].results | Where-Object rule -eq $rule).status -ne 'passed' -or
        $record.changed -notcontains $rule) { throw "A correção de $rule não foi preservada no PDF." }
}
$fixedField = Join-Path $Folder 'campo-corrigido.pdf'
$fixedJson = & $qpdf --json $fixedField | Out-String | ConvertFrom-Json
if ($LASTEXITCODE -ne 0) { throw 'O leitor independente não abriu o formulário corrigido.' }
$dicts = $fixedJson.qpdf[1].PSObject.Properties.Value.value
$catalog = $dicts | Where-Object { $_.'/Type' -eq '/Catalog' }
if ($catalog.'/Lang' -cne 'u:pt-BR' -or !$catalog.'/ViewerPreferences'.'/DisplayDocTitle' -or
    'u:Cadastro local' -cnotin $dicts.'/Title' -or ($dicts | Where-Object { $_.'/Type' -eq '/Page' }).'/Tabs' -ne '/S' -or
    ($dicts | Where-Object { $_.'/T' -eq 'u:Cliente' }).'/TU' -cne 'u:Nome completo do cliente' -or
    ($fieldAudit[11].result[0].results | Where-Object rule -eq 'tagged-form-fields').status -ne 'failed' -or
    $record.after.sha256 -ne (Get-FileHash -LiteralPath $fixedField).Hash) { throw 'O formulário gravado diverge da revisão de acessibilidade.' }
'Idioma, título da janela, ordem de tabulação e descrição de campo corrigidos no arquivo. O campo sem tag continuou sinalizado.'

$base = Join-Path $Folder 'texto.pdf'
& $Cli render $base --page 1 --dpi 72 --out (Join-Path $Folder 'folha-escaneada.png') | Out-Null
if ($LASTEXITCODE) { throw 'Não foi possível preparar a imagem para o teste de acessibilidade.' }
$scanAudit = Run-Steps @(
    @{tool='doc_create';args=@{from='blank';width=595;height=842}}
    @{tool='page_add_image';args=@{doc=1;page=1;path='folha-escaneada.png';rect=@(0,0,595,842)}}
    @{tool='doc_save';args=@{doc=1;path='somente-imagem.pdf'}}
    @{tool='doc_open';args=@{path='somente-imagem.pdf'}}
    @{tool='accessibility_check';args=@{doc=2;all=$true}}
    @{tool='page_add_text';args=@{doc=2;page=1;at=@(20,24);text='Texto legivel';size=12}}
    @{tool='doc_save';args=@{doc=2;path='imagem-com-texto.pdf'}}
    @{tool='doc_open';args=@{path='imagem-com-texto.pdf'}}
    @{tool='accessibility_check';args=@{doc=3;all=$true}}
)
if (($scanAudit[4].result[0].results | Where-Object rule -eq 'image-only').status -ne 'failed' -or
    ($scanAudit[8].result[0].results | Where-Object rule -eq 'image-only').status -ne 'passed') {
    throw 'A revisão não distinguiu uma folha escaneada da cópia com texto digital.'
}
$twentyPages = (@('1') * 20) -join ','
& $qpdf --empty --pages $base $twentyPages -- (Join-Path $Folder 'vinte-folhas.pdf')
if ($LASTEXITCODE) { throw 'Não foi possível preparar as vinte folhas do ensaio.' }
$bookmarkAudit = Run-Steps @(
    @{tool='doc_open';args=@{path='vinte-folhas.pdf'}}
    @{tool='accessibility_check';args=@{doc=1;all=$true}}
    @{tool='page_insert_blank';args=@{doc=1;at=21;width=595;height=842}}
    @{tool='doc_save';args=@{doc=1;path='vinte-e-uma.pdf'}}
    @{tool='doc_open';args=@{path='vinte-e-uma.pdf'}}
    @{tool='accessibility_check';args=@{doc=2;all=$true}}
    @{tool='bookmark_add';args=@{doc=2;page=21;title='Anexo'}}
    @{tool='doc_save';args=@{doc=2;path='com-marcador.pdf'}}
    @{tool='doc_open';args=@{path='com-marcador.pdf'}}
    @{tool='accessibility_check';args=@{doc=3;all=$true}}
)
$statuses = foreach ($index in 1,5,9) { ($bookmarkAudit[$index].result[0].results | Where-Object rule -eq 'bookmarks').status }
if (($statuses -join ',') -ne 'passed,failed,passed') { throw "Resultado inesperado da revisão dos marcadores: $statuses" }
'A revisão distinguiu páginas só com imagem e documentos de vinte e vinte e uma páginas com e sem marcador.'
