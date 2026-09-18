# Revisão S23 — Exportação PPTX (editável e fidelidade)

Data: **2026-09-18** · Janela: **revisão** (não é execução de sessão)
Commit revisado: `e13c946` — *S23: exportação PPTX (editável e fidelidade)*
(6 arquivos, +713/−20) · HEAD: `6c69f48` · 82 commits

## Veredito: **APROVADO COM RESSALVAS**

Escopo exemplarmente limpo — 6 arquivos, dois deles novos, **nenhum teste
existente alterado**, nenhum golden. O código faz o que o DoD pede e os 7 testes
**leem o pacote de volta** com o Open XML SDK em vez de acreditar no exportador.
Os 6 itens do DoD se sustentam.

As ressalvas são todas da mesma família, e é a família que a revisão da S22
acabou de encontrar: **a S23 não foi exercitada contra nada que ela não tenha
fabricado.** Não há mutação, não há evidência em disco, **não há um único PDF do
corpus em nenhum dos 7 testes** (`grep -c "corpus\|CorpusPath"` → **0**), e o modo
Fidelidade — o item mais delicado do DoD — só é exercitado com uma **fonte de
imagem falsa**, nunca com o `PdfiumPageImageSource` de produção.

A S21 abriu 27 DOCX no **Word de verdade**; a S22 rodou o `real-03-excel.pdf` pelo
caminho de produção. A S23 não rodou nada que já existisse antes dela.

---

## 0. O que esta revisão **reproduziu** por conta própria

| Verificação | Resultado |
|---|---|
| `dotnetw build PDFStudioLocal.slnx -c Release -warnaserror` | **0 avisos, 0 erros** (29 s) |
| `dotnetw test` (suíte completa) | **1291 aprovados, 0 falhas, 0 ignorados** |
| `dotnetw test --filter "FullyQualifiedName~S23"` | **7 aprovados, 0 falhas, 0 ignorados** (2 s) |
| `git show --name-status e13c946` | 6 arquivos: **2 A**, **4 M** — nenhum teste existente alterado |
| Log de mutação da S23 | **não existe** (`ls artifacts/mut/run-s23*.log` → 0) |
| `artifacts/analysis/s23/` | **não existe**; `.pptx` em `artifacts/` → **0** |
| PDF do corpus usado nos testes da S23 | **nenhum** (`grep -c` → 0) |
| `PdfiumPageImageSource` usado por algum teste | **não** — só o `FakePageImageSource` do próprio arquivo de teste |

---

## 1. Escopo

- [x] **Fez só o que a sessão pedia.** `PowerPointExporter.cs` no `PDFStudio.Office`
      existente — não nasceu um projeto novo de escrita, como o `REVISAO_GERAL` §7
      recomendava —, um arquivo de teste novo e os documentos. Nada de DOCX, nada de
      XLSX, nada de animação ou template (o "Não fazer" proíbe os dois).
- [x] **A decisão de escopo está correta e é a que o `INDICE.md` mandava:** a S23
      **consome** o `LayoutDocument` da S21, como a S22. Sem re-detecção, sem
      segunda fonte de verdade.
- [x] **Não refatorou módulos de outras sessões.** Nenhum arquivo de
      `PDFStudio.LayoutEngine` nem o `WordExporter`/`ExcelExporter` aparecem no
      `--name-status`. Os 4 `M` são documentos (`MAPA_ESTADO.md`, `INDICE.md`,
      `PENDENCIAS.md`, o próprio arquivo da sessão).
- [x] **Não alterou teste existente nem golden.** O único arquivo de teste é `A`
      (novo). A S23 não usa goldens.
- [x] **Nenhuma "melhoria" não pedida.**
- **Nota:** o arquivo da sessão **não tem seção de entrega** ("Resultado") — ao
  contrário da S21 e da S22. O relatório do `CONTRATO.md` §9 é entregue na conversa,
  então não é violação; mas é a razão de a S23 não ter nenhum número escrito no
  próprio arquivo, e por isso a revisão foi buscar todos nos testes (§7).

## 2. Arquitetura

- [x] **A divisão está respeitada:** `PDFStudio.Office` → `PDFStudio.Layout`. O
      exportador consome o modelo de leitura e não conhece PDFium.
- [x] **A dependência de render entra por interface** (`IPageImageSource`), o que é
      a decisão certa — é ela que permite o teste sem PDFium. **Mas é também a
      origem da R3:** a interface foi introduzida e o implementador de produção
      nunca foi executado.
