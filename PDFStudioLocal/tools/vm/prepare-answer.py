"""Create a removable FAT image containing the unattended Windows answer file."""
import argparse
import xml.etree.ElementTree as ET
from pathlib import Path
from pyfatfs.PyFat import PyFat
from pyfatfs.PyFatFS import PyFatFS

parser = argparse.ArgumentParser()
parser.add_argument("output", type=Path)
parser.add_argument("--bios", action="store_true")
args = parser.parse_args()
with args.output.open("xb") as image:
    image.truncate(16 * 1024 * 1024)
fat = PyFat()
fat.mkfs(str(args.output), PyFat.FAT_TYPE_FAT16, label="PDFSTUDIO")
fat.close()
with PyFatFS(str(args.output)) as filesystem:
    source = Path(__file__).with_name("Autounattend.xml").read_bytes()
    if args.bios:
        ns = {"u": "urn:schemas-microsoft-com:unattend"}
        ET.register_namespace("", ns["u"])
        ET.register_namespace("wcm", "http://schemas.microsoft.com/WMIConfig/2002/State")
        document = ET.fromstring(source)
        disk = document.find(".//u:Disk", ns)
        create = disk.find("u:CreatePartitions", ns)
        modify = disk.find("u:ModifyPartitions", ns)
        create.clear()
        modify.clear()
        create.append(ET.fromstring('<CreatePartition xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State" wcm:action="add"><Order>1</Order><Type>Primary</Type><Extend>true</Extend></CreatePartition>'))
        modify.append(ET.fromstring('<ModifyPartition xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State" wcm:action="add"><Order>1</Order><PartitionID>1</PartitionID><Active>true</Active><Format>NTFS</Format><Label>Windows</Label><Letter>C</Letter></ModifyPartition>'))
        document.find(".//u:InstallTo/u:PartitionID", ns).text = "1"
        source = ET.tostring(document, encoding="utf-8", xml_declaration=True)
    filesystem.writebytes("Autounattend.xml", source)
    if filesystem.readbytes("Autounattend.xml") != source:
        raise SystemExit("Answer file verification failed")
print(args.output)
