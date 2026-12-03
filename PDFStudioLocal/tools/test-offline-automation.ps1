$schema = @(& $Cli tools | Out-String | ConvertFrom-Json)
if ($schema.Count -eq 1 -and $schema[0] -is [array]) { $schema = $schema[0] }
$toolNames = @($schema | ForEach-Object { $_.name })
if ($LASTEXITCODE -ne 0 -or $toolNames.Count -ne (@($toolNames | Sort-Object -Unique)).Count -or
    ($schema | Where-Object { !$_.name -or $_.input_schema.type -ne 'object' })) {
    throw 'O catálogo de automação contém ferramentas repetidas ou sem esquema de argumentos.'
}
$registry = Run-Steps @(
    @{tool='command_list';args=@{}}
    @{tool='doc_open';args=@{path='caderno.pdf'}}
    @{tool='command_list';args=@{doc=1}}
    @{tool='command_list';args=@{doc=1;filter='rotate';enabled_only=$true}}
    @{tool='doc_close';args=@{doc=1}}
    @{tool='command_list';args=@{enabled_only=$true}}
)
$homeCommands = @($registry[0].result[0].commands)
$commands = @($registry[2].result[0].commands)
$ids = @($commands | ForEach-Object { $_.id })
$shortcuts = @($commands | ForEach-Object { $_.shortcut } | Where-Object { $_ })
if ($ids.Count -lt 1 -or @($ids | Sort-Object -Unique).Count -ne $ids.Count -or
    @($shortcuts | Sort-Object -Unique).Count -ne $shortcuts.Count -or
    @($commands | Where-Object { !$_.id -or !$_.label -or ($_.tool -and ($_.tool -notin $toolNames -or $_.params.type -ne 'object')) }).Count) {
    throw 'O catálogo de comandos contém identificador ou atalho duplicado, nome ausente ou ferramenta sem esquema.'
}
$rotate = @($registry[3].result[0].commands | Where-Object id -eq 'page.rotate')
if ($rotate.Count -ne 1 -or $rotate[0].tool -ne 'page_rotate' -or $rotate[0].menu -ne 'Pages' -or
    !($commands | Where-Object { $_.id -eq 'file.open' -and $_.shortcut -eq 'Ctrl+O' -and $_.tool -eq 'doc_open' }) -or
    ($homeCommands | Where-Object { $_.id -eq 'page.rotate' -and $_.enabled }) -or
    ($registry[5].result[0].commands | Where-Object id -eq 'page.rotate')) {
    throw 'O catálogo não refletiu o menu, o atalho ou a disponibilidade do comando ao abrir e fechar o PDF.'
}
'Comandos, menus, atalhos e esquemas das ferramentas locais conferidos com o arquivo aberto e fechado'
$sourceDoc = Join-Path $Folder 'caderno.pdf'
$editedDoc = Join-Path $Folder 'caderno-cli.pdf'
$combinedDoc = Join-Path $Folder 'uniao-cli.pdf'
$extractDoc = Join-Path $Folder 'selecao-cli.pdf'
$splitDir = Join-Path $Folder 'partes-cli'
& $Cli edit $sourceDoc --out $editedDoc --title 'Revisao CLI' --rotate '1:90' | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Falha na edição por linha de comando.' }
& $Cli combine $editedDoc (Join-Path $Folder 'texto.pdf') --out $combinedDoc | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Falha na combinação por linha de comando.' }
& $Cli extract $combinedDoc --pages '3,2,1' --out $extractDoc | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Falha na extração por linha de comando.' }
& $Cli split $extractDoc --before '2' --out-dir $splitDir | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Falha na divisão antes da segunda página.' }
$parts = @(Get-ChildItem -LiteralPath $splitDir -Filter '*.pdf' | Sort-Object Name)
if ($parts.Count -ne 2) { throw 'O número de divisões da cópia exportada está incorreto.' }
$firstText = & $Cli text $parts[0].FullName | Out-String
$otherText = & $Cli text $parts[1].FullName | Out-String
$properties = & $Cli info $editedDoc | Out-String | ConvertFrom-Json
$previewPath = Join-Path $Folder 'pagina-cli.png'
& $Cli render $editedDoc --page 1 --dpi 72 --out $previewPath | Out-Null
$header = [IO.File]::ReadAllBytes($previewPath)
if ($LASTEXITCODE -ne 0 -or $properties.title -cne 'Revisao CLI' -or $properties.pages -ne 3 -or
    $firstText -notmatch 'Folha GAMA' -or $otherText -notmatch '(?s)Folha BETA.*Pagina 1 de 1' -or
    [BitConverter]::ToString($header,0,8) -ne '89-50-4E-47-0D-0A-1A-0A') {
    throw 'A inspeção, a imagem ou a ordem das páginas divergiram após edição e divisão pela CLI.'
}
'Inspeção, renderização PNG, edição, combinação, extração e divisão antes da página escolhida pela linha de comando incluída'

