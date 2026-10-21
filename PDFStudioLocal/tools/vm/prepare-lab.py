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
parser.add_argument("--ocr-fixture", type=Path, help="Synthetic scanned PDF for guest visual QA")
parser.add_argument("--output", type=Path, required=True)
parser.add_argument("--progress", action="store_true")
parser.add_argument("--omit-answer", action="store_true", help="Use an independent removable answer image")
args = parser.parse_args()
if args.output.exists():
    raise SystemExit(f"Refusing to overwrite {args.output}")
iso = pycdlib.PyCdlib()
iso.new(interchange_level=3, joliet=3, vol_ident="PDFSTUDIO_QA")
streams = []
def add_bytes(name, content):
    stream = io.BytesIO(content)
    streams.append(stream)
    iso.add_fp(stream, len(content), iso_path=f"/{name.upper().replace('-', '_')};1",
               joliet_path=f"/{name}")
def add_file(name, path):
    # Keep the original file streaming; the installer can be large.
    iso.add_file(str(path), iso_path=f"/{name.upper()};1", joliet_path=f"/{name}")
script_dir = Path(__file__).resolve().parent
for name in ("Autounattend.xml", "guest-qa.ps1"):
    if name == "Autounattend.xml" and args.omit_answer:
        continue
    add_bytes(name, (script_dir / name).read_bytes())
add_bytes("PDFSTUDIO-LAB.txt", b"Disposable offline release verification VM\n")
manifest = []
for p in sorted(args.package.rglob("*")):
    if not p.is_file() or p.suffix.lower() in (".pdb", ".lib"):
        continue
    relative = str(p.relative_to(args.package))
    if args.progress:
        print(f"Hashing {relative}", flush=True)
    with p.open("rb") as content:
        digest = hashlib.file_digest(content, "sha256").hexdigest().upper()
    manifest.append({"path": relative, "sha256": digest})
add_bytes("manifest.json", json.dumps(manifest).encode())
add_file("setup.exe", args.installer)
if args.previous_installer:
    add_file("previous.exe", args.previous_installer)
for fixture in sorted(args.corpus.glob("sample-*.pdf")):
    add_bytes(fixture.name, fixture.read_bytes())
if args.ocr_fixture:
    add_bytes("scan-qa.pdf", args.ocr_fixture.read_bytes())
temporary = args.output.with_suffix(args.output.suffix + ".partial")
if temporary.exists():
    raise SystemExit(f"Partial media already exists: {temporary}")
iso.write(str(temporary))
iso.close()
temporary.replace(args.output)
print(json.dumps({"iso": str(args.output), "files_verified": len(manifest)}))
