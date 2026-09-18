# Revisão S11b — Estilo de texto e inserção de texto novo

Data: **2026-09-18** · Janela: **revisão** (não é execução de sessão)
Commit revisado: `595c97b` — *S11b: estilo de texto (fonte/tamanho/cor) e insercao de texto novo*
(21 arquivos, **10 A** / **11 M**, +5523/−72) · HEAD: `1b4d03a` · 86 commits

## Veredito: **APROVADO COM RESSALVAS**

**A sessão mais bem testada da dívida até agora** — e a primeira revisão desta série
em que o veredito é bom notícia. 79 testes em 5 arquivos, sobre **documentos reais do
corpus** (`hard-09-fontes-std14-subset.pdf` para o estilo,
`hard-12-vetorial-sem-texto.pdf` para a inserção), com o **par positivo/negativo no
mesmo ponto** e os comentários dizendo *por que* o par é necessário:

> *"se a regiao editada NAO mudasse, o teste de 'nada mudou fora' passaria com um
> writer que nao grava nada"* — `CorTrocada_AlteraAPropriaRegiao`

Os dois itens mais frágeis do DoD estão medidos do jeito certo: **"a cor muda de
verdade"** é provado na **tinta renderizada** (`CorTrocada_ApareceVermelhaNaTintaRenderizada`),
não no modelo, e **"as regiões não tocadas continuam idênticas"** tem o negativo
(`NaoAlteraNadaForaDaRegiaoEditada`, com `DiffRatio` fora da região e limiar) **mais** o
positivo. A evidência em disco existe desde a execução (`artifacts/analysis/s11b/`,
8 arquivos) e é honesta: prefixo **byte-idêntico**, content stream original conferido
**byte a byte**, e o levantamento diz explicitamente que os dois lados da prova são
necessários.

