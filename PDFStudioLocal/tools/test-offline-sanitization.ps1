# Contrato sintético com três dados na página e três fora do texto visível.
[IO.File]::WriteAllText((Join-Path $Folder 'registro.txt'), 'SIGILOANEXO904')
$privateFile = Run-Steps @(
    @{tool='doc_open';args=@{path='texto.pdf'}}
    @{tool='doc_set_info';args=@{doc=1;key='Title';value='SIGILOTITULO904'}}
    @{tool='attachment_add';args=@{doc=1;name='sigilo.txt';description='SIGILOANEXO904';path='registro.txt'}}
    @{tool='comment_add';args=@{doc=1;page=1;type='note';at=@(36,36);author='QA';contents='SIGILONOTA904'}}
    @{tool='page_add_text';args=@{doc=1;page=1;at=@(42,420);text='REG-2917';size=12}}
    @{tool='page_add_text';args=@{doc=1;page=1;at=@(42,460);text='auditoria@example.invalid';size=12}}
    @{tool='page_add_text';args=@{doc=1;page=1;at=@(42,500);text='LARANJA AZUL';size=12}}
    @{tool='doc_save';args=@{doc=1;path='origem-sigilo.pdf'}}
)
$originalPrivate = Join-Path $Folder 'origem-sigilo.pdf'
$originalHash = (Get-FileHash -LiteralPath $originalPrivate).Hash
$sanitized = Run-Steps @(
    @{tool='doc_open';args=@{path='origem-sigilo.pdf'}}
    @{tool='doc_hidden_info';args=@{doc=1}}
    @{tool='redact_mark';args=@{doc=1;regex='REG-[0-9]{4}'}}
    @{tool='redact_mark';args=@{doc=1;pattern='email'}}
    @{tool='redact_mark';args=@{doc=1;words=@('LARANJA');whole_words=$true}}
    @{tool='redact_apply';args=@{doc=1}}
    @{tool='doc_remove_hidden';args=@{doc=1;categories=@('metadata','attachments','comments')}}
    @{tool='doc_save';args=@{doc=1;path='publico.pdf'}}
    @{tool='doc_open';args=@{path='publico.pdf'}}
    @{tool='doc_hidden_info';args=@{doc=2}}
)
$published = Join-Path $Folder 'publico.pdf'
$visible = & $Cli text $published | Out-String
if ($sanitized[4].result[0].marks_pending -ne 3 -or $sanitized[5].result[0].marks_pending -ne 0 -or
    $sanitized[5].result[0].save_as -notlike '*_Redacted.pdf' -or $visible -notmatch 'AZUL' -or
    $visible -notmatch 'Pagina 1 de 1' -or $visible -match 'REG-2917|auditoria@|LARANJA') {
    throw 'As três tarjas não removeram os termos ou atingiram texto vizinho.'
}
'Expressão regular, padrão de e-mail e lista de palavras tarjaram três dados distintos e preservaram a palavra vizinha'
foreach ($category in 'comments','attachments') {
    if (($sanitized[1].result[0].categories | Where-Object category -eq $category).count -ne 1 -or
        ($sanitized[9].result[0].categories | Where-Object category -eq $category).count -ne 0) {
        throw "A categoria $category não foi removida da cópia."
    }
}
$secrets = @('SIGILOTITULO904','SIGILONOTA904','SIGILOANEXO904','REG-2917','auditoria@example.invalid','LARANJA')
foreach ($pdfPath in $originalPrivate,$published) {
    $expanded = $pdfPath + '.qdf'
    & $qpdf --qdf --object-streams=disable --stream-data=uncompress $pdfPath $expanded
    if ($LASTEXITCODE -ne 0) { throw 'O leitor independente não conseguiu expandir o PDF.' }
    $contents = [Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes($expanded))
    foreach ($secret in $secrets) {
        if ($contents.Contains($secret) -ne ($pdfPath -eq $originalPrivate)) {
            throw 'O conteúdo expandido difere do resultado esperado da higienização.'
        }
    }
}
if ((Get-FileHash -LiteralPath $originalPrivate).Hash -ne $originalHash) { throw 'O arquivo original foi alterado.' }
'Seis dados removidos da página, do título, da nota e do anexo, com objetos PDF expandidos por outro leitor e original intacto'
