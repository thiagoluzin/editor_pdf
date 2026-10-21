"""Read files from a paused disposable VM through a read-only localhost NBD export."""
import argparse
from functools import lru_cache
import io
import json
from pathlib import Path, PurePosixPath
import socket
import struct
from dissect.ntfs import NTFS
from dissect.ntfs.exceptions import FileNotFoundError as NtfsFileNotFoundError
from dissect.util.stream import RangeStream


class ReadOnlyNbd(io.RawIOBase):
    def __init__(self, port, name):
        super().__init__()
        self.socket = socket.create_connection(("127.0.0.1", port), timeout=30)
        self.position = 0
        self.handle = 0
        magic, options, flags = struct.unpack(">QQH", self.exact(18))
        if magic != 0x4E42444D41474943 or options != 0x49484156454F5054:
            raise ValueError("Expected fixed new-style NBD handshake")
        client_flags = 1 | (2 if flags & 2 else 0)
        self.socket.sendall(struct.pack(">I", client_flags))
        encoded = name.encode("utf-8")
        self.socket.sendall(struct.pack(">QII", options, 1, len(encoded)) + encoded)
        self.size, transmission_flags = struct.unpack(">QH", self.exact(10))
        if not transmission_flags & 2:
            raise ValueError("Refusing an export that is not marked read-only")
        if not client_flags & 2:
            self.exact(124)

    def exact(self, count):
        result = bytearray()
        while len(result) < count:
            data = self.socket.recv(count - len(result))
            if not data:
                raise EOFError("NBD server disconnected")
            result.extend(data)
        return bytes(result)

    @lru_cache(maxsize=128)
    def block(self, index):
        offset = index * 65536
        count = min(65536, self.size - offset)
        self.handle += 1
        # READ is the only data command implemented. There is no write path.
        self.socket.sendall(struct.pack(">IHHQQI", 0x25609513, 0, 0, self.handle, offset, count))
        magic, error, handle = struct.unpack(">IIQ", self.exact(16))
        if magic != 0x67446698 or error or handle != self.handle:
            raise IOError(f"NBD read failed: {magic:x}, {error}, {handle}")
        return self.exact(count)

    def readable(self):
        return True

    def seekable(self):
        return True

    def seek(self, offset, whence=0):
        position = offset if whence == 0 else self.position + offset if whence == 1 else self.size + offset
        if position < 0:
            raise ValueError("Negative seek")
        self.position = position
        return position

    def tell(self):
        return self.position

    def read(self, size=-1):
        if size < 0:
            size = self.size - self.position
        size = min(size, max(0, self.size - self.position))
        if size > 32 * 1024 * 1024:
            raise ValueError("Unbounded raw-volume read refused")
        result = bytearray()
        while len(result) < size:
            index, offset = divmod(self.position, 65536)
            data = self.block(index)
            count = min(size - len(result), len(data) - offset)
            result.extend(data[offset:offset + count])
            self.position += count
        return bytes(result)

    def readinto(self, buffer):
        data = self.read(len(buffer))
        buffer[:len(data)] = data
        return len(data)

    def close(self):
        if not self.closed:
            try:
                self.socket.sendall(struct.pack(">IHHQQI", 0x25609513, 0, 2, 0, 0, 0))
            finally:
                self.socket.close()
        super().close()


parser = argparse.ArgumentParser()
parser.add_argument("--port", type=int, default=44443)
parser.add_argument("--export", default="lab")
parser.add_argument("--output", type=Path, required=True)
parser.add_argument("--file", action="append", default=[])
parser.add_argument("--list", action="append", default=[])
args = parser.parse_args()
if args.output.exists():
    raise SystemExit("Refusing to replace an existing inspection directory")
with ReadOnlyNbd(args.port, args.export) as disk:
    mbr = disk.read(512)
    if mbr[510:512] != b"\x55\xaa" or mbr[450] != 7:
        raise SystemExit("Expected the lab's MBR with a first NTFS partition")
    start, sectors = struct.unpack_from("<II", mbr, 454)
    filesystem = NTFS(RangeStream(disk, start * 512, sectors * 512))
    args.output.mkdir(parents=True)
    for directory in args.list:
        print(json.dumps({"directory": directory, "entries": list(filesystem.mft.get(directory).listdir())}, default=str))
    for filename in args.file:
        relative = PurePosixPath(filename.replace("\\", "/"))
        if relative.is_absolute() or ".." in relative.parts or ":" in str(relative):
            raise SystemExit("Invalid output-relative guest path")
        try:
            with filesystem.mft.get(str(relative)).open() as source:
                data = bytearray()
                while len(data) <= 64 * 1024 * 1024:
                    chunk = source.read(min(1024 * 1024, 64 * 1024 * 1024 + 1 - len(data)))
                    if not chunk:
                        break
                    data.extend(chunk)
            if len(data) > 64 * 1024 * 1024:
                raise ValueError("Inspection file exceeds 64 MiB")
            target = args.output.joinpath(*relative.parts)
            target.parent.mkdir(parents=True, exist_ok=True)
            with target.open("xb") as stream:
                stream.write(data)
            print(json.dumps({"file": filename, "bytes": len(data)}))
        except (FileNotFoundError, NtfsFileNotFoundError):
            print(json.dumps({"file": filename, "missing": True}))
