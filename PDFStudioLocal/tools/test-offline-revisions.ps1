# Compara cada revisão incremental e a cópia integral com os bytes do documento de origem.
$base = Join-Path $Folder 'caderno.pdf'
$working = Join-Path $Folder 'historico.pdf'
Copy-Item -LiteralPath $base -Destination $working
$historySteps = Run-Steps @(
    @{tool='doc_open';args=@{path='historico.pdf'}}
    @{tool='text_word_count';args=@{doc=1;pages=@(2,3)}}
    @{tool='doc_set_info';args=@{doc=1;key='Title';value='Revisão intermédia'}}
    @{tool='doc_save';args=@{doc=1;full=$false}}
    @{tool='doc_set_info';args=@{doc=1;key='Title';value='Revisão final'}}
    @{tool='doc_save';args=@{doc=1;full=$false}}
    @{tool='doc_close';args=@{doc=1}}
    @{tool='doc_open';args=@{path='historico.pdf'}}
    @{tool='doc_revisions';args=@{doc=2}}
    @{tool='doc_open_revision';args=@{doc=2;revision=2}}
    @{tool='doc_info';args=@{doc=3}}
    @{tool='doc_revisions';args=@{doc=3}}
    @{tool='doc_save';args=@{doc=2;path='reescrita.pdf';full=$true}}
    @{tool='doc_open';args=@{path='reescrita.pdf'}}
    @{tool='doc_info';args=@{doc=4}}
    @{tool='doc_revisions';args=@{doc=4}}
)
$counts = $historySteps[1].result[0]
if ($counts.total.words -ne 4 -or $counts.total.characters -ne 20 -or $counts.total.characters_without_spaces -ne 18 -or
    $counts.pages.Count -ne 2 -or $counts.pages[0].page -ne 2 -or $counts.pages[1].page -ne 3 -or
    $counts.pages[0].counts.words -ne 2 -or $counts.pages[1].counts.words -ne 2) { throw 'Contagem incorreta no intervalo selecionado.' }
'Contagem de palavras e caracteres conferida individualmente nas páginas 2 e 3 e no total do intervalo'
$revisions = $historySteps[8].result[0].revisions
$sourceBytes = [IO.File]::ReadAllBytes($base)
$changedBytes = [IO.File]::ReadAllBytes($working)
if ($revisions.Count -ne 3 -or $revisions[0].end -ne $sourceBytes.Length -or $revisions[2].end -ne $changedBytes.Length -or
    [Convert]::ToBase64String($sourceBytes) -cne [Convert]::ToBase64String($changedBytes, 0, $sourceBytes.Length) -or
    $historySteps[10].result[0].title -cne 'Revisão intermédia' -or $historySteps[11].result[0].revisions.Count -ne 2 -or
    $historySteps[14].result[0].title -cne 'Revisão final' -or $historySteps[15].result[0].revisions.Count -ne 1) {
    throw 'O histórico ou a gravação integral alterou as revisões ou os bytes de origem.'
}
foreach ($file in @($working, (Join-Path $Folder 'reescrita.pdf'))) {
    $check = & $qpdf --check $file | Out-String
    if ($LASTEXITCODE -ne 0) { throw $check }
}
'Três revisões reabertas com o título de cada etapa, prefixo original idêntico e cópia integral validada pelo qpdf'
$latin = [Text.Encoding]::GetEncoding(28591)
$original = $latin.GetString($sourceBytes)
$invalid = [regex]::Replace($original, 'startxref\s+\d+\s+%%EOF\s*$', "startxref`n0`n%%EOF`n")
if ($invalid -ceq $original) { throw 'O ensaio precisa de uma tabela de referências identificável.' }
[IO.File]::WriteAllBytes((Join-Path $Folder 'referencias-danificadas.pdf'), $latin.GetBytes($invalid))
$repair = Run-Steps @(
    @{tool='doc_open';args=@{path='referencias-danificadas.pdf'}}
    @{tool='doc_info';args=@{doc=1}}
    @{tool='doc_save';args=@{doc=1;path='caderno-recuperado.pdf';full=$true}}
)
$repairedPath = Join-Path $Folder 'caderno-recuperado.pdf'
$check = & $qpdf --check $repairedPath | Out-String
if ($LASTEXITCODE -ne 0) { throw $check }
$repairedText = & $Cli text $repairedPath | Out-String
if ($LASTEXITCODE -ne 0 -or $repair[0].result[0].pages -ne 3 -or $repair[1].result[0].title -cne 'Caderno de revisão' -or
    ($repair[1].result[0].repairs -join ' ') -notmatch 'rebuilt cross-reference' -or
    $repairedText -notmatch '(?s)Pagina 1 de 1.*Folha BETA.*Folha GAMA') { throw 'O reparo não recuperou as três páginas e o título.' }
'Tabela de referências reconstruída com registro do reparo e três páginas recuperadas em cópia validada pelo qpdf'
