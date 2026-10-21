"""Local QEMU management (status, media, snapshots); no guest input automation."""
import argparse
import json
import socket

parser = argparse.ArgumentParser()
parser.add_argument("command")
parser.add_argument("--arguments", default="{}")
parser.add_argument("--timeout", type=int, default=30)
parser.add_argument("--port", type=int, default=44441)
args = parser.parse_args()
with socket.create_connection(("127.0.0.1", args.port), timeout=args.timeout) as connection:
    stream = connection.makefile("rwb", buffering=0)
    stream.readline()
    for request_id, (command, arguments) in enumerate([
        ("qmp_capabilities", {}),
        (args.command, json.loads(args.arguments)),
    ]):
        stream.write((json.dumps({"execute": command, "arguments": arguments, "id": request_id}) + "\n").encode())
        while True:
            line = stream.readline()
            if not line:
                raise SystemExit("QEMU closed the connection")
            response = json.loads(line)
            if response.get("id") == request_id:
                if "error" in response:
                    raise SystemExit(json.dumps(response["error"]))
                if request_id:
                    print(json.dumps(response["return"], indent=2))
                break
