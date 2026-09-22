# Índice de sessões

Uma janela por sessão. Abra a janela, cole o **prompt padrão** (abaixo) trocando `SXX`,
deixe executar, depois **volte aqui** e peça a revisão (`revise S07`).

## Prompt padrão

```
Leia D:\editor_pdf\SESSOES\CONTRATO.md e D:\editor_pdf\SESSOES\SXX_Nome.md.
Execute APENAS a sessão SXX, seguindo o contrato. Não invente escopo extra.
Se algo do plano estiver errado, pare e registre em D:\editor_pdf\SESSOES\BLOQUEIOS.md.
Ao terminar, entregue o relatório final do item 9 do contrato.
```

## Legenda

Tamanho: **P** (até ~20 min) · **M** (~20–50 min) · **G** (50+ min, considerar subdividir)
Status: `[ ]` pendente · `[~]` em execução · `[x]` concluída · `[!]` travada (ver BLOQUEIOS.md)

## Fase 0 — Fundação

| # | Sessão | Tam. | Depende | Status |
|---|---|---|---|---|
| S01 | Ambiente e repositório | P | — | [x] |
| S02 | Solution e projetos | P | S01 | [x] |
| S03 | PDFium nativo (P/Invoke + render) | M | S02 | [x] |
| S03a | Correções da revisão (R2/R2b/R2c) | P | S03 | [x] |

## Fase 1 — Viewer

| # | Sessão | Tam. | Depende | Status |
|---|---|---|---|---|
| S04 | Shell WPF e viewer | M | S03 | [x] |
| S05 | Miniaturas e navegação | M | S04 | [x] |
| S05a | Correção: `PageBitmapCache` thread-safe | P | S05 | [x] |
| S06 | Seleção de texto e busca | M | S05 | [x] |

## Fase 2 — Modelo de documento

| # | Sessão | Tam. | Depende | Status |
|---|---|---|---|---|
| S07 | PdfAnalyzer (PdfPig) | M | S03 | [x] |
| S08 | Classificação de página | P | S07 | [x] |
| S09 | Overlay de objetos e inspetor | M | S08 | [x] |

## Fase 3 — Edição (crítica)

| # | Sessão | Tam. | Depende | Status |
|---|---|---|---|---|
| S10 | Command stack, journal, workspace | M | S09 | [x] |
| S10a | Correção da revisão S10: versão do journal, asserção de atomicidade, filtro de mutação | M | S10 | [ ] |
| S11 | TextEngine nível 1 — Native Edit | G | S10 | [x] |
| S11b | Estilo de texto e inserção de texto novo | M | S11 | [x] |
| S11ba | Correção da revisão S11b: mutação, filtro e decisão do subset | P | S11b | [ ] |
| S12 | Incremental Patch Writer | G | S11 | [x] |
| S12b | Save/Save As na UI (conecta o writer) | P | S12 | [x] |
| S13 | Reflow nível 2 + pixel diff | G | S12 | [x] |
| S14 | Reconstrução de fonte (nível 3) | M | S13 | [x] |
| S14b | Editor de imagens (inserir/substituir/extrair) | M | S12, S09 | [x] |

## Fase 3b — Fiação de UI da edição *(criada depois de executar a Fase 3)*

A Fase 3 fechou no **Core**: S11b (texto) e S14b (imagem) entregaram comandos
completos, testados e medidos em documento real — e **nenhuma das duas ligou os
comandos à interface**. Decisão do usuário em 2026-09-15: ligar a edição à
interface **antes** da Fase 4. Quatro sessões, cada uma verificável sozinha.

| # | Sessão | Tam. | Depende | Status |
|---|---|---|---|---|
| S11c | UI: painel de estilo de texto editável (fonte, corpo, cor) | M | S11b, S09, S12b | [x] |
| S11ca | Correção da revisão S11c: evidência do painel, legibilidade das telas, recusa mensurável | P | S11c | [ ] |
| S11d | UI: modo "inserir texto novo" (arrastar caixa e digitar) | M | S11c | [x] |
| S11da | Correção da revisão S11d: filtro nomeado, leg de mutação (I01–I05), asserir qpdf --check | P | S11d | [x] |
| S14c | UI: imagem no overlay — seleção, mover, redimensionar, excluir, dpi | G | S14b, S09 | [x] |
| S14d | UI: trocar, inserir e extrair imagem pelos diálogos de arquivo | M/G | S14c | [x] |

**Ordem:** S11c → S11d → S14c → S14d. As duas primeiras reaproveitam o painel e
o overlay de texto que já existem; as duas últimas precisam que a imagem passe a
existir na UI (hoje há **zero** referências a `ImageObject` em
`PDFStudio.App`/`PDFStudio.UI`).

**Tamanho da S14d corrigido na especificação (2026-09-15):** o índice dizia `M`;
medido, é `M/G`. As três operações são fiação, mas a imagem **inserida** nunca
foi ligada ao modelo, ao picker nem ao overlay, e sem isso a inserção grava um
bloco que não aparece antes de salvar. Os quatro defeitos medidos e o que falta
estão em `S14d_UI_Dialogos_Imagem.md`.

## Fase 4 — Páginas, merge, criação

| # | Sessão | Tam. | Depende | Status |
|---|---|---|---|---|
| S15 | Page Manager | M | S10 | [x] |
| S16 | Merge (PDF + imagens + Office) | G | S15 | [x] |
| S16a | Office → PDF (LibreOffice headless) | P/M | S16 | [x] |
| S17 | Split e criar PDF | M | S15 | [x] |

## Fase 5 — OCR

| # | Sessão | Tam. | Depende | Status |
|---|---|---|---|---|
| S18 | Pré-processamento de imagem | M | S08 | [x] |
| S19 | RapidOCR + camada pesquisável | G | S18 | [x] |
| S19a | Correções da revisão S19: guarda de rede | P | S19 | [x] |
| S20 | Edição de página escaneada | G | S19 | [x] |
| S20a | Correção da revisão S20: página com `/Rotate` recusada | P | S20 | [x] |
| S20b | UI: OCR da página na interface (modelos, progresso, camada) | M | S19, S20/S20a, S18 | [x] |

## Fase 6 — Exportação Office

| # | Sessão | Tam. | Depende | Status |
|---|---|---|---|---|
| S21 | Layout Engine + export DOCX | G | S09 | [x] |
| S22 | Tabelas (consome S21) + XLSX | G | S21 | [x] |
| S22a | Correção da revisão S22: mutação e evidência | P | S22 | [x] |
| S23 | Export PPTX | M | S21 | [x] |
| S23a | Correção da revisão S23: corpus, imagem real e evidência | P | S23 | [x] |
| S23b | Fiação de UI da exportação Office (menu "Exportar para") | M | S21, S22, S23 | [x] |

## Fase 7 — Finalização

| # | Sessão | Tam. | Depende | Status |
|---|---|---|---|---|
| S24 | Compressão | M | S12 | [x] |
| S25 | Segurança (senha, assinatura) | P | S12 | [x] |
| S26 | Lote e instalador | M | várias | [~] |
## Ordem recomendada

Fluxo principal (entrega valor mais cedo):

```
S01 → S02 → S03 → S04 → S05 → S06 → S07 → S08 → S09
      → S10 → S11 → S12 → S13 → S14
      → S15 → S16 → S17
      → S18 → S19 → S20
      → S21 → S22 → S23
      → S24 → S25 → S26
```

Atalhos possíveis: S15/S16/S17 podem vir logo após S10 (não dependem de edição).
S24/S25 podem vir logo após S12.

## Sessões criadas depois da auditoria de cobertura

- `S03a` correções da revisão (alpha type, teste de render, falha silenciosa)
- `S11b` trocar fonte/tamanho/cor + inserir texto novo
- `S14b` inserir/substituir/extrair/remover imagem
- `S16a` Office → PDF no merge (LibreOffice headless, opcional; degradacão honesta)
- `S11c`/`S11d`/`S14c`/`S14d` fiação de UI da edição (Fase 3b) — a Fase 3
  entregou o Core e não ligou nada à interface
- `S05a` correção: `PageBitmapCache` thread-safe — não veio de revisão nem da
  auditoria, e sim do **log do aplicativo** (28 exceções em quatro dias) lido
  durante a verificação do instalador da S26. Ver `SESSOES/S05a_Cache_Thread_Safe.md`.
