"""Create a read-only QA CD. Requires pycdlib; refuses to replace an existing ISO."""
import argparse
import hashlib
import io
import json
from pathlib import Path
import pycdlib

parser = argparse.ArgumentParser()
parser.add_argument("--package", type=Path, required=True)
parser.add_argument("--installer", type=Path, required=True)
parser.add_argument("--previous-installer", type=Path)
parser.add_argument("--corpus", type=Path, required=True)
parser.add_argument("--output", type=Path, required=True)
args = parser.parse_args()
if args.output.exists():
    raise SystemExit(f"Refusing to overwrite {args.output}")
iso = pycdlib.PyCdlib()
iso.new(interchange_level=3, joliet=3, vol_ident="PDFSTUDIO_QA")
streams = []
def add_bytes(name, content):
    stream = io.BytesIO(content)
    streams.append(stream)
    iso.add_fp(stream, len(content), iso_path=f"/F{len(streams):07d}.DAT;1",
               joliet_path=f"/{name}")
def add_file(name, path):
    # Keep the original file streaming; the installer can be large.
    iso.add_file(str(path), iso_path=f"/{name.upper()};1", joliet_path=f"/{name}")
script_dir = Path(__file__).resolve().parent
for name in ("Autounattend.xml", "guest-qa.ps1"):
    add_bytes(name, (script_dir / name).read_bytes())
add_bytes("PDFSTUDIO-LAB.txt", b"Disposable offline release verification VM\n")
manifest = [
    {"path": str(p.relative_to(args.package)), "sha256": hashlib.sha256(p.read_bytes()).hexdigest().upper()}
    for p in sorted(args.package.rglob("*"))
    if p.is_file() and p.suffix.lower() not in (".pdb", ".lib")
]
add_bytes("manifest.json", json.dumps(manifest).encode())
add_file("setup.exe", args.installer)
if args.previous_installer:
    add_file("previous.exe", args.previous_installer)
for fixture in sorted(args.corpus.glob("sample-*.pdf")):
    add_bytes(fixture.name, fixture.read_bytes())
iso.write(str(args.output))
iso.close()
print(json.dumps({"iso": str(args.output), "files_verified": len(manifest)}))
