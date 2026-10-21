"""Persist disk, firmware and guest RAM together; QMP stop alone is not durable."""
import argparse
from datetime import datetime, timezone
import json
from pathlib import Path
import re
import socket

parser = argparse.ArgumentParser()
parser.add_argument("lab", type=Path)
parser.add_argument("--tag", default="latest")
parser.add_argument("--pause", action="store_true")
args = parser.parse_args()
configuration = json.loads((args.lab / "vm-process.json").read_text(encoding="utf-8-sig"))
if not re.fullmatch(r"[A-Za-z0-9_-]+", args.tag):
    raise SystemExit("Invalid snapshot tag")
with socket.create_connection(("127.0.0.1", configuration.get("qmp_port", 44441)), timeout=300) as connection:
    stream = connection.makefile("rwb", buffering=0)
    stream.readline()
    request_id = 0
    def call(command, arguments=None):
        global request_id
        request_id += 1
        stream.write((json.dumps({"execute": command, "arguments": arguments or {}, "id": request_id}) + "\n").encode())
        while line := stream.readline():
            response = json.loads(line)
            if response.get("id") == request_id:
                if "error" in response:
                    raise RuntimeError(response["error"])
                return response["return"]
        raise RuntimeError("QEMU disconnected before confirming snapshot")
    call("qmp_capabilities")
    was_running = call("query-status")["running"]
    call("stop")
    try:
        result = call("human-monitor-command", {"command-line": f"savevm {args.tag}"})
        if result.strip():
            raise RuntimeError(f"Snapshot not confirmed: {result}")
        inventory = call("human-monitor-command", {"command-line": "info snapshots"})
        if args.tag not in inventory:
            raise RuntimeError("Snapshot missing from inventory")
        media = [{"device": item["device"], "file": item.get("inserted", {}).get("file")}
                 for item in call("query-block")]
        record = {"tag": args.tag, "saved_utc": datetime.now(timezone.utc).isoformat(), "inventory": inventory,
                  "media": media, "process": configuration}
        output = args.lab / "checkpoint.json"
        temporary = output.with_suffix(".tmp")
        temporary.write_text(json.dumps(record, indent=2), encoding="utf-8")
        temporary.replace(output)
        print(json.dumps(record))
    finally:
        if was_running and not args.pause:
            call("cont")