- `S26a` correção: `publish.ps1` 100% ASCII (o `pwsh` documentado não existia e o
  5.1 morria no parser) e idempotente (a 2ª publicação aninhava `native/native`).
  Ver `SESSOES/S26a_Publish_Executavel.md`.
- `S26b` extensão: a cópia editável do PDF que o gravador incremental recusa é
  oferecida **na abertura** — o achado da S26 dizia que "a decodificação podia ser
  oferecida pela janela". Medida **única** do suporte de gravação no motor (o
  writer passou a delegar), preparo com o qpdf embarcado
  (`--object-streams=disable`, que resolve `/ObjStm`, xref stream e
  linearização) sem nunca tocar no original, e uma pergunta antes de abrir, com a
  barra dizendo o que foi aberto. Verificação: suíte **1452/1452**, leg de mutação
  novo (`s26b`, 10 âncoras, **10 mortas**, filtro de 33 testes) e evidência de
  janela no app **instalado** com o laudo real nas duas respostas, com o arquivo
  gravado conferido pelo `pdfium.dll` embarcado. Ver
  `SESSOES/S26b_Copia_Editavel.md`.
- `S22a` correção da revisão S22: a S22 era a única sessão da Fase 6 **sem leg de
  mutação** e **sem evidência em disco**, e o formato numérico do XLSX (moeda,
  percentual, data) não era afirmado por nenhum teste. **Entregue em 2026-09-18**:
  10 âncoras, **10 mortas** (as quatro do formato pelos testes novos), os XLSX e
  o `export.txt` em `artifacts/analysis/s22/`, e a seção **§29** no
  `MAPA_ESTADO.md` — que é o número que a linha 159 já citava. Ver
  `SESSOES/S22a_Mutacao_Evidencia.md`.
- `S23a` correção da revisão S23: a S23 era a única das três exportações **sem
  documento real** (`grep -c "corpus"` → 0), **sem leg de mutação** e **sem
  evidência em disco**, e o modo Fidelidade só rodou com uma fonte de imagem
  **falsa** — o `PdfiumPageImageSource` de produção nunca foi executado.
  **Entregue em 2026-09-18**: corpus pelo caminho de produção, o PDFium real
  exercitado (fundo decodificado, medido e distinto por página), os dois eixos da
  proporção, o negativo do modo editável, o controle independente pelo
  LibreOffice (PPTX → PDF de 3 páginas, lido pelo PdfPig) e **11 âncoras, 11
  mortas**. Ver `SESSOES/S23a_Corpus_ImagemReal.md`.
- `S23b` fiação de UI da exportação Office: **os três exportadores existiam e não
  eram alcançáveis** — o `PDFStudio.App` nunca referenciou o `PDFStudio.Office`
  (`grep "Exportar"` no app devolvia **0**), então não havia nem item de menu.
  Achado pelo uso, não por revisão: o DoD da Fase 6 fala de formato e conteúdo, e
  não de janela (as sessões da Fase 5 diziam "pela janela"; as da Fase 6, não).
  **Entregue em 2026-09-21**: `OfficeExportPipeline` (analisar → layout → gravar,
  com recusa explícita e relatório), `SaveOfficeAs` no diálogo, o submenu *Arquivo
  → Exportar para* (Word/Excel/PowerPoint) e **7 testes** sobre o corpus real;
  fiacao provada pela janela em `artifacts/uia_evidencia_fase6.ps1` (DOCX e PPTX
  gravados a partir do menu, com o texto conferido dentro do pacote). Ver a secao
  da Fase 6 em `SESSOES/PENDENCIAS.md`.
- `S10a` correção da revisão S10 (**a mais antiga da dívida**, e a primeira das
  sessões curtas que **mexe em código de produção** — as outras eram só teste).
  Três achados: o `ReadAll` do journal **não valida `version`**, então um journal com
  `"version":99` carrega em silêncio — exatamente o que o DoD complementar proíbe, e o
  teste homônimo da armadilha 11 nunca faz bump; a asserção de atomicidade do
  workspace é `File.Exists(ws.Path + ".tmp-*")`, com o `*` **literal**, e por isso
  **não pode falhar**; e **o filtro da sessão não existia** (`~S10` casa 0 testes,
  porque os testes são nomeados por assunto). Ver `SESSOES/S10a_CommandStack_Journal.md`
  e `SESSOES/REVISAO_S10.md`.
- `S11ba` correção da revisão S11b: a S11b é a **sessão mais bem testada da dívida**
  (79 testes, corpus real, par positivo/negativo, evidência em disco desde a execução),
  e o que falta é **medição de mutação** — `run.sh` não tem `s11b`. O filtro é a
  armadilha: `~S11b` casa **2 dos 79** testes (só o `S11bEvidenceTests`) e sai verde —
  pior que casar zero, porque *parece* funcionar. Mais dois achados: a tarefa 2 pedia
  *subset* e o artefato mede **fonte inteira** (+570 217 B numa linha — a política é
  deliberada e vem da S14, mas o texto da tarefa nunca foi reconciliado), e o item
  "abre em outro leitor" tem **dois** leitores (PdfPig + PDFium) na inserção e nenhum
  no estilo. Ver   `SESSOES/S11ba_Estilo_Insercao_Mutacao.md` e `SESSOES/REVISAO_S11b.md`.
- `S11ca` correção da revisão S11c: a S11c é uma sessão de UI **excepcionalmente
  documentada** (10 armadilhas, medição de terreno antes de executar, 4 telas versionadas
  como evidência) e o que falta é **durabilidade da evidência** e um **filtro de mutação
  nomeado**. O `9/9` que o commit afirmava era **verdadeiro** — re-executei o harness
  (`bash artifacts/mut/run.sh s11c`) e veio **9/9 PEGA**, `RESTAURACAO: identica` (md5
  `3743ca75…`), build final 0 erros, suíte **1307/1307**. Mas **não havia log** para
  provar — `artifacts/` é ignorado pelo git, então a execução da mutação não é
  versionada e o número vivia só no commit. Ressalva: o teste de evidência do painel ancora
  um defeito nomeado no `BLOQUEIOS.md` (a correção é sessão própria); e o DoD
  "conte tudo, conte uma linha por vizinho" é honrado literalmente (`RedDominantCount` = 0
  em cada vizinho, com asserção de que ≥3 vizinhos existem — não passa por vacuidade).
  Ver `SESSOES/S11ca_UI_Estilo_Evidencia.md` e `SESSOES/REVISAO_S11c.md`.
- `S11da` correção da revisão S11d: a S11d é da mesma família exemplar da S11c (12
  armadilhas, evidência em documento real `hard-12`, recusa que não deixa rastro), mas
  tem **três lacunas de prova** que a revisão isolou. **R1 (MÉDIO):** o filtro `~S11d`
  casa **4 dos 41** testes (só `S11dEvidenceTests`; `TextInsertionPlannerTests` com 37
  métodos fica de fora porque o nome não contém "S11d") — mesma família de S11b/S11c.
  **R2 (MÉDIO):** `run.sh` tem caso `s11c` mas **não** `s11d`, então a cobertura de
  mutação do planner (recusa ignorada, arrasto invertido, sequência `p0/new{n}`,
  caixa vazia, stream reescrito) é **não verificada**.  **R3 (BAIXO):** `qpdf --check` /
  `check-pdf-invariants.py` é **documentado mas nunca assertido** — nenhum teste xUnit
  o executa. Correção em `SESSOES/S11da_UI_Inserir_Correcao.md` e
  `SESSOES/REVISAO_S11d.md`. **Entregue em 2026-09-18** (a janela anterior parou por
  queda de energia sem tocar em código): filtro explícito registrado (41 testes, medido),
  **5 mutantes I01–I05, 5 mortos** (I02 virou "tirar a ordenação" porque trocar os cantos
  seria mutante equivalente — `FromEdges` ordena), e o `S11dInvariantsTests` executa e
  asserta o `qpdf --check` no PDF salvo (veredito como frase, não como "sem error" —
  a frase de sucesso do qpdf contém a palavra "errors"), com controle negativo de
  arquivo quebrado e SKIP visível por `FactAttribute`. Suíte: **1348 verdes**.
