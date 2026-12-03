[CmdletBinding()]
param([switch]$Guest, [string]$Installer, [string]$ProbeDirectory)

$ErrorActionPreference = 'Stop'
if ($Guest) {
    [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
    $OutputEncoding = [Console]::OutputEncoding
    $inputFolder = 'C:\PDFStudioEntrada'
    $results = 'C:\PDFStudioResultados'
    $report = [ordered]@{ Passed = $false; Checks = @(); Error = $null }
    function Set-GuestPhase([string]$Phase) {
        [IO.File]::WriteAllText((Join-Path $results 'etapa.txt'), $Phase)
    }
    try {
        Set-GuestPhase 'Verificando o Windows limpo'
        $other = Get-ItemProperty 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*',
            'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*',
            'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
            Where-Object { $_.DisplayName -match '(Adobe Acrobat|Adobe Reader|PdfCraft)' }
        if ($other) { throw 'O sistema convidado já contém um dos editores de referência.' }
        $report.Checks += 'Ausência de Acrobat e PdfCraft instalados'
        $target = Join-Path $env:LOCALAPPDATA 'Programs\PDFStudioLocal'
        $choiceKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.pdf\UserChoice'
        $beforeChoice = (Get-ItemProperty -LiteralPath $choiceKey -ErrorAction SilentlyContinue).ProgId
        $progId = 'PDFStudioLocal.Document'
        $program = "HKCU:\Software\Classes\$progId"
        $uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PDFStudioLocal'
        if (Test-Path (Join-Path $target 'PDFStudio.App.exe')) { throw 'O editor já existia antes do teste de instalação limpa.' }
        Set-GuestPhase 'Instalando o editor e os componentes locais'
        $setup = Start-Process "$inputFolder\Setup.exe" -ArgumentList @('--silent', ('--target="{0}"' -f $target)) -PassThru -Wait -WindowStyle Hidden
        if ($setup.ExitCode -ne 0) { throw "Instalador encerrou com código $($setup.ExitCode)." }
        $open = (Get-Item -LiteralPath "$program\shell\open\command").GetValue('')
        $listed = (Get-Item -LiteralPath 'HKCU:\Software\Classes\.pdf\OpenWithProgids').GetValueNames()
        $registration = Get-ItemProperty -LiteralPath $uninstallKey
        $afterChoice = (Get-ItemProperty -LiteralPath $choiceKey -ErrorAction SilentlyContinue).ProgId
        if ($open -ne ('"{0}\PDFStudio.App.exe" "%1"' -f $target) -or $listed -notcontains $progId -or
            $registration.InstallLocation -ne $target -or $beforeChoice -ne $afterChoice) { throw 'Registro de abertura ou desinstalação inválido.' }
        $report.Checks += 'Disponível em Abrir com e em Aplicativos instalados, preservando a preferência de PDF do Windows'
        Set-GuestPhase 'Abrindo o editor pelo executável instalado'
        $app = Start-Process "$target\PDFStudio.App.exe" -ArgumentList "$inputFolder\vertical-cid.pdf" -PassThru
        $limit = (Get-Date).AddMinutes(2)
        do {
            Start-Sleep -Milliseconds 500
            $app.Refresh()
            if ($app.HasExited) { throw 'O editor encerrou durante a abertura do PDF.' }
        } until (($app.MainWindowHandle -ne 0 -and $app.Responding -and $app.MainWindowTitle -eq 'PDF Studio Local') -or (Get-Date) -gt $limit)
        if ($app.MainWindowHandle -eq 0 -or !$app.Responding -or $app.MainWindowTitle -ne 'PDF Studio Local') { throw 'A janela principal não abriu.' }
        $report.Checks += 'Janela principal aberta a partir de um PDF'
        $cli = "$target\native\pdfcraft-cli\pdfcraft-cli.exe"
        $info = & $cli info "$inputFolder\dynamic-form.pdf" | Out-String | ConvertFrom-Json
        if ($LASTEXITCODE -ne 0 -or $info.pages -ne 2 -or $info.fields -ne 1 -or $info.xfa -ne 'dynamic') { throw 'Falha no layout XFA.' }
        $report.Checks += 'Formulário XFA dinâmico com duas páginas e um campo'
        $job = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ("pdfstudio-proof-" + [guid]::NewGuid()))
        Push-Location $job.FullName
        try {
            $probe = "PDFStudio.Tests.Deployment"
            $injected = @("$probe.exe", "$probe.dll", "$probe.runtimeconfig.json", "$probe.deps.json")
            foreach ($file in $injected) {
                if (Test-Path -LiteralPath (Join-Path $target $file)) { throw "Arquivo do teste já presente no pacote: $file" }
            }
            try {
                foreach ($suffix in ".exe", ".dll") {
                    Copy-Item -LiteralPath (Join-Path $inputFolder ($probe + $suffix)) -Destination $target
                }
                foreach ($suffix in ".runtimeconfig.json", ".deps.json") {
                    Copy-Item -LiteralPath (Join-Path $target ("PDFStudio.App" + $suffix)) -Destination (Join-Path $target ($probe + $suffix))
                }
                $start = New-Object Diagnostics.ProcessStartInfo
                $start.FileName = Join-Path $target "$probe.exe"
                $start.Arguments = '"{0}" "{1}"' -f $inputFolder, $job.FullName
                $start.UseShellExecute = $false
                $start.CreateNoWindow = $true
                $start.RedirectStandardOutput = $true
                $start.RedirectStandardError = $true
                $start.EnvironmentVariables['PDFSTUDIO_QA_GUEST_ONLY'] = '1'
                $start.StandardOutputEncoding = [Text.Encoding]::UTF8
                $start.StandardErrorEncoding = [Text.Encoding]::UTF8
                Set-GuestPhase 'Conferindo os fluxos no programa instalado'
                $runner = [Diagnostics.Process]::Start($start)
                try {
                    $stdout = $runner.StandardOutput.ReadToEndAsync()
                    $stderr = $runner.StandardError.ReadToEndAsync()
                    if (!$runner.WaitForExit(360000)) { throw "O teste do aplicativo excedeu seis minutos." }
                    if ($stdout.Wait(3000)) { $report.Checks += @($stdout.Result -split '\r?\n' | Where-Object { $_ }) }
                    if ($runner.ExitCode -ne 0) {
                        $failure = Join-Path $job.FullName 'deployment-error.txt'
                        if (Test-Path -LiteralPath $failure) { throw [IO.File]::ReadAllText($failure) }
                        $detail = if ($stderr.Wait(3000)) { $stderr.Result }
                        throw ("Teste encerrou com código {0}. {1}" -f $runner.ExitCode, $detail)
                    }
                } finally { $runner.Dispose() }
                Set-GuestPhase 'Conferindo edição, tarjas, comentários e formulários'
                $report.Checks += @(& "$inputFolder\test-offline-content.ps1" -Cli $cli -Sample "$inputFolder\texto.pdf" -Folder $job.FullName)
                Set-GuestPhase 'Recuperando uma edição com senha após encerrar o editor'
                $report.Checks += @(& "$inputFolder\test-guest-protected-recovery.ps1" -Cli $cli -Sample "$inputFolder\texto.pdf" -Folder $job.FullName)
                Set-GuestPhase 'Conferindo a impressão em uma fila virtual do Windows'
                $report.Checks += @(& "$inputFolder\test-guest-printing.ps1" -Cli $cli -Editor "$target\PDFStudio.App.exe" -Folder $job.FullName)
            } finally {
                foreach ($file in $injected) {
                    $candidate = Join-Path $target $file
                    if (Test-Path -LiteralPath $candidate) { Remove-Item -LiteralPath $candidate -Force }
                }
            }
            Copy-Item "$inputFolder\dynamic-form.pdf" 'form.pdf'
            $steps = @(
                @{tool='doc_open';args=@{path='form.pdf'}}
                @{tool='form_fill';args=@{doc=1;values=@{cliente='Revisado'}}}
                @{tool='doc_save';args=@{doc=1;path='salvo.pdf'}}
            )
            $steps | ConvertTo-Json -Depth 6 | Set-Content -Encoding ASCII 'preencher.json'
            $filled = & $cli run --script 'preencher.json' --root $job.FullName --report | Out-String | ConvertFrom-Json
            if ($LASTEXITCODE -ne 0 -or !$filled.ok) { throw 'Falha ao gravar o campo XFA.' }
            $steps = @(@{tool='doc_open';args=@{path='salvo.pdf'}}, @{tool='form_fields';args=@{doc=1}})
            $steps | ConvertTo-Json -Depth 6 | Set-Content -Encoding ASCII 'reabrir.json'
            $opened = & $cli run --script 'reabrir.json' --root $job.FullName --report | Out-String | ConvertFrom-Json
            if ($LASTEXITCODE -ne 0 -or !$opened.ok -or $opened.steps[1].result[0].fields[0].value -ne 'Revisado') {
                throw 'O valor gravado no campo XFA mudou ao reabrir.'
            }
            $report.Checks += 'Valor do campo XFA preservado ao reabrir'
            & "$target\native\ghostscript\bin\gswin64c.exe" -q -dSAFER -dBATCH -dNOPAUSE -sDEVICE=tiffsep -r150 '-sOutputFile=prova-%04d.tif' -f "$inputFolder\spot-process.pdf"
            if ($LASTEXITCODE -ne 0) { throw "O Ghostscript encerrou com código $LASTEXITCODE." }
            if (!(Test-Path -LiteralPath 'prova-0001(TintaEspecial).tif')) { throw 'A chapa da cor especial não foi gerada.' }
            $report.Checks += 'Exportação de chapas com cor especial'
            $profile = ([uri](Join-Path $job.FullName 'office-profile')).AbsoluteUri
            & "$target\native\libreoffice\program\soffice.com" "-env:UserInstallation=$profile" --headless --convert-to pdf --outdir $job.FullName "$inputFolder\nota.docx"
            if ($LASTEXITCODE -ne 0) { throw "O LibreOffice encerrou com código $LASTEXITCODE." }
            if (!(Test-Path 'nota.pdf')) { throw 'O LibreOffice não gerou o PDF do DOCX.' }
            $report.Checks += 'Conversão local de Word para PDF'
            $java = "$target\native\verapdf\jdk4py\java-runtime\bin\java.exe"
            $jar = "$target\native\verapdf\cli-1.30.4.jar"
            [xml]$validation = & $java -jar $jar --format xml -f 2b --maxfailuresdisplayed 1 "$inputFolder\spot-process.pdf" | Out-String
            $result = $validation.report.jobs.job.validationReport
            if ($result.profileName -notlike 'PDF/A-2b *' -or $result.isCompliant -ne 'false' -or
                !($result.details.rule | Where-Object status -eq 'failed')) { throw 'O validador não detectou as falhas do PDF de controle.' }
            $report.Checks += 'Validação PDF/A-2b com o Java e o veraPDF do instalador'
        } finally { Pop-Location }
        if (!$app.HasExited) {
            [void]$app.CloseMainWindow()
            if (!$app.WaitForExit(30000)) { throw 'A janela do PDF de teste não fechou.' }
        }
        $data = New-Item -ItemType Directory -Force (Join-Path $target 'native\pdfcraft-cli\PdfCraftData')
        $sentinel = Join-Path $data.FullName 'preservar-qa.txt'
        [IO.File]::WriteAllText($sentinel, 'Arquivo criado pelo usuário do teste')
        $uninstaller = Join-Path $target 'Desinstalar.exe'
        if ($registration.QuietUninstallString -ne ('"{0}" --uninstall --silent' -f $uninstaller)) { throw 'Comando de desinstalação incorreto.' }
        Set-GuestPhase 'Desinstalando e conferindo a preservação dos dados'
        $remove = Start-Process $uninstaller -ArgumentList @('--uninstall','--silent') -WindowStyle Hidden -Wait -PassThru
        if ($remove.ExitCode -ne 0 -or (Test-Path -LiteralPath (Join-Path $target 'PDFStudio.App.exe')) -or
            (Test-Path -LiteralPath $uninstallKey) -or (Test-Path -LiteralPath $program) -or (Test-Path -LiteralPath $uninstaller) -or
            [IO.File]::ReadAllText($sentinel) -ne 'Arquivo criado pelo usuário do teste') { throw 'A desinstalação não preservou os arquivos esperados.' }
        $report.Checks += 'Desinstalação remove o editor e preserva os dados locais do usuário'
        $report.Passed = $true
    } catch {
        $report.Error = $_.Exception.Message
        $events = Get-WinEvent -FilterHashtable @{
            LogName='Microsoft-Windows-CodeIntegrity/Operational'; Id=3033,3077; StartTime=(Get-Date).AddHours(-1)
        } -MaxEvents 10 -ErrorAction SilentlyContinue
        if ($events) {
            $report.CodeIntegrity = @($events | Select-Object Id,TimeCreated,Message)
        }
    }
    $temp = Join-Path $results 'report.tmp'
    $report | ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 $temp
    Move-Item -LiteralPath $temp -Destination (Join-Path $results 'report.json')
    exit
}

