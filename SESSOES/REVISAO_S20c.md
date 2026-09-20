# Revisão S20c — painel de regiões, sessão e save pela fonte única

Revisão em **modo rápido** (CONTRATO §6b) executada em 2026-09-20, na madrugada
seguinte à sessão e **antes de abrir nova janela** — regra da casa: revisar
antes de avançar.

## Veredito: **APROVADO COM CORREÇÃO APLICADA (R1)**

Um defeito real foi encontrado e corrigido na própria revisão (commit
`dc5c8e5`): **vazamento dos previews promovidos**. O `Aplicar` promove o par
(Antes/Depois/Comparação) a estado corrente; o `Prever` seguinte o substitui
**sem** passar pelo descarte do candidato (`_candidato` já é nulo, e o
`DescartarCandidato` retorna cedo) — os 3 bitmaps de cada decisão aplicada
iam para o GC sem `Dispose` (armadilha 4, ~2 MB por decisão, nativo do
Skia). O comentário do próprio método prometia o descarte e o código não
cumpria; nenhum teste cobria o ciclo Prever→Aplicar→Prever (o existente cobre
só Prever→Prever). Corrigido com `Dispose` antes da substituição + teste
assassino; filtro S20c **22/22** pós-fix (21 + 1).

## 0. Evidência de verificação

A revisão **não re-executou a rodada completa** — §6b.1 manda um ciclo por
janela, e a evidência abaixo é da janela da S20c:

- Leg `s20c` no harness escopado: **13/13 mutantes mortas** (C28 exigiu o
  filtro completo por regra do próprio gate, morto pelas 2 integrações de
  render real), restauração md5-idêntica nas 6 fatias.
- Build completo `--no-incremental` **0 aviso / 0 erro**; suíte completa
  **1407/1407** (1386 + 21 da sessão; 22 após o R1).
- Evidência UIA de ponta a ponta (OCR → painel → preview 400% → aplicar →
  salvar → reabrir) com prova byte-level: `VALOR TOTAL R$ 750,00` na camada
  do PDF salvo, gravação incremental 8421→35251 bytes, 2 `%%EOF`.

## 1. O que a revisão leu

Os 7 commits (`b767916`…`d4a2102` + `5bb1ec0`) contra o doc da sessão; o
código em disco: `ScannedEditSession.cs` (motor inteiro), `ScannedEditStore.cs`
(armazém), `ScannedEditWriter.BuildPagePatchTip` (tip), 
`ScannedRegionPanelViewModel.cs` (painel inteiro) e a fiação da
`MainViewModel` (registro no OCR, save mesclado, cristalizar no reabrir).

## 2. O que a sessão acertou (o que vale registrar)

- **Fonte única do save com segunda montagem estruturalmente impossível**: o
  armazém guarda estado pequeno (sem bitmap) e tanto o patch so-de-camada
  quanto o de imagem+camada saem exclusivamente dele — a camada que o viewer
  guarda é a MESMA instância registrada, não uma cópia.
- **A descoberta do tip do writer, medida e comentada no lugar**: N regiões
  via `BuildPagePatch` anexariam N streams do mesmo XObject (N−1 mortos,
  ~24 MB cada, xref apontando para o último); `BuildPagePatchTip` grava um
  bitmap, um patch, um stream — e o doc do método explica o porquê para a
  próxima manutenção.
- **Oráculo de byte-identity com render real** (Pdfium): o patch da sessão é
  igual byte a byte ao caminho da S20 sobre o documento real — e o segundo
  teste prova a armadilha 3 (um stream com 2 decisões), que é exatamente o
  que o tip resolve.
- **Honestidade nos dois extremos**: os testes de integração usam
  `Assert.Fail` com motivo (passar em silêncio mentiria numa máquina sem
  OCR), e o doc registra o que ficou fora (ajustes manuais, diálogo de
  XObject compartilhado — ambos em `PENDENCIAS.md`).
- **Modo rápido cumprido**: commit a cada marco (6 marcos + registro),
  um ciclo de verificação por janela, filtro por lista de nomes de classe.

## 3. Observações (sem ação; nenhuma com defeito medido)

1. **Edição identidade não é recusada na tela**: selecionar uma região e dar
   Prever/Aplicar sem trocar o texto aplica uma decisão sem efeito visual
   (o script UIA da própria sessão esbarrou nisso, com o TextBox errado —
   o mecanismo funcionou, mas gravou uma decisão inútil). O motor aceita;
   a tela poderia avisar ou recusar quando `NovoTexto == CurrentText`.
   Encaminhado como nota na pendência de ajustes manuais (mesma tela).
2. **`CriarSessao` do painel captura só `ArgumentException`** (armadilha 2);
   o `Prever` trata `ObjectDisposedException` da sessão fechada por baixo,
   mas `Aplicar`/`Desfazer` não — hoje inalcançável porque só
   `FecharSessao` dispõe (e zera o campo). Se um dia o dispose cruzar
   threads, ampliar **junto com um teste**.
3. **XObject compartilhado**: o patch carrega `AllowShared` e o writer recusa
   com motivo quando falso — caminho seguro; falta só o diálogo de
   confirmação (pendência registrada, não dívida desta sessão).

## 4. Encaminhamento

Dívida de revisão **zerada**. Pendências vivas continuam as duas da sessão
(ajustes manuais de estilo; diálogo de XObject compartilhado). Nada
bloqueado para a próxima janela.
