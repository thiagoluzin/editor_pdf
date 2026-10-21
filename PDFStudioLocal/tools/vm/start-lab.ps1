param(
    [Parameter(Mandatory=$true)][string]$LabDirectory,
    [switch]$Resume,
    [string]$SeedFile = 'seed-v6.iso',
    [ValidateSet('bios', 'uefi')][string]$Firmware = 'bios',
    [string]$AnswerFile = 'answer-v7.img',
    [string]$CheckpointTag,
    [string]$IsoFile,
    [string]$QemuDirectory,
    [ValidateRange(1024,65535)][int]$QmpPort = 44441,
    [ValidateRange(1,4)][int]$CpuCount = 1,
    [switch]$RepairBoot,
    [string]$VmName = 'PDFStudio-1.0.4-offline-lab'
)
$ErrorActionPreference = 'Stop'
$lab = (Resolve-Path -LiteralPath $LabDirectory).Path
$qemu = Join-Path $lab 'tools\qemu'
if ($QemuDirectory) { $qemu = (Resolve-Path -LiteralPath $QemuDirectory).Path }
$disk = Join-Path $lab 'windows.qcow2'
$firmwarePath = Join-Path $lab 'uefi-vars.qcow2'
$windows = Join-Path $lab 'downloads\windows11-ltsc-eval.iso'
if (Test-Path (Join-Path $lab 'downloads\windows11-ltsc-eval-noprompt.iso')) {
    $windows = Join-Path $lab 'downloads\windows11-ltsc-eval-noprompt.iso'
}
if ($IsoFile) { $windows = (Resolve-Path -LiteralPath $IsoFile).Path }
$seed = Join-Path $lab $SeedFile
$answer = Join-Path $lab $AnswerFile
foreach ($file in @($windows, $seed, $answer, "$qemu\qemu-system-x86_64.exe")) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing input: $file" }
}
if (-not $Resume) {
    if ((Test-Path -LiteralPath $disk) -or (Test-Path -LiteralPath $firmwarePath)) {
        throw 'VM already exists. Use -Resume to reuse it.'
    }
    & "$qemu\qemu-img.exe" create -f qcow2 $disk 64G
    if ($LASTEXITCODE -ne 0) { throw 'qemu-img failed' }
    if ($Firmware -eq 'uefi') {
        & "$qemu\qemu-img.exe" convert -f raw -O qcow2 "$qemu\share\edk2-i386-vars.fd" $firmwarePath
        if ($LASTEXITCODE -ne 0) { throw 'Firmware conversion failed' }
    }
}
if (-not (Test-Path -LiteralPath $disk) -or ($Firmware -eq 'uefi' -and -not (Test-Path -LiteralPath $firmwarePath))) {
    throw 'Missing existing VM disk or firmware'
}
$boot = if ($Resume) { 'order=c,strict=on' } else { 'order=c,once=d' }
if ($RepairBoot) {
    if (-not $Resume -or $CheckpointTag) { throw 'Repair boot requires an existing disk and no RAM checkpoint' }
    $boot = 'order=c,once=d,strict=on'
}
$acceleration = if ($CpuCount -gt 1) { 'tcg,thread=multi' } else { 'tcg,thread=single' }
# Every drive is backed by a lab file. There are no physical disks, shared folders
# or network cards. The unattended disk wipe can only reach windows.qcow2.
$arguments = @(
    '-name', $VmName,
    '-machine', 'q35,smm=off',
    '-accel', $acceleration,
    '-cpu', 'max',
    '-smp', "$CpuCount,sockets=1,cores=$CpuCount,threads=1",
    '-m', '4096',
    '-rtc', 'base=localtime',
    '-drive', "file=`"$disk`",format=qcow2,if=ide",
    '-drive', "file=`"$windows`",media=cdrom,readonly=on,if=ide,index=2",
    '-drive', "file=`"$seed`",media=cdrom,readonly=on,if=ide,index=3",
    '-boot', $boot,
    '-nic', 'none',
    '-vga', 'std',
    '-display', 'sdl',
    '-device', 'qemu-xhci',
    '-device', 'usb-tablet',
    '-drive', "file=`"$answer`",format=raw,if=none,id=answer,readonly=on",
    '-device', 'usb-storage,drive=answer,removable=on',
    '-serial', "file:`"$lab\guest-serial.log`"",
    '-qmp', "tcp:127.0.0.1:$QmpPort,server=on,wait=off"
)
if ($Firmware -eq 'uefi') {
    $arguments += @('-drive', "if=pflash,format=raw,readonly=on,file=`"$qemu\share\edk2-x86_64-code.fd`"", '-drive', "if=pflash,format=qcow2,file=`"$firmwarePath`"")
}
if ($CheckpointTag) {
    if ($CheckpointTag -notmatch '^[A-Za-z0-9_-]+$') { throw 'Invalid checkpoint tag' }
    $arguments += @('-loadvm', $CheckpointTag)
}
# This is the interactive guest console used for the requested visual QA.
$process = Start-Process "$qemu\qemu-system-x86_64.exe" -ArgumentList $arguments `
    -PassThru -RedirectStandardError "$lab\qemu-stderr.log"
@{ pid=$process.Id; disk=$disk; network='none'; accelerator='tcg'; cpu_count=$CpuCount; repair_boot=[bool]$RepairBoot; qmp_port=$QmpPort; iso=$windows; qemu=$qemu; name=$VmName; firmware=$Firmware; seed=$SeedFile; answer=$AnswerFile; started=(Get-Date).ToString('o') } |
    ConvertTo-Json | Set-Content "$lab\vm-process.json"
Write-Output "VM process: $($process.Id)"
