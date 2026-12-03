[CmdletBinding()]
param([Parameter(Mandatory)][string]$Cli, [Parameter(Mandatory)][string]$Sample,
    [Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference = 'Stop'
Copy-Item -LiteralPath $Sample -Destination (Join-Path $Folder 'texto.pdf')
function Run-Steps([array]$Steps) {
    $scriptPath = Join-Path $Folder 'document-steps.json'
    [IO.File]::WriteAllText($scriptPath, (ConvertTo-Json -InputObject $Steps -Depth 8))
    $reply = & $Cli run --script $scriptPath --root $Folder --report | Out-String | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or !$reply.ok) { throw "Falha no fluxo de edição. $($reply | ConvertTo-Json -Depth 7 -Compress)" }
    $reply.steps
}
$protected = Run-Steps @(
    @{tool='doc_open';args=@{path='texto.pdf'}}
    @{tool='doc_protect';args=@{doc=1;open_password='leitura-qa';permissions_password='edicao-qa';copy=$false;printing='none';changes='none'}}
    @{tool='doc_save';args=@{doc=1;path='contrato-protegido.pdf'}}
)
if (!$protected[2].result[0].document.encrypted) { throw 'O PDF de teste deveria exigir senha.' }
$protectedPath = Join-Path $Folder 'contrato-protegido.pdf'
$beforeRestrictedEdit = (Get-FileHash -LiteralPath $protectedPath).Hash
$restrictedSteps = @(
    @{tool='doc_open';args=@{path='contrato-protegido.pdf';password='leitura-qa'}}
    @{tool='page_rotate';args=@{doc=1;degrees=90;pages=@(1)}}
)
$restrictedPath = Join-Path $Folder 'permissoes-qa.json'
[IO.File]::WriteAllText($restrictedPath, (ConvertTo-Json -InputObject $restrictedSteps -Depth 8))
try {
    $ErrorActionPreference = 'Continue'
    $restrictedReport = & $Cli run --script $restrictedPath --root $Folder --report 2>$null | Out-String
    $restrictedExit = $LASTEXITCODE
} finally { $ErrorActionPreference = 'Stop' }
$restriction = $restrictedReport | ConvertFrom-Json
if ($restrictedExit -eq 0 -or $restriction.ok -or $restriction.steps[0].status -ne 'ok' -or
    $restriction.steps[1].error -notlike '*security settings*' -or
    (Get-FileHash -LiteralPath $protectedPath).Hash -ne $beforeRestrictedEdit) {
    throw 'A senha de leitura não respeitou as restrições de alteração.'
}
$secureSave = Run-Steps @(
    @{tool='doc_open';args=@{path='contrato-protegido.pdf';password='edicao-qa'}}
    @{tool='page_rotate';args=@{doc=1;degrees=90;pages=@(1)}}
    @{tool='doc_save';args=@{doc=1}}
    @{tool='doc_open';args=@{path='contrato-protegido.pdf';password='leitura-qa'}}
    @{tool='doc_info';args=@{doc=2}}
)
$checkedDocument = $secureSave[4].result[0]
if (!$secureSave[2].result[0].document.encrypted -or !$checkedDocument.security.protected -or
    $checkedDocument.security.method -notlike '*256*' -or $checkedDocument.security.copy -or
    $checkedDocument.security.modify -or $checkedDocument.security.printing -ne 'none' -or
    $checkedDocument.pages[0].rotation -ne 90) {
    throw 'O documento editado perdeu a criptografia, a rotação ou as permissões.'
}
'Edição com a senha do proprietário preserva AES-256, a senha do leitor e as restrições de impressão e cópia'
$cryptoQpdf = Join-Path (Split-Path (Split-Path $Cli -Parent) -Parent) 'qpdf/qpdf.exe'
$cipherCases = @(
    @{name='legado'; bits='40'; method='RC4, 40-bit'; flags=@()},
    @{name='filtro'; bits='128'; method='AES, 128-bit'; flags=@('--use-aes=y')},
    @{name='unicode'; bits='256'; method='AES, 256-bit'; flags=@()}
)
foreach ($case in $cipherCases) {
    $readerKey = if ($case.name -eq 'unicode') {'Leitura-ação-Ω'} else {'leitura-teste'}
    $ownerKey = if ($case.name -eq 'unicode') {'Edição-世界'} else {'edicao-teste'}
    $name = "ensaio-$($case.name).pdf"
    $locked = Join-Path $Folder $name
    $flags = @('--allow-weak-crypto','--encrypt',$readerKey,$ownerKey,$case.bits) + $case.flags + @('--',(Join-Path $Folder 'texto.pdf'),$locked)
    & $cryptoQpdf @flags | Out-Null
    if ($LASTEXITCODE -ne 0) {throw "O qpdf não gerou o arquivo de teste $name."}
    $before = (Get-FileHash -LiteralPath $locked).Hash
    $verified = Run-Steps @(
        @{tool='doc_open';args=@{path=$name;password=$readerKey}}
        @{tool='doc_info';args=@{doc=1}}
        @{tool='doc_open';args=@{path=$name;password=$ownerKey}}
        @{tool='doc_info';args=@{doc=2}}
        @{tool='doc_unprotect';args=@{doc=2}}
        @{tool='doc_save';args=@{doc=2;path="livre-$name"}}
        @{tool='doc_open';args=@{path="livre-$name"}}
        @{tool='doc_info';args=@{doc=3}}
    )
    $reader = $verified[1].result[0].security
    if ($reader.method -ne $case.method -or !$reader.protected -or $reader.opened_as_owner -or
        !$verified[3].result[0].security.opened_as_owner -or $verified[-1].result[0].security.protected -or
        $before -ne (Get-FileHash -LiteralPath $locked).Hash) {throw "A proteção do arquivo $name diverge do esperado."}
    $unlocked = & $Cli text (Join-Path $Folder "livre-$name") --page 1 | Out-String
    if ($LASTEXITCODE -ne 0 -or !$unlocked.Contains('Pagina 1 de 1')) {throw "O texto se perdeu na cópia de $name."}
}
'RC4 de 40 bits, filtro AES de 128 bits e senhas Unicode em AES-256 conferidos com leitor e proprietário. As cópias abertas sem senha preservaram o texto de cada origem.'
$compatibilities = @(
    @{kind='aes-256';bits=256;method='AESv3'}
    @{kind='aes-128';bits=128;method='AESv2'}
    @{kind='rc4-128';bits=128;method='RC4'}
    @{kind='rc4-40';bits=40;method='RC4'}
)
foreach ($compatibility in $compatibilities) {
    $name="compativel-$($compatibility.kind).pdf"
    $save=Run-Steps @(
        @{tool='doc_open';args=@{path='texto.pdf'}}
        @{tool='doc_protect';args=@{doc=1;compatibility=$compatibility.kind;open_password='abrir-qa';permissions_password='editar-qa';copy=$false;printing='none'}}
        @{tool='doc_save';args=@{doc=1;path=$name}}
    )
    $path=Join-Path $Folder $name
    $document=& ${cryptoQpdf} --password=abrir-qa --json --json-key=encrypt $path | Out-String | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or !$document.encrypt.encrypted -or !$document.encrypt.userpasswordmatched -or
        $document.encrypt.parameters.bits -ne $compatibility.bits -or $document.encrypt.parameters.streammethod -ne $compatibility.method -or
        $document.encrypt.capabilities.extract -or $document.encrypt.capabilities.printlow) {
        throw "A criptografia ou as permissões gravadas não correspondem ao perfil $($compatibility.kind)."
    }
    $opened=& $Cli info $path --password abrir-qa | Out-String | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $opened.pages -ne 1) { throw 'A senha de leitura não abriu o documento.' }
    $text=& $Cli text $path --password editar-qa --page 1 | Out-String
    if ($LASTEXITCODE -ne 0 -or !$text.Contains('Pagina 1 de 1')) {throw 'O texto autorizado ao proprietário diverge do original.'}
}
'Quatro perfis de compatibilidade conferidos em documentos novos com senha, por algoritmo, comprimento da chave, permissões e texto após reabrir'
$readLines = @{tool='text_lines';args=@{doc=1;page=1}}
$edit = Run-Steps @(
    @{tool='doc_open';args=@{path='texto.pdf'}}
    $readLines
    @{tool='text_edit';args=@{doc=1;page=1;line=1;text='Prova local'}}
    $readLines
    @{tool='object_move';args=@{doc=1;page=1;objects=@(@{kind='text';index=1});offset=@(15,20)}}
    @{tool='doc_save';args=@{doc=1;path='movido.pdf'}}
)
$before = $edit[1].result[0].lines[0]
$edited = $edit[3].result[0].lines[0]
if ($edited.text -ne 'Prova local' -or $edited.font -ne $before.font -or $edited.size -ne $before.size -or
    [Math]::Abs($edited.rect[0]-$before.rect[0]) -gt 0.02 -or [Math]::Abs($edited.rect[1]-$before.rect[1]) -gt 0.02) {
    throw 'A edição alterou a fonte, o tamanho ou a posição inicial do título.'
}
$saved = Run-Steps @(
    @{tool='doc_open';args=@{path='movido.pdf'}}
    $readLines
    @{tool='redact_mark';args=@{doc=1;find='Prova local'}}
    @{tool='redact_apply';args=@{doc=1}}
    @{tool='doc_save';args=@{doc=1;path='publicado.pdf'}}
)
$moved = $saved[1].result[0].lines | Where-Object text -eq 'Prova local'
if (!$moved -or $moved.font -ne $before.font -or $moved.size -ne $before.size -or
    [Math]::Abs($moved.rect[0]-$before.rect[0]-15) -gt 0.02 -or [Math]::Abs($moved.rect[1]-$before.rect[1]-20) -gt 0.02) {
    throw 'O título salvo não manteve a fonte e o deslocamento solicitado.'
}
'Edição e movimento de texto preservados após reabrir, com mesma fonte e tamanho'
$text = & $Cli text (Join-Path $Folder 'publicado.pdf') | Out-String
if ($LASTEXITCODE -ne 0 -or $text.Contains('Prova local') -or !$text.Contains('Pagina 1 de 1')) {
    throw 'O resultado da tarja diverge do texto esperado ao reabrir a publicação.'
}
'Tarja aplicada ao título e texto vizinho preservado na cópia publicada'