E a sessão **recusa em vez de degradar em silêncio**, que é o padrão que a S20a
consagrou: `TextoQueNaoCabe_RecusaEmVezDeTransbordar`,
`ReduzirSeriaNecessario_RecusaEmVezDeReduzirSozinho`,
`Justificado_LinhaSemEspaco_RecuaParaEsquerdaEAvisa` — este último é literalmente o
"Não fazer" da sessão ("não prometer justificação perfeita: se não der, alinhar à
esquerda e avisar") virado teste.

O que falta é **o mesmo buraco estrutural da S10**: não há leg de mutação. E aqui ele
vem com uma variante pior — o filtro da sessão **casa 2 dos 79 testes** e por isso
*parece* funcionar.

---

## 0. O que esta revisão **reproduziu** por conta própria

| Verificação | Resultado |
|---|---|
| `dotnetw build PDFStudioLocal.slnx -c Release -warnaserror` | **0 avisos, 0 erros** (reproduzido nesta janela, no mesmo HEAD) |
| `dotnetw test` (suíte completa) | **1307 aprovados, 0 falhas, 0 ignorados** |
| `--filter "FullyQualifiedName~S11b"` | **2 aprovados** — só o `S11bEvidenceTests` (ver R1) |
| Filtro explícito da sessão (5 nomes de classe) | **79 aprovados, 0 falhas, 0 ignorados** (5 s) |
| `git show --name-status 595c97b` | 21 arquivos: **10 A**, **11 M** — **nenhum teste existente alterado** (os 6 de teste são todos `A`) |
| Log de mutação da S11b | **não existe** — `run.sh` não tem `s11b` (`grep -c` → **0**) |
| `artifacts/analysis/s11b/` | **existe, 8 arquivos**: PNGs antes/depois (estilo e inserção), 2 PDFs salvos, 2 levantamentos `.md` |
| Documentos do corpus usados | **`hard-09`** (fonte std14 com subset) e **`hard-12`** (vetorial sem texto) — reais, não fixture |

---

## 1. Escopo

- [x] **Fez só o que a sessão pedia.** Dois comandos novos
      (`ChangeTextStyleCommand`, `InsertTextCommand`), `FontCatalog`, `InsertionLayout`,
      e as alterações em `TextEngine`/`LayoutEngine`/`EditPlanBuilder`/`ITextEngine`/
      `IncrementalPatchWriter` que as tarefas exigem.
- [x] **Não refatorou módulos de outras sessões.** Os 11 `M` são 8 de produção (no
      `PDFStudio.Core.Editing`/`DocumentModel`, todos no caminho da sessão) e 3 de
      documentação (`MAPA_ESTADO.md`, `INDICE.md`, `PENDENCIAS.md`).
- [x] **Não alterou teste existente nem golden.** Os 6 arquivos de teste/suporte são
      todos `A` — inclusive `EditPixelSupport.cs`, que é suporte **novo** e não a
      alteração de um existente.
- [x] **O "Não fazer" foi respeitado e é verificável:** `Writer_Insercao_NaoTocaNoConteudoOriginalDoArquivo`
      prova que o content stream original não foi reescrito (é patch incremental, não
      regravação), e nada de edição de imagem entrou.
- [x] **`TextoInvisivel_NaoTrocaEstilo`** e **`ObjetoComPattern_NaoTrocaCor`** cobrem
      duas armadilhas clássicas do projeto (`Tr 3` da S07, pattern da S09) **sem que a
      sessão tivesse uma lista de armadilhas escrita** — a S11b **não** está na tabela
      "Sessões endurecidas" do `INDICE.md` (a S11 está). Ainda assim os casos estão lá.

## 2. Arquitetura

- [x] **Divisão respeitada:** o estilo e o layout moram em `PDFStudio.Core.Editing`; a
      gravação continua no `IncrementalPatchWriter` (S12), por **trecho novo anexado** —
      o levantamento da inserção mostra o trecho `q … BT … ET … Q` e afirma
      "Content stream original: byte a byte o mesmo (verificado)".
- [x] **A ordem do trecho está certa e é a difícil:** o estado gráfico é
      **salvo e restaurado** (`q`/`Q`) e o operador de cor **volta** ao que estava no
      arquivo — `RestauracaoDaCor_SegueOOperadorQueEstavaNoArquivo` e
      `SoCor_NaoMexeNoTfNemEmbutiFonte`. É a armadilha que o teste de pixel
      (`NaoAlteraNadaForaDaRegiaoEditada`) existe para pegar, e o comentário diz isso.
- [x] **A escolha de recusar está explícita em cinco caminhos:** texto que não cabe,
      redução que seria necessária, escrita vertical, família sem arquivo localizado,
      família sem o glifo. Nenhum deles degrada em silêncio.
- [x] **Injeção para testabilidade:** `Insercao_ComMedidorInjetado_NaoAbreArquivoDeFonte`
      prova que o medidor é injetável e que o teste não depende do disco de fontes.

## 3. Os testes medem o artefato — e é o padrão mais alto da dívida

Dois testes leem o **arquivo salvo** com **dois leitores independentes**
(`Writer_Insercao_TextoApareceParaOPdfPigEOPdfium`), que é a mesma disciplina que a
S23a acabou de estabelecer para o PPTX. Os testes de pixel renderizam **antes e depois**
e comparam **por região** (`DiffRatio` fora, `DiffRatioInside` dentro), com dilatação da
caixa por margem de sonda — é a medição contra a **tinta**, não contra a caixa do
modelo, que é a regra que o `MEMORY.md` registra desde o `hard-09`.

Três testes de robustez de parser que valem citar porque são a classe de bug que
corrompe arquivo: `Writer_Insercao_EstadoGraficoNaoNeutro_Recusa`,
`Writer_Insercao_NaoConfundeQDeStringLiteral` (um `q` **dentro de string literal** não
pode contar como `q` de estado gráfico) e
`Writer_Insercao_RecursosDaPagina_SaoAcrescentadosSemApagarOsExistentes`.

**Uma assimetria a registrar (não é defeito, é assimetria):** o par de dois leitores
existe para a **inserção**; para a **troca de estilo** a prova é o par de PNGs + o
`qpdf --check` do levantamento. O item 1 do DoD diz "o PDF abre em **outro leitor**" —
ele está coberto para a inserção e coberto **por render próprio + qpdf** para o estilo.

## 4. Dependências e licença

- [x] Nenhum pacote novo. Nenhuma chamada de rede, nada de OCR, nenhuma AGPL.

## 5. Build e testes

- [x] `dotnetw build -c Release -warnaserror` → **0 avisos, 0 erros**, reproduzido.
- [x] `dotnetw test` → **1307/1307**, reproduzido.
- [x] Filtro da sessão → **79/79**, reproduzido (com filtro explícito — R1).
- [x] Critérios do DoD **executados**, não presumidos — §7.
- [x] `git status` limpo e commit com o padrão `S11b: ...`.
- [ ] **O teste tem dente? Não medido.** Não há log de mutação — R1.

---

## 6. Ressalvas

### R1 — Não existe leg de mutação, e o filtro `~S11b` casa **2 dos 79** testes — ALTO

`artifacts/mut/run.sh` tem 17 sessões e **não tem `s11b`** (medido: `grep -c s11b` →
**0**; não há log em `artifacts/mut/`). Mesma família da R1 da revisão da S10 — e a
S11b é anterior ao harness (entrada mais antiga: `s11c`).

**A variante aqui é pior que a da S10, e vale medir a diferença:**

| | S10 | S11b |
|---|---|---|
| `--filter "~SXX"` | **0 testes** | **2 testes** |
| O que uma janela futura conclui | "não rodou nada" (percebe) | "rodou e passou" (**não percebe**) |

O `~S11b` casa **só** o `S11bEvidenceTests`, porque os outros quatro arquivos são
nomeados por assunto (`TextStyleTests`, `TextInsertionTests`, `TextStylePixelTests`,
`InsertionLayoutTests`). Um filtro que roda 2 testes verdes e sai com exit 0 é
**pior** que um que roda zero: o zero é visível, o 2 não é. Reproduzido nesta janela:
`~S11b` → **2 aprovados**; filtro explícito dos 5 nomes → **79 aprovados**.

**Onde o custo aparece, medido** — os pontos que nenhum mutante alcança hoje:

- a **restauração do operador de cor** (`RestauracaoDaCor_SegueOOperadorQueEstavaNoArquivo`
  + o par de pixel) — é o item que o levantamento chama de "e isso que prova que o
  operador de cor foi **restaurado**";
- o **`q`/`Q` balanceado** e a recusa com estado gráfico não neutro;
- o **reflui mantendo o corpo pedido** (`TextoMaiorQueQuebra_RefluiMantendoOCorpoPedido`)
  contra o `RecusaEmVezDeReduzirSozinho` — os dois lados de uma decisão de política;
- a **quebra de linha por caractere em CJK** (`Cjk_QuebraPorCaractereENaoPorEspaco`).

**O que fazer:** sessão curta própria, criada nesta janela —
**`SESSOES/S11ba_Estilo_Insercao_Mutacao.md`**. Revisão não escreve mutante.

### R2 — A tarefa 2 prometia *subset*; o que foi medido é a **fonte inteira** (+570 KB numa linha) — MÉDIO

A tarefa 2 da sessão diz: *"criar `TextObject` novo com fonte escolhida (**embutir
subset se necessário**)"*. O levantamento da inserção mede o oposto:

