"""Transfer disposable guest evidence through its existing output-only serial log."""
import argparse
import base64
import hashlib
import io
import json
from pathlib import Path, PurePosixPath
import zipfile

parser = argparse.ArgumentParser()
sub = parser.add_subparsers(dest="command", required=True)
marker = sub.add_parser("marker")
marker.add_argument("output", type=Path)
receive = sub.add_parser("receive")
receive.add_argument("serial", type=Path)
receive.add_argument("output", type=Path)
args = parser.parse_args()

if args.command == "marker":
    import pycdlib
    if args.output.exists():
        raise SystemExit("Refusing to replace existing marker media")
    iso = pycdlib.PyCdlib()
    iso.new(interchange_level=3, joliet=3, vol_ident="PDFSTUDIO_EXPORT")
    stream = io.BytesIO(b"Collect disposable lab evidence after visual QA\n")
    iso.add_fp(stream, len(stream.getvalue()), iso_path="/COLLECT_NOW.TXT;1", joliet_path="/COLLECT-NOW.txt")
    iso.write(str(args.output))
    iso.close()
    print(json.dumps({"marker": str(args.output)}))
else:
    transfer = None
    completed = None
    for line in args.serial.read_text(encoding="utf-8-sig", errors="replace").splitlines():
        try:
            record = json.loads(line)
        except json.JSONDecodeError:
            continue
        if not isinstance(record, dict):
            continue
        kind = record.get("transfer")
        if kind == "begin":
            if not 0 <= record["bytes"] <= 128 * 1024 * 1024:
                raise SystemExit("Invalid declared evidence size")
            transfer = {"begin": record, "parts": [], "bytes": 0}
        elif kind == "chunk" and transfer is not None:
            if record["index"] != len(transfer["parts"]):
                raise SystemExit("Nonsequential evidence chunks")
            if len(record["data"]) > 8192:
                raise SystemExit("Oversized evidence chunk")
            part = base64.b64decode(record["data"], validate=True)
            transfer["parts"].append(part)
            transfer["bytes"] += len(part)
            if transfer["bytes"] > 128 * 1024 * 1024:
                raise SystemExit("Evidence archive exceeds 128 MiB")
        elif kind == "end" and transfer is not None:
            if record["chunks"] != len(transfer["parts"]):
                raise SystemExit("Evidence chunk count mismatch")
            data = b"".join(transfer["parts"])
            digest = hashlib.sha256(data).hexdigest().upper()
            if len(data) != transfer["begin"]["bytes"] or digest != transfer["begin"]["sha256"] or digest != record["sha256"]:
                raise SystemExit("Evidence size or SHA256 mismatch")
            completed = data
            transfer = None
    if completed is None:
        raise SystemExit("No complete evidence transfer yet")
    with zipfile.ZipFile(io.BytesIO(completed)) as archive:
        entries = archive.infolist()
        if len(entries) > 5000 or sum(item.file_size for item in entries) > 256 * 1024 * 1024:
            raise SystemExit("Evidence expansion exceeds lab limits")
        for item in entries:
            name = PurePosixPath(item.filename)
            if ("\\" in item.filename or ":" in item.filename or name.is_absolute() or ".." in name.parts
                    or not name.parts or name.parts[0] not in ("lab", "app-logs")
                    or name.suffix.lower() not in (".log", ".txt", ".json", ".jsonl", ".pdf")):
                raise SystemExit(f"Unexpected evidence entry: {item.filename}")
        if archive.testzip() is not None:
            raise SystemExit("Invalid evidence ZIP CRC")
        args.output.mkdir(parents=True, exist_ok=False)
        (args.output / "guest-evidence.zip").write_bytes(completed)
        manifest = []
        for item in entries:
            target = args.output.joinpath(*PurePosixPath(item.filename).parts)
            target.parent.mkdir(parents=True, exist_ok=True)
            payload = archive.read(item)
            with target.open("xb") as stream:
                stream.write(payload)
            manifest.append({"path": item.filename, "bytes": len(payload), "sha256": hashlib.sha256(payload).hexdigest().upper()})
        (args.output / "evidence-sha256.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
        print(json.dumps({"output": str(args.output), "files": len(manifest), "archive_sha256": hashlib.sha256(completed).hexdigest().upper()}))
