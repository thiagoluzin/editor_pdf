# Exercita o organizador com o mesmo PDF utilizado nas outras provas offline.
$pageResults = Run-Steps @(
    @{tool='doc_open';args=@{path='texto.pdf'}}
    @{tool='page_insert_blank';args=@{doc=1;at=2;width=360;height=240}}
    @{tool='page_add_text';args=@{doc=1;page=2;at=@(40,48);text='Folha BETA';size=16}}
    @{tool='page_insert_blank';args=@{doc=1;at=3;width=280;height=240}}
    @{tool='page_add_text';args=@{doc=1;page=3;at=@(40,48);text='Folha GAMA';size=16}}
    @{tool='doc_set_info';args=@{doc=1;key='Title';value='Caderno de revisão'}}
    @{tool='doc_set_info';args=@{doc=1;key='Projeto';value='Órbita'}}
    @{tool='page_number';args=@{doc=1;from=2;to=3;style='lower-roman';prefix='Anexo ';start=1}}
    @{tool='page_set_box';args=@{doc=1;pages=@(2);box='trim';rect=@(10,10,330,220)}}
    @{tool='page_transition_set';args=@{doc=1;pages=@(2);style='Fade';duration=1.5;display=4}}
    @{tool='link_add';args=@{doc=1;page=1;rect=@(20,18,90,38);to_page=3;zoom='fit_width';visible=$true}}
    @{tool='doc_save';args=@{doc=1;path='caderno.pdf'}}
    @{tool='doc_open';args=@{path='caderno.pdf'}}
    @{tool='doc_info';args=@{doc=2}}
    @{tool='link_list';args=@{doc=2}}
    @{tool='page_duplicate';args=@{doc=2;pages=@(2);at=4}}
    @{tool='page_move';args=@{doc=2;pages=@(4);to=1}}
    @{tool='page_delete';args=@{doc=2;pages=@(3)}}
    @{tool='page_reverse';args=@{doc=2;pages=@(1,2,3)}}
    @{tool='doc_save';args=@{doc=2;path='caderno-reordenado.pdf'}}
    @{tool='doc_open';args=@{path='caderno-reordenado.pdf'}}
    @{tool='link_list';args=@{doc=3}}
    @{tool='page_extract';args=@{doc=3;pages=@(1,3);out='folhas-extraidas.pdf'}}
    @{tool='doc_split';args=@{doc=3;every=2;out_dir='partes'}}
)
$originalInfo = $pageResults[13].result[0]
$changedLink = $pageResults[21].result[0].links[0]
$originalLink = $pageResults[14].result[0].links[0]
if ($originalInfo.title -cne 'Caderno de revisão' -or $originalInfo.custom[0].name -ne 'Projeto' -or
    $originalInfo.custom[0].value -cne 'Órbita' -or $originalInfo.pages[1].label -cne 'Anexo i' -or
    $originalInfo.pages[2].label -cne 'Anexo ii' -or $originalInfo.pages[1].width -ne 360 -or
    $originalInfo.transitions[0].page -ne 2 -or $originalInfo.transitions[0].style -ne 'Fade' -or
    $originalInfo.transitions[0].display -ne 4 -or $originalInfo.transitions[0].duration -ne 1.5) {
    throw 'Os metadados, a numeração romana ou as transições do caderno mudaram ao reabrir.'
}
'Título, propriedade personalizada, numeração com prefixo e transição entre páginas preservados'
if ($originalLink.page -ne 1 -or $originalLink.to_page -ne 3 -or $originalLink.zoom -ne 'fit_width' -or
    $changedLink.page -ne 2 -or $changedLink.to_page -ne 1 -or $changedLink.zoom -ne 'fit_width') {
    throw 'O link interno perdeu o destino ou o modo de zoom ao reorganizar o documento.'
}
'O link interno seguiu seu destino depois de duplicar, mover, excluir e inverter páginas'
$qpdf = Join-Path (Split-Path (Split-Path $Cli -Parent) -Parent) 'qpdf/qpdf.exe'
$caderno = Join-Path $Folder 'caderno.pdf'
$objects = & $qpdf --show-pages $caderno | Out-String
if ($LASTEXITCODE -ne 0 -or $objects -notmatch 'page 2:\s+(\d+) (\d+) R') { throw 'Não foi possível ler o objeto da segunda página.' }
$ref = "--show-object=$($Matches[1]),$($Matches[2])"
$dict = & $qpdf $ref $caderno | Out-String
if ($LASTEXITCODE -ne 0 -or $dict -notmatch '/TrimBox\s*\[\s*10\s+20\s+330\s+230\s*\]') {
    throw 'A caixa de corte não corresponde às coordenadas esperadas em pontos da página.'
}
'Caixa TrimBox do PDF conferida por outro leitor com as coordenadas solicitadas'
$extracted = & $Cli text (Join-Path $Folder 'folhas-extraidas.pdf') | Out-String
$pieces = $pageResults[23].result[0].files
$part1 = & $Cli text (Join-Path $Folder 'partes/caderno-reordenado-part1.pdf') | Out-String
$part2 = & $Cli text (Join-Path $Folder 'partes/caderno-reordenado-part2.pdf') | Out-String
if ($extracted -notmatch '(?s)Folha GAMA.*Folha BETA' -or $extracted.Contains('Pagina 1 de 1') -or
    $pieces.Count -ne 2 -or $pieces[0].last_page -ne 2 -or $pieces[1].first_page -ne 3 -or
    $part1 -notmatch '(?s)Folha GAMA.*Pagina 1 de 1' -or $part1.Contains('Folha BETA') -or $part2.Trim() -cne 'Folha BETA') {
    throw 'A extração ou a divisão em partes alterou o conteúdo ou a ordem das páginas.'
}
'Conteúdo e ordem das páginas conferidos nos PDFs extraídos e divididos'