$launcher = Join-Path $env:SystemRoot 'System32\WindowsSandbox.exe'
if (!(Test-Path $launcher)) { throw 'Windows Sandbox indisponível. Verifique a ativação do recurso e a reinicialização pendente.' }
$project = Split-Path -Parent $PSScriptRoot
if (!$Installer) { $Installer = Join-Path (Split-Path -Parent $project) 'PDFStudioLocal-Setup.exe' }
$work = Join-Path ([IO.Path]::GetTempPath()) ('pdfstudio-clean-' + [guid]::NewGuid().ToString('N'))
$inputFolder = New-Item -ItemType Directory -Force (Join-Path $work 'entrada')
$results = New-Item -ItemType Directory -Force (Join-Path $work 'resultado')
Copy-Item -LiteralPath $Installer -Destination (Join-Path $inputFolder 'Setup.exe')
$guestEncoding = [Text.UTF8Encoding]::new($true)
[IO.File]::WriteAllText((Join-Path $inputFolder 'verify.ps1'), [IO.File]::ReadAllText($PSCommandPath), $guestEncoding)
$printingProof = 'test-guest-printing.ps1'
$pdfDriver = Get-PrinterDriver -Name 'Microsoft Print To PDF' -ErrorAction SilentlyContinue
if ($pdfDriver -and (Test-Path -LiteralPath $pdfDriver.InfPath)) {
    Copy-Item -LiteralPath (Split-Path -Parent $pdfDriver.InfPath) -Destination (Join-Path $inputFolder 'print-driver') -Recurse
}
[IO.File]::WriteAllText((Join-Path $inputFolder $printingProof), [IO.File]::ReadAllText((Join-Path $PSScriptRoot $printingProof)), $guestEncoding)
$recoveryProof = 'test-guest-protected-recovery.ps1'
[IO.File]::WriteAllText((Join-Path $inputFolder $recoveryProof), [IO.File]::ReadAllText((Join-Path $PSScriptRoot $recoveryProof)), $guestEncoding)
foreach ($area in 'content','pages','accessibility','structure','sanitization','images','optimizer','markings','forms','form-data','field-authoring','prepress','xfa','signatures','revisions','comments','comment-appearance','automation') {
    $scriptName = "test-offline-$area.ps1"
    [IO.File]::WriteAllText((Join-Path $inputFolder $scriptName), [IO.File]::ReadAllText((Join-Path $PSScriptRoot $scriptName)), $guestEncoding)
}
Copy-Item -LiteralPath (Join-Path $project 'tests/corpus/pdf/sample-01-texto-1pagina.pdf') -Destination (Join-Path $inputFolder 'texto.pdf')
$probeDir = Join-Path $project "tests/tools/PDFStudio.Tests.Deployment"
if (!$ProbeDirectory) {
    $dotnet = & (Join-Path $PSScriptRoot 'find-dotnet.ps1')
    & $dotnet build $probeDir -c Release -m:2
    if ($LASTEXITCODE -ne 0) { throw "Falha ao compilar o verificador de instalação." }
    $ProbeDirectory = Join-Path $probeDir "bin/Release/net10.0-windows/win-x64"
}
foreach ($suffix in ".exe", ".dll") {
    Copy-Item -LiteralPath (Join-Path $ProbeDirectory ("PDFStudio.Tests.Deployment" + $suffix)) -Destination $inputFolder.FullName
}
foreach ($name in 'vertical-cid.pdf','dynamic-form.pdf','spot-process.pdf','repeated-nested-forms.pdf',
    'repeated-nested-forms-expected.pdf','rfc3161-document.pdf','rotated-preflight-image.pdf','portfolio-schema.pdf','redaction-searchable.pdf',
    'reflow-scaled-form.pdf','utm-sirgas23s.jp2','form-button-states.pdf','form-private-font.pdf','arrange-text-image.pdf','inherited-crop-shared-paths.pdf') {
    Copy-Item -LiteralPath (Join-Path $project "tests/app/PDFStudio.Tests.App/Fixtures/$name") -Destination $inputFolder.FullName
}
Copy-Item -LiteralPath (Join-Path $project 'tests/corpus/office/nota.docx') -Destination $inputFolder.FullName
$config = Join-Path $work 'PDFStudio.wsb'
$read = [Security.SecurityElement]::Escape($inputFolder.FullName)
$write = [Security.SecurityElement]::Escape($results.FullName)
@"
<Configuration>
  <Networking>Disable</Networking><ClipboardRedirection>Disable</ClipboardRedirection><PrinterRedirection>Disable</PrinterRedirection>
  <MappedFolders>
    <MappedFolder><HostFolder>$read</HostFolder><SandboxFolder>C:\PDFStudioEntrada</SandboxFolder><ReadOnly>true</ReadOnly></MappedFolder>
    <MappedFolder><HostFolder>$write</HostFolder><SandboxFolder>C:\PDFStudioResultados</SandboxFolder><ReadOnly>false</ReadOnly></MappedFolder>
  </MappedFolders>
  <LogonCommand><Command>powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\PDFStudioEntrada\verify.ps1 -Guest</Command></LogonCommand>