- `S20b` a fiação de UI que a Fase 5 nunca teve e que a `REVISAO_GERAL` chamava
  de "S27 (ou S20b)". Era mais que "falta o painel": **nenhum projeto de `src/`
  referenciava `PDFStudio.OCR`** — o motor nunca era instanciado no aplicativo e
  o instalador carregava 14 MB de `models/` sem consumidor. **Entregue em
  2026-09-18** (as duas passadas: motor T1–T2 e costura T3–T8): decisões no
  motor (`OcrModelLocator`, `OcrRasterPlan`, `PageOcrService` — 30 testes), UI
  liga e notifica (item com tooltip do caminho procurado, motor `Lazy` fora da
  thread de UI, progresso síncrono, cancelamento, camada gravada no salvamento
  via `ApplyScannedEdit` só-de-camada que **substitui** a camada velha — re-OCR
  não duplica texto), painel da S18 hospedado e amarrado ao `Recognize`,
  mutação `s20b` com **19 mutantes, 8 do serviço mortos** no run (H01 provou-se
  letal antes, quando ficou mutado na árvore e a suíte o derrubou com dimensões
  IGUAIS na mensagem), 1357 verdes e `PDFStudio.OCR.dll` no publish. A evidência
  visual dirigida por UIA (2026-09-19) provou o ciclo completo no publish e
  pegou seis defeitos de costura — inclusive o lock do Pdfium no `File.Replace`
  do salvamento ("Salvo:" nunca tinha aparecido em log) e a duplicação de
  camada pelo caminho anexo da S19; ver §"Verificação final" do doc. A edição de
  região (**S20c**) é a próxima e consome o `OcrPage` que a interface agora
  produz. Ver `SESSOES/S20b_UI_OCR_Escaneado.md`. **Revisada em 2026-09-19** —
  `SESSOES/REVISAO_S20b.md`, **`APROVADO COM RESSALVAS`**: build 0/0, suíte
  (1381) e filtro da sessão (30) reproduzidos, e o **leg de mutação re-executado
  nesta revisão: 19/19 PEGA, restauração idêntica** — o `19/19` do doc era
  composto (17/19 no run oficial + caso temporário `s20bh`) e agora tem log
  único que o sustenta. Ressalvas: R1 a escala do raster vem da LARGURA
  (registrar em PENDENCIAS), R2 os estados pendentes de camada sobrevivem a
  transições e o par (`Ocr`, `Camada`) viaja separado (destino S20c), R3 os 352
  linhas de `MainViewModel` seguem sem teste (estrutural; a evidência UIA que
  pegou seis defeitos de costura é a garantia), R4 o retry do gravador dorme
  em espera fixa. Nada bloqueia a S20c.
- `S27` o slot do **Jev** (System One, TypeSafe) para a recomendação de OCR,
  inspirado no `herdr-jev` (Flávio Martil): decisões type-safe com probabilidade
  calibrada sobre **features numéricas** da página (nunca conteúdo). **Postura
  local-first preservada**: o guardião do contrato §5 (`ContractSemRedeTests`)
  rejeitou o primeiro desenho (cliente HTTP no Analysis) — o limite da rede
  ficou **fora do processo**, no adaptador `tools/jev-triage.ps1` por
  stdin/stdout, o mesmo padrão do qpdf da S16. Sem `PDFSTUDIO_JEV_TOOL` o
  comportamento é idêntico ao de hoje: heurística da S08 decide sozinha. Página
  ambígua (**faixas por tipo da S08** — corrigido na S27a, era "< 0,5") e Jev
  ativo → consulta; confiante → heurística;
  **nunca lança** (fallback com motivo). **Entregue em 2026-09-19**: 24 testes
  novos (transporte injetado, sem rede), suíte **1381/1381**, build 0/0.
  Ver `SESSOES/S27_Triagem_Jev_Slot.md`. **Revisada em 2026-09-19** —
  `SESSOES/REVISAO_S27.md`, **`APROVADO COM RESSALVAS`**: build, suíte (1381) e
  filtro da sessão (24/24, contagem medida) reproduzidos; a decisão de
  subprocesso e o roteamento "só a ambígua" elogiados; ressala R1 de **documento
  divergente da API entregue** (`RecomendarOcrAsync`/`RecomendacaoOcr` no doc vs.
  `DecidirAsync`/`PageTriageDecision` no código, com faixa de ambiguidade e
  payload também divergentes), R2 de **transporte real (`ConsultarPorSubprocesso`)
  sem exercício por teste** — inclusive o filho não é morto no timeout (lição da
  árvore de processos da S16a não aplicada), R3 de **leg de mutação ausente** e
  R4/R5 menores (asserção do payload sensível à cultura do host; teto de 1,5 s
  assumido, não medido), além do **Jev não registrado em `DEPENDENCIAS.md`**. Encaminhamento: sessão curta
  S27a; **nada disso bloqueia a S20c**. **S27a executada no mesmo dia** —
  `SESSOES/S27a_Triagem_Transporte.md`: transporte de produção endurecido e
  testado (kill de árvore, dreno de stderr, exit ≠ 0 explícito; +5 testes de
  PowerShell real), leg `s27a` **13/13 PEGA**, R1 reconciliada no doc da S27,
  R4 com cultura invariante e Jev/TypeSafe registrado em `DEPENDENCIAS.md`;
  suíte **1386/1386** (R5 — medir a latência real — espera a API key).

Ver `AUDITORIA_COBERTURA.md` para o mapeamento completo contra o `projeto.md`.

## Estado real do projeto

Ver **`MAPA_ESTADO.md`** (raiz do projeto) — o retrato fiel do que está feito,
do que falta e do que está errado, atualizado a cada revisão. O corpo do mapa
fica defasado entre §28 e §30; **o addendum §31 (2026-09-19) é o retrato vivo**.

