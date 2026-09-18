# S20 — Edição de página escaneada (reconstrução de região)

**Fase 5 · Tamanho: G · Depende de: S19 · Risco: ALTO**

## Objetivo

O que nenhum editor gratuito faz bem: trocar o texto **dentro da fotografia** mantendo o
resto da imagem. O "content-aware fill de documento".

## Tarefas

1. No modo edição de página `SCANNED`/`MIXED`, cada `OCRObject` vira uma região editável.
2. Ao confirmar uma edição:
   - gerar **máscara** dos caracteres antigos (a partir das caixas do OCR + refinamento
     por cor/borda);
   - **reconstruir o fundo** na região (inpainting do OpenCV; se o fundo for liso — papel
     branco/grade — preferir preenchimento por cor dominante, que fica melhor que inpaint);
   - estimar fonte, tamanho, cor e inclinação a partir do texto original;
   - **redesenhar** o novo texto sobre o fundo reconstruído com SkiaSharp;
   - manter o resto da imagem **intacto** (recortar e recompor só a região).
3. Atualizar a camada OCR (texto pesquisável) no mesmo patch incremental.
4. Mostrar preview da região (zoom 400%) antes de aplicar; permitir ajuste manual
   de tamanho/fonte/posição.
5. `EditCapability = OCR` com a confiança do OCR propagada; se a confiança for baixa,
   avisar que o resultado pode não ficar perfeito.

## Definição de pronto

- [x] Trocar `R$ 500,00` → `R$ 750,00` numa foto de nota fiscal fica visualmente plausível
- [x] Sem fantasma do texto antigo (sem "borrão" visível em 200% de zoom)
- [x] Fonte/tamanho/cor aproximados do original
- [x] Resto da imagem **byte-idêntico** (teste por pixel diff restrito à região)
- [x] Camada pesquisável atualizada (busca acha o novo texto)
- [x] 5 casos de teste: papel branco, papel pautado, fundo cinza, foto com sombra,
      texto em negrito

> **Marcado pela revisão** (`SESSOES/REVISAO_S20.md`), que reproduziu o build
> (0 avisos/0 erros), a suíte (994 verdes, 36 da S20) e leu a evidência visual.
> Os 6 itens valem para página com `/Rotate 0`: a revisão **mediu por pixel** que
> uma página com `/Rotate 180` (ou quadrada com `/Rotate 90`) passa pelo portão
> de resolução e grava a imagem **girada** — ressalva R1 do relatório, pendência
> em `PENDENCIAS.md`, a fechar antes de fiar a interface.
>
> **Fechada pela S20a** (2026-09-17, `SESSOES/S20a_Correcao_Rotate.md`): o
> planejador passou a **recusar** a página com `/Rotate`, com o número na
> mensagem, e há um teste por rotação (`S20RotacaoTests`). A S20a **recusa**, não
> converte: aceitar a página girada continua sendo trabalho pendente
> (`PENDENCIAS.md`) e a fiação de interface não foi feita.

## Não fazer

- Não aplicar em página inteira de uma vez (só na região editada).
- Não usar IA generativa/nuvem.
- Não prometer perfeição: se a reconstrução não ficar boa, oferecer desfazer
  visivelmente.

## Commit

`git commit -m "S20: edição de escaneado com reconstrução de região"`
