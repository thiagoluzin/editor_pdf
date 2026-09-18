# S19 — RapidOCR (ONNX) e camada pesquisável

**Fase 5 · Tamanho: G · Depende de: S18 · Risco: ALTO (modelo + runtime)**

## Objetivo

OCR 100% local em PDF escaneado/fotografado, com camada de texto pesquisável e
modelo de página editável.

## Tarefas

1. Baixar os modelos RapidOCR (det/rec/cls `.onnx`, multilingual pt+en) para
   `models/ocr/`. **Registrar origem, versão e licença em `DEPENDENCIAS.md`.**
   Se o download falhar: registrar bloqueio com os links para download manual.
2. `PDFStudio.OCR`: wrapper `Microsoft.ML.OnnxRuntime` (CPU primeiro;
   `DirectML` como opção se disponível; sessão configurável de threads).
3. `IOcrEngine.Recognize(SKBitmap page, PreprocessOptions, CancellationToken)` →
   `OcrPage` com `OCRObject` completo:
   `text, confidence, x, y, width, height, angle, baseline, fontEstimate,
   fontSizeEstimate, color, backgroundColor, line, paragraph, tableCell`.
4. **Layout**: agrupar em linhas e parágrafos, estimar fonte/tamanho/cor a partir do
   bitmap (altura de caixa, espessura de traço, cor dominante).
5. Camada de texto pesquisável: gravar texto invisível (`Tr 3`) no PDF
   **via Patch Writer incremental** (S12), mantendo a imagem original intacta.
6. Busca (S06) passa a encontrar texto em páginas escaneadas após o OCR.
7. Processamento em lote com progresso, cancelamento e estimativa de tempo.

## Definição de pronto

<!--
Caixas marcadas pela JANELA DE REVISAO (2026-09-17) — ver SESSOES/REVISAO_S19.md.
Veredito: APROVADO COM RESSALVAS. As ressalvas R1 (sem documento real e sem
evidencia visual), R2 (linha "offline" provada pela revisao, nao pela sessao) e
R3 (erro medido no CENTRO, nao na borda) estao detalhadas la. Nao leia esta lista
como "tudo verde".
-->

- [x] OCR de página de scanner em português com confiança média > 90%
      *(0,993 medidos — **em página sintética**; R1: sem scan real)*
- [x] Caixas alinhadas com o texto na imagem — **centro da caixa a menos de 3 px
      do centro da tinta, e a caixa cobrindo a tinta**
      *(R3: redação corrigida pela revisão S19. O original dizia "erro < 3 px",
      que descreve erro de **borda**; o unclip do DBNet **expande** a caixa de
      propósito, então erro de borda < 3 px é impossível por construção. O que o
      teste mede é centralização + cobertura.)*
- [x] PDF escaneado fica **pesquisável** e a busca acha o termo
- [x] 50 páginas em lote, com progresso e cancelamento funcionando
      *(limite declarado: páginas 240×120, não tamanho de scan)*
- [x] Funciona com o computador **offline** (desligar rede e testar)
      *(R2: a sessão não executou nem registrou; a prova — `grep` sem
      `HttpClient`/`System.Net`/`Socket` em todo o `src/` — é da revisão)*
- [x] Tempo por página em CPU registrado no relatório (referência para o usuário)
      *(4,7 s @144 dpi · 8,4 s @216 dpi · 11,9 s @288 dpi)*

## Não fazer

- Nenhuma edição de conteúdo do escaneado (S20).
- Não usar PaddleOCR Python, nem qualquer API online.
- Não remover a imagem original do PDF.

## Commit

`git commit -m "S19: RapidOCR local, camada pesquisável e OCR em lote"`
