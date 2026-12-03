[CmdletBinding()]
param([Parameter(Mandatory)][string]$Cli, [Parameter(Mandatory)][string]$Sample,
    [Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference = 'Stop'
$case = New-Item -ItemType Directory -Path (Join-Path $Folder ('recuperacao-' + [guid]::NewGuid().ToString('N')))
$engine = New-Item -ItemType Directory -Path (Join-Path $case.FullName 'editor')
$bundle = Split-Path -Parent $Cli
$qpdf = Join-Path (Split-Path -Parent $bundle) 'qpdf/qpdf.exe'
$exe = Join-Path $engine.FullName 'pdfcraft.exe'
Copy-Item -LiteralPath (Join-Path $bundle 'pdfcraft.exe') -Destination $exe
Copy-Item -LiteralPath (Join-Path $bundle 'portable.txt') -Destination $engine.FullName
$document = Join-Path $case.FullName 'contrato.pdf'
$reader = 'leitor-qa'
$owner = 'autor-qa'
& $qpdf --encrypt $reader $owner 256 --modify=none -- $Sample $document
if ($LASTEXITCODE -ne 0) { throw 'Falha ao preparar o contrato de teste.' }
$originalHash = (Get-FileHash -LiteralPath $document).Hash
$process = $null

function Start-TestEditor([string]$channel, [string]$path) {
    $arguments = '--new-window --control "{0}"' -f $channel
    if ($path) { $arguments += ' "{0}"' -f $path }
    Start-Process -FilePath $exe -ArgumentList $arguments -WorkingDirectory $engine.FullName -PassThru
}
function Stop-TestEditor {
    if ($process -and !$process.HasExited) {
        if ($process.MainModule.FileName -ne $exe) { throw 'O processo aberto não pertence ao ensaio.' }
        $process.Kill()
        if (!$process.WaitForExit(10000)) { throw 'O processo de teste não encerrou.' }
    }
}
function Invoke-Editor([string]$action, [string[]]$parameters = @()) {
    $raw = & $Cli ui --control $control $action @parameters | Out-String
    if ($LASTEXITCODE -ne 0) { throw "Falhou o comando de interface $action." }
    $reply = $raw | ConvertFrom-Json
    if ($reply.PSObject.Properties['result']) { return $reply.result }
    return $reply
}
function Wait-For([string]$stage, [scriptblock]$check, [int]$seconds = 75) {
    Write-Verbose $stage
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    do {
        if ($process.HasExited) { throw "O editor encerrou durante a etapa $stage." }
        $value = & $check
        if ($value) { return $value }
        Start-Sleep -Milliseconds 350
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Tempo esgotado durante a etapa $stage."
}
function Submit-Password([string]$key) {
    $null = Invoke-Editor 'type' @("text=$key")
    $null = Invoke-Editor 'key' @('key=Enter')
}
function Wait-ForPassword {
    $null = Wait-For 'solicitar a senha' {
        if (!(Test-Path -LiteralPath $control)) { return }
        (Invoke-Editor 'inspect' @('query=contrato')).widgets.Count -gt 0
    }
}
try {
    $control = Join-Path $case.FullName 'primeira.json'
    $process = Start-TestEditor $control $document
    Wait-ForPassword
    Submit-Password 'incorreta-qa'
    if ((Invoke-Editor 'state').documents.Count -ne 0) { throw 'O editor abriu o PDF com a senha incorreta.' }
    Submit-Password $reader
    $null = Wait-For 'abrir com a senha de leitura' { (Invoke-Editor 'state').documents.Count -eq 1 }
    $dismiss = Wait-For 'mostrar as restrições do proprietário ao leitor' {
        $widgets = (Invoke-Editor 'inspect').widgets
        if ($widgets | Where-Object { $_.label -match '^(Security settings|Configurações de segurança)$' }) {
            $widgets | Where-Object { $_.label -match "^(Don't show again|Não mostrar novamente)$" } | Select-Object -First 1
        }
    }
    $null = Invoke-Editor 'click' @("id=$($dismiss.id)")
    $null = Wait-For 'ocultar a barra de restrições' {
        @((Invoke-Editor 'inspect').widgets | Where-Object { $_.label -match "^(Don't show again|Não mostrar novamente)$" }).Count -eq 0
    }
    if ((Invoke-Editor 'state').documents[0].dirty) { throw 'O aviso de restrições alterou o PDF.' }
    Stop-TestEditor
    $process.Dispose()
    $control = Join-Path $case.FullName 'proprietario.json'
    $process = Start-TestEditor $control $document
    Wait-ForPassword
    Submit-Password $owner
    $null = Wait-For 'abrir com a senha do proprietário' { (Invoke-Editor 'state').documents.Count -eq 1 }
    $null = Invoke-Editor 'command' @('id=page.rotate')
    $null = Wait-For 'registrar a edição' { (Invoke-Editor 'state').documents[0].dirty }
    $recovery = Join-Path $engine.FullName 'PdfCraftData/Recovery'
    $snapshot = Wait-For 'gravar a recuperação criptografada' {
        if (!(Test-Path -LiteralPath $recovery)) { return }
        Get-ChildItem -LiteralPath $recovery -Filter '*.pdf' | Where-Object { Test-Path -LiteralPath ([IO.Path]::ChangeExtension($_.FullName, '.json')) } | Select-Object -First 1
    } 100
    $meta = Get-Content -LiteralPath ([IO.Path]::ChangeExtension($snapshot.FullName,'.json')) -Raw | ConvertFrom-Json
    if (!$meta.encrypted) { throw 'A recuperação não registrou a proteção.' }
    & $qpdf --requires-password $snapshot.FullName
    if ($LASTEXITCODE -ne 0) { throw 'O rascunho de recuperação pode ser aberto sem senha.' }
    $steps = @(@{tool='doc_open';args=@{path=$snapshot.Name;password=$reader}}, @{tool='doc_info';args=@{doc=1}})
    $script = Join-Path $case.FullName 'conferir.json'
    [IO.File]::WriteAllText($script,(ConvertTo-Json -InputObject $steps -Depth 6))
    $verified = & $Cli run --script $script --root $recovery --report | Out-String | ConvertFrom-Json
    $details = $verified.steps[1].result[0]
    if (!$verified.ok -or !$details.security.protected -or $details.security.method -notlike '*256*' -or $details.security.modify -or $details.pages[0].rotation -ne 90) {
        throw 'O rascunho perdeu a rotação, a senha ou as permissões.'
    }
    Stop-TestEditor
    $process.Dispose()
    $control = Join-Path $case.FullName 'segunda.json'
    $process = Start-TestEditor $control ''
    $button = Wait-For 'oferecer a recuperação' {
        if (!(Test-Path -LiteralPath $control)) { return }
        (Invoke-Editor 'inspect' @('query=rec')).widgets | Where-Object { $_.label -match '^(Recover|Recuperar)$' } | Select-Object -First 1
    }
    $null = Invoke-Editor 'click' @("id=$($button.id)")
    Wait-ForPassword
    if ((Invoke-Editor 'state').documents.Count -ne 0) { throw 'O editor restaurou o rascunho sem solicitar a senha.' }
    Submit-Password $owner
    $null = Wait-For 'reabrir a edição recuperada' {
        $docs = (Invoke-Editor 'state').documents
        $docs.Count -eq 1 -and $docs[0].dirty
    }
    if ((Get-FileHash -LiteralPath $document).Hash -ne $originalHash) { throw 'A recuperação alterou o arquivo original.' }
    'PDF com senha de leitura mostra na janela do documento as restrições impostas pelo proprietário'
    'PDF protegido recuperado após encerrar o editor com edição pendente, mantendo AES-256, permissões, rotação e original íntegro'
} finally {
    Stop-TestEditor
    if ($process) { $process.Dispose() }
}