$chapterSteps = Run-Steps @(
    @{tool='doc_open';args=@{path='caderno.pdf'}}
    @{tool='page_rotate';args=@{doc=1;pages=@(1,2,3);degrees=90;subset='even';orientation='landscape'}}
    @{tool='bookmark_add';args=@{doc=1;page=1;title='Entrada'}}
    @{tool='bookmark_add';args=@{doc=1;page=3;title='Conclusao'}}
    @{tool='bookmark_set_style';args=@{doc=1;path=@(2);color=@(0.25,0.5,0.75);bold=$true;italic=$true}}
    @{tool='link_edit';args=@{doc=1;page=1;index=1;url='https://example.org/anexo';visible=$true;color='#FF0000';width=3;highlight='outline'}}
    @{tool='doc_save';args=@{doc=1;path='capitulos.pdf'}}
    @{tool='doc_open';args=@{path='capitulos.pdf'}}
    @{tool='doc_info';args=@{doc=2}}
    @{tool='bookmark_list';args=@{doc=2}}
    @{tool='link_list';args=@{doc=2}}
    @{tool='doc_split';args=@{doc=2;bookmarks=$true;out_dir='capitulos'}}
)
$angles = @($chapterSteps[8].result[0].pages | ForEach-Object { $_.rotation })
if (($angles -join ',') -ne '0,90,0') { throw "Rotação de páginas por paridade e orientação inesperada: $angles." }
$chapter = @($chapterSteps[9].result[0].bookmarks | Where-Object title -eq 'Conclusao')
if ($chapter.Count -ne 1 -or !$chapter[0].bold -or !$chapter[0].italic -or $chapter[0].page -ne 3 -or
    [math]::Abs($chapter[0].color[0] - 0.25) -gt 0.01 -or [math]::Abs($chapter[0].color[2] - 0.75) -gt 0.01) {
    throw 'O marcador perdeu o destino, a cor ou o estilo.'
}
$firstChapter = & $Cli text (Join-Path $Folder 'capitulos/capitulos-Entrada.pdf') | Out-String
$lastChapter = & $Cli text (Join-Path $Folder 'capitulos/capitulos-Conclusao.pdf') | Out-String
if ($chapterSteps[11].result[0].files.Count -ne 2 -or $firstChapter -notmatch '(?s)Pagina 1 de 1.*Folha BETA' -or
    $firstChapter.Contains('Folha GAMA') -or $lastChapter.Trim() -cne 'Folha GAMA') { throw 'A divisão por marcadores perdeu um capítulo.' }
'Rotação só das páginas pares horizontais, cor e estilo dos marcadores e divisão do PDF por capítulos conferidos após a gravação'
$linkProperties = $chapterSteps[10].result[0].links[0]
$linkObjects = & $qpdf --json (Join-Path $Folder 'capitulos.pdf') | Out-String | ConvertFrom-Json
$linkDict = @($linkObjects.qpdf[1].PSObject.Properties.Value | ForEach-Object { $_.value } | Where-Object { $_.'/Subtype' -ceq '/Link' })
if ($linkProperties.url -cne 'https://example.org/anexo' -or !$linkProperties.visible -or $linkDict.Count -ne 1 -or
    $linkDict[0].'/H' -cne '/O' -or ($linkDict[0].'/C' -join ',') -ne '1,0,0' -or
    ($linkDict[0].'/BS'.'/W' -ne 3 -and @($linkDict[0].'/Border')[2] -ne 3)) { throw 'O endereço ou a aparência do link não foram gravados.' }
'Destino web, borda vermelha e realce de contorno de um link conferidos com um segundo leitor'
