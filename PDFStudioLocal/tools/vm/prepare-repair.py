"""Prepare a WinPE-only service-timeout repair for the disposable lab disk.

No ImageInstall or DiskConfiguration exists here: this medium cannot request
Windows Setup to format or reinstall a disk. The lab marker must already exist.
"""
import argparse
from pathlib import Path
from pyfatfs.PyFat import PyFat
from pyfatfs.PyFatFS import PyFatFS

parser = argparse.ArgumentParser()
parser.add_argument('output', type=Path)
args = parser.parse_args()
with args.output.open('xb') as stream:
    stream.truncate(16 * 1024 * 1024)
fat = PyFat()
fat.mkfs(str(args.output), PyFat.FAT_TYPE_FAT16, label='PDFLABREPAIR')
fat.close()
xml = '''<?xml version="1.0" encoding="utf-8"?>
<unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
<settings pass="windowsPE"><component name="Microsoft-Windows-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
<RunSynchronous><RunSynchronousCommand wcm:action="add"><Order>1</Order>
<Path>cmd.exe /c for %d in (C D E F G H I J K L M N O P) do @if exist %d:\\PDFLAB-REPAIR.txt call %d:\\repair.cmd</Path>
</RunSynchronousCommand></RunSynchronous>
</component></settings></unattend>'''
script = r'''@echo off
rem Only the installed disposable lab is eligible. Never format or install.
for %%d in (C D E F G H I J K L M N O P) do if exist %%d:\Windows\Panther\UnattendGC\setupact.log if exist %%d:\Windows\System32\config\SYSTEM call :repair %%d:
wpeutil reboot
exit /b
:repair
set "labos=%~1"
rem Stock Setup WinPE has no findstr.exe; use the installed OS binary.
"%labos%\Windows\System32\findstr.exe" /c:"PDFSTUDIO-LAB" "%labos%\Windows\Panther\UnattendGC\setupact.log" >nul || exit /b 10
if not exist "%labos%\PDFStudioLab" mkdir "%labos%\PDFStudioLab"
if not exist "%labos%\PDFStudioLab\SYSTEM.before-timeout" copy /b "%labos%\Windows\System32\config\SYSTEM" "%labos%\PDFStudioLab\SYSTEM.before-timeout" >nul
if not exist "%labos%\PDFStudioLab\SYSTEM.before-timeout" exit /b 12
reg load HKLM\PDFLABREPAIR "%labos%\Windows\System32\config\SYSTEM" >"%labos%\PDFStudioLab\repair-timeout.log" 2>&1 || exit /b 13
for %%s in (ControlSet001 ControlSet002) do (
    reg query HKLM\PDFLABREPAIR\%%s\Control >nul 2>&1
    if not errorlevel 1 reg add HKLM\PDFLABREPAIR\%%s\Control /v ServicesPipeTimeout /t REG_DWORD /d 120000 /f >>"%labos%\PDFStudioLab\repair-timeout.log" 2>&1
)
reg unload HKLM\PDFLABREPAIR >>"%labos%\PDFStudioLab\repair-timeout.log" 2>&1
exit /b
'''.replace('\n', '\r\n')
with PyFatFS(str(args.output)) as fs:
    for name, data in {'Autounattend.xml':xml.encode(), 'repair.cmd':script.encode('ascii'), 'PDFLAB-REPAIR.txt':b'Disposable PDFStudio lab only\r\n'}.items():
        fs.writebytes(name, data)
        assert fs.readbytes(name) == data
print(args.output)