</Configuration>
"@ | Set-Content -Encoding UTF8 $config
$wsb = Get-Command wsb.exe -ErrorAction SilentlyContinue
if ($wsb) {
    $live = & $wsb.Source list --raw | ConvertFrom-Json
    if ($LASTEXITCODE -eq 0 -and $live.WindowsSandboxEnvironments.Count -gt 0) {
        throw 'Já existe uma sessão do Windows Sandbox aberta. O Windows reutilizaria essa sessão sem montar o instalador deste teste.'
    }
}
$null = Start-Process $launcher -ArgumentList ('"{0}"' -f $config) -PassThru
$resultFile = Join-Path $results 'report.json'
Write-Output "Relatório da instalação limpa: $resultFile"
$limit = (Get-Date).AddMinutes(25)
$lastPhase = ''
$phasePath = Join-Path $results 'etapa.txt'
while (!(Test-Path -LiteralPath $resultFile)) {
    if (Test-Path -LiteralPath $phasePath) {
        $phase = Get-Content -LiteralPath $phasePath -Encoding UTF8 -Raw -ErrorAction SilentlyContinue
        if ($phase -and $phase -ne $lastPhase) {
            $lastPhase = $phase
            Write-Output $phase
            $limit = (Get-Date).AddMinutes(25)
        }
    }
    if ((Get-Date) -ge $limit) { throw "O Windows Sandbox não avançou por 25 minutos. Etapa '$lastPhase'. $work" }
    Start-Sleep -Seconds 3
}
$report = Get-Content $resultFile -Raw | ConvertFrom-Json
$closed = $false
if ($wsb) {
    # A área de resultados só está mapeada na instância que executou este ensaio.
    $live = & $wsb.Source list --raw | ConvertFrom-Json
    if ($LASTEXITCODE -eq 0 -and $live.WindowsSandboxEnvironments.Count -eq 1) {
        $instance = $live.WindowsSandboxEnvironments[0].Id
        $marker = "encerramento-$([guid]::NewGuid().ToString('N')).txt"
        $probe = "cmd.exe /d /c if exist C:\PDFStudioEntrada\verify.ps1 echo qa>C:\PDFStudioResultados\$marker"
        & $wsb.Source exec --id $instance -r ExistingLogin -c $probe --raw | Out-Null
        if ($LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath (Join-Path $results $marker))) {
            & $wsb.Source stop --id $instance --raw | Out-Null
            $closed = $LASTEXITCODE -eq 0
        }
    }
}
if ($closed) {
    Remove-Item -LiteralPath (Join-Path $inputFolder.FullName 'Setup.exe') -Force
}
$report.Checks
if (!$report.Passed) { throw $report.Error }
