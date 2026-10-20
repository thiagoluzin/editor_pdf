param(
    [Parameter(Mandatory=$true)][string]$LabDirectory,
    [switch]$Resume
)
$ErrorActionPreference = 'Stop'
$lab = (Resolve-Path -LiteralPath $LabDirectory).Path
$qemu = Join-Path $lab 'tools\qemu'
$disk = Join-Path $lab 'windows.qcow2'
$firmware = Join-Path $lab 'uefi-vars.fd'
$windows = Join-Path $lab 'downloads\windows11-ltsc-eval.iso'
if (Test-Path (Join-Path $lab 'downloads\windows11-ltsc-eval-noprompt.iso')) {
    $windows = Join-Path $lab 'downloads\windows11-ltsc-eval-noprompt.iso'
}
$seed = Join-Path $lab 'seed.iso'
if (Test-Path (Join-Path $lab 'seed-v4.iso')) { $seed = Join-Path $lab 'seed-v4.iso' }
foreach ($file in @($windows, $seed, "$qemu\qemu-system-x86_64.exe")) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing input: $file" }
}
if (-not $Resume) {
    if ((Test-Path -LiteralPath $disk) -or (Test-Path -LiteralPath $firmware)) {
        throw 'VM already exists. Use -Resume to reuse it.'
    }
    & "$qemu\qemu-img.exe" create -f qcow2 $disk 64G
    if ($LASTEXITCODE -ne 0) { throw 'qemu-img failed' }
    Copy-Item -LiteralPath "$qemu\share\edk2-i386-vars.fd" -Destination $firmware
}
# Every drive is a file inside this lab. There are no physical disks, shared folders
# or network cards. The unattended disk wipe can only reach windows.qcow2.
$arguments = @(
    '-name', 'PDFStudio-1.0.4-offline-lab',
    '-machine', 'q35',
    '-accel', 'tcg,thread=single',
    '-cpu', 'max',
    '-smp', '2',
    '-m', '4096',
    '-drive', "if=pflash,format=raw,readonly=on,file=`"$qemu\share\edk2-x86_64-code.fd`"",
    '-drive', "if=pflash,format=raw,file=`"$firmware`"",
    '-drive', "file=`"$disk`",format=qcow2,if=ide",
    '-drive', "file=`"$windows`",media=cdrom,readonly=on,if=ide,index=2",
    '-drive', "file=`"$seed`",media=cdrom,readonly=on,if=ide,index=3",
    '-boot', 'order=c,once=d',
    '-nic', 'none',
    '-vga', 'std',
    '-display', 'sdl',
    '-device', 'qemu-xhci',
    '-device', 'usb-tablet',
    '-serial', "file:`"$lab\guest-serial.log`"",
    '-qmp', 'tcp:127.0.0.1:44441,server=on,wait=off'
)
# This is the interactive guest console used for the requested visual QA.
$process = Start-Process "$qemu\qemu-system-x86_64.exe" -ArgumentList $arguments `
    -PassThru -RedirectStandardError "$lab\qemu-stderr.log"
@{ pid=$process.Id; disk=$disk; network='none'; accelerator='tcg'; started=(Get-Date).ToString('o') } |
    ConvertTo-Json | Set-Content "$lab\vm-process.json"
Write-Output "VM process: $($process.Id)"