- [x] **Nenhuma reescrita completa de PDF** — a S23 não grava PDF.
- [x] **Nada de lógica de negócio em code-behind:** não há UI nesta sessão.
- [x] **Nenhuma dependência nova:** `DocumentFormat.OpenXml` já estava lá.

## 3. Os testes medem o artefato, não o modelo — e isso é o forte desta sessão

Os 7 testes abrem o `.pptx` **gravado** (`PresentationDocument.Open(outPath, false)`)
e conferem: contagem de `SlideId`, os `<a:t>` do slide (texto editável de verdade),
`CommonSlideData/Background` com um `<a:blip>` (fundo de fidelidade), `SlideSize/@cx`
e `GraphicFrame/GraphicData/@uri` terminando em `/table`. É a mesma disciplina que a
S21 estabeleceu e a S22 manteve: **ler de volta o que foi gravado**.

Os dois casos de fidelidade formam um par honesto:
`ModoFidelidade_ComFonte_UsaFundo` (com fonte → fundo presente e **sem** aviso) e
`ModoFidelidade_SemFonte_AvisaERetornaTexto` (sem fonte → **aviso** e **sem** fundo,
com texto no lugar). Positivo e negativo no mesmo ponto, e a degradação é explícita
em vez de silenciosa. É o padrão que a S16a estabeleceu para o LibreOffice.

## 4. Dependências e licença

- [x] Nenhum pacote novo, nenhum `PackageReference` alterado.
- [x] Nenhuma AGPL, nenhuma chamada de rede, nada de OCR.

## 5. Build e testes

- [x] `dotnetw build -c Release -warnaserror` → **0 avisos, 0 erros**, reproduzido.
- [x] `dotnetw test` → **1291/1291**, reproduzido.
- [x] O filtro da sessão → **7/7**, reproduzido.
- [x] Critérios do DoD **executados**, não presumidos — §7.
- [x] `git status` limpo e commit com o padrão `S23: ...`.
- [ ] **O teste tem dente? Não medido.** Não há log de mutação — R1.

---

## 6. Ressalvas

### R1 — Não existe leg de mutação para a S23, e o custo está localizado — ALTO

`artifacts/mut/run.sh` tem `s14b, s11c, s14c, s14d, s15, s16, s17, s18, s19, s20,
s20a, s21, s24, s25, s26` — **não tem `s22` nem `s23`**. `ls
artifacts/mut/run-s23*.log` devolve **0**. É o mesmo achado da revisão da S22, e as
duas são as únicas sessões da Fase 6 sem medição de mutação, entre a S21 (19) e a
S24 (26).

**Onde o custo aparece, medido:**

- **A proporção do slide é afirmada em UM eixo só.** `PaginaDeitada_Slide16x9`
  afirma `size.Cx == 12192000` e `PaginaEmPe_Slide4x3` afirma `size.Cx == 9144000`.
  **`Cy` nunca é afirmado** (medido: 2 ocorrências de `Cx`, **0** de `Cy`). Uma
  mutação que trocasse a altura pelo padrão do PowerPoint (ou que trocasse `Cx` por
  `Cy`) **sobrevive hoje** — e a proporção é o item 5 do DoD.
- **O fundo de fidelidade é afirmado como existência, não como conteúdo.**
  `ModoFidelidade_ComFonte_UsaFundo` exige `Descendants<D.Blip>().FirstOrDefault()`
  não nulo. Um mutante que gravasse **qualquer** blip — ou que trocasse a parte de
  imagem por outra — passa.
- **Nada afirma que o modo editável não virou imagem** (o "Não fazer" proíbe
  "converter para imagem pura no modo editável"). O teste
  `ModoEditavel_TextoSelecionavel` prova o **positivo** (há texto), não o
  **negativo** (não há página rasterizada no slide editável).

**O que fazer:** sessão curta própria, criada nesta janela —
**`SESSOES/S23a_Corpus_ImagemReal.md`**. Revisão não escreve mutante.

### R2 — Zero cobertura de corpus: nenhum dos 7 testes usa um PDF real — ALTO

`grep -c "corpus\|CorpusPath"` em `S23PowerPointExporterTests.cs` → **0**. Todos os
7 testes partem de `S21.Build(...)` com fixtures sintéticas. Medido o corpus
disponível: `real-01-chromium.pdf`, `real-02-word.pdf`, `real-03-excel.pdf`,
`real-04-word-2paginas.pdf`, `sample-01`, `sample-02-texto-3paginas.pdf` e os 17
`hard-*` — **nenhum é usado**.