$reviews = Run-Steps @(
    @{tool='doc_open';args=@{path='texto.pdf'}}
    @{tool='bookmark_add';args=@{doc=1;page=1;title='Seção inicial';position=1}}
    @{tool='bookmark_add';args=@{doc=1;page=1;title='Detalhe';parent=@(1)}}
    @{tool='bookmark_export';args=@{doc=1;out='marcadores.json'}}
    @{tool='comment_add';args=@{doc=1;page=1;type='note';at=@(36,36);author='Revisora';contents='Conferir revisão'}}
    @{tool='comment_reply';args=@{doc=1;page=1;index=1;author='Editor';text='Conferido'}}
    @{tool='comment_set_status';args=@{doc=1;page=1;index=1;author='Revisora';status='completed'}}
    @{tool='measure_scale';args=@{doc=1;page=1;units_per_point=0.5;unit='cm';precision=2}}
    @{tool='measure_distance';args=@{doc=1;page=1;points=@(@(100,100),@(130,140));label='Diagonal'}}
    @{tool='doc_save';args=@{doc=1;path='revisado.pdf'}}
    @{tool='doc_open';args=@{path='revisado.pdf'}}
    @{tool='comment_list';args=@{doc=2;page=1}}
    @{tool='measure_list';args=@{doc=2;page=1}}
    @{tool='bookmark_list';args=@{doc=2}}
    @{tool='doc_open';args=@{path='texto.pdf'}}
    @{tool='bookmark_import';args=@{doc=3;file='marcadores.json';replace=$true}}
    @{tool='doc_save';args=@{doc=3;path='importado.pdf'}}
    @{tool='doc_open';args=@{path='importado.pdf'}}
    @{tool='bookmark_list';args=@{doc=4}}
)
$note = @($reviews[11].result[0].comments | Where-Object author -eq 'Revisora')
if ($note.Count -ne 1 -or $note[0].contents -cne 'Conferir revisão' -or $note[0].status -ne 'Completed' -or
    $note[0].replies[0].author -ne 'Editor' -or $note[0].replies[0].contents -ne 'Conferido') {
    throw 'A nota, a resposta ou o estado de revisão mudou ao reabrir.'
}
'Comentário, autoria, resposta e revisão concluída preservados ao reabrir'
$measurement = $reviews[12].result[0].measurements[0]
if ($measurement.label -ne 'Diagonal' -or $measurement.scale.x -ne 0.5 -or $measurement.reading.unit -ne 'cm' -or
    $measurement.reading.value -ne 25 -or $measurement.reading.delta_x -ne 15) { throw 'Escala ou medida incorreta ao reabrir.' }