$readRoot = (New-Item -ItemType Directory -Path (Join-Path $Folder 'leitura-mcp')).FullName
$writeRoot = (New-Item -ItemType Directory -Path (Join-Path $Folder 'saidas-mcp')).FullName
$readCopy = Join-Path $readRoot 'caderno-cli.pdf'
$writeCopy = Join-Path $writeRoot 'revisao.pdf'
Copy-Item -LiteralPath $editedDoc -Destination $readCopy
$readHash = (Get-FileHash -LiteralPath $readCopy).Hash
$calls = @(
    @{id=1;method='initialize';params=@{protocolVersion='2025-06-18';capabilities=@{};clientInfo=@{name='pdfstudio-local-test';version='1'}}}
    @{method='notifications/initialized'}
    @{id=2;method='tools/list';params=@{}}
    @{id=3;method='tools/call';params=@{name='doc_open';arguments=@{path=$readCopy}}}
    @{id=4;method='tools/call';params=@{name='doc_info';arguments=@{doc=1}}}
    @{id=5;method='resources/list';params=@{}}
    @{id=6;method='resources/templates/list';params=@{}}
    @{id=7;method='resources/read';params=@{uri='pdfcraft://doc/1/page/2/text'}}
    @{id=8;method='resources/read';params=@{uri='pdfcraft://doc/1/page/2/image?dpi=36'}}
    @{id=9;method='tools/call';params=@{name='doc_set_info';arguments=@{doc=1;key='Title';value='Revisão autorizada'}}}
    @{id=10;method='tools/call';params=@{name='doc_save';arguments=@{doc=1;path=$readCopy}}}
    @{id=11;method='tools/call';params=@{name='doc_save';arguments=@{doc=1;path=$writeCopy}}}
    @{id=12;method='tools/call';params=@{name='doc_open';arguments=@{path=$editedDoc}}}
)
$serverInfo = New-Object Diagnostics.ProcessStartInfo
$serverInfo.FileName = $Cli
$serverInfo.Arguments = 'mcp --root "' + $Folder + '" --automation-read-root "' + $readRoot + '" --automation-write-root "' + $writeRoot + '"'
$serverInfo.UseShellExecute = $false
$serverInfo.CreateNoWindow = $true
$serverInfo.RedirectStandardInput = $serverInfo.RedirectStandardOutput = $serverInfo.RedirectStandardError = $true
$inputEncodingBeforeLaunch = [Console]::InputEncoding
try {
    # .NET Framework creates and flushes its input writer when starting the child.
    # MCP messages are UTF-8 JSON lines, starting with the JSON object itself.
    [Console]::InputEncoding = [Text.UTF8Encoding]::new($false)
    $server = [Diagnostics.Process]::Start($serverInfo)
} finally { [Console]::InputEncoding = $inputEncodingBeforeLaunch }
$replies = @()
try {
    $stderr = $server.StandardError.ReadToEndAsync()
    foreach ($call in $calls) {
        $line = ConvertTo-Json -InputObject ($call + @{jsonrpc='2.0'}) -Depth 8 -Compress
        $bytes = [Text.Encoding]::UTF8.GetBytes($line + [char]10)
        $server.StandardInput.BaseStream.Write($bytes, 0, $bytes.Length)
        $server.StandardInput.BaseStream.Flush()
        if (!$call.ContainsKey('id')) { continue }
        $readLine = $server.StandardOutput.ReadLineAsync()
        if (!$readLine.Wait(30000) -or !$readLine.Result) { throw "O servidor MCP não respondeu a $($call.method)." }
        $message = $readLine.Result | ConvertFrom-Json
        if ($message.id -ne $call.id -or $message.error) { throw "Resposta inválida de $($call.method): $($readLine.Result)" }
        $replies += $message
    }
    $server.StandardInput.Close()
    if (!$server.WaitForExit(10000)) { throw 'O servidor MCP continuou aberto após concluir a sessão.' }
    if ($server.ExitCode -ne 0) { throw "Erro do servidor MCP: $($stderr.Result)" }
} finally {
    if (!$server.HasExited) { $server.Kill(); $server.WaitForExit() }
    $server.Dispose()
}
$toolsReply = ($replies | Where-Object id -eq 2).result.tools
$opened = ($replies | Where-Object id -eq 3).result
$read = ($replies | Where-Object id -eq 4).result
if ($replies.Count -ne @($calls | Where-Object { $_.ContainsKey('id') }).Count -or
    !($replies | Where-Object id -eq 1).result.capabilities.tools) { throw 'A negociação MCP não anunciou as ferramentas ou perdeu uma resposta.' }
