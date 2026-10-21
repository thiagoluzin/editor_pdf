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
    # Native command-line parsing consumes a trailing backslash before a quote
    # ("E:\" becomes E:"). A dot keeps the quoted drive root intact.
    $taskSeedRoot = $SeedRoot.TrimEnd('\') + '\.'
    $action = New-ScheduledTaskAction -Execute (Join-Path $PSHOME 'powershell.exe') -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -SeedRoot `"$taskSeedRoot`""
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
function Wait-AppWindow($process) {
    $deadline = (Get-Date).AddMinutes(5)
    do {
        Start-Sleep -Seconds 2
        $process.Refresh()
        if ($process.HasExited) { throw "Application exited before opening a window: $($process.ExitCode)" }
        if ($process.MainWindowHandle -ne 0) { return }
    } while ((Get-Date) -lt $deadline)
    throw 'Application did not create a window within five minutes'
}
function Assert-CurrentRevision([string]$stage) {
    foreach ($entry in @($expected | Where-Object { $_.path -match '^PDFStudio\.[^\\]+\.dll$' })) {
        Assert ((Get-FileHash (Join-Path $app $entry.path)).Hash -eq $entry.sha256) 'current-revision-file-integrity' @{stage=$stage;file=$entry.path}
    }
    Report 'current-revision-version' @{stage=$stage;version=(Get-Item $exe).VersionInfo.FileVersion}
}
try {
    Report 'environment' (Get-CimInstance Win32_OperatingSystem | Select-Object Caption,Version,OSArchitecture)
    Assert (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) 'standard-user-token' $identity.Name
    Assert (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) 'no-sdk' 'dotnet not installed'
    $adapters = @(Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object HardwareInterface)
    Assert ($adapters.Count -eq 0) 'offline' 'No virtual network adapter attached'
    $installer = Join-Path $SeedRoot 'setup.exe'
    Report 'installer-sha256' (Get-FileHash $installer -Algorithm SHA256).Hash
    $arguments = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /TASKS=desktopicon'
    $setup = Start-Process $installer -ArgumentList "$arguments /LOG=$lab\install-clean.log" -WindowStyle Hidden -PassThru -Wait
    Assert ($setup.ExitCode -eq 0) 'install' $setup.ExitCode
    $app = Join-Path $env:LOCALAPPDATA 'Programs\PDFStudioLocal'
    $expected = Get-Content (Join-Path $SeedRoot 'manifest.json') -Raw | ConvertFrom-Json
    foreach ($file in $expected) {
        $installed = Join-Path $app $file.path
        Assert ((Test-Path $installed) -and ((Get-FileHash $installed -Algorithm SHA256).Hash -eq $file.sha256)) 'file-integrity' $file.path
    }
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class LabNativeLoader {
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    public static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
    [DllImport("kernel32.dll", CharSet=CharSet.Ansi, ExactSpelling=true)]
    public static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("kernel32.dll")]
    public static extern bool FreeLibrary(IntPtr module);
}
'@
    foreach ($relative in @('onnxruntime.dll','OpenCvSharpExtern.dll','libSkiaSharp.dll','native\pdfium\pdfium.dll')) {
        $module = [LabNativeLoader]::LoadLibraryEx((Join-Path $app $relative), [IntPtr]::Zero, 0x900)
        $loadError = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
        Assert ($module -ne [IntPtr]::Zero) 'native-library-load' @{file=$relative;error=$loadError}
        try {
            if ($relative -eq 'onnxruntime.dll') {
                Assert ([LabNativeLoader]::GetProcAddress($module,'OrtGetApiBase') -ne [IntPtr]::Zero) 'onnx-api-present' $true
            }
        } finally { [void][LabNativeLoader]::FreeLibrary($module) }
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
    Wait-AppWindow $process
    $process.Refresh()
    Assert (-not $process.HasExited) 'app-starts' $process.Id
    Assert ($process.MainWindowHandle -ne 0) 'app-window' $process.MainWindowTitle
    [void]$process.CloseMainWindow()
    if (-not $process.WaitForExit(90000)) { throw 'Application failed to close normally' }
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
        $setup = Start-Process $previous -ArgumentList "$arguments /LOG=$lab\install-previous.log" -WindowStyle Hidden -PassThru -Wait
        Assert ($setup.ExitCode -eq 0) 'previous-version-install' $setup.ExitCode
        $previousVersion = (Get-Item $exe).VersionInfo.FileVersion
        Assert ($previousVersion.StartsWith('1.0.3')) 'previous-app-version' $previousVersion
    }
    $setup = Start-Process $installer -ArgumentList "$arguments /LOG=$lab\install-upgrade.log" -WindowStyle Hidden -PassThru -Wait
    Assert ($setup.ExitCode -eq 0) 'reinstall' $setup.ExitCode
    Assert-CurrentRevision 'upgrade'
    Assert ((Get-FileHash $document).Hash -eq $originalHash) 'reinstall-preserves-document' $originalHash
    if (Test-Path $previous) {
        $uninstall = Start-Process (Join-Path $app 'unins000.exe') -ArgumentList "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=$lab\rollback-uninstall.log" -PassThru -Wait
        Start-Sleep -Seconds 5
        Assert ($uninstall.ExitCode -eq 0) 'rollback-uninstall' $uninstall.ExitCode
        $setup = Start-Process $previous -ArgumentList "$arguments /LOG=$lab\install-rollback.log" -WindowStyle Hidden -PassThru -Wait
        Assert ($setup.ExitCode -eq 0) 'rollback-install' $setup.ExitCode
        Assert ((Get-Item $exe).VersionInfo.FileVersion.StartsWith('1.0.3')) 'rollback-version' (Get-Item $exe).VersionInfo.FileVersion
        Assert ((Get-FileHash $document).Hash -eq $originalHash) 'rollback-preserves-document' $originalHash
        $process = Start-Process $exe -PassThru
        Wait-AppWindow $process
        $process.Refresh()
        Assert (-not $process.HasExited -and $process.MainWindowHandle -ne 0) 'rollback-app-starts' (Get-Item $exe).VersionInfo.FileVersion
        [void]$process.CloseMainWindow()
        if (-not $process.WaitForExit(90000)) { throw 'Previous application failed to close normally' }
        $setup = Start-Process $installer -ArgumentList "$arguments /LOG=$lab\install-restore-current.log" -WindowStyle Hidden -PassThru -Wait
        Assert ($setup.ExitCode -eq 0) 'restore-current-version' $setup.ExitCode
        Assert-CurrentRevision 'restore-current'
    }
    # Guest-only entry points keep visual QA independent of clipboard support
    # in the VM console. These are lab shortcuts, not installer output.
    foreach ($sample in @(
        @{name='Ensaio PDF protegido';file='sample-04-protegido.pdf'},
        @{name='Ensaio OCR';file='scan-qa.pdf'}
    )) {
        $fixture = Join-Path $lab $sample.file
        if (Test-Path $fixture) {
            $shortcut = $shell.CreateShortcut((Join-Path ([Environment]::GetFolderPath('Desktop')) ($sample.name + '.lnk')))
            $shortcut.TargetPath = $exe
            $shortcut.Arguments = '"' + $fixture + '"'
            $shortcut.Save()
        }
    }
    Report 'AUTOMATED-QA-PASSED' 'Ready for manual UI checks'
    Start-Process $exe -ArgumentList "$lab\sample-02-texto-3paginas.pdf"
    # Export lab evidence after visual QA, without a guest network adapter or
    # shared host folder. The operator inserts a read-only marker CD when ready.
    $collectionDeadline = (Get-Date).AddMinutes(45)
    while (-not (Test-Path (Join-Path $SeedRoot 'COLLECT-NOW.txt'))) {
        if ((Get-Date) -gt $collectionDeadline) { return }
        Start-Sleep -Seconds 3
    }
    Add-Type -AssemblyName System.IO.Compression
    $archivePath = Join-Path $lab ('evidence-' + [Guid]::NewGuid().ToString('N') + '.zip')
    $archiveStream = [IO.File]::Open($archivePath, [IO.FileMode]::CreateNew)
    $archive = New-Object IO.Compression.ZipArchive($archiveStream, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $files = @(Get-ChildItem $lab -File | Where-Object { $_.Extension -in @('.log','.jsonl','.json','.pdf') } |
            ForEach-Object { @{file=$_.FullName;entry=('lab/' + $_.Name)} })
        $logRoot = Join-Path $env:LOCALAPPDATA 'PDFStudioLocal\logs'
        if (Test-Path $logRoot) {
            $files += @(Get-ChildItem $logRoot -File -Recurse | ForEach-Object {
                @{file=$_.FullName;entry=('app-logs/' + $_.FullName.Substring($logRoot.Length).TrimStart('\').Replace('\','/'))}
            })
        }
        foreach ($item in $files) {
            $inputStream = [IO.File]::Open($item.file, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
            try {
                if ($inputStream.Length -gt 64MB) { throw 'Lab evidence file exceeds 64 MiB' }
                $entry = $archive.CreateEntry($item.entry, [IO.Compression.CompressionLevel]::Optimal)
                $outputStream = $entry.Open()
                try { $inputStream.CopyTo($outputStream) } finally { $outputStream.Dispose() }
            } finally { $inputStream.Dispose() }
        }
    } finally { $archive.Dispose(); $archiveStream.Dispose() }
    $archiveHash = (Get-FileHash $archivePath).Hash
    $bytes = [IO.File]::ReadAllBytes($archivePath)
    $serial.WriteLine((@{transfer='begin';bytes=$bytes.Length;sha256=$archiveHash} | ConvertTo-Json -Compress))
    $chunkIndex = 0
    for ($offset = 0; $offset -lt $bytes.Length; $offset += 3072) {
        $count = [Math]::Min(3072, $bytes.Length - $offset)
        $serial.WriteLine((@{transfer='chunk';index=$chunkIndex;data=[Convert]::ToBase64String($bytes,$offset,$count)} | ConvertTo-Json -Compress))
        $chunkIndex++
    }
    $serial.WriteLine((@{transfer='end';chunks=$chunkIndex;sha256=$archiveHash} | ConvertTo-Json -Compress))
} catch {
    Report 'QA-FAILED' ($_ | Out-String)
    exit 1
} finally {
    $serial.Close()
    Stop-Transcript
}
