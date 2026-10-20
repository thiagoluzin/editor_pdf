param([Parameter(Mandatory=$true)][string]$SeedRoot)
$ErrorActionPreference = 'Stop'
$lab = 'C:\PDFStudioLab'
New-Item $lab -ItemType Directory -Force | Out-Null
# FirstLogonCommands runs elevated. Exercise the per-user installer with the
# ordinary filtered user token instead of accidentally proving only admin use.
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal $identity
if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $acl = Get-Acl $lab
    $rule = New-Object Security.AccessControl.FileSystemAccessRule($identity.Name, 'Modify', 'ContainerInherit,ObjectInherit', 'None', 'Allow')
    $acl.SetAccessRule($rule)
    Set-Acl $lab $acl
    $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -SeedRoot `"$SeedRoot`""
    $user = New-ScheduledTaskPrincipal -UserId $identity.Name -LogonType Interactive -RunLevel Limited
    Register-ScheduledTask -TaskName 'PDFStudioOfflineQA' -Action $action -Principal $user -Force | Out-Null
    Start-ScheduledTask -TaskName 'PDFStudioOfflineQA'
    return
}
Start-Transcript -Path "$lab\qa.log" -Append
$serial = New-Object System.IO.Ports.SerialPort 'COM1',115200,'None',8,'One'
$serial.Open()
function Report([string]$name, $detail) {
    $line = @{ time = (Get-Date).ToString('o'); check = $name; detail = $detail } | ConvertTo-Json -Compress -Depth 5
    Add-Content "$lab\results.jsonl" $line
    $serial.WriteLine($line)
    Write-Output $line
}
function Assert([bool]$condition, [string]$name, $detail) {
    if (-not $condition) { throw "$name failed: $detail" }
    Report $name $detail
}
try {
    Report 'environment' (Get-CimInstance Win32_OperatingSystem | Select-Object Caption,Version,OSArchitecture)
    Assert (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) 'standard-user-token' $identity.Name
    Assert (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) 'no-sdk' 'dotnet not installed'
    $adapters = @(Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object HardwareInterface)
    Assert ($adapters.Count -eq 0) 'offline' 'No virtual network adapter attached'
    $installer = Join-Path $SeedRoot 'setup.exe'
    Report 'installer-sha256' (Get-FileHash $installer -Algorithm SHA256).Hash
    $arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /TASKS=desktopicon /LOG=$lab\install.log"
    $setup = Start-Process $installer -ArgumentList $arguments -PassThru -Wait
    Assert ($setup.ExitCode -eq 0) 'install' $setup.ExitCode
    $app = Join-Path $env:LOCALAPPDATA 'Programs\PDFStudioLocal'
    $expected = Get-Content (Join-Path $SeedRoot 'manifest.json') -Raw | ConvertFrom-Json
    foreach ($file in $expected) {
        $installed = Join-Path $app $file.path
        Assert ((Test-Path $installed) -and ((Get-FileHash $installed -Algorithm SHA256).Hash -eq $file.sha256)) 'file-integrity' $file.path
    }
    $desktop = Join-Path ([Environment]::GetFolderPath('Desktop')) 'PDFStudioLocal.lnk'
    $menu = Join-Path ([Environment]::GetFolderPath('Programs')) 'PDFStudioLocal\PDFStudioLocal.lnk'
    Assert ((Test-Path $desktop) -and (Test-Path $menu)) 'shortcuts-created' @($desktop,$menu)
    $shell = New-Object -ComObject WScript.Shell
    Assert ($shell.CreateShortcut($desktop).TargetPath -eq (Join-Path $app 'PDFStudio.App.exe')) 'shortcut-target' $shell.CreateShortcut($desktop).TargetPath
    $exe = Join-Path $app 'PDFStudio.App.exe'
    Report 'app-version' (Get-Item $exe).VersionInfo.FileVersion
    Copy-Item (Join-Path $SeedRoot '*.pdf') $lab
    $process = Start-Process $exe -PassThru
    Start-Sleep -Seconds 30
    $process.Refresh()
    Assert (-not $process.HasExited) 'app-starts' $process.Id
    Assert ($process.MainWindowHandle -ne 0) 'app-window' $process.MainWindowTitle
    [void]$process.CloseMainWindow()
    if (-not $process.WaitForExit(30000)) { throw 'Application failed to close normally' }
    $document = Join-Path $app 'documento-do-usuario.pdf'
    Copy-Item "$lab\sample-01-texto-1pagina.pdf" $document
    $originalHash = (Get-FileHash $document).Hash
    $uninstall = Start-Process (Join-Path $app 'unins000.exe') -ArgumentList "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=$lab\uninstall.log" -PassThru -Wait
    Start-Sleep -Seconds 5
    Assert ($uninstall.ExitCode -eq 0) 'uninstall' $uninstall.ExitCode
    Assert (-not (Test-Path $exe)) 'executable-removed' $exe
    Assert ((Test-Path $document) -and (Get-FileHash $document).Hash -eq $originalHash) 'user-document-preserved' $originalHash
    Assert (-not (Test-Path $desktop) -and -not (Test-Path $menu)) 'shortcuts-removed' $true
    $previous = Join-Path $SeedRoot 'previous.exe'
    if (Test-Path $previous) {
        Report 'previous-installer-sha256' (Get-FileHash $previous).Hash
        $setup = Start-Process $previous -ArgumentList $arguments -PassThru -Wait
        Assert ($setup.ExitCode -eq 0) 'previous-version-install' $setup.ExitCode
        Report 'previous-app-version' (Get-Item $exe).VersionInfo.FileVersion
    }
    $setup = Start-Process $installer -ArgumentList $arguments -PassThru -Wait
    Assert ($setup.ExitCode -eq 0) 'reinstall' $setup.ExitCode
    Assert ((Get-FileHash $document).Hash -eq $originalHash) 'reinstall-preserves-document' $originalHash
    if (Test-Path $previous) {
        $uninstall = Start-Process (Join-Path $app 'unins000.exe') -ArgumentList "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=$lab\rollback-uninstall.log" -PassThru -Wait
        Start-Sleep -Seconds 5
        Assert ($uninstall.ExitCode -eq 0) 'rollback-uninstall' $uninstall.ExitCode
        $setup = Start-Process $previous -ArgumentList $arguments -PassThru -Wait
        Assert ($setup.ExitCode -eq 0) 'rollback-install' $setup.ExitCode
        Assert ((Get-FileHash $document).Hash -eq $originalHash) 'rollback-preserves-document' $originalHash
        $process = Start-Process $exe -PassThru
        Start-Sleep -Seconds 30
        $process.Refresh()
        Assert (-not $process.HasExited -and $process.MainWindowHandle -ne 0) 'rollback-app-starts' (Get-Item $exe).VersionInfo.FileVersion
        [void]$process.CloseMainWindow()
        if (-not $process.WaitForExit(30000)) { throw 'Previous application failed to close normally' }
        $setup = Start-Process $installer -ArgumentList $arguments -PassThru -Wait
        Assert ($setup.ExitCode -eq 0) 'restore-current-version' $setup.ExitCode
    }
    Report 'AUTOMATED-QA-PASSED' 'Ready for manual UI checks'
    Start-Process $exe -ArgumentList "$lab\sample-02-texto-3paginas.pdf"
} catch {
    Report 'QA-FAILED' ($_ | Out-String)
    exit 1
} finally {
    $serial.Close()
    Stop-Transcript
}
