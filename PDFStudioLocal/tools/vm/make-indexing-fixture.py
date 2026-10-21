"""Generate a deterministic, text-heavy PDF for manual indexing/lifetime QA."""
import argparse
from pathlib import Path

parser = argparse.ArgumentParser()
parser.add_argument("output", type=Path)
parser.add_argument("--pages", type=int, default=1000)
args = parser.parse_args()
if not 1 <= args.pages <= 10000:
    raise SystemExit("Page count must be between 1 and 10000")
lines = ["BT /F1 8 Tf 36 795 Td 11 TL"]
lines += [f"(agulha verificacao de busca local durante indexacao documento sintetico linha {i}) Tj T*" for i in range(60)]
content = ("\n".join(lines) + "\nET").encode("ascii")
objects = [
    b"<</Type /Catalog /Pages 2 0 R>>",
    (f"<</Type /Pages /Count {args.pages} /Kids [" + " ".join(f"{i} 0 R" for i in range(5, 5 + args.pages)) + "]>>").encode(),
    b"<</Type /Font /Subtype /Type1 /BaseFont /Helvetica>>",
    b"<</Length " + str(len(content)).encode() + b">>\nstream\n" + content + b"\nendstream",
]
objects += [b"<</Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources <</Font <</F1 3 0 R>>>> /Contents 4 0 R>>"] * args.pages
pdf = bytearray(b"%PDF-1.4\n")
offsets = [0]
for index, obj in enumerate(objects, 1):
    offsets.append(len(pdf))
    pdf.extend(f"{index} 0 obj\n".encode() + obj + b"\nendobj\n")
xref = len(pdf)
pdf.extend(f"xref\n0 {len(offsets)}\n0000000000 65535 f \n".encode())
for offset in offsets[1:]:
    pdf.extend(f"{offset:010d} 00000 n \n".encode())
pdf.extend(f"trailer\n<</Root 1 0 R /Size {len(offsets)}>>\nstartxref\n{xref}\n%%EOF\n".encode())
with args.output.open("xb") as output:
    output.write(pdf)
print(f"{args.output}: {args.pages} pages, {len(pdf)} bytes")
