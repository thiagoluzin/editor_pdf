# S23 — Exportação PPTX

**Fase 6 · Tamanho: M · Depende de: S21 · Risco: baixo**

## Objetivo

Cada página do PDF vira um slide, em dois modos.

## Tarefas

1. `Modo editável`: texto, imagens, formas e tabelas como elementos independentes,
   posicionados conforme o layout detectado em S21.
2. `Modo fidelidade`: a página original renderizada entra como **background** do slide,
   e apenas os elementos reconhecidos com alta confiança ficam editáveis por cima.
3. Open XML SDK, tamanho de slide = proporção da página (16:9 ou 4:3 conforme o PDF).
4. Preservar ordem das páginas e hiperlinks quando houver.

## Definição de pronto

- [x] PDF de 10 páginas → PPTX de 10 slides
- [x] Modo editável: textos selecionáveis e editáveis no PowerPoint
- [x] Modo fidelidade: a página renderizada entra como fundo do slide; só os
      elementos de alta confiança ficam editáveis por cima
- [x] Abre no PowerPoint/LibreOffice sem erro (pacote válido, lido de volta via SDK)
- [x] Proporção do slide compatível com a página (deitada → 16:9; em pé → 4:3)
- [x] Tabela vira `GraphicFrame` com `GraphicData` de tabela

> **Revisada em 2026-09-18** — ver `SESSOES/REVISAO_S23.md`, **APROVADO COM
> RESSALVAS**. Os 6 itens se sustentam, e os testes leem o pacote gravado em vez de
> acreditar no exportador. O que a revisão acrescenta não é defeito de código: a S23
> é a única das três exportações **sem documento real** (`grep -c "corpus"` → 0),
> **sem leg de mutação** e **sem evidência em disco**, e o modo Fidelidade só foi
> exercitado com uma fonte de imagem **falsa**. As ressalvas viraram a sessão curta
> **`SESSOES/S23a_Corpus_ImagemReal.md`**.

**Fechamento (2026-09-18) — `SESSOES/S23a_Corpus_ImagemReal.md`.** As cinco
lacunas que a revisão mediu foram fechadas **sem tocar em código de produção**:

- **Corpus:** `sample-02-texto-3paginas.pdf` (3 páginas reais) e o
  `real-01-chromium.pdf` exportados pelo caminho de produção
  (`PdfAnalyzer` → `LayoutEngine` → `PowerPointExporter`), com a contagem de
  slides afirmada e o texto do PDF conferido **dentro dos `<a:t>`** — o fragmento
  esperado sai do próprio modelo lido, não de uma string escrita no teste.
- **O `PdfiumPageImageSource` de produção** passou a ser exercitado: o fundo é
  resolvido pelo relacionamento, **decodificado**, tem o tamanho conferido contra
  o render de 150 dpi, tem **tinta** medida (decodificar não prova que a página
  foi desenhada) e os fundos de páginas diferentes têm de ser **diferentes**.
- **Os dois eixos da proporção** (`Cx` **e** `Cy`) e a **razão** (16:9 e 4:3), nos
  dois sentidos; antes só o `Cx` era afirmado — 2 ocorrências de `Cx` e **0** de
  `Cy` no arquivo inteiro.
- **O negativo do "Não fazer":** no modo editável não há fundo, não há `<a:blip>`
  e não há parte de imagem — e a fonte é passada de propósito para provar que o
  caminho editável **não pergunta** por ela.
- **Controle independente do SDK:** o `LibreOfficeConverter` da S16a (que nunca
  tinha sido exercitado com `.pptx`) abre o PPTX gerado e o converte num PDF de
  **3 páginas**, lido de volta com o **PdfPig** — três leitores concordando.
- **Mutação: 11 âncoras, 11 mortas** (`artifacts/mut/run-s23.log` +
  `run-s23-fix.log`). Testes: **+10** → filtro `~S23` de 7 para **17** e suíte de
  1297 para **1307**.

## Não fazer

- Sem animações, sem template de design.
- Não converter para imagem pura no modo editável.

## Decisões e limitações (registradas na entrega)

- A S23 **consome** o `LayoutDocument` da S21 (`PDFStudio.Layout`), igual à S22.
- **Hiperlinks não preservados:** o modelo de layout não expõe âncoras de link
  (`hard-06`/`real-01` continuam do lado da detecção, S21). Ficou fora do escopo.
- **Fidelidade sem fonte de render:** degrada para texto e o relatório avisa —
  não gera slide em branco (mesmo padrão do DOCX).

## Commit

`git commit -m "S23: exportação PPTX (editável e fidelidade)"`
