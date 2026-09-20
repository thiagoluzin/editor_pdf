#!/usr/bin/env python3
"""Diz se cada sitio de mutacao esta ORIGINAL ou MUTADO.

Existe por um motivo medido: um `run.sh` interrompido no meio deixa a arvore
mutada (o `.mutbak` so e restaurado no fim daquele identificador, e o `trap` do
bash nao roda quando o processo e morto). Sem esta ferramenta, a proxima janela
descobre o estrago pelo sintoma errado — o build passa e um teste distante falha
por um motivo que nao tem nada a ver com a sessao em curso.

Uso:  python artifacts/mut/state.py            # classifica todos
      python artifacts/mut/state.py D03 D05    # so alguns

Codigo de saida: 0 = todos ORIGINAL, 1 = algum MUTADO, 2 = algum indeterminado.
"""

import io
import sys
import os

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from apply import MUTATIONS  # noqa: E402


def classificar(ident):
    path, old, new, _what = MUTATIONS[ident]
    if not os.path.exists(path):
        return "ARQUIVO-AUSENTE", 0, 0
    # newline padrao (universal), NAO `newline=""`: com autocrlf=true, um
    # `git checkout` legitimo regrava o fonte com CRLF e as ancoras de 2+
    # linhas do apply.py (que leem universal e gravam LF) deixam de casar —
    # medido na S27a: U11 saia INDETERMINADO apos a restauracao por checkout,
    # bloqueando o preflight do run.sh sobre uma arvore perfeitamente ORIGINAL.
    # Ler como o apply.py le fecha a classe inteira de falso-positivo.
    text = io.open(path, encoding="utf-8").read()
    n_old = text.count(old)
    # `new` vazio (D03, D05, D06) significa "apaga": nao da para procurar o
    # vazio, a prova de mutacao e a ausencia do `old`.
    n_new = text.count(new) if new else 0

    # Se `old` for substring de `new`, o arquivo MUTADO ainda contem `old`
    # (dentro de `new`) e a contagem nao distingue os dois estados — a
    # classificacao diria ORIGINAL para uma arvore mutada. Auditado na S14d:
    # nenhuma das 43 ancoras cai nisso (C01 tem `new` como SUFIXO de `old`, que
    # e o caso inverso e inofensivo, porque a checagem de `old` vem primeiro).
    # A guarda existe para a proxima ancora nao entrar aqui em silencio.
    if new and old in new:
        return "ANCORA-AMBIGUA", n_old, n_new

    if n_old == 1:
        return "ORIGINAL", n_old, n_new
    if new and n_new >= 1:
        return "MUTADO", n_old, n_new
    if not new and n_old == 0:
        return "MUTADO", n_old, n_new
    return "INDETERMINADO", n_old, n_new


def main(argv):
    alvos = argv[1:] or list(MUTATIONS)
    mutados = 0
    incertos = 0
    for ident in alvos:
        if ident not in MUTATIONS:
            print(f"{ident}: DESCONHECIDA")
            incertos += 1
            continue
        estado, n_old, n_new = classificar(ident)
        path = MUTATIONS[ident][0]
        extra = f"(old={n_old}, new={n_new})"
        print(f"{ident}: {estado:14s} {path} {extra}")
        if estado == "MUTADO":
            mutados += 1
        elif estado != "ORIGINAL":
            incertos += 1
    print(f"--- {len(alvos)} sitio(s): {mutados} MUTADO(s), {incertos} indeterminado(s) ---")
    if mutados:
        return 1
    if incertos:
        return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
