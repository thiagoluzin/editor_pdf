"""Le um PDF com o MESMO PDFium que o aplicativo embarca.

Por que existe: a evidencia da interface precisa conferir o ARQUIVO GRAVADO com
o motor de verdade, e nao com o que a janela mostrou. O projeto nao expoe a API
de texto do PDFium (o modelo usa PdfPig), entao aqui ela e chamada direto pelo
`ctypes` contra o `pdfium.dll` publicado — o mesmo binario que renderiza a tela.

Modos:

    texto  <pdf> [pagina]              texto extraido (FPDFText_GetText)
    contem <pdf> <frase>               quantas vezes a frase aparece (case-sensitive)
    zona   <pdf> <x> <y> <w> <h> [esc] fracao de pixels brancos da zona (pt, Y para CIMA)
    diff   <a> <b> [pagina] [esc]      pixels diferentes entre dois PDFs + caixa em pt

Uso tipico:

    python tools/pdfium-probe.py contem artefato.pdf "BLOCO NOVO 456"
    python tools/pdfium-probe.py diff antes.pdf depois.pdf 0 2
"""

from __future__ import annotations

import ctypes
import os
import sys

sys.stdout.reconfigure(encoding="utf-8", errors="replace")

# Formato dos pixels: BGRA, sem byte order reverso.
BGRA = 4
FORMAT_BGRA = 4


def _achar_dll() -> str:
    candidatos = []
    base = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    candidatos.append(os.path.join(base, "artifacts", "publish", "native", "pdfium", "pdfium.dll"))
    instalado = os.path.expandvars(
        r"%LOCALAPPDATA%\Programs\PDFStudioLocal\native\pdfium\pdfium.dll")
    candidatos.append(instalado)
    for caminho in candidatos:
        if os.path.exists(caminho):
            return caminho
    raise SystemExit("pdfium.dll nao encontrado (publish ou instalado)")


class _Config(ctypes.Structure):
    """FPDF_LIBRARY_CONFIG — a inicializacao que o PDFium moderno exige.

    O `FPDF_InitLibrary()` legado continua exportado, mas neste binario NAO
    inicializa: os bitmaps nascem nulos. Medido em 2026-09-21.
    """

    _fields_ = [
        ("version", ctypes.c_int),
        ("m_pUserFontPaths", ctypes.c_void_p),
        ("m_pIsolate", ctypes.c_void_p),
        ("m_v8EmbedderSlot", ctypes.c_uint),
        ("m_pPlatform", ctypes.c_void_p),
    ]


