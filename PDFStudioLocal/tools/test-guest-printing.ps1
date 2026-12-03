# Executado apenas pelo verificador dentro do Windows Sandbox descartável.
param([string]$Cli, [string]$Editor, [string]$Folder)
$ErrorActionPreference = 'Stop'
if ($env:USERNAME -ne 'WDAGUtilityAccount' -or !(Test-Path 'C:\PDFStudioEntrada\verify.ps1')) {
    throw 'O ensaio de fila virtual precisa do Windows Sandbox do instalador.'
}
Start-Service Spooler
$driverName = 'Microsoft Print To PDF'
if (!(Get-PrinterDriver -Name $driverName -ErrorAction SilentlyContinue)) {
    $store = Join-Path $env:windir 'System32\DriverStore\FileRepository'
    $inf = Get-ChildItem "$store\prnms009.inf_*\prnms009.inf" -ErrorAction SilentlyContinue | Select-Object -First 1
    if (!$inf) {
        $testDriver = 'C:\PDFStudioEntrada\print-driver\prnms009.inf'
        if (Test-Path -LiteralPath $testDriver) {
            & pnputil.exe /add-driver $testDriver | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "O Windows recusou o driver de impressão virtual ($LASTEXITCODE)." }
        } else {
            Enable-WindowsOptionalFeature -Online -FeatureName Printing-PrintToPDFServices-Features -All -NoRestart | Out-Null
        }
        $inf = Get-ChildItem "$store\prnms009.inf_*\prnms009.inf" -ErrorAction SilentlyContinue | Select-Object -First 1
    }
    if (!(Get-PrinterDriver -Name $driverName -ErrorAction SilentlyContinue)) {
        if (!$inf) { throw 'O Windows convidado não contém o componente Microsoft Print to PDF.' }
        Add-PrinterDriver -Name $driverName -InfPath $inf.FullName
    }
}
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$shell = New-Object -ComObject WScript.Shell
$network = New-Object -ComObject WScript.Network
function Find-Control($process, $property, [string[]]$values, $parent = $null) {
    $limit = [DateTime]::UtcNow.AddSeconds(40)
    do {
        if ($process.HasExited) { throw 'A janela do editor encerrou durante a impressão.' }
        $roots = if ($parent) { @($parent) } else {
            [Windows.Automation.AutomationElement]::RootElement.FindAll('Children',
                [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id))
        }
        foreach ($root in $roots) {
            foreach ($value in $values) {
                $found = $root.FindFirst('Subtree', [Windows.Automation.PropertyCondition]::new($property, $value))
                if ($found -and $found.Current.IsEnabled) { return $found }
            }
        }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $limit)
    throw "Controle de impressão indisponível: $($values -join ', ')."
}
function Press-Control($control) {
    $control.SetFocus()
    $shell.SendKeys('{ENTER}')
}
function Set-TextControl($control, [string]$text) {
    $control.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($text)
}
function Send-TestPrint([string]$mode, [string]$printer, [string]$source) {
    $network.SetDefaultPrinter($printer)
    $process = Start-Process -FilePath $Editor -ArgumentList ('"{0}"' -f $source) -PassThru
    $byName = [Windows.Automation.AutomationElement]::NameProperty
    $byId = [Windows.Automation.AutomationElement]::AutomationIdProperty
    try {
        $menu = Find-Control $process $byName 'Arquivo'
        $menu.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        Press-Control (Find-Control $process $byName 'Montagem e prévia de impressão…')
        $dialog = Find-Control $process $byName 'Montagem e prévia de impressão'
        $null = Find-Control $process $byName 'Prévia das folhas pronta.' $dialog
        $pages = Find-Control $process $byId 'Pages' $dialog
        if ($mode -eq 'windows') {
            Set-TextControl $pages '3'
            Press-Control (Find-Control $process $byName 'Imprimir com opções do Windows…' $dialog)
            # A caixa nativa tem seu próprio HWND e um botão padrão de impressão.
            $limit = [DateTime]::UtcNow.AddSeconds(40)
            do {
                $windows = [Windows.Automation.AutomationElement]::RootElement.FindAll('Children',
                    [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id))
                $native = $windows | Where-Object { $_.Current.Name -in 'Print','Imprimir','Impressão' } | Select-Object -First 1
                if ($native) { break }
                Start-Sleep -Milliseconds 200
            } while ([DateTime]::UtcNow -lt $limit)
            if (!$native) { throw 'A caixa de impressão do Windows não abriu.' }
            $button = $native.FindFirst('Descendants',[Windows.Automation.PropertyCondition]::new($byId,'1'))
            if (!$button) {
                $button = $native.FindAll('Descendants',[Windows.Automation.PropertyCondition]::new(
                    [Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Button)) |
                    Where-Object { $_.Current.Name -in 'Print','Imprimir' } | Select-Object -First 1
            }
            if (!$button) { throw 'O botão de impressão do Windows não está disponível.' }
            Press-Control $button
        } else {
            Set-TextControl $pages '2-3'
            Set-TextControl (Find-Control $process $byId 'Copies' $dialog) '2'
            if ($mode -eq 'separado') {
                (Find-Control $process $byId 'Collate' $dialog).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
            }
            Press-Control (Find-Control $process $byName 'Imprimir' $dialog)
        }
        $null = Find-Control $process $byName 'Trabalho enviado à impressora.' $dialog
    } finally {
        if (!$process.HasExited) { $null = $process.CloseMainWindow() }
        if (!$process.WaitForExit(3000)) { $process.Kill() }
        $process.Dispose()
    }
}
$source = Join-Path $Folder 'folhas-coloridas.pdf'
$psFile = Join-Path $Folder 'folhas-coloridas.ps'
@('%!PS', '<< /PageSize [280 350] >> setpagedevice', '1 0 0 setrgbcolor clippath fill showpage',
    '0 1 0 setrgbcolor clippath fill showpage', '0 0 1 setrgbcolor clippath fill showpage') | Set-Content -Encoding ASCII $psFile
$gs = Join-Path (Split-Path -Parent $Editor) 'native/ghostscript/bin/gswin64c.exe'
& $gs -q -dSAFER -dBATCH -dNOPAUSE -sDEVICE=pdfwrite "-sOutputFile=$source" -f $psFile
if ($LASTEXITCODE -ne 0) { throw 'Falha ao gerar as três folhas de teste.' }
foreach ($mode in 'agrupado','separado','windows') {
    $name = 'PDFStudio-QA-' + [guid]::NewGuid().ToString('N')
    $output = Join-Path $Folder ($name + '.pdf')
    Add-PrinterPort -Name $output
    try {
        Add-Printer -Name $name -DriverName $driverName -PortName $output
        try {
            $collate = $mode -eq 'agrupado'
            Send-TestPrint $mode $name $source
            $limit = (Get-Date).AddSeconds(60)
            do {
                Start-Sleep -Milliseconds 400
                $jobs = @(Get-PrintJob -PrinterName $name)
            } until (((Test-Path -LiteralPath $output) -and $jobs.Count -eq 0) -or (Get-Date) -gt $limit)
            if (!(Test-Path -LiteralPath $output)) { throw 'A fila virtual não recebeu o trabalho.' }
            $info = & $Cli info $output | Out-String | ConvertFrom-Json
            if ($mode -eq 'windows') {
                if ($LASTEXITCODE -ne 0 -or $info.pages -ne 1) { throw 'A impressão pelo Windows não respeitou o intervalo de folhas.' }
                $png = Join-Path $Folder 'folha-escolhida.png'
                & $Cli render $output --page 1 --dpi 72 --out $png | Out-Null
                if ($LASTEXITCODE -ne 0) { throw 'O leitor não conseguiu renderizar a folha impressa pelo Windows.' }
                Add-Type -AssemblyName System.Drawing
                $sheet = [Drawing.Bitmap]::FromFile($png)
                try { $pixel = $sheet.GetPixel([int]($sheet.Width/2),[int]($sheet.Height/2)) }
                finally { $sheet.Dispose() }
                if ($pixel.B -lt 180 -or $pixel.R -gt 50 -or $pixel.G -gt 50) { throw 'O Windows imprimiu outra página do documento.' }
                'Impressão pela caixa do Windows respeita a impressora e a folha escolhidas depois da montagem'
                continue
            }
            if ($LASTEXITCODE -ne 0 -or $info.pages -ne 4) { throw "O driver recebeu $($info.pages) páginas com duas cópias de duas folhas." }
            $hashes = foreach ($page in 1..4) {
                $png = Join-Path $Folder "$name-$page.png"
                & $Cli render $output --page $page --dpi 72 --out $png | Out-Null
                if ($LASTEXITCODE -ne 0) { throw 'Falha ao ler a folha impressa.' }
                (Get-FileHash -LiteralPath $png).Hash
            }
            if ($collate) {
                if ($hashes[0] -eq $hashes[1] -or $hashes[0] -ne $hashes[2] -or $hashes[1] -ne $hashes[3]) { throw 'As cópias agrupadas saíram fora de ordem.' }
            } elseif ($hashes[0] -ne $hashes[1] -or $hashes[2] -ne $hashes[3] -or $hashes[1] -eq $hashes[2]) {
                throw 'As cópias sem agrupamento saíram fora de ordem.'
            }
        } finally { Remove-Printer -Name $name -ErrorAction Continue }
    } finally { Get-PrinterPort -Name $output -ErrorAction SilentlyContinue | Remove-PrinterPort -ErrorAction Continue }
}
'Impressora virtual do Windows recebeu duas cópias de duas folhas, com e sem agrupamento'
