# S05 — Miniaturas e navegação

**Fase 1 · Tamanho: M · Depende de: S04 · Risco: baixo**

## Objetivo

Painel lateral de miniaturas (estilo Acrobat) e navegação fluida por teclado e clique.

## Tarefas

1. Painel esquerdo com `ListBox` virtualizado de miniaturas (largura ~120 px).
2. Render das miniaturas em **background**, em escala baixa (ex.: 0.15), progressivo:
   as visíveis primeiro, o resto depois, sempre cancelável.
3. Cache de miniaturas em disco (`%LOCALAPPDATA%\PDFStudioLocal\cache\thumbs\`,
   chave = hash do arquivo + índice da página + revisão).
4. Navegação: clique na miniatura vai para a página; `PageUp/PageDown`, `Home/End`,
   setas; campo "ir para página" na barra de status.
5. Sincronização bidirecional: rolar o documento seleciona a miniatura correspondente.
6. Indicador visual da página atual.

## Definição de pronto

- [ ] PDF de 500 páginas: miniaturas aparecem progressivamente, UI nunca trava
- [ ] Memória estável (não manter 500 bitmaps em RAM)
- [ ] Segunda abertura do mesmo arquivo usa o cache de disco (visivelmente mais rápido)
- [ ] Rolar o documento atualiza a seleção da miniatura
- [ ] Cancelar a abertura de outro arquivo não mistura miniaturas

## Não fazer

- Sem arrastar/reordenar páginas ainda (S15).
- Sem busca (S06).
- Não renderizar miniaturas na thread de UI.

## Commit

`git commit -m "S05: miniaturas com cache em disco e navegação"`