| Medida | Valor |
|---|---|
| Original | 4048 bytes |
| Salvo | **574 265 bytes** |
| Acrescimo | **570 217 bytes (fonte inteira + stream novo)** |

570 KB para **uma linha de 40 caracteres**. A **política** de embutir a fonte inteira
é deliberada e está registrada (`PENDENCIAS.md` §"S16 — Fonte do TXT é embutida inteira
(~284 KB/face)", que remete à política da S14: "fonte inteira, não subset", para não
introduzir um subsetter em runtime). O que **não** está registrado é a contradição: a
**tarefa 2 da S11b pede subset**, e a sessão entregou fonte inteira sem reconciliar o
texto da tarefa — e sem registrar o número no seu próprio documento (ele só aparece no
levantamento, que é artefato não versionado).

Isto não é um defeito de correção: o PDF é válido e abre. É uma **divergência entre o
que a sessão pediu e o que ela mediu**, num ponto que o usuário sente (o tamanho do
arquivo salvo).

**O que fazer:** entra na S11ba — decidir e **registrar** (subset ou política
explícita), e trazer o número para dentro do documento da sessão. Se a decisão for
manter a fonte inteira, a tarefa 2 tem de dizer isso.

### R3 — O item 1 do DoD ("abre em **outro** leitor") tem dois leitores na inserção e nenhum no estilo — BAIXO

`Writer_Insercao_TextoApareceParaOPdfPigEOPdfium` abre o arquivo salvo com **PdfPig e
PDFium** — dois leitores independentes do escritor, que é a prova forte. Para a **troca
de estilo**, o caminho equivalente não existe: a prova é o par de PNGs (render do
próprio projeto) + `qpdf --check` (estrutural). Nenhuma alegação falsa — o levantamento
declara os comandos que rodou —, mas o item do DoD é o mesmo para os dois caminhos, e
só um deles tem dois leitores.

**O que fazer:** entra na S11ba — é barato: reusar `Writer_Insercao_TextoApareceParaOPdfPigEOPdfium`
sobre o PDF do `estilo-hard-09.pdf`.

---

## 7. Definição de pronto — conferida e **marcada**

Os 6 itens já estavam `[x]`; conferi cada um contra um teste nomeado. **Nenhum foi
desmarcado.**

