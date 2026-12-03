$base = Join-Path $Folder 'texto.pdf'
$page = (& $qpdf --json --json-key=pages $base | Out-String | ConvertFrom-Json).pages[0]
$art = "BT /F1 16 Tf 40 700 Td (Cliente: __________________) Tj 0 -55 Td (Cidade: __________________) Tj ET"
$objects = @{}
$objects['obj:'+$page.contents[0]] = @{stream=@{dict=@{};data=[Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes($art))}}
$changes = Join-Path $Folder 'ficha-modelo.json'
[IO.File]::WriteAllText($changes,(@{qpdf=@(@{jsonversion=2},$objects)} | ConvertTo-Json -Depth 12))
$model = Join-Path $Folder 'ficha-modelo.pdf'
& $qpdf $base "--update-from-json=$changes" $model
if ($LASTEXITCODE) {throw 'Não foi possível montar a ficha de inscrição.'}
$scan = Run-Steps @(
    @{tool='doc_open';args=@{path='ficha-modelo.pdf'}}
    @{tool='form_detect_fields';args=@{doc=1;add=$false}}
    @{tool='form_fields';args=@{doc=1}}
    @{tool='form_detect_fields';args=@{doc=1;add=$true}}
    @{tool='form_fields';args=@{doc=1}}
    @{tool='edit_undo';args=@{doc=1}}
    @{tool='form_fields';args=@{doc=1}}
    @{tool='edit_redo';args=@{doc=1}}
    @{tool='doc_save';args=@{doc=1;path='ficha-com-campos.pdf'}}
)
$found = $scan[4].result[0].fields
if ($found.Count -ne 2 -or $scan[2].result[0].fields.Count -ne 0 -or $scan[6].result[0].fields.Count -ne 0 -or
    @($found | Where-Object name -ceq Cliente).Count -ne 1 -or @($found | Where-Object name -ceq Cidade).Count -ne 1) {
    throw "Detecção de campos divergente dos rótulos da ficha: $($found.name -join ', ')."
}
Add-Type -AssemblyName System.Drawing
$imageFile = Join-Path $Folder 'foto-cadastro.png'
$photo = [Drawing.Bitmap]::new(32,20)
try {
    $graphics = [Drawing.Graphics]::FromImage($photo)
    try { $graphics.Clear([Drawing.Color]::Magenta) } finally { $graphics.Dispose() }
    $photo.Save($imageFile,[Drawing.Imaging.ImageFormat]::Png)
} finally { $photo.Dispose() }
$edited = Run-Steps @(
    @{tool='doc_open';args=@{path='ficha-com-campos.pdf'}}
    @{tool='form_set_props';args=@{doc=1;field='Cliente';name='NomeCivil';required=$true;rect=@(92,110,330,138)}}
    @{tool='form_add_field';args=@{doc=1;type='checkbox';name='Aceite';page=1;rect=@(70,320,92,342)}}
    @{tool='form_set_props';args=@{doc=1;field='Aceite';check_style='star'}}
    @{tool='form_add_field';args=@{doc=1;type='image';name='Retrato';page=1;rect=@(100,230,228,310)}}
    @{tool='form_set_image';args=@{doc=1;field='Retrato';path='foto-cadastro.png'}}
    @{tool='form_fill';args=@{doc=1;values=@{NomeCivil='Lia';Cidade='Limeira';Aceite=$true}}}
    @{tool='form_set_props';args=@{doc=1;field='NomeCivil';locked=$true}}
    @{tool='doc_save';args=@{doc=1;path='inscricao-preenchida.pdf'}}
    @{tool='doc_open';args=@{path='inscricao-preenchida.pdf'}}
    @{tool='form_fields';args=@{doc=2}}
)
$fields = $edited[-1].result[0].fields
$client = $fields | Where-Object name -ceq NomeCivil
if ($fields.Count -ne 4 -or $client.value -cne 'Lia' -or !$client.required -or
    ($fields | Where-Object name -ceq Cidade).value -cne 'Limeira') {throw 'As propriedades ou as respostas mudaram ao reabrir a inscrição.'}
$file = Join-Path $Folder 'inscricao-preenchida.pdf'
$data = (& $qpdf --json --json-key=acroform --json-key=qpdf $file | Out-String | ConvertFrom-Json)
$id = ($data.acroform.fields | Where-Object fullname -ceq NomeCivil).annotation.object
$key = 'obj:'+$id
$rect = $data.qpdf[1].$key.value.'/Rect'
if (($data.qpdf[1].$key.value.'/F' -band 128) -ne 128 -or $rect.Count -ne 4 -or [Math]::Abs($rect[0]-92) -gt 0.01 -or [Math]::Abs($rect[2]-330) -gt 0.01 -or
    [Math]::Abs($rect[3]-$rect[1]-28) -gt 0.01) {throw 'O retângulo do campo mudou no PDF publicado.'}