class Pdfium:
    """O minimo do PDFium: abrir, extrair texto e renderizar."""

    def __init__(self) -> None:
        self.dll = ctypes.WinDLL(_achar_dll())
        d = self.dll
        d.FPDF_InitLibraryWithConfig.argtypes = [ctypes.POINTER(_Config)]
        d.FPDF_LoadDocument.restype = ctypes.c_void_p
        d.FPDF_LoadDocument.argtypes = [ctypes.c_char_p, ctypes.c_char_p]
        d.FPDF_GetPageCount.restype = ctypes.c_int
        d.FPDF_GetPageCount.argtypes = [ctypes.c_void_p]
        d.FPDF_LoadPage.restype = ctypes.c_void_p
        d.FPDF_LoadPage.argtypes = [ctypes.c_void_p, ctypes.c_int]
        d.FPDF_ClosePage.argtypes = [ctypes.c_void_p]
        d.FPDF_CloseDocument.argtypes = [ctypes.c_void_p]
        # Versao float (sufixo F) devolve `float`, nao `double`: ler como double
        # da lixo (na pratica, zero) e o bitmap nasce com tamanho zero.
        d.FPDF_GetPageWidth.restype = ctypes.c_double
        d.FPDF_GetPageWidth.argtypes = [ctypes.c_void_p]
        d.FPDF_GetPageHeight.restype = ctypes.c_double
        d.FPDF_GetPageHeight.argtypes = [ctypes.c_void_p]
        d.FPDF_GetLastError.restype = ctypes.c_ulong
        d.FPDFText_LoadPage.restype = ctypes.c_void_p
        d.FPDFText_LoadPage.argtypes = [ctypes.c_void_p]
        d.FPDFText_ClosePage.argtypes = [ctypes.c_void_p]
        d.FPDFText_CountChars.restype = ctypes.c_int
        d.FPDFText_CountChars.argtypes = [ctypes.c_void_p]
        d.FPDFText_GetText.restype = ctypes.c_uint
        d.FPDFText_GetText.argtypes = [
            ctypes.c_void_p, ctypes.c_int, ctypes.c_int, ctypes.POINTER(ctypes.c_ushort)]
        d.FPDFBitmap_Create.restype = ctypes.c_void_p
        d.FPDFBitmap_Create.argtypes = [ctypes.c_int, ctypes.c_int, ctypes.c_int]
        d.FPDFBitmap_FillRect.restype = None
        d.FPDFBitmap_FillRect.argtypes = [
            ctypes.c_void_p, ctypes.c_int, ctypes.c_int, ctypes.c_int,
            ctypes.c_int, ctypes.c_ulong]
        d.FPDFBitmap_GetBuffer.restype = ctypes.c_void_p
        d.FPDFBitmap_GetBuffer.argtypes = [ctypes.c_void_p]
        d.FPDFBitmap_GetStride.restype = ctypes.c_int
        d.FPDFBitmap_GetStride.argtypes = [ctypes.c_void_p]
        d.FPDFBitmap_Destroy.argtypes = [ctypes.c_void_p]
        d.FPDF_RenderPageBitmap.restype = None
        d.FPDF_RenderPageBitmap.argtypes = [
            ctypes.c_void_p, ctypes.c_void_p, ctypes.c_int, ctypes.c_int,
            ctypes.c_int, ctypes.c_int, ctypes.c_int, ctypes.c_int]
        _cfg = _Config()
        _cfg.version = 2
        d.FPDF_InitLibraryWithConfig(ctypes.byref(_cfg))

    # ---------------------------------------------------------------- abrir --
    def abrir(self, caminho: str):
        doc = self.dll.FPDF_LoadDocument(caminho.encode("utf-8"), None)
        if not doc:
            raise SystemExit(
                f"PDFium nao abriu {caminho} (erro {self.dll.FPDF_GetLastError()})")
        return doc

    def texto(self, caminho: str, pagina: int | None = None) -> list[str]:
        doc = self.abrir(caminho)
        try:
            total = self.dll.FPDF_GetPageCount(doc)
            indices = range(total) if pagina is None else [pagina]
            saida = []
            for i in indices:
                pg = self.dll.FPDF_LoadPage(doc, i)
                if not pg:
                    raise SystemExit(f"PDFium nao carregou a pagina {i}")
                tp = self.dll.FPDFText_LoadPage(pg)
                try:
                    n = self.dll.FPDFText_CountChars(tp)
                    buf = (ctypes.c_ushort * (n + 1))()
                    self.dll.FPDFText_GetText(tp, 0, n, buf)
                    saida.append("".join(chr(buf[k]) for k in range(n)))
                finally:
                    self.dll.FPDFText_ClosePage(tp)
                    self.dll.FPDF_ClosePage(pg)
            return saida
        finally:
            self.dll.FPDF_CloseDocument(doc)

    # ------------------------------------------------------------- renderizar --
    def render(self, caminho: str, pagina: int, escala: float):
        """Devolve (largura, altura, buffer BGRA) da pagina renderizada."""
        doc = self.abrir(caminho)
        try:
            pg = self.dll.FPDF_LoadPage(doc, pagina)
            if not pg:
                raise SystemExit(f"PDFium nao carregou a pagina {pagina}")
            try:
                larg = round(self.dll.FPDF_GetPageWidth(pg) * escala)
                alt = round(self.dll.FPDF_GetPageHeight(pg) * escala)
                bmp = self.dll.FPDFBitmap_Create(larg, alt, 1)
                if not bmp:
                    raise SystemExit("FPDFBitmap_Create falhou")
                try:
                    # O bitmap nasce zerado (PRETO opaco), e o conteudo de uma
                    # pagina PDF nao pinta fundo nenhum: sem este branco, toda a
                    # area vazia viraria "tinta". Medido em 2026-09-21.
                    self.dll.FPDFBitmap_FillRect(
                        bmp, 0, 0, larg, alt, 0xFFFFFFFF)
                    # Flags 0: sem anotacoes, sem LCD, cor normal.
                    self.dll.FPDF_RenderPageBitmap(bmp, pg, 0, 0, larg, alt, 0, 0)
                    stride = self.dll.FPDFBitmap_GetStride(bmp)
                    ponteiro = self.dll.FPDFBitmap_GetBuffer(bmp)
                    buf = ctypes.string_at(ponteiro, stride * alt)
                finally:
                    self.dll.FPDFBitmap_Destroy(bmp)
                return larg, alt, stride, buf
            finally:
                self.dll.FPDF_ClosePage(pg)
        finally:
            self.dll.FPDF_CloseDocument(doc)


