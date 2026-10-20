"""Use Microsoft's no-prompt EFI boot image in a COPY of its evaluation ISO."""
import argparse
import hashlib
import io
from pathlib import Path
import shutil
import pycdlib

parser = argparse.ArgumentParser()
parser.add_argument("source", type=Path)
parser.add_argument("destination", type=Path)
args = parser.parse_args()
if args.destination.exists():
    raise SystemExit("Destination already exists")
iso = pycdlib.PyCdlib()
iso.open(str(args.source))
images = []
for name in ("efisys.bin", "efisys_noprompt.bin"):
    data = io.BytesIO()
    iso.get_file_from_iso_fp(data, udf_path=f"/efi/microsoft/boot/{name}")
    images.append(data.getvalue())
entries = [
    entry
    for section in iso.eltorito_boot_catalog.sections
    if section.platform_id == 0xEF
    for entry in section.section_entries
]
if len(entries) != 1 or len(images[0]) != len(images[1]):
    raise SystemExit("Unexpected boot layout")
offset = entries[0].load_rba * 2048
iso.close()
with args.source.open("rb") as original:
    original.seek(offset)
    if original.read(len(images[0])) != images[0]:
        raise SystemExit("EFI image did not match the boot catalog")
shutil.copyfile(args.source, args.destination)
with args.destination.open("r+b") as patched:
    patched.seek(offset)
    patched.write(images[1])
print(f"Replaced only EFI boot image at {offset}; original preserved.")
print("SHA256:", hashlib.file_digest(args.destination.open("rb"), "sha256").hexdigest())