$check = ($data.acroform.fields | Where-Object fullname -ceq Aceite).annotation
$checkKey = 'obj:'+$check.object
if ($data.qpdf[1].$checkKey.value.'/MK'.'/CA' -cne 'u:H') {throw 'A caixa de seleção perdeu a estrela.'}
$png = Join-Path $Folder 'foto-publicada.png'
& $Cli render $file --page 1 --dpi 72 --out $png
if ($LASTEXITCODE) {throw 'Falha ao abrir a página com o retrato.'}
$render = [Drawing.Bitmap]::new($png)
try {
    $pixel = $render.GetPixel(160,270)
    if ($pixel.R -lt 245 -or $pixel.B -lt 245 -or $pixel.G -gt 10) {throw 'O retrato não apareceu no campo do PDF publicado.'}
} finally { $render.Dispose() }
$actions = Run-Steps @(
    @{tool='doc_open';args=@{path='inscricao-preenchida.pdf'}}
    @{tool='form_add_field';args=@{doc=1;type='button';name='Controles';caption='Mostrar detalhes';page=1;rect=@(250,320,390,350)}}
    @{tool='form_set_actions';args=@{doc=1;field='Controles';actions=@(
        @{trigger='mouse_up';show=@('Cidade')}
        @{trigger='mouse_down';hide=@('Retrato','Aceite')}
        @{trigger='mouse_enter';page=1}
        @{trigger='mouse_exit';menu='FirstPage'}
        @{trigger='on_focus';reset=@('Cidade')}
        @{trigger='on_blur';menu='LastPage'}
    )}}
    @{tool='edit_undo';args=@{doc=1}}
    @{tool='form_actions';args=@{doc=1;field='Controles'}}
    @{tool='edit_redo';args=@{doc=1}}
    @{tool='doc_save';args=@{doc=1;path='controles-da-inscricao.pdf'}}
    @{tool='doc_open';args=@{path='controles-da-inscricao.pdf'}}
    @{tool='form_actions';args=@{doc=2;field='Controles'}}
)
if ($actions[4].result[0].actions.Count -ne 0 -or $actions[-1].result[0].actions.Count -ne 6) {
    throw 'As ações não foram restauradas ao refazer ou reabrir o PDF.'
}
$published = Join-Path $Folder 'controles-da-inscricao.pdf'
$data = (& $qpdf --json --json-key=acroform --json-key=qpdf $published | Out-String | ConvertFrom-Json)
$widget = ($data.acroform.fields | Where-Object fullname -ceq Controles).annotation.object
$dictionary = $data.qpdf[1].('obj:' + $widget).value
function Resolve-FormEntry($value) {
    if ($value -is [string] -and $value -match '^\d+ \d+ R$') { return $data.qpdf[1].('obj:' + $value).value }
    return $value
}
$events = Resolve-FormEntry $dictionary.'/AA'
$show = Resolve-FormEntry $events.'/U'
if (!$show) { $show = Resolve-FormEntry $dictionary.'/A' }
$hide = Resolve-FormEntry $events.'/D'
$reset = Resolve-FormEntry $events.'/Fo'
if ($show.'/S' -cne '/Hide' -or $show.'/H' -ne $false -or (@($show.'/T') -join ',') -cne 'u:Cidade' -or
    $hide.'/S' -cne '/Hide' -or $hide.'/H' -eq $false -or (@($hide.'/T') -join ',') -cne 'u:Retrato,u:Aceite' -or
    $reset.'/S' -cne '/ResetForm' -or (@($reset.'/Fields') -join ',') -cne 'u:Cidade' -or
    (Resolve-FormEntry $events.'/E').'/S' -cne '/GoTo' -or (Resolve-FormEntry $events.'/X').'/N' -cne '/FirstPage' -or
    (Resolve-FormEntry $events.'/Bl').'/N' -cne '/LastPage') {throw 'As ações associadas aos seis eventos do botão mudaram no PDF.'}
'Campos detectados pelos rótulos da ficha. Nome, posição, obrigatoriedade, bloqueio, marca de estrela e fotografia conferidos depois de salvar.'
