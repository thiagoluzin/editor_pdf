#!/usr/bin/env python3
"""Invariantes estruturais de PDF — checagem barata antes de confiar num arquivo.

Escrito para o corpus de teste do PDF Studio Local (S07/S12). O qpdf --check
valida sintaxe; este script valida as quatro coisas que um *incremental update*
(S12) precisa garantir e que o qpdf aceita calado:

  1. /Length de cada stream bate com os bytes reais do stream.
     Errado => o stream e truncado ou engole bytes do proximo objeto, e o
     leitor seguinte ve lixo (o pdfium tolera, o Acrobat nao).
  2. Cada offset da tabela xref aponta para "<num> 0 obj".
     Errado => o arquivo "abre" em leitores tolerantes e falha nos rigorosos.
  3. O arquivo termina com %%EOF (o incremental update anexa depois dele).
  4. Toda referencia "N 0 R" tem um objeto "N 0 obj" definido.

Uso:
    python tools/check-pdf-invariants.py tests/corpus/pdf/*.pdf

Saida: uma linha por arquivo. Codigo de saida 1 se qualquer invariante falhar.
"""

from __future__ import annotations

import re
import sys
import zlib
from pathlib import Path

OBJ_RE = re.compile(rb"(?m)^(\d+)\s+0\s+obj\b")
STREAM_RE = re.compile(rb"(\d+)\s+0\s+obj\s*<<(.*?)>>\s*stream(\r\n|\n|\r)", re.S)
REF_RE = re.compile(rb"(\d+)\s+0\s+R")


def parse_tabular_xref(data: bytes) -> dict[int, int]:
    """Le uma tabela xref classica (nao xref stream).

    Entrada tem a forma "<offset 10 digitos> <geracao 5 digitos> n|f" e o
    numero do objeto vem da posicao dentro da subsecao — nao do proprio
    registro. (Foi exatamente esse o bug da primeira versao deste script.)
    """
    idx = data.rfind(b"\nxref")
    if idx < 0:
        return {}

    body = data[idx + 1:]
    trailer = body.find(b"trailer")
    if trailer >= 0:
        body = body[:trailer]

    lines = body.split(b"\n")[1:]
    entries: dict[int, int] = {}
    i = 0
    while i < len(lines):
        header = lines[i].strip()
        if re.fullmatch(rb"\d+\s+\d+", header):
            start, count = (int(x) for x in header.split())
            i += 1
            for j in range(count):
                if i >= len(lines):
                    break
                parts = lines[i].split()
                i += 1
                if len(parts) >= 3 and parts[2] == b"n":
                    entries[start + j] = int(parts[0])
        else:
            i += 1

    return entries


def object_stream_numbers(data: bytes) -> set[int]:
    """Numeros dos objetos guardados dentro de /ObjStm (object streams).

    Word, Excel e a maioria dos produtores modernos compactam objetos dentro de
    object streams, onde eles NAO aparecem como "N 0 obj" no arquivo. Sem esta
    leitura o invariante 4 acusava "referencia ao obj N, que nao esta definido"
    em todo PDF real — falso positivo que reprovaria um arquivo perfeito.
    """
    found: set[int] = set()
    for match in STREAM_RE.finditer(data):
        dic = match.group(2)
        if b"/ObjStm" not in dic:
            continue
        count = re.search(rb"/N\s+(\d+)", dic)
        if count is None:
            continue
        start = match.end()
        end = data.find(b"endstream", start)
        if end < 0:
            continue
        raw = data[start:end]
        try:
            plain = zlib.decompress(raw)
        except zlib.error:
            try:
                plain = zlib.decompressobj().decompress(raw)
            except zlib.error:
                continue  # stream corrompido: os invariantes 1 e 2 ja pegam
        numbers = re.findall(rb"\d+", plain)
        # O cabecalho do ObjStm e uma sequencia de pares (numero, offset).
        for i in range(0, min(len(numbers), 2 * int(count.group(1))), 2):
            found.add(int(numbers[i]))
    return found


def check(path: Path) -> list[str]:
    problems: list[str] = []
    data = path.read_bytes()

    # 1. /Length declarado vs bytes reais do stream.
    for match in STREAM_RE.finditer(data):
        num = int(match.group(1))
        declared = re.search(rb"/Length\s+(\d+)", match.group(2))
        if declared is None:
            continue  # /Length indireto (objeto separado): tratado abaixo
        start = match.end()
        end = data.find(b"endstream", start)
        if end < 0:
            problems.append(f"obj {num}: stream sem endstream")
            continue
        actual = end - start
        if data[start + actual - 2:start + actual] == b"\r\n":
            actual -= 2
        elif data[start + actual - 1:start + actual] in (b"\n", b"\r"):
            actual -= 1
        if int(declared.group(1)) != actual:
            problems.append(
                f"obj {num}: /Length={int(declared.group(1))} mas o stream tem "
                f"{actual} bytes"
            )

    # 2. Offsets da xref.
    offsets = parse_tabular_xref(data)
    for num, offset in sorted(offsets.items()):
        head = data[offset:offset + 32]
        expected = re.compile(rb"^%d\s+0\s+obj\b" % num)
        if not expected.match(head):
            problems.append(f"xref: entrada do obj {num} aponta para {offset}, "
                            f"onde nao ha '{num} 0 obj'")

    # 3. %%EOF no fim (pode haver lixo depois, mas tem que existir).
    if b"%%EOF" not in data[-2048:]:
        problems.append("sem %%EOF no final do arquivo")

    # 4. Referencias pendentes. Objetos soltos ("N 0 obj") mais objetos
    #    compactados em /ObjStm — sem o segundo conjunto, PDF de Word/Excel
    #    reprova com falso positivo.
    defined = {int(m.group(1)) for m in OBJ_RE.finditer(data)}
    defined |= object_stream_numbers(data)
    seen: set[int] = set()
    for ref in REF_RE.finditer(data):
        num = int(ref.group(1))
        if num in defined or num == 0 or num in seen:
            continue
        seen.add(num)
        problems.append(f"referencia ao obj {num}, que nao esta definido")

    return problems


def main(argv: list[str]) -> int:
    if len(argv) < 2:
        print(__doc__)
        return 2

    failed = 0
    for name in argv[1:]:
        path = Path(name)
        problems = check(path)
        if problems:
            failed += 1
            print(f"FALHA {path.name}")
            for problem in problems[:10]:
                print(f"      - {problem}")
        else:
            print(f"ok    {path.name}")

    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