| Item do DoD | Situação |
|---|---|
| Mudar fonte e tamanho de um bloco e salvar: abre em outro leitor com a fonte nova, sem sobrepor vizinhos | **cumprido com ressalva** — `FamiliaDiferente_EmbutiFonteNovaEMantemORecursoDeOrigem` + `TextoMaiorQueQuebra_RefluiMantendoOCorpoPedido` + `TextoQueNaoCabe_RecusaEmVezDeTransbordar`. **R3:** sem segundo leitor no caminho do estilo |
| Mudar cor: a cor muda **de verdade** (não é só na tela) | **cumprido, e do jeito certo** — `CorTrocada_ApareceVermelhaNaTintaRenderizada` mede a **tinta renderizada**, não o modelo |
| Inserir texto novo em página que **não tinha** texto: aparece no PDF salvo | **cumprido** — `Writer_InsercaoEmPaginaSemTexto_ApareceNoArquivoSalvo` + `Writer_InsercaoEmPaginaSemTextoDoCorpus` (`hard-12`) + `BlocoInserido_EmPaginaSemTexto_ApareceNaTinta` |
| Inserir em página que **já tem** texto: o conteúdo original continua intacto | **cumprido** — `Writer_Insercao_NaoTocaNoConteudoOriginalDoArquivo`, com o levantamento afirmando "byte a byte o mesmo (verificado)" |
| Undo/redo dos dois comandos | **cumprido** — `Comando_InserirEDesfazer_AdicionaERemoveDoModelo` e `Comando_AplicarEDesfazer_VoltaAoEstiloDeAntes`, mais `Comando_RecusadoPeloMotor_NaoTocaNoModelo` e `Comando_NaoCoalesce` nos dois |
| Pixel diff: regiões não tocadas continuam idênticas | **cumprido, com o par completo** — `CorTrocada_NaoAlteraNadaForaDaRegiaoEditada` **e** `CorTrocada_AlteraAPropriaRegiao`; `BlocoInserido_ApareceNaTintaSemMexerNoResto` **e** `BlocoInserido_EmPaginaSemTexto_ApareceNaTinta` |

**Tarefas 1–5, quanto ao entregue:** 1 (estilo) ✓ · 2 (inserção) ✓ com a ressalva **R2**
do subset · 3 (alinhamento e entrelinhas) ✓ — `InsertionLayoutTests` cobre
esquerda/centro/direita/justificado, entrelinha declarada e 1,2 em, e os dois casos de
recuo com aviso · 4 (painel de propriedades **editar**) — é **UI**, mora na `S11c`
(registrado no `INDICE.md`); o Core está pronto · 5 (preview + undo/redo) — undo/redo ✓;
o preview é UI (S11c).

---

## 8. O que esta janela mudou nos documentos

| Arquivo | Mudança |
|---|---|
| `SESSOES/REVISAO_S11b.md` | este documento |
| `SESSOES/S11ba_Estilo_Insercao_Mutacao.md` | **novo** — a sessão curta que fecha R1–R3 |
| `SESSOES/S11b_Estilo_Insercao_Texto.md` | nota apontando para esta revisão e para a S11ba |
| `SESSOES/INDICE.md` | a S11b sai da dívida de revisão; a S11ba entra na tabela; o `Próxima:` passa para a próxima mais antiga (S11c) |

Nenhum arquivo de código foi tocado. Nenhum teste ou golden foi alterado.

---

## 9. Riscos para quem abrir a próxima janela

1. **A S11b é o contraexemplo útil da S10.** Mesma família de achado (sem mutação), mas
   a execução é claramente melhor: corpus real, par positivo/negativo no mesmo ponto,
   evidência em disco desde o primeiro dia, e recusa em vez de degradação silenciosa em
   cinco caminhos. Quem for revisar a S11c/S11d deve usar **esta** como régua de
   "como o Core da Fase 3 deveria ter sido provado".
2. **O filtro `~S11b` é uma armadilha ativa.** Ele roda **2** testes e sai verde. Antes
   de qualquer coisa na S11ba, escolher o filtro e escrevê-lo no `run.sh` — e provar que
   ele casa > 0. `~S11` (sem o `b`) é ainda pior: pega a S11 e a S11b juntas.
3. **Não "resolver" o subset embutindo um subsetter em runtime** para satisfazer a
   tarefa 2. A política (fonte inteira, sem subset) é deliberada e vem da S14; o que
   falta é **registrar a decisão** e reconciliar o texto da tarefa — não introduzir
   complexidade nova.
4. **A S11b e a S10 compartilham a mesma dívida de harness:** nenhuma das duas tem
   entrada no `run.sh`, e a entrada mais antiga é `s11c`. Vale decidir as duas juntas —
   o formato do log é o mesmo.