'Medida diagonal de 25 cm conferida após a reabertura da página calibrada'
foreach ($output in @($reviews[13], $reviews[18])) {
    $chapter = $output.result[0].bookmarks[0]
    if ($chapter.title -cne 'Seção inicial' -or $chapter.children[0].title -ne 'Detalhe' -or $chapter.children[0].page -ne 1) {
        throw 'A hierarquia ou o destino do marcador mudou ao salvar ou importar.'
    }
}
'Hierarquia e destino dos marcadores preservados ao salvar, exportar e importar'

$formResults = Run-Steps @(
    @{tool='doc_open';args=@{path='texto.pdf'}}
    @{tool='form_add_field';args=@{doc=1;page=1;name='Qtd';type='text';rect=@(40,100,140,120)}}
    @{tool='form_add_field';args=@{doc=1;page=1;name='Preco';type='text';rect=@(40,140,140,160)}}
    @{tool='form_add_field';args=@{doc=1;page=1;name='Total';type='text';rect=@(40,180,140,200)}}
    @{tool='form_set_props';args=@{doc=1;field='Qtd';validate=@{min=1;max=100}}}
    @{tool='form_set_props';args=@{doc=1;field='Total';calculate=@{op='product';fields=@('Qtd','Preco')};format=@{type='number';decimals=2}}}
    @{tool='doc_save';args=@{doc=1;path='modelo.pdf'}}
    @{tool='form_fill';args=@{doc=1;values=@{Qtd='3';Preco='12.5'}}}
    @{tool='doc_save';args=@{doc=1;path='preenchido.pdf'}}
    @{tool='doc_open';args=@{path='preenchido.pdf'}}
    @{tool='form_fields';args=@{doc=2}}
    @{tool='doc_export_data';args=@{doc=2;path='campos.xfdf';what='fields'}}
    @{tool='doc_open';args=@{path='modelo.pdf'}}
    @{tool='doc_import_data';args=@{doc=3;path='campos.xfdf'}}
    @{tool='form_fields';args=@{doc=3}}
    @{tool='doc_save';args=@{doc=3;path='reimportado.pdf'}}
    @{tool='doc_open';args=@{path='reimportado.pdf'}}
    @{tool='form_fill';args=@{doc=4;values=@{Qtd='4'}}}
    @{tool='form_fields';args=@{doc=4}}
)
foreach ($index in @(10,14,18)) {
    $values = @{}
    foreach ($field in $formResults[$index].result[0].fields) { $values[$field.name] = $field.value }
    $expectedTotal = if ($index -eq 18) { 50 } else { 37.5 }
    $expectedQuantity = if ($index -eq 18) { 4 } else { 3 }
    if ($values.Count -ne 3 -or [double]$values['Qtd'] -ne $expectedQuantity -or
        [double]$values['Preco'] -ne 12.5 -or [double]$values['Total'] -ne $expectedTotal) {
        throw "Os valores dos campos ou o cálculo do total divergiram na etapa $index."
    }
}
'Cálculo de quantidade por preço, exportação e importação de campos XFDF e recálculo após reabrir'
$rangeSteps = @(
    @{tool='doc_open';args=@{path='preenchido.pdf'}}
    @{tool='form_fill';args=@{doc=1;values=@{Qtd='101'}}}
    @{tool='doc_save';args=@{doc=1;path='invalido.pdf'}}
)
$rangePath = Join-Path $Folder 'faixa.json'
[IO.File]::WriteAllText($rangePath, (ConvertTo-Json -InputObject $rangeSteps -Depth 8))
try {
    $ErrorActionPreference = 'Continue'
    $rangeReply = & $Cli run --root $Folder --script $rangePath --report 2>$null | Out-String
    $rangeExit = $LASTEXITCODE
} finally { $ErrorActionPreference = 'Stop' }
$rangeCheck = $rangeReply | ConvertFrom-Json
if ($rangeExit -eq 0 -or $rangeCheck.steps[0].status -ne 'ok' -or $rangeCheck.steps[1].error -notlike '*Invalid value*' -or
    $rangeCheck.steps[2].status -ne 'skipped' -or (Test-Path -LiteralPath (Join-Path $Folder 'invalido.pdf'))) {
    throw 'A regra de validação do formulário não impediu gravar a quantidade fora da faixa configurada.'
}
'Validação de faixa rejeitou 101 em um campo de 1 a 100 e impediu gravar a cópia inválida'
. (Join-Path $PSScriptRoot 'test-offline-pages.ps1')
. (Join-Path $PSScriptRoot 'test-offline-accessibility.ps1')
. (Join-Path $PSScriptRoot 'test-offline-structure.ps1')
. (Join-Path $PSScriptRoot 'test-offline-sanitization.ps1')
. (Join-Path $PSScriptRoot 'test-offline-images.ps1')
. (Join-Path $PSScriptRoot 'test-offline-optimizer.ps1')
. (Join-Path $PSScriptRoot 'test-offline-markings.ps1')
. (Join-Path $PSScriptRoot 'test-offline-forms.ps1')
. (Join-Path $PSScriptRoot 'test-offline-xfa.ps1')
& (Join-Path $PSScriptRoot 'test-offline-form-data.ps1')
& (Join-Path $PSScriptRoot 'test-offline-field-authoring.ps1')
& (Join-Path $PSScriptRoot 'test-offline-prepress.ps1')
. (Join-Path $PSScriptRoot 'test-offline-signatures.ps1')
. (Join-Path $PSScriptRoot 'test-offline-revisions.ps1')
. (Join-Path $PSScriptRoot 'test-offline-comments.ps1')
. (Join-Path $PSScriptRoot 'test-offline-comment-appearance.ps1')
. (Join-Path $PSScriptRoot 'test-offline-automation.ps1')
