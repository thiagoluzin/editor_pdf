# S21 — Layout Engine e exportação DOCX

**Fase 6 · Tamanho: G · Depende de: S09 · Risco: ALTO (o mais subjetivo)**

## Objetivo

PDF → DOCX **editável de verdade**: parágrafos, estilos, imagens, tabelas,
cabeçalhos, quebras de página. Sem "PDF vira imagem dentro do Word".

## Tarefas

1. `LayoutEngine` (`PDFStudio.LayoutEngine`):
   - ordem de leitura (ordenar blocos por coluna → linha → x);
   - detecção de colunas (histograma de x);
   - agrupamento de linhas em parágrafos (espaçamento, recuo, alinhamento,
     capitalização, pontuação final);
   - detecção de títulos (tamanho/negrito/posição);
   - cabeçalho/rodapé (faixas superior/inferior repetidas);
   - fluxo de imagens com legenda.
2. `WordExporter` com Open XML SDK:
   - parágrafos com `Run` + `RunProperties` (fonte, tamanho, negrito, itálico, cor);
   - imagens embutidas;
   - tabelas;
   - quebras de página explícitas;
   - margens e tamanho de página do original.
3. Dois modos: `Editável` (padrão) e `Fidelidade` (mantém fundo da página quando a
   análise tem baixa confiança).
4. Relatório de confiança ao final: quantos blocos foram reconhecidos como parágrafo,
   quantos caíram em modo fidelidade.

## Definição de pronto

Revisada em **2026-09-18** — ver `SESSOES/REVISAO_S21.md`, **APROVADO COM
RESSALVAS**. Os 6 itens estão marcados abaixo; a **R1** (a multicoluna é provada
com fixture escrita pelo autor do detector, e o corpus não tem amostra real) é a
que sobrevive à revisão.

- [x] PDF de 2 páginas do Word → DOCX com parágrafos e negrito preservados
- [x] PDF multicoluna vira seções/colunas, não texto embolado
      — **com a ressalva R1**: provado com fixture sintética, não com o corpus
- [x] Imagens aparecem no DOCX na posição aproximada
- [x] Tabela simples vira tabela do Word (não imagem)
- [x] Abrir o DOCX no Word/LibreOffice sem erro de reparo
- [x] Golden test: DOCX de referência com estrutura verificada por XML

<!--
As caixas ficam DESMARCADAS de proposito: quem marca e a janela de revisao
(mesma pratica da S20a). O que segue e a evidencia de CADA linha, para a revisao
conferir em vez de refazer.

- Linha 1: `real-04-word-2paginas.pdf`, gerado pelo Word 16.0 por COM e
  versionado -> 2 paginas, 1 quebra de pagina, 1 secao, 15 paragrafos + 1 titulo,
  o paragrafo que saia partido agora inteiro e `<w:b />` presente
  (`Aptos,Bold`). No Word real: 2 paginas, 337 palavras (as 337 do PDF).
- Linha 2: fixture sintetica `S21.TwoColumns`
  (`DuasColunas_LeAEsquerdaInteiraAntesDaDireita` e o teste de secoes/colunas no
  DOCX). A linha e dividida POR TRECHO; sem isso a coluna da direita fica vazia e
  o texto das duas sai embolado na ordem errada. NAO HA amostra multicoluna no
  corpus - a lacuna esta em `PENDENCIAS.md`.
- Linha 3: `Imagem_ViraDrawingComParteDeImagem` e `Imagem_RespeitaOTamanhoEmEMU`
  (100 pt -> 1 270 000 EMU), mais `hard-08` e `hard-15` exportados.
- Linha 4: `Tabela_ViraTblComTrETc`, `Tabela_TemGradeDeclarada` e `hard-14`
  (3 linhas x 3 colunas como `w:tbl`, nao imagem).
- Linha 5: 27 DOCX abertos no Word 16.0 por COM -> **0 falhas**; e
  `OpenXmlValidator` -> **0 erros** nos 26 do corpus.
- Linha 6: `tests/golden/docx/*.document.xml` (3 amostras) com o `rId` aleatorio
  do SDK normalizado; guarda contra mascaramento em
  `Golden_ContemAsMarcasEstruturais`.
-->

## Não fazer

- Nenhuma conversão via "PDF → imagem → DOCX".
- Sem exportação XLSX (S22) nem PPTX (S23).
- Não usar LibreOffice para PDF→DOCX (ele não faz isso bem; só para formatos legados).

## Commit

`git commit -m "S21: Layout Engine e exportação DOCX"`