Resumo em 2026-09-19: **36 de 36** sessões do plano concluídas mais as extensões
S16a, S19a, S20a, **S20b**, S26a, **S27** e **S27a** — todas as fases fechadas;
S26 só dever a verificação do instalador em máquina limpa. Suíte: **1386
aprovados, 0 falhas** (build `-c Release -warnaserror` → 0 avisos, 0 erros,
reproduzido pela S27a). **S27 revisada** (`REVISAO_S27.md`, `APROVADO COM
RESSALVAS`) e **S20b revisada** (`REVISAO_S20b.md`, `APROVADO COM RESSALVAS`;
leg `s20b` re-executado: 19/19). **S27a executada**
(`S27a_Triagem_Transporte.md` — R1–R4 da revisão da S27 resolvidas; leg `s27a`
**13/13 PEGA**; **revisada** — `REVISAO_S27a.md`, `APROVADO SEM RESSALVAS`,
modo rápido §6b). **Dívida de revisão zerada** — a S26 só deve a
verificação do instalador em máquina limpa. **S20c executada**
(`S20c_Edicao_Regiao_UI.md`, 2026-09-19 — painel de regiões com preview a 400%
e aplicar/desfazer fechando a Fase 5 pela janela; leg `s20c` **13/13 PEGA**;
suíte **1407/1407**; o que ficou fora do escopo está registrado no doc).
**S20c revisada** em 2026-09-20 (`REVISAO_S20c.md`, modo rápido §6b —
`APROVADO COM CORREÇÃO APLICADA`: R1 vazamento dos previews promovidos no
Prever pós-Aplicar, corrigido no `dc5c8e5` com teste assassino; filtro S20c
**22/22** pós-fix). Dívida de revisão **zerada**. **S20d executada** em
2026-09-20 (pendência 1 da S20c, modo rápido §6b, sem doc próprio — registro
no `PENDENCIAS.md`): ajustes manuais no painel com parser de cultura
invariante no motor, recusa de edição identidade na porta, promove as opções
previstas; leg `s20d` **3/3 PEGA** (C34–C36; C35 sobreviveu na 1ª rodada e
exigiu teste novo pelo gate); harness com cronometragem nativa (`TEMPO` por
id e total, estreou a 18s/mutante); build 0/0, suíte **1417/1417**.
**Pendência 2 da S20c resolvida** no mesmo dia (`dd7642d`): diálogo de
confirmação para XObject compartilhado no save (molde S14b; remonta com
`allowShared` ao confirmar; teste de contagem/propagação no store) — build
0/0, suíte **1418/1418**. Re-medidas de custos dos legs: W (`s26`) ~22
s/mutante escopado, K (`s24`) **26/26 PEGA**, ~17 s/mutante limpo (A/B −35%);
detalhes nos docs da S24/S26. **S20d revisada** em 2026-09-20 (turno noturno,
`REVISAO_S20d.md`, modo rápido §6b — `APROVADO`: R1 `NaN`/`Infinity`
escapavam do gate de positivo do parser (`NaN <= 0` é `false`), corrigido com
`IsFinite` no mesmo gate + teste novo (`6591bc8`); filtro `S20dParser` 9/9.
Pendência da S17 resolvida no mesmo turno (`d754ab3`: teto absoluto → invariante
de escala com referência de 50 páginas na mesma execução; filtro Split 83/83).
**S20e executada e revisada** no mesmo turno (pendência "Edit síncrono" da S20):
`PreverAsync` na sessão (worker roda o Edit sobre cópia, adoção guardada na
thread da UI) + `AsyncRelayCommand` com cancelamento e adoção exclusiva na VM
(`a33da8d`); a revisão (`REVISAO_S20e.md`, modo rápido §6b — `APROVADO COM
CORREÇÃO APLICADA`) achou R1 (guarda de adoção cego ao Prever sincrono →
corrupção de decisão; corrigido com a época da sessão e ponto único de
instalação) e R5 (cópia lendo bitmap da sessão dentro do `Task.Run` → crash
0xC0000005; cópia tomada sincronamente) — `b9eb58f`, suíte **1423/1423**.
**Checklist da máquina limpa** criado no mesmo dia (`CHECKLIST_MAQUINA_LIMPA.md`):
passo a passo do fechamento do DoD do instalador (geração com ISCC, instalação,
uso offline e desinstalação, com as medidas de rede e resíduos que o DoD pede) —
pronto para executar numa máquina sem SDK/Inno Setup.

Resumo anterior (2026-09-17): **31 de 36** sessões concluídas (S01–S14 + S03a + S11b +
S11c + S11d + S12b + S14b + S14c + S14d + S15 + S16 + S17 + S18 + S19 + **S19a** +
S20 + S20a + **S21**).
Fases 0, 1, 2, 3, 3b, **4 e 5** fechadas; **Fase 6 aberta** com a **S21**
(Layout Engine + exportação DOCX) entregue. Suíte: **1097 aprovados, 0 falhas**
(build `-c Release -warnaserror` → 0 avisos, 0 erros). **S20 revisada** (2026-09-17) —
`REVISAO_S20.md`, **`APROVADO COM RESSALVAS`**: a revisão reproduziu build (0/0)
e suíte (994 verdes), leu a evidência visual e **mediu por pixel** um buraco não
coberto pela sessão — página com `/Rotate 180` (ou quadrada com `/Rotate 90`)
passa pelo portão de resolução e grava a imagem **girada**, porque o bitmap do
PDFium é a vista **exibida** e o XObject está no espaço do **conteúdo**. Correção
entregue pela **S20a** (2026-09-17): o planejador passou a **recusar** a página
com `/Rotate`, com o número na mensagem, antes de fiar a interface. **S19 revisada**
(2026-09-17) — `REVISAO_S19.md`, **`APROVADO COM RESSALVAS`**: o leg de mutação é
o melhor do projeto (18 mutações; 2 furos reais de cobertura e 1 mutante
equivalente, os três diagnosticados e corrigidos **em teste**), e a regra de ouro
está provada por bytes. A ressalva é de **cobertura de entrada**: a sessão mediu
tudo contra páginas que ela mesma desenhou, **nunca rodou em documento real** e
**não gerou evidência visual** — o corpus tem `hard-11-scan-com-camada-ocr.pdf`
(imagem em 91,6% da página) e ele passou ao largo. A linha do DoD "funciona
offline" nunca foi executada nem registrada; a revisão provou-a por varredura
(nenhum `HttpClient`/`System.Net`/`Socket` em `src/`). Correção proposta:
sessão curta `S19a`.
A S20 fecha a Fase 5 (OCR) trocando o texto **dentro da fotografia** de uma
página escaneada — máscara da tinta, reconstrução do fundo (cor dominante da
moldura ou `Cv2.Inpaint`) e redesenho com SkiaSharp, com o resto da imagem
**byte-idêntico** e a camada pesquisável trocada no mesmo `incremental update`.
A **S20a** fecha o buraco que a revisão mediu: `ScannedEditPlanner.Plan` recebe
`pageRotation` (**obrigatório** — um padrão `0` é um portão que o próximo
chamador esquece) e recusa qualquer valor diferente de zero com o motivo na mão;
8 testes novos (`S20RotacaoTests`), um por rotação, com o caso que o portão por
dimensão aceitava (imagem quadrada + `/Rotate 90`), evidência em **arquivo
real** com `/Rotate 180` e a medição do achado **versionada** (a grade exibida
gravada de volta sai 100,0000 % igual ao giro de 180° e 65,0000 % igual ao
original). O **tratamento completo** (aceitar a página girada) é *feature* e
ficou registrado em `PENDENCIAS.md`.
Ver `MAPA_ESTADO.md` §25 (S20) — e a nota de numeração nele: as seções §25–§27
para S17/S18/S19 não existem (dívida em `PENDENCIAS.md`).

A **S21** abre a Fase 6 entregando o caminho PDF → DOCX **editável de verdade**:
o `PDFStudio.Layout` (namespace `PDFStudio.Layout`, para não colidir com a
**classe** `PDFStudio.Core.Editing.LayoutEngine` — colidir dava 14 erros `CS0234`
em código que a sessão não tocou) reconstrói colunas, parágrafos, títulos,
cabeçalho/rodapé, tabelas e imagens a partir do `PageModel`, e o
`PDFStudio.Office` grava o pacote com o **Open XML SDK 3.3.0**. O defeito real da
sessão foi o **agrupamento de parágrafos**: a folga de uma linha quebrada é a
largura de uma **palavra**, não um número fixo — em texto alinhado à esquerda —, e
**3 dos 16 parágrafos** de um Word de verdade saíam partidos em dois (folgas de
13,6 e 24,5 pt contra um limiar de 12 pt). O limiar passou a ser **fração da
medida** (`WrappedLineFillRatio`, 0,85 — que já existia em `LayoutOptions` e
**nunca era lido**), com a medida do corpo vinda de duas bordas robustas
(percentil 80 à direita, percentil 20 à esquerda). Prova fora do teste: **27 de
27** DOCX abertos no **Word 16.0 por COM** sem erro de reparo e **0 erros** do
`OpenXmlValidator` nos 26 do corpus; a linha do DoD foi medida no
`real-04-word-2paginas.pdf` — Word de 2 páginas gerado por COM e **versionado**,
para que a linha não ficasse **presumida**. Suíte: **1097 aprovados, 0 falhas**;
mutação: **19 de 19 letais** (4 mutações precisaram ser corrigidas: 1 lacuna de
teste real e 3 que não mediam nada — ver §26). Ver `MAPA_ESTADO.md` §26 (S21).

S15 abriu a Fase 4
(Páginas, Merge, Split, Criar PDF) com a decisão de design certa — **in-place ×
produtor**: reordenar/girar/duplicar/excluir/inserir em branco são incrementais
e nunca chamam `qpdf`; extrair faixa, inserir de outro PDF e **merge** são o
oposto, sempre `qpdf` em subprocesso com `ArgumentList`. Ver `MAPA_ESTADO.md`
§23 (S15) e §24 (S16).
*(Parágrafo histórico — a Fase 4 já fechou; ver o "Resumo em 2026-09-17" acima.)*
Fases 0 a 5 entregues. **Atenção:** "entregue" **não** é "revisada" neste projeto.
As revisões existentes são S01–S03, S04–S06, S07, S08, S09, **S10**, S11, **S11b**, S12,
S12b, S13, S14, **S19**, S20, **S20a**, **S21**, **S22** e **S23**. **Sete sessões
entregues nunca foram revisadas** — S14b, S14c, S14d, S15, S16, S17 e S18.
A dívida, o estado medido e o plano de continuação estão em
`SESSOES/REVISAO_GERAL_2026-09-17.md`. S07, S08 e S09 aprovadas com ressalvas —
`REVISAO_S07.md`, `REVISAO_S08.md`, `REVISAO_S09.md`. Corpus real
(Word/Excel/Chromium) incluído; defeitos expostos por documento real
foram corrigidos (ver `MAPA_ESTADO.md` §11).

A S09 fechou as armadilhas que a revisão tinha escrito antes de executar: o
hit-test por **quadrilátero** (o AABB de texto em diagonal cobre 4,29× a área
do bloco — medido em `hard-16`) e um **único** `IEditCapabilityEvaluator` (a UI
não tem nenhuma regra de editabilidade própria, verificável por teste).

**Duas coisas que a S09 NÃO entregou**, e que a revisão precisa cobrar:

1. **As anotações continuam sem extração.** A revisão da S08 tinha registrado
   que "a extração completa de anotações é trabalho da S09 (overlay/inspetor)".
   Não foi feito: `PageModel` ainda só tem `FormWidgetCount`/`HasAcroForm`.
   Link, destaque, carimbo, comentário e texto flutuante não existem no modelo,
   logo não aparecem no overlay nem no inspetor. Ver `PENDENCIAS.md`.
2. **`ModelBounds` × `Core.Pdf.PdfRect` continuam as duas** — a S09 era a
   primeira sessão a encostar nas duas ao mesmo tempo e não unificou (a
   pendência previa S08/S09). Segue aberta para a S10.

**Fase 6 fechada (2026-09-17):** S21 (DOCX) + S22 (XLSX, consome a tabela da
S21 via `PDFStudio.Tables`/`ExcelExporter`, valor numérico de verdade, cabeçalho
em negrito, mesclagens, aviso sem tabela) + S23 (PPTX, editável e fidelidade, 1
slide por página, proporção 16:9/4:3). O `PDFStudio.Office` é o dono da escrita.

Próxima: **a dívida de revisão.** A **S20a** foi revisada em 2026-09-17
(`REVISAO_S20a.md`), e a **S21**, a **S22** e a **S23** em 2026-09-18
(`REVISAO_S21.md`, `REVISAO_S22.md`, `REVISAO_S23.md`) — **as quatro APROVADO COM
RESSALVAS**. A `REVISAO_GERAL_2026-09-17.md` §7 pedia "S20a e S21 primeiro", e
está feito: as três exportações da Fase 6 estão revisadas.

**O padrão que a Fase 6 deixou, e as duas sessões que ele abriu — as duas
entregues em 2026-09-18.** A S21 tem mutação (19) e documento real (o `real-04`
gerado pelo Word por COM); a S22 e a S23 **não tinham nem um nem outro** — eram
as duas únicas sessões da Fase 6 sem leg de mutação, e a S23 era a única das três
exportações sem **nenhum** PDF do corpus. A **S22a** fechou o lado da S22 (10
mutantes, **10 mortos**; a evidência em `artifacts/analysis/s22/`; a seção §29 no
`MAPA_ESTADO.md`). A **S23a** fechou o lado da S23 (**11 mortos**): corpus pelo
caminho de produção, o `PdfiumPageImageSource` de produção finalmente exercitado
(o fundo resolvido pelo relacionamento, decodificado, medido e **distinto por
página**), os **dois eixos** da proporção, o negativo do modo editável e o
controle independente pelo **LibreOffice** (PPTX → PDF de 3 páginas, lido de
volta com o PdfPig). Ver `SESSOES/S23a_Corpus_ImagemReal.md`.

**Com isso a Fase 6 está fechada de verdade:** as três exportações têm revisão,
leg de mutação, documento real e evidência em disco.

A **S10** foi revisada em 2026-09-18 (`REVISAO_S10.md`) — **APROVADO COM RESSALVAS**
—, e a sessão curta **S10a** (`S10a_CommandStack_Journal.md`) foi aberta para fechar
os achados. É a **primeira das sessões curtas que mexe em código de produção** (as
outras eram só teste): o `ReadAll` do journal não valida `version`, a asserção de
atomicidade do workspace usa um curinga literal e por isso não pode falhar, e o
filtro da sessão **não existia** (`~S10` casava 0 testes).

Depois dela, a **S11b** foi revisada em 2026-09-18 (`REVISAO_S11b.md`) — também
**APROVADO COM RESSALVAS** —, com a sessão curta **S11ba**
(`S11ba_Estilo_Insercao_Mutacao.md`). É o **contraexemplo útil**: mesma família de
achado da S10 (sem leg de mutação), mas a execução é claramente melhor — 79 testes,
documentos reais do corpus (`hard-09`, `hard-12`), o par positivo/negativo no mesmo
ponto e evidência em disco desde o primeiro dia. Duas particularidades: o filtro
`~S11b` casa **2 dos 79** testes (pior que casar zero, porque *parece* funcionar), e a
tarefa 2 pedia *subset* enquanto o artefato mede **fonte inteira** (+570 KB numa linha).

Depois dela, a dívida de revisão mais antiga é a **S11c**, seguida de S11d — a
lista completa está no parágrafo "Fases 0 a 5 entregues", acima.
Das sessões de execução, **S26 está [~] parcial**
(engrenagem, empacotamento e **tela Lote** entregues; falta só a verificação do
instalador em máquina limpa). A **S16a foi fechada em 2026-09-17** — o usuário
instalou o LibreOffice e o conversor entrou com degradação honesta mais
`docs/INSTALACAO.md`; o que **não** foi feito é a **fiação de UI** do aviso de
instalação, que mora em `PDFStudio.App` e por isso ficou fora do escopo. A
**fiação de UI da edição de escaneado** continua sem sessão própria; o que falta
para **aceitar**
a página com `/Rotate` (em vez de recusá-la) está em `PENDENCIAS.md`.

### S24 — Compressão (entregue em 2026-09-17)

`PDFStudio.Compression` (namespace próprio; conferido que não colide com nada
em `PDFStudio.Core`). Decisão sobre o **modelo**, leitura de pixels pelo
PdfPig, reamostragem com SkiaSharp (Mitchell), gravação incremental reusando o
`ImageEngine`/writer da S14b, compactação com qpdf e deduplicação por assinatura
dos pixels. 37 testes; mutação de 9 ids **todas mortas**.

Três achados que mudam o que a sessão entrega:

- **Atualização incremental faz o arquivo CRESCER.** Os streams novos são
  anexados e os antigos ficam no prefixo, então reamostrar sozinho não tira um
  byte do disco. A redução só aparece depois da **compactação** (qpdf), que
  descarta os órfãos. Sem esse passo a S24 não entregaria o que promete.
- **Trocar o `Do` da duplicata não libera o stream.** O nome continua no
  dicionário de recursos da página, então o XObject abandonado não vira órfão e
  a compactação o mantém — medido: deduplicar deixava o arquivo **maior**
  (5979 → 8375). O ganho exige que o XObject perca os bytes (vira 1×1), e só
  quando é desenhado uma única vez.
- **`ResourceName` vem sem a barra** (`Im1`, não `/Im1`): escrever `Im1 Do`
  grava operador inválido, o arquivo abre e simplesmente não desenha.

**Segunda janela (2026-09-18): a superfície de usuário.** O que faltava era o
diálogo de perfil com o preview — a engrenagem existia e era invisível.

- **Preview:** `CompressionPreview`/`CompressionPreviewer` estimam, por perfil,
  o tamanho final (`45,0 MB → 6,2 MB  (−86 %) · 4 imagem(ns) reamostrada(s)`) a
  partir do que a reamostragem **sabe** que vai perder. A ressalva que acompanha
  é uma invariante, não enfeite: *a estimativa é um teto*.
- **Um buraco de projeto, achado ao ligar a tela:** o analisador é **puro**
  (trabalha sobre o modelo) e por isso nunca preenche `StreamBytes` — o preview
  cairia **sempre** no ramo "não foi possível estimar", uma função que existe e
  nunca funciona, sem erro que a denuncie. Fechado com `IImageStreamSizer`/
  `PdfImageStreamSizer` (que abre o arquivo) e com `ImageStreamBytes` extraído,
  para que o preview e o `CompressionPipeline` **meçam do mesmo jeito**.
- **Nome da saída:** `CompressionOutput.SugerirCaminho` (`-comprimido`, o mesmo
  sufixo do lote). Não é cosmético — nome sugerido igual ao do original
  transforma "Salvar como" numa sobrescrita silenciosa do documento do usuário.
- **Relatório medido:** `CompressionReport.ToDisplayText` diz o que **de fato**
  aconteceu, inclusive quando o arquivo **cresceu** — o que é possível, porque a
  compactação estrutural nem sempre vence num arquivo minúsculo.
- **Mutação:** 17 ids novos (K10–K26), **todos mortos**; 26 no total da sessão.

**Achado que só a captura de tela daria:** o aviso de degradação dizia *"O perfil
**Extreme** reduz a qualidade…"* — o nome do enum em inglês dentro de uma frase
em português, ao lado de um combo que mostra "Extremo", fazendo o usuário
procurar um terceiro perfil que não existe. O motor agora descreve o **efeito**;
quem exibe sabe o **nome**.

**Validação em PDF grande (o DoD pedia 45 MB):** o corpus não tem nenhuma imagem
XObject (medido com qpdf: **zero** em todos os candidatos; o
`hard-08-imagens-inline-xobject.pdf` tem imagens *inline*, que nenhuma reescrita
de objeto alcança), então o fixture foi construído — ruído RGB 4000×4000 embutido
por `FlateDecode` numa página 612×792 pt, ou seja ~470 dpi efetivos:

| | |
|---|---|
| original | 48 015 296 B (45,8 MB) |
| preview | `45,8 MB → 13,9 MB (−70 %)` |
| **medido** | **`45,8 MB → 2,8 MB (−94 %)`** |
| saída | `qpdf --check` limpo, 1 página |

O preview prometeu −70 % e a realidade entregou −94 %: a estimativa é teto **na
prática**, não só na intenção (ela ignora o codec real — no ramo do teto, bytes
crus do alvo; daí a folga).

### S25 — Segurança (entregue em 2026-09-17)

`PDFStudio.Security` (namespace próprio; conferido que não há classe
`Security`/`Protect`/`Encrypt`/`Crypto` em `src/`). Inspeção, proteção, remoção
de senha e detecção de assinatura — **tudo por subprocesso qpdf**. Não existe uma
linha de RC4 ou AES escrita à mão neste repositório, de propósito: criptografia
caseira é onde um editor local costuma errar.

Cinco achados, todos medidos no qpdf 12.4.1:

- **`--allow-insecure` produz um PDF que abre sem senha.** Com senha de abertura
  e senha de permissão vazia, o qpdf recusa e oferece essa flag. Geramos o
  arquivo e o testamos: `--show-encryption` descreve R=6 e AESv3, e o arquivo
  **abre sem pedir nada**. É proteção de fachada — a pior coisa que esta tela
  poderia entregar, porque o usuário sairia acreditando que protegeu. Com apenas
  senha de abertura, a de permissão recebe o **mesmo** valor; a flag nunca é
  emitida.
- **`--show-encryption` sai com código 0 tanto para "sem criptografia" quanto
  para "senha errada".** Quem usar o código de saída como "deu certo" trata PDF
  protegido como desprotegido — o erro na pior direção. A leitura é pela frase
  (`Incorrect password supplied`), e "exige senha" é **medido** chamando o qpdf
  sem senha: se a senha vazia foi rejeitada, o arquivo pede senha.
- **Arquivo ilegível saía como "protegido".** Num arquivo que não é PDF o qpdf
  sai com 2 e não escreve nada em stdout; a saída vazia caía no ramo
  "criptografado" e a tela pediria uma senha inexistente. Daí o
  `LeituraOk`/`Confiavel`: ausência de leitura nunca vira afirmação.
- **`--modify` e `--form` são ortogonais** (matriz de 6 combinações lida de volta
  com `--json`). Isso é o que permite "pode preencher formulário, mas não pode
  editar o texto" — o caso de uso real de contrato para assinatura.
- **A leitura semântica do `--json` enxerga assinatura dentro de `ObjStm`**,
  onde varrer bytes não vê. A varredura continua como plano B, mas a detecção
  informa **qual método** sustenta a resposta (`Origem`).

O DoD "PDF não abre sem ela em outro leitor" é verificado com o **PdfPig** —
outra biblioteca, outro decodificador. Conferir com o qpdf que gerou o arquivo
seria circular.

**A fiação de UI entrou na mesma janela.** `IPasswordPrompt` +
`PasswordPromptService` + `PasswordWindow` (PasswordBox, senha lida uma vez e não
guardada em campo); o `catch (PdfPasswordException)` do `MainViewModel` deixou de
dizer "será implementada na S25" e passou a pedir a senha (3 tentativas, motivo
da recusa de volta no diálogo) e a abrir uma **cópia** descriptografada num
temporário — o original nunca é tocado. A faixa "DOCUMENTO ASSINADO
DIGITALMENTE" vem de `SignatureInfo.Faixa`, e o Save consulta o `SignatureGate`
do motor: sem confirmação, `PodeEditar` é falso. A ordem "aviso antes de salvar"
virou contrato, não `if`.

**Continua só por API:** proteger, remover senha e escolher as quatro permissões
(a tela não tem menu para isso) — ver `PENDENCIAS.md`.

### Achado de suíte (2026-09-17): dois testes flaky, os dois consertados

A suíte tinha **duas** asserções que mediam a máquina em vez do código, e as
duas apareceram na mesma janela:

- **`SearchIndexTests.BuscaEmPdfGrande_DeveCompletarRapido`** asseria teto
  absoluto de 30 s para indexar 300 mil termos. Medido: **36,5 s** numa execução
  carregada (outro agente compilando e a mutação rodando) contra ~25 s numa
  tranquila. Passou a medir a invariante que de fato guarda — **escala linear** —
  contra uma referência de 30 páginas medida na mesma execução; um defeito
  quadrático daria ~100× e estoura mesmo numa máquina lenta.
- **`S26BatchTests.Paralelismo_respeita_o_limite`** afirmava "2 em voo" com uma
  operação instantânea, ou seja, dependia de sorte do escalonador. Agora um
  **portão** segura o item até o segundo chegar: a sobreposição é forçada com
  paralelismo 2 e impossível com paralelismo 1.

O segundo caso escondia um defeito **no próprio teste**: o item que estourava o
tempo limite saía sem decrementar o contador, e o vazamento fazia todo item
seguinte ver 2 em voo. Foi assim que a mutação W07 **sobreviveu** na primeira
tentativa de conserto — o teste passava medindo o próprio vazamento. Com o
`finally`, W07 volta a ser morta (vermelho em 9 s).

### S26 — Lote e instalador (parcial, 2026-09-17)

`PDFStudio.Batch`: o **núcleo** (planejador + runner) não depende de nada, e por
isso é testável sem um único PDF. A saída **nunca** é o original por construção
(sufixo, ou recusa quando a pasta de saída resolve para a origem). A operação
escreve num **temporário** e o runner faz o `File.Move` — "cancelar não deixa
arquivo corrompido" é consequência do contrato, não promessa de quem implementa.
Falha de um item vira linha no relatório, não aborta os outros 99.

`BatchOperations.Comprimir` liga o lote à compressão da S24 — **é o que faz o
"100 PDFs comprimidos em lote" do DoD deixar de ser promessa** (teste com 100
arquivos, progresso e relatório).

Empacotamento: `tools/publish.ps1` (self-contained win-x64), `installer/setup.iss`
(por usuário, sem UAC, sem serviço, sem auto-update) e `docs/PRIVACIDADE.md`.
Os **modelos de OCR vão juntos** (14 MB) em vez de baixados no primeiro uso:
o DoD exige funcionar com a internet desligada.

**Tela Lote (segundo corte, 2026-09-17):** `PDFStudio.UI/Batch/BatchPanel.xaml`
+ `BatchViewModel`, hospedados por `PDFStudio.App/BatchWindow.xaml` (menu
*Documento → Processar em lote...*). A tela é fina **de propósito**: quem decide
o que entra, para onde vai a saída, se o pedido pode começar e o que o relatório
diz é o motor, coberto pela suíte. A razão é medida: `PDFStudio.UI` é
`net10.0-windows` e a suíte é `net10.0`, então nada que ficasse na tela teria
teste. O que a tela exigiu do motor, tudo testado e mutado: `BatchCatalog` (as
operações com disponibilidade e motivo — e dono do sufixo da saída, antes um
dicionário privado do planejador), `BatchRequest`/`BatchValidator` (recusar
**antes** de começar: uma senha esquecida geraria cem erros), `BatchOperations.
Proteger` (ponte para a S25 por delegado — a recusa vira falha **com o motivo
real**), `BatchPauseGate` (pausa entre arquivos, retomável, cancelar funciona
pausado), `BatchPlanner.Expandir` (pasta vira os PDFs de dentro, um nível só) e
`BatchReport`/`BatchPlan.ToDisplayText` (o relatório nomeia cada falha e cada
recusa — é o único produto do lote que sobrevive ao fechamento da janela).

Três operações aparecem no seletor **apagadas, com o motivo no tooltip**: OCR (o
lote não escolhe motor nem modelos), Converter para Office (o lote não guarda o
formato de destino) e Mesclar (**não é operação de lote, por forma**: junta muitos
em um só, e o lote trata um por vez).

**Pendente:** só a verificação do instalador em máquina limpa. As **quatro
permissões** de proteção continuam sem interface — o lote aplica
`PdfPermissions.SomenteLeitura` e diz isso na descrição da operação.

**Pendências vivas da S21 que atravessam a Fase 6:** **tabela desenhada num
único `TJ` com kerning não é reconhecida** (`hard-06`) e **o cabeçalho de tabela
não é marcado** (`real-01`) — ambas em `PENDENCIAS.md`, junto com **"o corpus
não tem amostra multicoluna"**. **Hiperlinks:** o modelo de layout (`PDFStudio.Layout`)
não expõe âncoras de link, então a S23 (e a S21 no DOCX) não os preserva — lacuna
registrada, fora do escopo destas sessões.

**Antes dela, e fora da Fase 6, ficam duas dívidas:** a **revisão da S19** —
**feita em 2026-09-17** (`REVISAO_S19.md`, `APROVADO COM RESSALVAS`), que deixou
a **`S19a`** proposta: rodar o OCR no `hard-11` ponta a ponta, medir a confiança
num scan real e gravar a evidência visual que a S19 não gerou — e a **fiação de
UI da edição de escaneado**, que segue sem sessão própria. A **S20a** (correção
do achado `/Rotate` da revisão da S20) foi
entregue em 2026-09-17 — `SESSOES/S20a_Correcao_Rotate.md` — e fechou o portão,
mas **não** a fiação de interface. A **S20a não implementou o tratamento** da
página girada (recusa em vez de converter): quem quiser atender `/Rotate 180` de
scanner de ADF tem de fazer a feature, registrada em `PENDENCIAS.md`.

**Especificação endurecida em 2026-09-15:** `S14d_UI_Dialogos_Imagem.md`. Medir o
terreno antes de escrever mostrou **quatro defeitos** no caminho da imagem
inserida — o bloco novo não tem `Ctm`, `Range` nem `ImageIndex` de verdade, e
toda função que assume "imagem do arquivo" mente para ele **em silêncio**:
`DisplayQuad` devolve o quadrado unitário; `ImageExtractor` correlaciona pelo
`ImageIndex` (que vale `0`) e extrairia **a primeira imagem da página**;
`EditPlanBuilder` grava um bloco apagado (o overlay esconde, o arquivo recebe); e
`PlanTransform` recusa mover um bloco novo com o motivo *"a posição vem da CTM"*,
que é falso para quem não está no arquivo. Também não existe `NextSequence` para
ids `img{n}` — um `Count + 1` na UI reaproveita id depois de apagar. Os quatro
entraram na especificação como tarefa com teste.

A S14 **capturou o `Tf` cru** no analyzer (`TextObject.RawFontSize`), que era o
pré-requisito declarado da gravação da **redução de fonte** do reflow — hoje
calculada e recusada na hora de gravar (ver `REVISAO_S13.md`). A gravação da
redução em si **não** foi feita nesta janela; o que destravou foi a captura do
valor. A S11b **também não** gravou a redução: numa troca de corpo explícita ela
passou a ser **recusa**, com motivo legível, porque reduzir sozinho contradiz o
corpo que o usuário pediu. Gravar a redução (com uma opção explícita de "pode
reduzir" na interface) continua aberto.

A S11b entregou o **Core** de estilo e inserção (comandos, plano, layout e
gravação por content stream novo), mas a **fiação de UI** — painel de
propriedades editável e o modo "arrastar uma caixa e digitar" — ficou
registrada em `PENDENCIAS.md`.

As duas pendências acima (anotações sem extração e `ModelBounds` ×
`Core.Pdf.PdfRect`) seguem abertas.

## Sessões endurecidas (armadilhas escritas antes de executar)

Uma sessão com a especificação original deixa a janela livre para improvisar —
e é aí que nascem os bugs caros. Estas já têm a lista de armadilhas, cada uma
virando item verificável na Definição de pronto:

| Sessão | Por que foi endurecida | Commit |
|---|---|---|
| S07 PdfAnalyzer | Form XObject (`Do`), Type3, CID sem `/ToUnicode`, `Tr 3`/`Tr 7` | a26748f |
| S11 Native Edit | kerning de `TJ`, `Tz`/`Ts`, bytes ≠ caracteres em `Identity-H` | 86e54ee |
| S12 Patch Writer | `/Length`, `ObjStm`, linearização, criptografia, `%%EOF` | 86e54ee |
| S10 Command Stack | memento (não replay inverso), coalescing, crash no `Apply`, hash do original | 980239b |
| S13 Reflow | largura ≠ `FontSize × n`, classe de escrita, pixel diff por desvio | 980239b |
| **S08 Classificação** | scan com camada OCR (`Tr 3`) passando por DIGITAL, cobertura de imagem com CTM | ed09f9f+ |
| **S09 Overlay** | AABB de texto rotacionado no hit-test, `EditCapability` de fonte única | ed09f9f+ |
| **S14 Fontes** | `fsType` restrito, glifo ≠ `char`, recurso no XObject, reflow das posições | ed09f9f+ |
| **S14b Imagens** | **`cm` concatena na CTM**, `/SMask` órfão, XObject compartilhado, `/Length` ausente | (S14b) |
| **S14c Imagem no overlay** | **`Canvas.Left` no DataTemplate é ignorado**, `Freezable` só-leitura mutado no lugar não repinta, `DisplayQuad` preso à `Ctm` velha | (S14c) |
| **S14d Diálogos de imagem** | **bloco novo não tem `Ctm`/`Range`/`ImageIndex`**, `PlanTransform` recusa com motivo falso, id `img{n}` sem `NextSequence`, bloco apagado ainda vai para o arquivo | (S14d) |
| **S15 Page Manager** | **conflito in-place × produtor**, copy-on-write na página duplicada, `FindTopLevelKey` retornava posição antes do nome, `ReadDictArray` não consumia `R`, `ApplyMove` calculava antes de remover, `/Contents` de ref. única, guard morto de rotação, `Clone()` perdia `RotationDelta` | (S15) |
| **S16 Merge** | **injeção de argumento na linha do qpdf**, EXIF, `/AcroForm`, `/ID` | (S16) |
| **S17 Split** | parser de faixas hostil, destino nomeado no bookmark, MAX_PATH | ed09f9f+ |
| **S16a Office → PDF** | **`soffice.exe --version` não imprime nada** — é o launcher de subsistema gráfico, sem console; quem responde é o `soffice.bin --version` (`LibreOffice 26.8.0.3 bce0998…`). Uma implementação que perguntasse ao `.exe` relataria "versão desconhecida" *em silêncio*. **A primeira conversão da vida da máquina levou 66 s**, contra 7–8 s em regime permanente: um teto de 30 s — o número que se escolheria de cabeça — falharia a primeira conversão do usuário e passaria em **todo** teste seguinte, porque o perfil já existiria. **O filtro é escolhido pelo LibreOffice, pelo tipo do documento** (`writer_pdf_Export` / `calc_pdf_Export` / `impress_pdf_Export`): não há filtro a escolher, então a única coisa que se pode errar é a *invocação*, e é ela que os testes têm de medir. **Exit code 0 não é prova**: o LibreOffice sai 0 e **não escreve nada** quando não há filtro para aquele tipo — "o arquivo existe" é a condição, não o código de saída (a lição da armadilha 25, ao contrário). **O stderr sempre traz `Could not find platform independent libraries`**, ruído do Python embutido presente em **todas** as execuções, inclusive nas que dão certo: repassá-lo como motivo mandaria o usuário caçar um problema que não existe. **Matar só o launcher deixa o `soffice.bin` órfão** — o kill tem de ser de **árvore**. **Teste de "processo morto" precisa de controle positivo**: sem amostrar o *pico* de processos, "não ficou pendurado" passa por vacuidade se o processo nunca chegou a subir. **Porta no Core, implementação no Office**: a interface mora onde está o consumidor (`MergePipeline`), mas a implementação fica junto do `DocumentFormat.OpenXml` — se o Core referenciasse o Office, o SDK da Microsoft entraria no Core pela porta dos fundos. | (S16a) |
| **S19 RapidOCR** | **Modelos não estão no GitHub nem no Hugging Face** (só ModelScope `RapidAI/RapidOCR`, e o `models/` é ignorado pelo git — a procedência vive em `DEPENDENCIAS.md`). **Dicionário do CTC**: 185 linhas viram **187 classes** (`[branco] + linhas + [espaço]`); errar a ordem não lança nada, desloca todos os caracteres com confiança alta. **Caixa do DBNet ≈ corpo da fonte** (medido 30–38 px para texto de 33 px), não 1,4×. **Unclip de retângulo = expandir semilados**: a soma de Minkowski com disco é exatamente `(a+d, b+d)`, sem amostrar arco. **`Progress<T>` posta fora de ordem** em teste (usa a thread pool): progresso tem de ser `IProgress` sincrono. **O motor compartilhado nos testes**: 10 construções de `RapidOcrEngine` somam ~400 MB de alocação nativa e encarecem a coleta de lixo do processo inteiro. **Garantias do lote são do lote**: com o motor real, desligar o `ThrowIfCancellationRequested` e o `catch` por página do `OcrBatch` não deixa nenhum teste vermelho — é o motor quem para; só um motor falso que ignora o token e estoura numa página prova cada garantia com o dono dela. **Mutante equivalente**: no OpenCV, `RGBA2RGB` e `BGRA2BGR` são os dois "larga o alfa" — para trocar vermelho por azul de verdade o mutante é `RGBA2BGR`. **Furo de cobertura achado pelo harness**: `BoxScore` com caixa alinhada ao eixo não distingue média no polígono de média no AABB; e nada verificava a inversão do Y na camada (o texto é invisível: a busca continuava verde apontando para o lugar errado). | (S19) |
| **S20 Edição de escaneado** | **A caixa do OCR não é a região a apagar**: pintá-la de fundo levaria junto a pauta, a sombra e o carimbo atrás do texto — a máscara tem de sair da **cor** (fechamento morfológico 9×9 + `\|gray − fundo\| > 40`), dilatada 2 px para o antialiasing. **A ordem limpar-pauta × dilatar**: dilatar depois de limpar a pauta a traz de volta (o texto encosta na régua e o kernel 5×5 alcança duas linhas) — a pauta tem de sair **depois** da dilatação. **Pauta por traço contínuo, não por limiar de cinza nem por contagem de pixels**: pauta clara de caderno ficaria de fora e seria apagada, e uma linha de texto densa seria poupada inteira (o texto antigo sobreviveria — o pior resultado possível). **Fundo liso com inpaint** produz mancha visível a 200%: cor dominante da moldura (mediana por canal, não média) é melhor que inpaint quando não há estrutura a propagar. **O inpaint tem de ser recortado**: rodar na página inteira *deveria* dar o mesmo fora da máscara, e "deveria" não é prova por pixel diff. **Resolução do OCR × resolução da imagem** (a armadilha central): com escalas diferentes a caixa erra o alvo por vários pixels e sobra fatia do caractere antigo; a tolerância é de **1 px** (erro de arredondamento do render), não de 1% — 1% em 2500 px são 25 px de folga para aceitar um OCR a 200 dpi por engano. **A geometria sai do polígono, não de `OCRObject.Angle`**: o ângulo estimado e o eixo do polígono divergem em décimos de grau e o texto novo sai com um degrau em relação ao buraco. **O marcador `%PDFStudio-OCR-Layer` e a troca de `/Contents`**: sem ele a camada velha fica e a busca acha os dois valores; o objeto órfão **permanece** no arquivo (apagá-lo exigiria reescrever). **`SKColorType.Bgra8888` é B,G,R,A** (terceira vez no projeto: S11b, S19, S20). **Furo de cobertura achado pelo harness**: o fixture em tons de cinza esconde a troca de canais (com R=G=B, trocar R por B não muda um pixel) — a mutação de ordem RGB sobrevivia até entrar um teste com **tinta colorida**. | (S20) |
| **S20a `/Rotate`** | **Mesma dimensão NÃO é mesma grade.** O portão do planejador conferia a **dimensão** do bitmap do OCR contra a da imagem, e dimensão é condição **necessária e não suficiente**: não diz nada sobre **orientação**. O bitmap do PDFium é a vista **exibida** (rotação aplicada) e o XObject está no espaço do **conteúdo** — numa página com `/Rotate 180` as dimensões coincidem, o portão aceitava e a gravação escrevia a fotografia inteira **girada** (medido: 100,00 % igual ao giro de 180°, com o prefixo do arquivo **byte-idêntico**, ou seja, não era o gravador). **`ImageObject.Ctm` não carrega o `/Rotate`** (é `[300 0 0 400 0 0]` nos cinco casos medidos) e **`BoundingBox` dá a mesma caixa** com `/Rotate 0` e `/Rotate 180` — nenhum par de caixas do `ImageObject` distingue 180 de 0, então a rotação **tem** de vir de `PageModel.Rotation`. **Recusar é estritamente melhor que aceitar-e-corromper**: o meio-termo (aceitar e escrever girado) é o único defeito da fase que corrompe arquivo do usuário **em silêncio**. **O portão vem antes do casamento de imagem**, senão `/Rotate 90` retangular recusa pela dimensão com a mensagem errada (manda renderizar na resolução da imagem, que já estava certa) e `/Rotate 90` quadrado não recusa. **Parâmetro obrigatório, não opcional**: um padrão `0` é um portão que o próximo chamador esquece em silêncio — foi assim que o defeito nasceu. **Mutante que prova o controle**: inverter o portão (recusar o que **não** tem rotação) é o que mostra que "recusar sempre" não passaria. | (S20a) |
| **S21 Layout + DOCX** | **A folga de uma linha quebrada é uma PALAVRA, não um número fixo.** A regra "a linha continua no mesmo parágrafo se a folga até a margem é de até um corpo (12 pt)" é verdadeira só em texto **justificado**. Em texto **alinhado à esquerda** a folga é a largura da palavra que não coube (medido: 13,6 e 24,5 pt), e o resultado era **3 dos 16 parágrafos de um Word real partidos em dois**. O limiar tem de ser uma **fração da medida** (`WrappedLineFillRatio`, 0,85 — que já existia em `LayoutOptions` e **nunca era lido**), com a largura útil vinda de duas bordas robustas (percentil 80 à direita, **percentil 20** à esquerda). **A ordem dos filhos do OOXML é uma SEQUÊNCIA e o SDK não reordena**: `w:rPr` exige `rFonts, b, bCs, i, iCs, …, color, …, sz, szCs` e `w:tblBorders` exige `top, left, bottom, right, insideH, insideV` — a ordem "natural de leitura" (tamanho antes da cor, baixo antes da esquerda) grava um arquivo **inválido** e o Word oferece **reparar** (236 erros do `OpenXmlValidator` no `real-01` antes da correção). **O `rId` de uma parte de imagem é ALEATÓRIO no SDK** (`Rd76411817062483c` numa execução, `R35f618cb0fc34a84` na seguinte) — um golden de DOCX com imagem só é estável se normalizar **esse** valor. **Id de desenho é contador, não constante**: repetir `wp:docPr/@id` em duas figuras faz o Word reclamar. **A caixa que o PdfPig devolve é TINTA, não avanço**: `:` e `.` medem 1,56 pt de caixa para 6,6 pt de avanço, e declarar `/Widths` no PDF sintético **não** muda isso (o espaço sintético entre objetos pode aparecer onde não existe — não ocorre no corpus, ver `PENDENCIAS.md`). **O corpus não tinha Word de 2 páginas**: a linha do DoD só podia ser *presumida*, então a amostra foi gerada pelo Word de verdade (COM) e versionada. **Ordem das etapas do motor**: tabela **antes** de coluna (uma tabela de 3 colunas *é* uma página de 3 colunas) e a linha tem de ser **dividida por coluna** — a junção por linha de base atravessa o corredor e manda a linha inteira para a coluna 0. **A fronteira de parágrafo pode ser invisível** no PDF (o "O" do parágrafo seguinte no fim da linha anterior, com a mesma lacuna vertical) — limite registrado, não limiar mal ajustado. | (S21) |

Ainda com a especificação original: S18, S20, S21, S22, S23, S24, S25,
S26, S16a.

## Regras de ouro entre sessões

1. **Uma sessão por janela.** Não acumule duas na mesma janela.
2. **Commite antes de fechar** a janela. Sem commit, sem revisão.
3. **Volte aqui para revisar** antes de abrir a próxima.
4. Se uma sessão travar, registre em `BLOQUEIOS.md` e me chame — não insista na janela.