def _pixel(buf, stride, x, y):
    i = (y * stride) + (x * BGRA)
    return buf[i], buf[i + 1], buf[i + 2]


def _branco(buf, stride, x0, y0, x1, y1, limiar=250):
    """Fracao de pixels quase brancos na caixa em PIXELS (origem no topo)."""
    total = 0
    brancos = 0
    for y in range(y0, y1):
        for x in range(x0, x1):
            b, g, r = _pixel(buf, stride, x, y)
            total += 1
            if r >= limiar and g >= limiar and b >= limiar:
                brancos += 1
    return brancos / total if total else 0.0


def _retangulo_px(altura_pt, escala, x, y, w, h, largura_px, altura_px):
    """Zona em pontos (origem embaixo) -> pixels do bitmap (origem no topo)."""
    x0 = max(0, int(x * escala))
    x1 = min(largura_px, int(round((x + w) * escala)))
    y0 = max(0, int((altura_pt - (y + h)) * escala))
    y1 = min(altura_px, int(round((altura_pt - y) * escala)))
    return x0, y0, x1, y1


def main(argv: list[str]) -> int:
    if len(argv) < 3:
        print(__doc__)
        return 2

    modo = argv[1]
    caminho = argv[2]
    pdfium = Pdfium()

    if modo == "texto":
        pagina = int(argv[3]) if len(argv) > 3 else None
        for i, pagina_texto in enumerate(pdfium.texto(caminho, pagina)):
            indice = i if pagina is None else pagina
            print(f"=== pagina {indice} ({len(pagina_texto)} chars)")
            print(pagina_texto)
        return 0

    if modo == "contem":
        frase = argv[3]
        if not frase:
            raise SystemExit("frase vazia")
        texto = "\n".join(pdfium.texto(caminho))
        n = texto.count(frase)
        print(f"OCORRENCIAS {n} :: {frase!r} em {os.path.basename(caminho)}")
        return 0 if n else 1

    if modo == "zona":
        x, y, w, h = (float(v) for v in argv[3:7])
        escala = float(argv[7]) if len(argv) > 7 else 1.0
        larg, alt, stride, buf = pdfium.render(caminho, 0, escala)
        # A zona vem em pontos com origem EMBAIXO (espaco da pagina); o bitmap
        # tem origem no topo, entao o Y e espelhado na altura da pagina.
        altura_pt = alt / escala
        x0 = max(0, int(x * escala))
        x1 = min(larg, int(round((x + w) * escala)))
        y0 = max(0, int((altura_pt - (y + h)) * escala))
        y1 = min(alt, int(round((altura_pt - y) * escala)))
        fracao = _branco(buf, stride, x0, y0, x1, y1)
        print(f"ZONA branca={fracao:.4f} pixels={x0},{y0}..{x1},{y1} escala={escala}")
        return 0

    if modo == "tinta":
        x, y, w, h = (float(v) for v in argv[3:7])
        escala = float(argv[7]) if len(argv) > 7 else 2.0
        larg, alt, stride, buf = pdfium.render(caminho, 0, escala)
        altura_pt = alt / escala
        x0, y0, x1, y1 = _retangulo_px(altura_pt, escala, x, y, w, h, larg, alt)
        tinta = 0
        for yy in range(y0, y1):
            for xx in range(x0, x1):
                b, g, r = _pixel(buf, stride, xx, yy)
                if r < 200 or g < 200 or b < 200:
                    tinta += 1
        print(f"TINTA {tinta} px na zona x[{x}..{x + w}] y[{y}..{y + h}] escala={escala}")
        return 0

    if modo == "diffzona":
        outro = argv[3]
        x, y, w, h = (float(v) for v in argv[4:8])
        escala = float(argv[8]) if len(argv) > 8 else 1.0
        la, aa, sa, ba = pdfium.render(caminho, 0, escala)
        lb, ab, sb, bb = pdfium.render(outro, 0, escala)
        if (la, aa) != (lb, ab):
            print(f"TAMANHOS DIFERENTES: {la}x{aa} vs {lb}x{ab}")
            return 1
        altura_pt = aa / escala
        x0, y0, x1, y1 = _retangulo_px(altura_pt, escala, x, y, w, h, la, aa)
        dentro = 0
        fora = 0
        for yy in range(aa):
            na_faixa = y0 <= yy < y1
            for xx in range(la):
                r1, g1, b1 = _pixel(ba, sa, xx, yy)
                r2, g2, b2 = _pixel(bb, sb, xx, yy)
                if abs(r1 - r2) > 24 or abs(g1 - g2) > 24 or abs(b1 - b2) > 24:
                    if na_faixa and x0 <= xx < x1:
                        dentro += 1
                    else:
                        fora += 1
        print(f"DIFERENCAS dentro={dentro} fora={fora} px (escala {escala})")
        print(f"ZONA considerada: x[{x}..{x + w}] y[{y}..{y + h}] pt")
        return 0

    if modo == "diff":
        outro = argv[3]
        pagina = int(argv[4]) if len(argv) > 4 else 0
        escala = float(argv[5]) if len(argv) > 5 else 2.0
        la, aa, sa, ba = pdfium.render(caminho, pagina, escala)
        lb, ab, sb, bb = pdfium.render(outro, pagina, escala)
        if (la, aa) != (lb, ab):
            print(f"TAMANHOS DIFERENTES: {la}x{aa} vs {lb}x{ab}")
            return 1
        # Uma passada por pixel sobre as duas imagens, com o buffer lido como
        # uint32 (BGRA) — em Python puro, pixel a pixel, 500 mil iteracoes ja
        # custam segundos; separar em tres varreduras custaria o triplo.
        import array

        diferentes = 0
        tinta_a = 0
        tinta_b = 0
        mine = [la, aa, la, aa]  # x0, y0, x1, y1 dos pixels diferentes
        linha_a = array.array("I")
        linha_b = array.array("I")
        for y in range(aa):
            linha_a = array.array("I", ba[y * sa:(y * sa) + (la * BGRA)])
            linha_b = array.array("I", bb[y * sb:(y * sb) + (lb * BGRA)])
            for x, (p, q) in enumerate(zip(linha_a, linha_b)):
                # O buffer vem BGRA: B no byte baixo, depois G, R e A.
                b1, g1, r1 = p & 0xFF, (p >> 8) & 0xFF, (p >> 16) & 0xFF
                b2, g2, r2 = q & 0xFF, (q >> 8) & 0xFF, (q >> 16) & 0xFF
                if r1 < 200 or g1 < 200 or b1 < 200:
                    tinta_a += 1
                if r2 < 200 or g2 < 200 or b2 < 200:
                    tinta_b += 1
                if abs(r1 - r2) > 24 or abs(g1 - g2) > 24 or abs(b1 - b2) > 24:
                    diferentes += 1
                    if x < mine[0]:
                        mine[0] = x
                    if y < mine[1]:
                        mine[1] = y
                    if x > mine[2]:
                        mine[2] = x
                    if y > mine[3]:
                        mine[3] = y
        print(f"TINTA antes={tinta_a} depois={tinta_b} px (escala {escala})")
        print(f"PIXELS DIFERENTES {diferentes}")
        if diferentes:
            altura_pt = aa / escala
            esq = mine[0] / escala
            dir = mine[2] / escala
            # Converte a caixa em pixels (topo) para pontos com origem embaixo.
            baixo = altura_pt - (mine[3] / escala)
            cima = altura_pt - (mine[1] / escala)
            print(f"CAIXA DAS DIFERENCAS pt: x[{esq:.1f}..{dir:.1f}] y[{baixo:.1f}..{cima:.1f}]")
        return 0

    print(f"modo desconhecido: {modo}")
    return 2


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