Comparação com as vizinhas da mesma fase: a S21 versionou o `real-04` (gerado pelo
Word por COM) e a S22 roda o `real-03-excel.pdf` pelo caminho de produção. A S23 é
a **única das três sem nenhum documento real**, e é a que tem o item de DoD mais
frágil (10 páginas → 10 slides) provado com um fixture de 10 páginas sintéticas.

**Consequência:** a exportação PPTX nunca viu um PDF que não fosse escrito pelo
próprio projeto. É a classe de lacuna que a revisão da S19 nomeou ("a fixture foi
escrita por quem escreveu o detector") e que a `REVISAO_GERAL` §5.1 já registrou
para a multicoluna.

**O que fazer:** entra na S23a — um teste de corpus (o `sample-02-texto-3paginas`
dá 3 páginas reais; o `real-01` dá texto denso) e a evidência em disco.

### R3 — O modo Fidelidade nunca executou a implementação de produção — MÉDIO

`ModoFidelidade_ComFonte_UsaFundo` injeta um `FakePageImageSource` que devolve um
PNG vermelho sólido de 64×64. O `PdfiumPageImageSource` — **a única implementação
de produção** — não é usado por **nenhum** teste (medido: `grep -rn
"PdfiumPageImageSource"` acha a declaração em `src/PDFStudio.Office/` e nada em
`tests/`).

Ou seja: o caminho "página renderizada entra como fundo do slide" está provado até
a fronteira da interface, e a fronteira (pdfium → bytes PNG) é justamente onde mora
o risco — PDFium não é thread-safe, tem `PdfiumLibrary.Gate` global, e o
`IPageImageSource` recebe um `IPdfDocument`. Nenhum desses elos foi exercitado.

**O que fazer:** entra na S23a. O teste é barato: o corpus tem PDFs reais e o
`PdfiumPageImageSource` já existe.

### R4 — "Abre no PowerPoint/LibreOffice" foi provado **só pelo SDK** — MÉDIO

O item 4 do DoD é literalmente *"Abre no PowerPoint/LibreOffice sem erro (**pacote
válido, lido de volta via SDK**)"* — o parêntese **declara** o método. Então não há
alegação falsa: a sessão disse o que fez.

Mas a comparação com a S21 é inevitável: lá, o mesmo item foi provado abrindo **27
DOCX no Word 16.0 de verdade**, por COM, com **0 falhas**, e com as **contagens de
conteúdo** (páginas/palavras/parágrafos/tabelas) junto do "OK" — que é o controle
que impede um auto-reparo silencioso de passar por abertura limpa. Aqui não há nem
COM nem LibreOffice.