if (Compare-Object ($toolNames | Sort-Object) (@($toolsReply | ForEach-Object { $_.name }) | Sort-Object)) { throw "Catálogo MCP diferente da CLI ($($toolsReply.Count) e $($toolNames.Count))." }
if ($opened.isError -or $opened.structuredContent.pages -ne 3) { throw "Falha ao abrir as três páginas pelo MCP: $($opened | ConvertTo-Json -Depth 4 -Compress)" }
if ($read.isError -or $read.structuredContent.title -cne 'Revisao CLI') { throw "Falha ao ler o título pelo MCP: $($read | ConvertTo-Json -Depth 4 -Compress)" }
'Catálogo de ferramentas, negociação MCP por entrada e saída padrão e leitura de um documento na mesma sessão local'
$listed = ($replies | Where-Object id -eq 5).result.resources
$templates = ($replies | Where-Object id -eq 6).result.resourceTemplates
$pageText = ($replies | Where-Object id -eq 7).result.contents[0]
$pageImage = ($replies | Where-Object id -eq 8).result.contents[0]
$referencePng = Join-Path $Folder 'pagina-2-36dpi.png'
& $Cli render $readCopy --page 2 --dpi 36 --out $referencePng | Out-Null
if ($LASTEXITCODE -ne 0 -or $listed.uri -notcontains 'pdfcraft://doc/1/page/2/image' -or
    $templates.mimeType -notcontains 'image/png' -or $pageText.mimeType -ne 'text/plain' -or $pageText.text -cne 'Folha BETA' -or
    $pageImage.mimeType -ne 'image/png' -or $pageImage.blob -cne [Convert]::ToBase64String([IO.File]::ReadAllBytes($referencePng))) {
    throw 'O recurso de página não corresponde ao texto e aos pixels do PDF aberto.'
}
'Recursos MCP enumerados e lidos. A página 2 devolveu o texto esperado e a mesma imagem PNG que a renderização local a 36 dpi.'
$deniedWrite = ($replies | Where-Object id -eq 10).result
$allowedWrite = ($replies | Where-Object id -eq 11).result
$deniedRead = ($replies | Where-Object id -eq 12).result
if (!$deniedWrite.isError -or $allowedWrite.isError -or !$deniedRead.isError -or
    (Get-FileHash -LiteralPath $readCopy).Hash -ne $readHash -or !(Test-Path -LiteralPath $writeCopy)) {
    throw 'As pastas de leitura e de gravação da sessão não foram respeitadas.'
}
$savedCopy = & $Cli info $writeCopy | Out-String | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or $savedCopy.title -cne 'Revisão autorizada') { throw 'A cópia gravada na pasta de saída perdeu a edição.' }
'O documento da pasta de leitura ficou intacto. A cópia revisada foi gravada apenas na pasta de saída e uma origem fora da pasta de leitura foi recusada.'