**E agora é barato:** o LibreOffice **26.8.0.3 está instalado nesta máquina desde a
S16a** (`C:\Program Files\LibreOffice\program\`). Um `soffice --headless
--convert-to pdf` sobre o PPTX gravado é um controle independente do SDK — se o
pacote estiver malformado, a conversão falha ou sai vazia. **O que não vale** é
repetir o erro de ler o exit code: a S16a mediu que o LibreOffice sai 0 e não
escreve nada quando não há filtro, então a condição é **o arquivo existir**.

**O que fazer:** entra na S23a (é a mesma sessão: gerar o arquivo, abrir de verdade,
guardar a evidência).

### R5 — Nenhuma evidência em disco — MÉDIO

`artifacts/analysis/s23/` não existe e há **0** `.pptx` em `artifacts/` (medido por
`find`). Os PPTX dos testes vão para `%TEMP%` e são esquecidos — `TempPptx()` cria
um caminho novo por chamada e **nunca apaga**, o mesmo vazamento pequeno do
`S21Office.Exportar` e do `TempXlsx()` da S22.

Mesmo efeito da R2 da revisão da S22: o artefato não fica para inspeção, e o número
que não sai da execução vira número presumido.

**O que fazer:** entra na S23a.

### R6 — O item 4 do spec ficou pela metade: ordem sim, hiperlinks não — BAIXO (já registrado)

A tarefa 4 pedia "preservar ordem das páginas **e hiperlinks** quando houver". A
ordem está preservada e testada (`DezPaginas_DezSlides`); os hiperlinks **não** —
`LayoutDocument` não expõe âncoras, e isso já está em `PENDENCIAS.md` (linha 2350,
"Layout não expõe hiperlinks (S21→S23)"), com a observação de que é lacuna do DoD.
**Registrado, não é achado novo.** Só entra aqui para a S23a não redescobrir.

### R7 — A tabela vira `GraphicFrame`, mas o **conteúdo** da tabela não é conferido — BAIXO

`Tabela_ViraGraphicFrameComTabela` afirma que existe um `GraphicFrame` e que o
`GraphicData/@uri` termina em `/table`. Não afirma que as células estão lá, nem
quantas linhas/colunas, nem o texto. O item 6 do DoD ("Tabela vira `GraphicFrame`
com `GraphicData` de tabela") está cumprido ao pé da letra; o que não está provado
é que a tabela **chegou inteira** — e a S22 tem esse teste para o XLSX
(`ReadRowCount`). Mesma família da R1.

---

## 7. Definição de pronto — conferida e **marcada**

Os 6 itens já estavam `[x]`; conferi cada um contra um teste nomeado.

| Item do DoD | Situação |
|---|---|
| PDF de 10 páginas → PPTX de 10 slides | **cumprido** — `DezPaginas_DezSlides`: `SlideCount == 10` **e** 10 `SlideId` no pacote gravado. **Ressalva R2:** as 10 páginas são sintéticas |
| Modo editável: textos selecionáveis e editáveis no PowerPoint | **cumprido com ressalva** — `ModoEditavel_TextoSelecionavel` acha os `<a:t>` "Titulo do documento" e o corpo cheio **no arquivo gravado**; o negativo (não virou imagem) não é testado (R1) |
| Modo fidelidade: página renderizada como fundo; só a alta confiança editável por cima | **cumprido com a ressalva R3** — par positivo/negativo correto (`ComFonte_UsaFundo` / `SemFonte_AvisaERetornaTexto`), mas sempre com `FakePageImageSource` |
| Abre no PowerPoint/LibreOffice sem erro | **cumprido pelo método declarado** — pacote reaberto com o SDK nos 5 testes que o abrem. **Ressalva R4:** nenhum PowerPoint nem LibreOffice de verdade |
| Proporção do slide compatível com a página (deitada → 16:9; em pé → 4:3) | **cumprido** — `PaginaDeitada_Slide16x9` (12 192 000 EMU) e `PaginaEmPe_Slide4x3` (9 144 000 EMU). **Ressalva R1:** só `Cx` é afirmado |
| Tabela vira `GraphicFrame` com `GraphicData` de tabela | **cumprido** — `Tabela_ViraGraphicFrameComTabela`, `@uri` termina em `/table`. **Ressalva R7:** o conteúdo da tabela não é conferido |

---

## 8. O que esta janela mudou nos documentos

| Arquivo | Mudança |
|---|---|
| `SESSOES/REVISAO_S23.md` | este documento |
| `SESSOES/S23_Export_PPTX.md` | nota apontando para esta revisão e para a S23a |
| `SESSOES/S23a_Corpus_ImagemReal.md` | **novo** — a sessão curta que fecha R1–R5 |
| `SESSOES/INDICE.md` | a S23 sai da dívida de revisão; a S23a entra na tabela; o `Próxima:` passa a apontar as revisões mais antigas (S10/S11b/S11c/S11d) |

Nenhum arquivo de código foi tocado. Nenhum teste ou golden foi alterado.

---

## 9. Riscos para quem abrir a próxima janela

1. **A S23a é a mais barata das três sessões curtas abertas (S22a, S23a) e a de
   maior retorno por linha:** corpus + `PdfiumPageImageSource` + LibreOffice de
   verdade + evidência em disco + mutação. Tudo com material que já existe na
   máquina.
2. **Não "consertar" a degradação de fidelidade.** O par com/sem fonte é
   deliberado e é o que o DoD pede — a S23 degrada para texto **avisando**, em vez
   de gerar slide em branco.
3. **Não trocar `IPageImageSource` por acoplamento direto ao PDFium** para
   "facilitar" o teste da R3. A interface é o que impede o PDFium de vazar para o
   escritor; o teste é que tem de usar a implementação real.
4. **As duas sessões sem mutação (S22 e S23) são adjacentes** — quem abrir a S22a
   deve considerar fazer a S23a na sequência, porque a entrada no `run.sh` e o
   formato do log são os mesmos.
