> **Estado vigente em 11/10/2026:** consulte o addendum §32 e [a entrega do candidato 1.0.4](SESSOES/ENTREGA_CANDIDATO_1.0.4_2026-10-11.md). O retrato abaixo é histórico.

# Mapa de estado — PDF Studio Local

Retrato do projeto em **2026-09-19**, depois das **revisões da S27**
(`REVISAO_S27.md`) **e da S20b** (`REVISAO_S20b.md`), ambas **`APROVADO COM
RESSALVAS`** — a dívida de revisão está zerada.
S01–S26 do plano executadas, mais as extensões S16a, S19a, S20a, **S20b**,
S26a, **S27** e as correções (S03a, S05a, S10a, S11ba/ca/da, S22a, S23a).
O corpo deste arquivo está defasado a partir do §28 (parou no retrato de
2026-09-17) — **o estado atual está no addendum §31**, que cobre o que
aconteceu desde então. Atualizado a cada revisão.

Legenda de gravidade: **CRÍTICO** (quebra resultado) · **ALTO** (engana quem
vem depois) · **MÉDIO** · **BAIXO**.

---

## 1. Onde estamos, em números

| Métrica | Valor |
|---|---|
| Sessões concluídas | **36 de 36** do plano + extensões fora do plano (**S16a**, **S19a**, **S20a**, **S20b**, **S26a**, **S27**) — ver §31 para o que foi entregue desde o retrato de 2026-09-17. S26 segue `[~]` só na verificação do instalador em máquina limpa (ver `SESSOES/PENDENCIAS.md`) |
| Fases fechadas | **Fase 0** (fundação), **Fase 1** (viewer), **Fase 2** (modelo), **Fase 3** (edição) e **Fase 3b** (fiação de UI) — S10, S11, S11b, S11c, S11d, S12, S12b, S13, S14, S14b, S14c, S14d entregues. **Fase 4** fechada: **S15** (Page Manager), **S16** (Merge), **S17** (Split + Criar PDF). **Fase 5** fechada: **S18** (pré-processamento de imagem), **S19** (RapidOCR local, camada pesquisável `Tr 3`, OCR em lote) e **S20** (edição de página escaneada por reconstrução de região). **Fase 6 fechada: S21** (Layout Engine + DOCX), **S22** (XLSX) e **S23** (PPTX) entregues, e **S23b** (2026-09-21) levou as três exportações à **janela** — elas existiam como motor desde a S21 e o App não conhecia o `PDFStudio.Office` (`grep "Exportar"` no app: **0** linhas). |
| Esforço do plano concluído | ~13,5 de ~26 SP (≈52%) — **número desatualizado**: não é recalculado desde a Fase 3 (§4) |
| Build | `-c Release -warnaserror` → **0 avisos, 0 erros** (reproduzido pela revisão S27, 2026-09-19) |
| Testes | **1386 aprovados, 0 falhas** (reproduzido pela S27a; 1381 após a S27, 1357 antes) |
| Corpus | 25 PDFs: 4 básicos + 17 difíceis sintéticos + **4 reais** |
| Corpus real | **4 arquivos** — Word 2016 (1 e 2 páginas), Excel 2016 e Chromium/Edge (ver §11) |
| Commits | **13** no repositório atual (`git rev-list --count HEAD`) — a contagem da história anterior vale a partir do repositório reconstruído em 2026-09-18 |
| **Revisões em atraso** | **nenhuma** — S27 e S20b revisadas em 2026-09-19 (`REVISAO_S27.md`, `REVISAO_S20b.md`, ambas `APROVADO COM RESSALVAS`). A S20b teve o leg de mutação **re-executado pela revisão**: 19/19 PEGA, restauração idêntica (o log oficial anterior era composto: 17/19 + caso temporário). A S26 só deve a verificação do instalador em máquina limpa |

O que existe e funciona hoje: abre um PDF, renderiza com PDFium, navega com
miniaturas, seleciona texto, busca com FTS5 (inclusive em texto rotacionado),
trata PDF protegido por senha, **extrai o modelo de objetos de cada página**
(texto com geometria, fonte, encoding e confiança; imagens; paths) via PdfPig,
**classifica cada página** (DIGITAL/SCANNED/MIXED/VECTOR/FORM/TABLE_HEAVY/BLANK)
dizendo se o OCR será necessário, e — no modo "Editar PDF" — **desenha o
quadrilátero de cada objeto de texto sobre a página**, permite clicar para
selecionar, navegar com `Tab` na ordem de leitura, e mostra no inspetor o motivo
legível de o objeto ser ou não editável nativamente.
No **Core**, a edição está completa: trocar texto, estilo e cor, inserir texto
novo, **trocar, inserir, extrair, remover, mover e redimensionar imagem**, tudo
com undo/redo e gravado por **incremental update** (o original continua prefixo
byte-idêntico do arquivo salvo). **A interface ainda não chama esses comandos** —
é a lacuna registrada no §18.

---

## 2. O que a Parte 3 entregou

| Commit | Conteúdo | Veredito |
|---|---|---|
| `fbfee73` | `tools/make-hard-samples.ps1` (557 linhas) + `hard-01..10` + `HardCorpusSamplesTests` + atualização de S07/PENDENCIAS | **aceito com correções** (ver §3) |
| `980239b` | Endurecimento de S10 (command stack/journal) e S13 (reflow/pixel diff) | **aceito** — 15 e 11 armadilhas nomeadas, todas verificáveis |

O endurecimento das sessões está bom: S07, S10, S11, S12 e S13 agora listam as
armadilhas que derrubam editor de PDF (`TJ` com kerning, `Identity-H` sem
`/ToUnicode`, `Tr 7`, `/Length` errado, `ObjStm`, linearização, coalescing de
undo, pixel diff por desvio de canal). Nada a corrigir aí.

O corpus sintético também é bom trabalho — com **um defeito grave** (§3.1).

### 2.1 Segunda onda de endurecimento (esta revisão)

Como a revisão não encontrou nada a corrigir no endurecimento existente,
continuei com o trabalho que é meu: endurecer as sessões que **ainda estavam
com a especificação original** e que serão executadas em breve ou onde o erro
sai caro. Sete sessões ganharam a lista de armadilhas:

| Sessão | Armadilha mais séria encontrada |
|---|---|
| **S08** Classificação | PDF escaneado **com camada OCR** tem centenas de blocos de texto invisíveis (`Tr 3`) — contados ingenuamente, um scan passa por DIGITAL e o OCR nunca é sugerido. É o caso mais comum do mundo real e o objetivo da sessão é exatamente esse. |
| **S09** Overlay | Bounding box de texto rotacionado: o AABB é muito maior que os glifos, e o clique seleciona o objeto vizinho. Hit-test tem que ser no quadrilátero. |
| **S14** Fontes | Ler `fsType` do `OS/2` antes de re-embutir: `fsType` 2 ou 4 **proíbe** — é recusar, não avisar. E "adicionar um glifo a um subset" não existe: a saída é fonte nova. |
| **S15** Page Manager | **Conflito arquitetural real:** a tarefa 5 manda usar qpdf para extrair/inserir, mas o qpdf reescreve o documento e invalida o journal incremental. Separei em operações **in-place** (incremental, preserva identidade) e **produtoras** (qpdf, workspace novo). Também: página duplicada compartilha o content stream — editar uma edita as duas, exige copy-on-write. |
| **S16** Merge | **A linha de comando do qpdf é montada com nomes de arquivo do usuário → injeção de argumento.** Um arquivo chamado `--output=/x.pdf` vira flag. Mais: EXIF orientation, `/AcroForm` que colide, `/ID` reaproveitado. |
| **S17** Split | Parser de faixas tem que ser hostil (`74-32`, `501`, `1,,2`); split por bookmark depende de resolver **destinos nomeados**; MAX_PATH do Windows em 500 arquivos. **Endurecido (revisão pós-entrega):** (1) `SplitPipeline` ignorava `Overwrite` e sempre chamava `File.Move(..., overwrite:true)` — violava a regra central "nada sobrescreve sem confirmação"; agora há pré-check que recusa destino existente quando `Overwrite=false`; (2) o `MAX_PATH` só media o caminho de saída, não o prefixo do diretório de estágio (`.pdfstudio-split-XXXXXXXX/`) — corrigido para incluir o estágio; (3) padrão de nome sem token de unicidade (`{n}`/`{first}`/`{last}`/`{bookmark}`) gerava colisão dentro da própria operação — agora recusado em pré-validação. |
| **S18** Pré-processamento | **Colisão de nome:** o spec pede o projeto `PDFStudio.ImageEngine`, mas já existe a **classe** `PDFStudio.Core.Editing.ImageEngine` (S14). Um namespace `PDFStudio.ImageEngine` é membro de `PDFStudio` e é achado **antes** dos `using` da unidade de compilação — quebra `PdfViewerViewModel` e os testes S14c/S14d. O projeto mantém o nome; o **namespace** é `PDFStudio.Imaging` (ver `BLOQUEIOS.md`). **Projeção trocada:** em `Cv2.Reduce`, `ReduceDimension.Row` reduz as linhas (produz um valor por COLUNA) e `Column` produz um valor por LINHA — trocados, a orientação saía 90° errada. **Eixo ≠ polaridade:** o perfil de projeção distingue o eixo (0/180 vs 90/270) mas **nunca** 0 de 180, porque página de cabeça para baixo tem linhas igualmente horizontais; a polaridade vem da assimetria (3º momento) do perfil de cada faixa de texto. **CLAHE:** `clipLimit` 2,0 (típico de imagem médica) quase não corrige sombra — 8,0 para documento. **Denoise:** `h` tem que ser da ordem do sigma do ruído (h=12 para sigma=25 reduz 11%; h=25 reduz bem mais). **Endurecido (revisão pós-entrega):** (1) Mat 0x0 chegava ao OpenCV e estourava com assertion -215 — agora cada etapa recusa com `ArgumentException` claro; (2) quadrilátero degenerado em `CorrectPerspective` daria imagem de tamanho zero — agora devolve clone sem corrigir; (3) teste de posse prova que `Process` clona e não consome o Mat do chamador. **Defeito do harness de mutação descoberto aqui (vale para TODAS as sessões):** mutação que **derruba o host de teste** (access violation, ex.: usar Mat já disposto) anula a execução e não produz linha `Com falha:` — o relatório dizia **SOBREVIVEU** exatamente para o bug mais grave. Corrigido em `artifacts/mut/run.sh`: host caído = mutação letal. |

Nada disso é hipotético — são os erros que aparecem depois de a feature "já
estar funcionando". Cada armadilha virou item verificável na Definição de pronto
da respectiva sessão.

---

## 3. O que estava errado

### 3.1 CRÍTICO — texto invisível em 4 amostras do corpus *(corrigido)*

`make-hard-samples.ps1` desenhava um retângulo de fundo com `rg` e **nunca
voltava o preenchimento para preto** antes do `BT`. Em modo de render 0, o `rg`
também é a cor do texto. Resultado:

| Amostra | O que ficou invisível |
|---|---|
| `hard-01` | o texto dentro do Form XObject |
| `hard-02` | o **stream 4 inteiro** (o objetivo da amostra) |
| `hard-06` | **as 5 linhas da tabela** (o objetivo da amostra) |
| `hard-10` | o texto dentro do Form XObject |

O texto estava no arquivo e o PdfPig o encontrava — só não aparecia no render.

**Por que isso é CRÍTICO e não estético:** gerou um achado **falso** —
*"PDFium não renderiza texto de Form XObject"* — que foi registrado no README do
corpus, em `PENDENCIAS.md` e em `S07_PdfAnalyzer.md`. Se a janela da S07
abrisse lendo isso, poderia concluir que o PDFium não serve para ler geometria
de XObject e desviar a arquitetura por causa de um bug de cor. É exatamente o
tipo de erro que custa dias depois.

**Corrigido:** `0 0 0 rg` antes de cada bloco de texto nas 4 amostras, corpus
regerado (só esses 4 arquivos mudaram — o gerador é determinístico), PNGs
refeitos, e as três afirmações erradas removidas da documentação. Agora o
render mostra o texto do XObject (1,96% de pixels escuros dentro do retângulo
do XObject, medido por teste).

### 3.2 ALTO — o teste do corpus não tinha dente *(corrigido)*

`HardCorpusSamplesTests` só verificava `PageCount >= 1` e `Words != null`.
`NonWhiteRatio` era calculado e **jogado no log, sem asserção**. Ou seja: o
teste passava com o corpus todo invisível — e passou, por horas, sem ninguém
notar.

**Corrigido:** `DarkRatio` (pixels com R,G,B < 128) com piso de 0,05% na
verificação geral, mais um teste dedicado
(`Hard01_TextoDentroDoFormXObjectEstaVisivel`) que mede **dentro do retângulo
do XObject** — porque a asserção global não pega esse caso (a página tem texto
preto em outro lugar). Margem medida: a amostra mais fraca dá 0,15%, o piso é
0,05% — 3× de folga, sem ficar frágil.

### 3.3 MÉDIO — teste escrevia PNG em disco sempre *(corrigido)*

`Medir()` gravava um PNG por amostra a cada execução da suíte. Efeito colateral
em teste unitário. Agora só grava com `PDFSTUDIO_EVIDENCE=1`.

### 3.4 BAIXO — índice marcava S03a como pendente *(corrigido)*

As correções da S03a (`Unpremul`, checagem de `GetPixels() == 0`) já estavam no
código desde a onda S04–S06, mas `INDICE.md` mostrava `[ ]`. Marcado `[x]`.

### 3.5 BAIXO — README apontava para arquivo inexistente *(corrigido)*

O README do corpus mandava validar com `Rendering/_ProbeCorpusDificil.cs`, um
"probe temporário" que não existe mais (nunca foi versionado). Substituído pelo
caminho real: `HardCorpusSamplesTests.cs`.

### 3.6 Higiene — lixo da onda S06 *(não corrigido, sem impacto)*

Em `artifacts/` (gitignored): `drive_s06.py`, `hard-samples.log`,
`evidencia-s06-rot0.png`. Não sujam o repo, mas acumulam. Podem ser apagados
quando alguém estiver na máquina.

---

## 4. O que falta

### 4.1 Sessões pendentes (**6 de 35**) — *atualizado em 2026-09-17*

| Fase | Situação | Pendente | Observação |
|---|---|---|---|
| 0–3b | **fechadas** | — | S01–S14d entregues. Revisão em atraso: ver `SESSOES/REVISAO_GERAL_2026-09-17.md` |
| **4 — Páginas** | **fechada** | — | S15 ✓ (§23) · S16 ✓ (§24) · S17 ✓ · **S16a** ✓ (Office→PDF pelo LibreOffice headless, opcional e com degradação honesta; 18 testes, `docs/INSTALACAO.md`). Falta só a **fiação de UI** do aviso de instalação (`PDFStudio.App`) |
| **5 — OCR** | fechada | — | S18 ✓ · S19 ✓ · **S19a** ✓ (§28) · S20 ✓ (§25) · **S20a** ✓ (correção do `/Rotate`). A **fiação de UI da edição de escaneado** segue sem sessão própria |
| **6 — Office** | **fechada** | S21 DOCX · S22 XLSX · S23 PPTX | S21 ✓ (§26) · S22 ✓ (XLSX, §29) · **S23** ✓ (PPTX, §30). As três **consomem** o modelo de leitura que a S21 criou; o `PDFStudio.Office` já é o dono da escrita. As duas sessões curtas de fechamento (**S22a**, **S23a**) entregaram o que faltava às exportações: leg de mutação, documento real e evidência em disco. **S23b** (fiação, 2026-09-21) fechou o buraco que o uso revelou: os três exportadores **não tinham porta de entrada na janela** — agora há `Arquivo > Exportar para` (Word/Excel/PowerPoint), `OfficeExportPipeline` testado sobre o corpus e evidência de UI em `artifacts/uia_evidencia_fase6.ps1` |
| 7 — Final | **fechada no motor** | **S24** compressão · **S25** segurança · **S26** lote/instalador | **S24** ✓ (decisão, reamostragem, gravação, compactação qpdf e deduplicação; 37 testes, mutação 9/9 morta). **A redução de tamanho só aparece com a compactação**: por atualização incremental o arquivo cresce. **A fiação de UI entrou na mesma fase** (diálogo de perfil, preview com estimativa por perfil e relatório medido; `CompressionPreview`/`CompressionOutput`/`CompressionReport`, 17 mutantes novos, **26/26** mortos). **Medido em PDF grande:** 45,8 MB → **2,8 MB (−94 %)** contra um preview que prometia −70 % — a estimativa é teto na prática, não só na intenção. **S25** ✓ (`PDFStudio.Security`: inspeção, proteção, remoção e assinatura por subprocesso qpdf; 32 testes, mutação 16/16 morta). **Nunca emite `--allow-insecure`** — medido que produz PDF que abre sem senha. **A fiação de UI da S25 entrou na mesma janela** (diálogo de senha com `PasswordBox`, faixa de assinado e portão antes do Save). **S26** ✓ na engrenagem, no empacotamento e na **tela Lote** (`PDFStudio.Batch` + `PDFStudio.UI/Batch`, mutação **22/22** morta, 100 PDFs em lote; a tela é fina porque `PDFStudio.UI` é `net10.0-windows` e não tem suíte — toda decisão ficou no motor). O que sobra da Fase 7 é a verificação do instalador em máquina limpa (**S26**). **Dois testes flaky** foram encontrados e consertados nesta janela (`SearchIndexTests` e `S26BatchTests.Paralelismo`), ver `SESSOES/INDICE.md` |

**Nota de revisão:** a tabela anterior deste §4.1 dizia "17 de 35" e marcava S14d
como "em execução" — contradizia o §1 do próprio arquivo. Corrigido.

**A lacuna entre fases foi reconhecida e virou fase.** A Fase 3 fechou no
**Core** e nenhuma das duas últimas sessões ligou os comandos à interface
(§18 item 1). A Fase 3b existe para fechar isso antes da Fase 4 — quatro
sessões, cada uma verificável sozinha, na ordem S11c → S11d → S14c → S14d.

### 4.2 Decisões que só você pode tomar

1. **Corpus real** — resolvido em parte: **4 arquivos** (Word 2016 de 1 e de 2
   páginas, Excel 2016, Chromium/Edge), que já expuseram e fizeram corrigir
   defeitos reais (ver §11). O `real-04` entrou na S21. O que **falta**, em ordem
   de urgência: (a) **PDF multicoluna** — a S21 provou a detecção só com fixture
   escrita pelo próprio autor do detector; (b) **tabela que atravesse duas
   páginas** — sem ela o cabeçalho de tabela (`w:tblHeader`) da S22 seria chute;
   (c) um **scan real** (página de imagem com camada OCR); (d) um **PDF com
   imagem real** — a S14b mediu que os 4 reais têm **zero** imagens, e os
   caminhos `/DCTDecode`/`/SMask`/CMYK só foram exercitados por arquivos que o
   próprio teste sintetiza. Ver `PENDENCIAS.md`.
2. **LibreOffice** — **resolvido em 2026-09-17**: o usuário instalou
   (26.8.0.3, MPL-2.0, roda **fora** do processo, offline) e a **S16a** está
   entregue. O conversor é **opcional**: sem ele, o item Office do merge fica
   marcado como "não convertido", com motivo, e o resto do lote segue. O passo a
   passo para o usuário está em `docs/INSTALACAO.md`.
3. **Idioma da UI** — pt-BR exclusivo ou bilíngue? Ainda não decidido.
4. **Fiação de UI da edição** — **decidido e executado** (2026-09-15): a
   **Fase 3b** (S11c → S11d → S14c → S14d) ligou texto e imagem à interface
   antes da Fase 4, e as quatro estão entregues. **A mesma dívida reapareceu na
   Fase 5 e continua aberta:** a **edição de página escaneada** (S20/S20a)
   entregou o Core e **nenhuma** linha de interface — não há painel de OCR nem
   gesto de edição por região no app. É uma sessão nova, ainda sem arquivo em
   `SESSOES/`.

### 4.3 Riscos técnicos abertos (herdados das revisões)

| # | Risco | Onde resolver |
|---|---|---|
| R1a | O gate global do PDFium serializa render, miniaturas e qualquer outra coisa. Abrir 500 páginas: ~180 ms de miniaturas antes de a rolagem fluir. | S05a ou início da S07 |
| R2 | `ThumbnailDiskCache` cresce sem teto nem compactação | quando incomodar |
| R3 | `Microsoft.Data.Sqlite 10.0.0` com `NU1903` suprimido | subir versão |
| R5 | PDF com senha não indexa (extrator não recebe senha) | ~~S25~~ **motor entregue** (`PDFStudio.Security` abre e remove senha, e `PdfAnalyzer` já marca `IsEncrypted`); falta a **fiação de UI** que pede a senha e repassa ao extrator — em `PENDENCIAS.md` |
| R6 | Caixa de destaque da busca ~3 pt mais larga à direita | se aparecer reclamação |

---

## 5. Correção de rota: a S07 está liberada *(histórico — já executada em 2026-09-14)*

A S07 tinha um pré-requisito bloqueante ("se o corpus ainda estiver só com as
amostras, a sessão para e me chama"). **Revisto.** O bloqueio existia porque o
corpus só tinha 4 PDFs de Helvetica; agora tem 10 amostras que exercitam, uma a
uma, as armadilhas estruturais do analyzer — com valores esperados medidos.

Então: **S07 pode rodar.** O corpus real passa a ser pré-requisito da **S12**
(patch writer), que é onde o produtor real morde.

Armadilhas que a S07 vai encontrar, já medidas e documentadas:

- `hard-03`: `AB` sai pelo **nome de glifo** (AGL), não por `/ToUnicode`.
- `hard-04`: PdfPig devolve **bytes crus** (`"\x01\x02\x03\x04"`) como se fossem
  texto — o extrator existente não detecta `Identity-H`.
- `hard-05`: PdfPig extrai **também** o texto com `Tr 3` (invisível). `Tr 3` e
  `Tr 7` têm que ser marcados explicitamente, não tratados como texto normal.
- `hard-10`: `Tm` rotacionado faz o PdfPig devolver as **letras em ordem
  inversa**. Decisão de design: normalizar ou respeitar a transformação.

---

## 6. Ferramentas novas

| Ferramenta | Para que serve |
|---|---|
| `tools/check-pdf-invariants.py` | Confere `/Length` vs bytes reais, offsets da xref, `%%EOF` e referências pendentes. As 14 amostras passam. É o mesmo invariante que a S12 tem que garantir ao gravar. |
| `PDFSTUDIO_EVIDENCE=1 dotnetw test` | Regenera os PNGs de evidência em `artifacts/hard-corpus/`. Sem a variável, o teste não escreve nada. |

Nota de honestidade: a primeira versão do `check-pdf-invariants.py` acusava as
14 amostras como corrompidas. O bug era meu (lia o offset da xref como se fosse
o número do objeto). Corrigido — e o erro ficou registrado no próprio script,
porque é o mesmo erro que alguém vai cometer ao escrever o leitor de xref.

---

## 7. "Acaba isso hoje?"

**Não.** Os números, sem otimismo:

- Fases 0 e 1 (as fáceis) levaram **um dia** — mas são ~3 de ~26 SP.
- A **Fase 3** (edição nativa + patch writer + reflow) é 4–6 SP sozinha e é
  onde o projeto prova se é Acrobat ou caixa branca. Não fecha em um dia.
- Depois dela ainda faltam Fases 4, 5, 6 e 7.

Estimativa realista, no ritmo de hoje (janelas de execução + revisão):

| Etapa | Prazo plausível |
|---|---|
| Fase 2 (S07–S09) | 1 dia |
| Fase 3 (S10–S14b) — a crítica | 3 a 5 dias |
| Fase 4 (S15–S17) | 1 dia |
| Fase 5 (S18–S20) | 1 a 2 dias |
| Fase 6 (S21–S23) | 1 a 2 dias |
| Fase 7 (S24–S26) | 1 a 2 dias |
| **Total** | **~1,5 a 2 semanas de trabalho contínuo** |

O que é honestamente possível **hoje**: fechar a **Fase 2** (S07, S08, S09) e
começar a S10. A Fase 3 não fecha hoje — e é melhor que não feche, porque é
onde eu vou revisar com lupa.

Se o objetivo é ter *algo utilizável* o mais cedo possível, o caminho é
**Fase 2 → S10 → S15/S16/S17** (gerenciar páginas, juntar, dividir): isso dá um
organizador de PDF funcional antes de encostar na edição de texto.

---

## 8. S07 entregue e revisada (2026-09-14)

**Commit `3c9811b`** · veredito **APROVADO COM RESSALVAS** (`SESSOES/REVISAO_S07.md`).

O que a S07 pôs de pé:

| Projeto | Conteúdo |
|---|---|
| `PDFStudio.DocumentModel` (novo, sem dependência externa) | `PdfDocumentModel`, `PageModel`, `TextObject`, `ImageObject`, `VectorPath`, `FontInfo`, `PageResources`, `ModelBounds`, `ModelMatrix`, `ModelColor`, `OperatorRange`, `TextRenderMode`, `AnalysisDiagnostic` |
| `PDFStudio.Analysis` | `IPdfAnalyzer`/`PdfAnalyzer`, `ContentStreamWalker`, `PdfResourceResolver`, `PdfTokenNavigator`, `PdfStreamDecoder`, `PdfAnalysisJson` |
| Testes | 45 novos (114 no total da solution) |
| Golden | `tests/golden/analysis/` — 4 arquivos (hard-01, -04, -05, -09) |

### O que a revisão confirmou (executado, não presumido)

- Build `-warnaserror` **0/0**; testes **114/114**; nenhum `FPDF_Save*`.
- `hard-05` devolve exatamente **2 blocos invisíveis** e `hard-08` devolve as
  **2 imagens** — as armadilhas foram medidas, não só "não quebraram".
- Achados falsos removidos dos três documentos que os repetiam.

### Ressalvas que a S08 herda (detalhe em `REVISAO_S07.md`)

1. **R-S07-1 (MÉDIO)** — `PageModel` **não tem `CropBox`**. A S08 exige área de
   página pelo CropBox. `WidthPt/HeightPt` já trazem `/Rotate` aplicado
   (conferido: `hard-10` → 842×595), mas a base é o MediaBox.
2. **R-S07-2 (MÉDIO)** — o corpus **não tem amostra SCANNED, VECTOR nem FORM**.
   Sem elas o DoD da S08 ("um de cada classe") não é verificável. `hard-05` é o
   caso do scan **com camada OCR**, mas não tem imagem grande — testa só metade
   da armadilha. Precisa de `hard-11/12/13`.
3. **R-S07-3 (BAIXO)** — existe `IsInvisible`, não `IsVisible`. A S08 conta o
   inverso; não vale mexer no modelo.
4. **R-S07-4 (BAIXO)** — texto `Tr 3` sai com `EditCapability.Native` (correto:
   é editável). A S09 é quem não deve desenhá-lo.

**Próximo passo:** a S08 fechou as duas extensões acima dentro do próprio escopo
— ver **§9**.

---

## 9. S08 entregue (2026-09-14)

**Commit** `5727f5e` — "S08: classificação de página e diagnóstico" · veredito
**APROVADO COM RESSALVAS** (`SESSOES/REVISAO_S08.md`).

### O que a S08 pôs de pé

| Onde | Conteúdo |
|---|---|
| `PDFStudio.DocumentModel` | `PageClassification` + `enum PageKind` (8 estados, `Unknown` = 0 de propósito); `PageModel` ganhou `CropBox`, `FormWidgetCount`, `HasAcroForm`, `AnalysisFailed`, `VisibleTextCount`, `InvisibleTextCount` |
| `PDFStudio.Analysis` | `IPageClassifier`/`PageClassifier` (heurísticas auditáveis), `PageClassificationIndex` (cache por página), `DocumentOpenPipeline` (integridade → segurança → varredura → classificação, cada etapa no seu `try`) |
| `PDFStudio.UI` | `PageDiagnosticsPanel` (XAML + code-behind) e `PageDiagnosticsViewModel` — painel F8 dentro da própria janela |
| `PDFStudio.App` | `MainViewModel` orquestra a classificação em background; barra de status no formato do item 4 |
| Testes | 28 novos → **142 no total** |
| Corpus | `hard-11..15` (SCANNED com camada OCR, VECTOR, FORM com widgets, TABLE_HEAVY, MIXED) |

### Os dois pré-requisitos herdados foram fechados

1. **`CropBox` no `PageModel`** — `WidthPt`/`HeightPt` agora derivam do CropBox com
   `/Rotate` aplicado. **Os 4 goldens de `tests/golden/analysis/` não mudaram**,
   que era exatamente a condição de segurança que a revisão da S07 tinha escrito.
2. **`hard-11/12/13`** — e mais `hard-14/15`, porque `TABLE_HEAVY` e `MIXED`
   também não tinham amostra. As 5 são geradas por `tools/make-hard-samples.ps1`,
   passam `qpdf --check` (0 warnings) e `check-pdf-invariants.py`.

### Medições (executadas, não presumidas)

- **Classificação de 500 páginas: 3 ms** (0,006 ms/página) contra o teto de 2 s do
  DoD — logo classificar na abertura, de forma síncrona, é aceitável. Registrado
  em `artifacts/analysis/classification/tempo-500-paginas.txt`.
- `hard-11`: cobertura de imagem **91,6%**, 1 bloco de texto visível (o rodapé do
  scanner) e **2 invisíveis** (`Tr 3`) → `SCANNED`, `RequiresOcr = true`. É a
  armadilha nº 1 da sessão: contar "tem texto → DIGITAL" erraria aqui.
- `hard-12`: **88 paths**, 0 texto visível → `VECTOR`.
- `hard-13`: `/AcroForm` com 2 widgets `/Tx` → `FORM`.
- `hard-10` (`/Rotate 90`): área vem do CropBox com largura/altura trocadas.

### Dois defeitos de UI encontrados por evidência de tela (e corrigidos)

1. **A barra de status nunca apareceu — desde a S02.** No `DockPanel` da
   `MainWindow`, o `Grid` não tinha `Dock` (logo valia `Left`) e a `StatusBar` era
   o **último** filho; com `LastChildFill` (padrão) o último filho preenche o que
   sobra, e não sobrava nada. A barra ficava com altura zero. Só apareceu agora
   porque a S08 é a primeira sessão que exige conteúdo **obrigatório** na barra.
   Corrigido movendo a `StatusBar` para antes do `Grid`.
2. **Porcentagem com espaço:** `:P0` com cultura invariante escreve `92 %`. Como
   o zoom ao lado escreve `107%` e o DoD pede "confiança 91%", a confiança passou
   a ser formatada como `{valor × 100:0}%` → `92%`.

**Lição de método:** as duas só apareceram porque a evidência foi **medida** —
captura de tela recortada e ampliada. Na primeira tentativa a janela abria
maximizada e a barra de status ficava **atrás da barra de tarefas**; a captura
"saiu" sem barra nenhuma e parecia que estava tudo certo.

**Próximo passo:** **S09** (overlay de objetos e inspetor), que depende de S08 e
é a primeira sessão a encostar em `ModelBounds` e `PdfRect` ao mesmo tempo.

---

## 10. S09 entregue — overlay de objetos e inspetor (2026-09-14)

**Commit** `S09: overlay de objetos e inspetor de propriedades` · aguardando
revisão. Fecha a **Fase 2**.

### O que a S09 pôs de pé

| Onde | Conteúdo |
|---|---|
| `PDFStudio.DocumentModel` | `ModelPoint`/`ModelQuad` (quadrilátero orientado, `Contains` por lado de aresta); `TextObject.Quad`; `IEditCapabilityEvaluator` + `NativeEditCapabilityEvaluator` (implementação única); `TextObjectDescription` (motivo legível); `FontEmbeddingState` |
| `PDFStudio.Analysis` | `TextObjectHitTester` (`DisplayGeometry`, `HitTest` ponto-no-quadrilátero, `DeviceCorners`, `ReadingOrder`); `IPageObjectProvider` |
| `PDFStudio.UI` | `ObjectOverlay` (polígono, não retângulo), `ObjectInspectorPanel` (XAML + code-behind), overlay no `PdfViewerControl`, `Tab` no `OnPreviewKeyDown` |
| `PDFStudio.App` | botão `Editar PDF`, `Esc` global para limpar seleção, painel na coluna 4 |
| Testes | **81 novos** → **223 no total** |
| Corpus | `hard-16` (texto a 30°) e `hard-17` (cor não resolvida) |

### As armadilhas da sessão, uma a uma

| # | Armadilha | Como foi fechada | Medição |
|---|---|---|---|
| 1 | Fórmula de coordenada fora de `PageGeometry` | `DisplayGeometry` usa **rotação 0** sobre o tamanho **exibido**; teste de fonte confere que só 3 arquivos constroem `PageGeometry` | passar `page.Rotation` daria `PixelWidth` 595 em vez de 842 |
| 2 | Hit-test por AABB em texto inclinado | Ponto-dentro-do-quadrilátero; teste que discrimina ponto-no-AABB-mas-fora-do-quadrilátero | AABB = **4,291×** a área do quadrilátero em `hard-16` (19074,49 pt² vs 4445,19 pt²) |
| 3 | Borda de 1 px que vira N px com zoom | Todo o overlay vive num `Canvas` em espaço de dispositivo | `StrokeThickness = 1` é 1 px em qualquer zoom, sem conversão |
| 4 | `Tab` na ordem do content stream | Ordem de leitura (topo→base, esq→dir) no espaço **exibido** | `hard-10` stream `t1 t2 t3` vs leitura `t3 t1 t2` |
| 5 | Seleção perdida ao reciclar o container | Seleção/hover guardados por **id** no ViewModel, reaplicados ao realizar a página | duas análises independentes dão ids idênticos |
| 6 | Overlay em todas as 500 páginas | Só páginas da faixa visível ganham elementos | faixa = 4 páginas → 800 objetos, contra 100 000 ingênuos |
| 7 | Hover disparando render | Hover só troca pincel | — |
| 8 | Regra de editabilidade duplicada na UI | Um único `IEditCapabilityEvaluator`; teste confere **zero** menções a `EditCapability.` na UI (26 arquivos varridos) | — |
| 10 | Cor pode não ser RGB | `ModelColor` com estado não resolvido + `hard-17` | — |
| 11 | Fonte embutida tem 3–4 estados | `FontEmbeddingState` | ver a ressalva de corpus abaixo |
| 13 | Anotações | **NÃO FECHADA** — ver abaixo | — |

### DoD: as medições exigidas, com número

| Exigência do DoD | Medido |
|---|---|
| Erro de alinhamento < 2 px em 100% | **pior folga no eixo do texto = 0,60 px** (`hard-06 p0/t6`); 19 objetos em 5 arquivos |
| Clique em texto rotacionado (`hard-10`) | 1 pt dentro acerta, 1 pt fora não acerta, em todos os objetos |
| Clique nas bordas em 0/90/180/270 | quadrilátero coincide com o AABB (razão **1,000**); 0,5 pt dentro acerta, 0,5 pt fora não |
| Rolagem de 500 páginas com overlay | faixa realizada **4 páginas / 800 objetos**; montar os quadriláteros custou **0,44 µs por objeto** |
| `PageGeometry` é a única fonte de transformação | verificável por teste de fonte (com guarda de vacuidade e auto-teste do matcher) |
| `IEditCapabilityEvaluator` é uma só | `Assert.Single` sobre 1 implementação, com o caminho conferido |
| `hard-03`/`hard-04` não editáveis com motivo legível | `hard-03`: "Fonte Type3: os glifos sao desenho, nao ha texto editavel para reescrever"; `hard-04`: "Fonte CID (Identity-H) sem /ToUnicode: os bytes nao podem ser lidos" |
| `Esc` e clique no vazio limpam a seleção | confirmado por captura, com `Tab` ciclando `t2 → t1 → t2` entre eles |

### Um elo que faltava, e que agora está medido

O overlay é dimensionado por **duas fontes diferentes** de "tamanho da página":
o **PDFium** dimensiona o bitmap (`Image.Width`), e o **modelo do PdfPig**
dimensiona o polígono (`PageModel.WidthPt`). Se os dois números divergissem, a
caixa sairia **escalada** em relação ao texto — e o erro cresceria com a
distância até a origem, que é exatamente o sintoma de "caixa deslocada".

Medido no corpus inteiro: **22 páginas, divergência máxima 0 pt**. Os dois
concordam exatamente. Teste novo:
`ObjectOverlayTests.TamanhoDaPagina_PdfiumEOAnalisador_ConcordamNoCorpusInteiro`.

### Achado falso que a S09 quase registrou (e não registrou)

Durante a evidência de tela, a caixa do `hard-16` **parecia** deslocada para o
canto inferior direito, longe do texto. Investiguei em vez de registrar:
a detecção do retângulo da página na própria captura estava errada (devolvia
681×1004 px para uma página 595×842 pt — **4% de erro de proporção**), então toda
conversão pixel→ponto daquela captura carregava erro sistemático. O "deslocamento"
era da minha régua, não do overlay.

**Lição:** medida de tela em captura reduzida, com origem imprecisa, não serve
para provar nem para refutar geometria. O que serve é medir contra a **tinta
renderizada** — que é o que o teste de alinhamento faz.

### Duas coisas que a S09 NÃO entregou

1. **Anotações continuam sem extração.** A revisão da S08 tinha registrado que
   isso era trabalho da S09; não foi feito (não estava na lista de tarefas da
   sessão). Link, destaque, carimbo e comentário não existem no modelo, logo não
   aparecem no overlay nem no inspetor. Ver `PENDENCIAS.md`.
2. **`ModelBounds` × `Core.Pdf.PdfRect` continuam as duas.** A pendência da S07
   previa unificar em S08/S09; segue aberta para a S10.

**Próximo passo:** **S10** (command stack, journal e workspace), que depende de
S09 e é a porta de entrada da Fase 3.

---

## 12. S10 entregue — command stack, journal e workspace (2026-09-15)

**Commit** `dbf9a40 S10: command stack, journal e workspace (273 testes, 0 falhas)`.
**Status:** aguardando revisão por outra janela. **Fase 3** entrou em curso.

### O que a S10 pôs de pé

| Onde | Conteúdo |
|---|---|
| `PDFStudio.Core/Editing` | `ICommand` + `CommandStack` (undo/redo + memento + coalesce + redo invalidation + limite com aviso), `CommandJournal` (edits.jsonl versionado), `Workspace` (cópia atômica + SHA-256 + manifest.json), `EditableDocument` (estado mutável da sessão, com `Clone()` de TextObject via `MemberwiseClone`), `TextObjectCopy.WithBoundingBox` |
| `PDFStudio.Core/Editing/Commands` | `EditTextCommand` (com coalesce de 200 ms por objeto, memento original preservado), `MoveObjectCommand`, `DeleteObjectCommand` — cada um com par Execute/Undo testado |
| `PDFStudio.DocumentModel/TextObject` | `public TextObject Clone()` (shallow copy suficiente: campos são value-type ou imutáveis) |
| `PDFStudio.App` | `UndoCommand` + `RedoCommand` em `MainViewModel`, com `NextUndoDescription`/`NextRedoDescription` para o hint da UI; Ctrl+Z / Ctrl+Y em `MainWindow.xaml` |

### As armadilhas da sessão, uma a uma

| # | Armadilha | Como foi fechada | Medido |
|---|---|---|---|
| 1 | Undo por memento | Cada comando carrega `_originalText` / `_original` no construtor; `Undo()` restaura | `Armadilha1_UndoEhMemento_ExecutaInversoDoComando` |
| 2 | Journal replayable | `edits.jsonl` append-only, `version` no `CommandRecord`, manifesto com SHA-256. **"De qualquer ponto" NÃO vale**: não existe snapshot nenhum (S10a reescreveu o cabeçalho do `CommandJournal`, que prometia isso — era a contradição que a revisão da S10 achou) | `Armadilha7_*` + `DoD_Reabrir_OfereceRecuperar` + `EditSessionTests` |
| 3 | Coalescing dos triviais | Janela de 200 ms por objeto, `committal` para Enter/paste | `DoD_TDigitarThiagoDepoisCtrlZ_DevolveExatamente` |
| 4 | Novo execute invalida redo | `_redo.Clear()` antes de empilhar | `Armadilha4_NovoExecuteAposUndo_LimpaRedoStack` |
| 5 | Crash durante Apply não corrompe | `Push` empilha só depois do `Execute()` retornar, e o journal só é anexado depois. **A ordem vivia num fixture de teste** (S10a): `CommandJournal` não tinha nenhum chamador em produção; agora está em `EditSession.Apply` | `Push_NaoEmpurra_QuandoExecuteLanca` + `Apply_ExecuteQueLanca_NaoGravaNoJournal` |
| 6 | Cópia workspace atômica | `File.Copy` para `.tmp` + `File.Move`; temp é limpo no catch. **A medição era vacuosa** (`File.Exists(ws.Path + ".tmp-*")`, curinga literal num caminho): S10a trocou por varredura do diretório pai + controle positivo | `Armadilha6_CopiaAtomica_*` (ausência **e** `_ControlePositivo_`) |
| 7 | Hash do original | SHA-256 antes da cópia, gravado no manifesto, validado no `Workspace.Open` | `Armadilha7_SourceAlteradoDuranteSessao_ERecusadoNoRecovery` |
| 8 | Lock do source | (delegado a S15/S17 — S10 abre do workspace copy) | — |
| 9 | Espaço em disco | (delegado a S11/S12 — snapshot não implementado nesta janela) | — |
| 10 | Autosave fora do thread de UI | **NÃO implementado** — journal é append síncrono dentro de `Apply` (limitação documentada; a S11b **não** moveu — segue pendente) | — |
| 11 | Journal com `version` | `ReadAll` **recusa** versão diferente (`JournalVersionException`, com a linha). Uma única constante para escrever e ler (S10a: eram duas independentes — `CommandRecordConstants.CurrentVersion` e `CommandJournal.FormatVersion`) | `Armadilha11_RegistroComVersaoErrada_ERecusado` + `_RegistroNaVersaoAtual_Carrega` |
| 12 | Limite de undo configurável com aviso | `CommandStack(undoLimit)` + `OldestEntryDiscarded` event | `Armadilha12_LimiteDeUndoDescarteMaisAntigoEAvisa` |
| 13 | Recovery opcional, Não default | **NÃO implementado** — UI de recovery fica para a janela que for revisar a S10 | — |
| 14 | Workspace por documento | GUID no nome, `Delete()` por sessão | `Armadilha14_WorkspacePorDocumento_GuidsDiferentes` |
| 15 | Cada comando testado em Execute/Undo | `EditTextCommandTests`, `MoveObjectCommandTests`, `DeleteObjectCommandTests` | todos os pares |

### Dois defeitos reais que o próprio S10 encontrou e corrigiu

**1.** A primeira chamada `CommandStack.Push` invocava
`prev.TryCoalesce(new)` — mas o parâmetro do método é "o anterior", então
`delta = primeiro._timestamp - segundo._timestamp` saía **negativo** e o
coalesce recusava sempre. Detectado pelo teste `DoD_TDigitarThiago…`
(UndoCount=6 em vez de 1). Corrigido para `new.TryCoalesce(prev)`.

**2.** Coalescer **antes** de executar descartava comandos sem efeito: o
estado ficava preso no `_newText` do primeiro comando da run. Detectado por
`Armadilha3_CoalesceDeCaracteres_JuntaEmUmaEntrada` (`calls=1` em vez de 3).
Corrigido: executa primeiro, depois coalesce.

### Medições que viraram DoD

| Exigência | Medido |
|---|---|
| Editar → Ctrl+Z devolve exatamente | `DoD_EditarDepoisCtrlZ_VoltaExatamente` (real-02-word.pdf) |
| Original não modificado até Salvar | SHA-256 do `real-02-word.pdf` antes e depois da sessão: idêntico |
| Reabrir oferece recuperar | `DoD_Reabrir_OfereceRecuperar_ComHashValido`: journal tem 2 registros, hash bate |
| 1000 comandos sem degradação | `DoD_1000Comandos_SemDegradacao`: ~milissegundos |
| Journal legível e versionado | `CommandRecord.Version = 1`, `FormatVersion = 1` |
| Cada comando em par Execute/Undo | 7 testes em `Commands/*Tests.cs` |

### Visual test (gauntlet)

App + `real-02-word.pdf`: render OK, status bar
`Página 1/1 · 135% · OCR: não necessário · real-02-word.pdf`, Ctrl+Z
pressionado e aceito (no-op até S11 empilhar). Sem regressão na UI.

### Limitações conhecidas (para a revisão cobrar)

1. **Autosave não é em thread de UI** (armadilha 10). Journal é append
   síncrono dentro de `Apply`. A S11b **não** moveu: segue pendente mover para
   `Task.Run` com escrita atômica (`.tmp` + rename).
2. **Recovery não tem diálogo** (armadilha 13). `Workspace.Open` devolve o
   status, mas a UI não oferece "Recuperar / Descartar" ainda. **S10a levou a
   *decisão* para o motor** (`Workspace.PromptRecovery()` → `RecoveryPrompt`,
   com `PadraoDescartar = false` sempre que há trabalho): o que falta agora é
   só a fiação da janela, que se prova por captura de tela.
3. **Lock do source** (armadilha 8) é delegado: S10 abre do workspace copy,
   mas o file share no source não foi apertado.
4. **`OpenFileAsync` ainda abre do path original**, não do workspace copy.
   Integração mínima na UI foi feita só para o stack; a abertura via workspace
   é uma mudança de uma linha que a revisão pode exigir antes da S11.
5. **Snapshot de modelo no autosave** (4ª tarefa da S10) **não
   implementado** — só o journal é gravado. Pendente: uma sessão deve
   acrescentar `pages.snapshot.json` para recovery de qualquer ponto (armadilha 2).

### Revisão da S10 (2026-09-18) — `APROVADO COM RESSALVAS`

`SESSOES/REVISAO_S10.md`. Reproduzido: build `-warnaserror` **0/0**, suíte
**1307/1307**, filtro da sessão **39/39** (explícito — ver abaixo).

**Correção de rumo nesta tabela:** as linhas 2 e 5 acima (armadilhas 2 e 5)
declaram **"fechada"** — e a lista de limitações, três telas abaixo, diz que o
snapshot **não** foi implementado e que a escrita do journal **não** é atômica. A
tabela está otimista; **vale a lista de limitações**. A revisão mediu:

- **`ReadAll` não valida `version`** — `"version":99` carrega em silêncio, o oposto
  do DoD complementar. O teste `Armadilha11_VersaoFormatada_CarregaTudo` **nunca faz
  bump** (é round-trip). Para o manifesto o teste de recusa existe.
- **`Armadilha6_CopiaAtomica` é vacuosa:** `File.Exists(ws.Path + ".tmp-*")` tem um
  `*` **literal**, então a asserção nunca falha. A implementação está certa; a prova
  não existe.
- **O filtro da sessão não existe:** `--filter "FullyQualifiedName~S10"` casa **0
  testes** (nomeados por assunto). E `run.sh` não tem `s10` — a sessão é anterior ao
  harness (entrada mais antiga: `s11c`).
- **A janela de 200 ms** do coalescing aparece em **0** testes, e o guarda
  `delta < TimeSpan.Zero` (criado pelo defeito nº 1 da própria S10) não tem teste.
- **A ordem "journal só depois do `Execute`"** vive num comentário do fixture
  `Session`, não em produção — e nenhum teste exige journal vazio após um `Execute`
  que lançou.
- **"Crash simulado (matar processo)"** do DoD é um `Journal.Close()` gracioso.

**Encaminhamento:** sessão curta **`SESSOES/S10a_CommandStack_Journal.md`** — a
primeira das sessões curtas que mexe em **código de produção**, e a dona da armadilha
13 (recovery opcional com default "Não"), que esta lista já endereçava "para a janela
que for revisar a S10".

**Próximo passo:** **S12 — Incremental Patch Writer** (Tamanho G). Consome
`TextEditPlan` + `TextEditState` e reescreve o `Tj`/`TJ` no PDF por
**incremental update** (append do operador novo + xref novo). Preserva
byte-identidade do que não foi editado (regra de ouro §2). `IPatchWriter.Apply`
já existe como stub `NotImplementedException` apontando para S12.

---

## 11. S11 — TextEngine nível 1 (Native Edit): ENTREGUE (commit `1340cf7`)

**Build:** 0/0 (`-warnaserror`). **Testes:** 318/318 verde, **38+ novos**.

### 11.1 O que a S11 entrega

- `ITextEngine.Edit(TextObject, string) → TextEditPlan` decide Native /
  Reflow / FontReconstruction / Reconstruction e devolve o estado do
  operador preservado.
- `InlineEditLayout` (UI-agnóstico, testável) + `InlineTextEdit` (WPF) +
  binding no `PdfViewerControl.xaml`: duplo clique em edit mode abre a
  caixa sobre o quadrilátero, Enter commita, Esc cancela.
- Veredito de editabilidade vem **só do motor** — `InlineEditBox.CanApply`
  + `Warning` (regra S09, validada por
  `OverlaySourceInvariantTests.UI_NaoTemRegraPropriaDeEditabilidade`).
- `IPatchWriter.Apply` é o stub da S12 (lança `NotImplementedException`
  com mensagem explícita).

### 11.2 Os 5 defeitos reais que o corpus expôs (e a S11 corrigiu)

1. **`TransformMatrix` em PAGE space, `Quad` em DISPLAYED space.**
   `sample-03` (`/Rotate 90`): matriz 0°, quad −90°. Fix: rotação lida
   do quad, available-width = lado P0→P1 do quad.
2. **Ink extent ≠ advance.** `Quad` é bounding box de **tinta** (sem side
   bearings). Em `real-01`, "l" tem 2.74 pt de tinta mas 5.55 pt de
   advance (erro 102%); "." 1.30 vs 3.00 (130%). Fix:
   `AvailableWidth = max(advance do original, lado do quad)`.
3. **`Tc`/`Tw` multiplicados pelo font size** (12× sobrecontagem). Em
   `hard-06` (`2 Tc 4 Tw` em `12 Tf`) dava 600 pt em vez de 54 pt. Fix:
   `SpacingAdvance = LetterSpacing*(n-1) + WordSpacing*spaces`,
   sem multiplicar.
4. **Direção do advance na convenção row-vector.** `(A,C)` (segunda linha)
   em vez de `(A,B)` (primeira coluna). Espelha texto rotacionado. Fix:
   `hScale=hypot(A,B)`, `vScale=hypot(C,D)`, `RotationDegrees=Atan2(B,A)`.
5. **Regra própria de editabilidade na UI.** Regressão pega pelo teste
   `UI_NaoTemRegraPropriaDeEditabilidade`: `BeginInlineEdit` referenciava
   `EditCapability.`. Fix: UI delega, motor decide.

### 11.3 Evidências

- `artifacts/analysis/textedit/textedit-levels.txt` — distribuição por
  arquivo: `Native=43, Reflow=339, FontReconstruction=1, Reconstruction=6`.
- `artifacts/analysis/textedit/mesmo-texto.txt` — "mesmo texto cabe"
  foi de **229 falhas → 0** após o fix de available-width.
- Visual test: `artifacts/drive_s11.py` (ctypes, passo `dd:` para
  duplo-clique). Duplo clique em edit mode abre o TextBox in-place
  sobre o quadrilátero do objeto (geometria alinhada). A digitação +
  Enter não pôde ser automatizada via `SendInput` neste host (limitação
  conhecida do WPF DataTemplate); o caminho *Enter → `CommitInlineEdit` →
  `EditMessage`* é coberto pelos testes unitários.

### 11.4 Pontos que o revisor deve olhar (e a S12 vai precisar)

- **`TextObject.BoundingBox` ainda é AABB** (decisão S07). Em texto
  diagonal diverge do quadrilátero — a S11 usa o quad via
  `DeviceCorners`, nunca o AABB.
- **`TextEditState.SourceStreamId` + `OperatorRange`** precisam bater
  exatamente com o que o PdfPig devolve, para a S12 reescrever **só** o
  operador alvo sem tocar no resto do content stream.
- **Medição SkiaSharp depende da typeface estar instalada** no host.
  `IsFamilyInstalled` está exposto; se cair para a typeface padrão,
  pode superestimar largura e recusar edições legítimas.

### 11.5 DoD cumprido (S11)

- Trocar `TOTAL: R$ 950,00` → `TOTAL: R$ 1.250,00` gera plano Native
  (`Real_TrocarValorMonetario_GeraPlanoNativo`).
- Fonte, tamanho, cor, posição, rotação, baseline preservados no `State`.
- Escape de acentos/parênteses/cedilha correto (DoD 02–04).
- Identity-H → hexstring `<....>` válido (DoD 11 + recusas).
- Undo restaura o texto original (`Undo_RestauraTextoOriginal`).
- 10+ casos de teste do contrato cobertos (simples, acento, parêntese,
  negrito, rotacionado, escalado, sobrescrito, cor, TJ kerning, glifo
  faltando).

**Próximo passo:** **S12 — Incremental Patch Writer** (Tamanho G). Consome
`TextEditPlan` + `TextEditState` e reescreve o `Tj`/`TJ` no PDF por
**incremental update** (append do operador novo + xref novo). Preserva
byte-identidade do que não foi editado (regra de ouro §2). `IPatchWriter.Apply`
já existe como stub `NotImplementedException` apontando para S12.

---

## 12. S12 — Incremental Patch Writer + S12b (UI conectada): ENTREGUE

Implementado `IncrementalPatchWriter : IPatchWriter`. Grava o `TextEditPlan`
por **incremental update** real: copia o PDF original byte a byte, anexa as
novas definições dos content streams editados e um novo `xref` + `trailer` com
`/Prev`, gravando atomicamente (`.tmp` + `File.Replace`/`Move`). Moveu o
`IPatchWriter.Apply` de stub (`NotImplementedException`) para implementação de
verdade.

### 12.1 Decisão de design (reusar número de objeto, não criar novo)

O incremental update permite redefinir um objeto com o **mesmo número** numa
seção posterior; o xref mais recente vence. Ao reusar o número do content
stream, a página (`/Contents C 0 R`), o `/Pages/Kids` e o `/Catalog` continuam
apontando para o mesmo número e ficam **byte-identicos** — não há cascata de
redefinição página → /Pages → /Catalog. É a forma mais segura de satisfazer
"resto das páginas byte-identico" e "nunca renumerar objetos existentes". O
MVP cobre o caso de uma edição por content stream por salvamento (armadilha 7:
várias edições no mesmo content stream são combinadas numa única nova
definição).

### 12.2 O que a S12 entrega

- `Apply(sourcePath, outputPath, plans)`: agrupa planos por content stream
  (número do objeto), decodifica o stream original (sem filtro ou
  `/FlateDecode`), substitui o intervalo `OperatorRange` do operador por
  `<encoded> Tj\n` (Literal: `(...)`, HexString: `<...>`), anexa a nova
  definição reusando o número, e escreve xref/trailer novos.
- Preserva font, cor, tamanho, posição e rotação: só o **operando** do
  operador de exibição é trocado; `Tm`/`Td`, `Tf`, `Tz`, `Ts`, `Tr` e o
  operador de cor ficam intactos (vem do `TextEditState`/plano da S11).
- `/Length` correto no novo stream; xref de 20 bytes por entrada, tolerante a
  19 ou 20 bytes; `/Size`, `/Root` e `/ID` preservados; `/Prev` aponta para o
  `startxref` anterior.
- Recusa com `NotSupportedException` (mensagem clara, sem gravar): `/Encrypt`,
  `/Sig` (assinado), `/Linearized`, `/ObjStm` (objetos comprimidos) e xref
  stream (`/Type /XRef`).
- Escrita atômica: `.tmp` + `File.Replace` (ou `Move` se o destino não
  existir). Nunca deixa PDF pela metade.

### 12.3 Testes (11, todos verdes)

`IncrementalPatchWriterTests.cs` — PDF sintético mínimo com offsets conhecidos +
documento real do corpus:
1. `EdicaoSimples_TrocaTextoEDeixaPrefixoOriginalByteIdentico` — troca
   `(Hello)`→`(Hi)`; prefixo original byte-identico; PdfPig lê `Hi`.
2. `TresSavesEncadeados_Funcionam_EGuardamPrefixoOriginal` — 3 incrementais;
   prefixo original intacto; texto final correto.
3. `DuasEdicoes_MesmoContentStream_CombinadasEmUmStream` — 2 edições no mesmo
   stream viram 1 definição; PdfPig lê ambas.
4. `FeaturesForaDoMVP_SaoRecusadasComErroClaro` (Theory) — `/Encrypt`,
   `/Type /Sig`, `/Linearized`, `/Type /ObjStm`, `/Type /XRef` →
   `NotSupportedException`, nada gravado.
5. `DocumentoReal_EdicaoNativaTopLevel_PdfPigEPdfiumLeem` — varre o corpus,
   edita o primeiro arquivo compatível (xref tradicional, objeto Native
   top-level) ponta a ponta: PdfPig lê o novo texto, **PDFium abre e renderiza
   (PageCount > 0)**, prefixo original byte-identico.
6. `Break_PaginaInexistente_RecusaSemGravar` / `Break_OperatorRangeForaDoStream_RecusaSemGravar`
   — entrada inválida recusada sem corromper.

Regressão geral (S12): **329 testes verdes** (318 herdados + 11 novos), build
`-warnaserror` 0/0.

### 12.4 Limitações conhecidas (MVP — revisor deve cobrar)

- **`/ObjStm` e xref stream:** o gravador incremental nao mexe dentro deles
  (guard da S12, mantido) e o corpus do Word cai aqui — por isso o teste real
  varre e pega um arquivo tradicional. **Desde a S26b o app resolve isso para o
  usuario:** ao abrir, ele mede o arquivo e oferece preparar uma copia editavel
  com o qpdf embarcado (`--object-streams=disable`, que tambem remove xref stream
  e a linearizacao). O original nunca e alterado.
- **Assinatura:** recusada com erro claro; o fluxo de "avisar e confirmar"
  (UI) é da S15. A S12 não tenta preservar assinatura falsamente.
- **Criptografia:** recusada; regravar mantendo o handler é trabalho futuro.
- **Content stream único por página / sem Form XObject aninhado:** o MVP
  resolve `p{page}/c{content}` no content stream da página; operador dentro de
  XObject aninhado (`p0/c0/Fm1`) está fora do escopo e deve ser tratado na S14.
- **Save/Save As na UI:** CONECTADO na S12b (ver §12.6). O `MainViewModel`
  grava via `IncrementalPatchWriter` e **reabre** o arquivo salvo para que o
  `OperatorRange` seja reanalisado (evita corromper em saves encadeados).

### 12.5 DoD cumprido (S12)

- [x] Após editar e salvar, o PDF abre em PdfPig **e** PDFium sem erro.
- [x] Texto editado com fonte/cor/posição corretas (só o operando trocado).
- [x] Resto das páginas byte-identico (prefixo original preservado — testado).
- [x] 3 saves encadeados funcionam.
- [x] Arquivo com senha → erro claro, sem corromper (`/Encrypt`).
- [x] Arquivo assinado → erro claro (`/Sig`).
- [x] PdfPig e PDFium leem o salvo.

**Próximo passo:** seguir para **S13 — Reflow** (largura ≠ `FontSize × n`).

---

### 12.6 S12b — Save/Save As na UI conectado ao IncrementalPatchWriter (commit `4997d4b`)

Micro-passo que fechou o ciclo S11→S12: o app agora grava de verdade.

- **`EditPlanBuilder`** (`src/PDFStudio.Core/Editing/EditPlanBuilder.cs`, novo,
  **sem WPF**): ponto único que varre as `PageModel`s e produz os
  `TextEditPlan` aplicáveis dos objetos modificados (`CurrentText !=
  OriginalText` **e** `CanApply`). Também expõe `HasUnsavedEdits`. Usado pela UI
  e pelos testes — a regra "só grava o que o motor consegue aplicar" vive em um
  só lugar.
- **`PdfViewerViewModel.GetDirtyEditPlans()` / `HasUnsavedEdits`**: delegam ao
  `EditPlanBuilder` (varrem **todas** as páginas do modelo de análise, não só as
  visíveis).
- **`MainViewModel`**: `SaveCommand` (`IAsyncRelayCommand`) + `SaveAsCommand`,
  habilitados só quando há edição não gravada; `Ctrl+S` ligado. `SaveAsync`
  grava no próprio arquivo (overwrite incremental); `SaveAsAsync` abre o
  `SaveFileDialog` e grava em novo arquivo. Ambos chamam
  `WriteAndReloadAsync`, que aplica os planos e **reabre** o arquivo salvo (o
  `OpenFileAsync` reanalisa → `OperatorRange` fresco; o bitmap passa a mostrar o
  texto editado e a pilha de undo é reiniciada). Guarda o caso de **zero planos
  aplicáveis** (objeto não-Native editado): mostra "Nenhuma edição aplicável
  para salvar" e não chama o writer (evita o `ArgumentException` do
  `IncrementalPatchWriter`).
- **`IFileDialogService.SavePdfAs` + `FileDialogService`** (`SaveFileDialog`).
- **`MainWindow.xaml`**: itens "Salvar"/"Salvar como..." ligados aos comandos;
  `Ctrl+S` adicionado aos `InputBindings`.
- **`EditPlanBuilderTests.cs`** (4 testes, todos verdes): coleta de plano de
  objeto modificado; **ignora objeto não-aplicável** (guarda); **real-doc**
  (varre o corpus, edita o primeiro compatível, PdfPig + PDFium leem, prefixo
  byte-identico); **save encadeado com reanálise** (prova que reanalisar antes
  do 2º Save evita corromper — o ponto central do `WriteAndReloadAsync`).
- **Gauntlet S12b:** build `-warnaserror` 0/0; **333 testes verdes** (329 + 4),
  **0 regressão**; teste de quebra (objeto não-Native → 0 planos) capturou a
  guarda necessária e foi corrigido; teste visual de WPF não executável neste
  ambiente headless (documentado como limitação — a lógica de gravação é
  exercitada headless via `EditPlanBuilderTests`).

---

## 13. S13 — Reflow nível 2 + pixel diff: ENTREGUE

**Commits** `d7cf3ea` (LayoutEngine + emissão multilinha), `80eae79` (pixel
diff) e `d22314d` (selo na UI). Build `-warnaserror` **0/0**;
**347 testes verdes** (333 herdados + 14 novos), **0 regressão**.

### 13.1 O que a S13 entrega

- **`LayoutEngine`** (Core, sem WPF, **puro**): quebra em linhas, entrelinha,
  redução de fonte com **piso de 80%**, detecção de colisão e recusa. Recebe um
  `IGlyphMeasurer` — a quebra fica determinística e testável sem depender de
  fonte instalada no host.
- **Classe de escrita:** latim quebra no espaço; **CJK quebra por caractere**;
  **RTL é recusado** com mensagem (embaralhar é pior que recusar).
- **`TextEngine.Edit`** passa a **tentar** reflow em vez de recusar sempre que o
  texto não cabe. Novo overload `Edit(obj, newText, obstacles)` recebe as caixas
  dos vizinhos; a assinatura antiga continua compilando (default interface
  method).
- **`IncrementalPatchWriter`** emite várias linhas e **restaura a matriz** no
  fim — sem a volta, o operador seguinte herdaria a posição da última linha e o
  resto da página deslocaria.
- **Selo na UI** após salvar: "Verificado: resto da página inalterado".

### 13.2 O achado da sessão (bug real, pego por teste)

`IGlyphMeasurer.MeasureEm` devolve **fração** do em (1.0 = 1 em), porque o Skia
mede com corpo 1000 e divide por 1000 — e a documentação da interface dizia
"1000 por em", **errado**. O medidor de teste devolvia `500` por caractere, cada
linha pareceu 1000× mais larga e o reflow recusou tudo: **9 de 12 testes
falharam na primeira rodada**. Corrigido no teste **e no XML doc**.

### 13.3 Pixel diff (medido)

| Exigência | Medido |
|---|---|
| Determinismo do render (2× o mesmo PDF) | **diff = 0,0** |
| Região editada muda | sim (guarda anti-vacuidade) |
| Resto da página | **< 0,5%** dos pixels |
| DPI/origem fixos | 144 DPI, origem (0,0) |

### 13.4 Limitações conhecidas (revisor deve cobrar)

1. **Redução de fonte é calculada mas NÃO gravada.** Exige reemitir `Tf` com o
   tamanho **original** para restaurá-lo depois, e o modelo não carrega esse
   valor (`TextObject.FontSize` é o efetivo, já com a matriz aplicada). O motor
   **recusa** em vez de gravar texto fora de escala. Caminho: capturar o `Tf`
   cru no analyzer (S14).
2. **Colisão por caixa**, não por path de glifo (armadilha 6). Tolerância 1 pt².
3. **Selo da UI** é consequência do método de gravação (prefixo byte-idêntico),
   não um pixel diff por salvamento — o diff roda na suíte.
4. Testes de pixel diff ficaram em `tests/unit`: **não existe projeto de
   integração** (`tests/integration/` está vazia, sem `.csproj`).

**Próximo passo:** **S14 — Reconstrução de fonte**, inclusive capturar o `Tf`
cru para habilitar a gravação da redução de fonte.

---

## 14. S14 parte 1 — Reconstrução de fonte: decisão de fonte (commit `aa33165`)

*(Parte 3, que fecha a sessão, em §15.)*

**Sessão incompleta e honesta** (contrato §6.5). A **tarefa 3 (embutir a fonte)
não foi implementada**; está registrada em `SESSOES/BLOQUEIOS.md`. Não foi
improvisada meia-solução.

### 14.1 O que foi entregue

- **`IFontResolver` / `FontResolver`**: escolha da fonte substituta por
  **métricas medidas** (avanço do 'n' e do 'o', altura-x, altura de maiúscula) —
  nunca pelo nome, que mente (armadilha 4).
- **Cobertura por glifo com NFC**: `.notdef` rejeita a candidata (armadilhas 5
  e 10). Nunca se digita com glifo faltando.
- **`FontEmbeddingPolicy`**: gate de `fsType` lido da tabela `OS/2`.
  `fsType` 2 (restrito), 4 (preview & print) e bitmap-only → **recusa**, não
  aviso (armadilha 3). Sem arquivo → recusa.
- **`FontSubstitution`** no `EditPlan`, com métricas e motivo, para a escolha
  ser **reprodutível** (armadilha 12).
- **16 testes verdes**; suíte em **363**, 0 regressão; build 0/0.

### 14.2 O que NÃO foi feito e por quê

**Embutir a fonte (tarefa 3).** O `IncrementalPatchWriter` só reusa o número do
content stream e **nunca cria objetos novos**. Embutir exige `/FontFile2`,
`/FontDescriptor`, `/Font` **e** redefinir `/Resources` — da página ou do
XObject (armadilha 7). Isso reintroduz a cascata que a S12 evitou de propósito
para garantir o prefixo byte-idêntico. Consequência: o plano segue
`CanApply = false` e o DoD "digitar 'ç' e o caractere aparecer" **não** está
cumprido.

### 14.3 Um achado de API

`SKTypeface.GetGlyph` está **obsoleto** no SkiaSharp 4 ("use SKFont"). A API
viva é `SKFont.ContainsGlyph(int)`. Confirmado lendo o XML do pacote antes de
chutar — vale registrar porque a mensagem de obsolete não diz o substituto.

**Próximo passo:** estender o writer para criar objetos novos + redefinir
`/Resources`, mantendo o pixel diff da S13 verde; decidir política de subset
(a especificação proíbe `fontTools` em runtime).

---

## 15. S14 parte 3 — embutir a fonte nova: **ENTREGUE**

Fecha o bloqueio de `SESSOES/BLOQUEIOS.md`. Build `-warnaserror` **0/0**;
**381 testes verdes** (363 herdados + 18 novos), **0 regressão**.

### 15.1 O que a parte 3 põe de pé

- **`TrueTypeFontProgram`** (novo): leitor mínimo de sfnt — `head`, `hhea`,
  `hmtx`, `OS/2`, `post` e `cmap` (formatos 4 e 12, com o Windows preferido).
  Devolve `null` para `OTTO`/`ttcf`, porque CFF e coleção **não** viram
  `/FontFile2`.
- **`SimpleFontEmbedder`** (novo): monta os **três** objetos — `/FontFile2`
  (deflate + `/Length1` = tamanho descomprimido), `/FontDescriptor` (Flags,
  BBox, Ascent/Descent, CapHeight, StemV) e `/Font` (`/Subtype /TrueType`,
  `/Encoding /WinAnsiEncoding`, `/Widths` de 32..255). Sem prefixo de subset no
  `/BaseFont`: o prefixo é reservado a subsets, e uma fonte completa com
  prefixo faria os leitores acreditarem que faltam glifos.
- **`PdfDictionaryText`** (novo): edição de dicionário PDF em nível de texto —
  acha a chave de topo com rastreio de profundidade, pula string e comentário,
  lê o dicionário balanceado, insere entrada e escolhe nome livre
  (`PSF0..PSF999`).
- **`WinAnsiEncoding`** (novo): tabela bidirecional Windows-1252 compartilhada
  (a faixa 0x80–0x9F **não** é Latin-1).
- **`IncrementalPatchWriter` estendido**: aloca números acima do maior
  existente, anexa os objetos novos, redefine `/Resources` (o da página, o do
  `/Font` indireto, ou o **do Form XObject**) e **corrige `/Size` no trailer** —
  sem isso os objetos novos ficariam fora do xref.
- **`TextObject.RawFontSize`**: o `Tf` **cru**, capturado no analyzer. O
  `FontSize` do modelo é o efetivo (matriz aplicada): reemitir `Tf` com ele
  aplicaria `Tm` e CTM uma segunda vez. Sem `Tf` cru, o plano **recusa**.

### 15.2 As decisões de projeto, com o motivo

| Decisão | Motivo |
|---|---|
| **Fonte inteira**, sem subsetter | Não existe "acrescentar um glifo" a um subset; `fontTools` em runtime está proibido pela sessão; `fsType` bit 8 pode **exigir** a fonte inteira. Custo medido: 570.448 bytes (§`PENDENCIAS.md`) |
| **Detecção de glifo ausente por faixa declarada** | O caso do corpus é `hard-09`: `/F2 = /ABCDEE+ArialMT` com `/FirstChar 32 /LastChar 126`. `ç` (0xE7) está fora |
| **O portão é `IsSubset`, não `/Widths`** | O `hard-09` **não tem `/Widths`** — amarrar a detecção a ele desligaria a checagem no próprio arquivo que ela existe para pegar. E numa fonte completa o código fora da faixa ainda **tem** glifo: o que falta é a largura, o que é outro defeito |
| **Métrica divergente é recusa** | Trocar por fonte de largura diferente desloca o resto da linha. Recalcular as posições seguintes é layout (S13) |
| **A checagem de métrica vem antes da de arquivo** | Quando a candidata é metricamente incompatível o resolvedor devolve caminho nulo. Checar o arquivo primeiro relataria "arquivo não localizado" — falso, e manda o usuário procurar um problema que não existe |
| **A licença é revalidada na gravação** | Entre planejar e salvar a fonte pode ter mudado. O writer relê o `fsType` e **recusa sem gravar** |
| **Depois do trecho, o `Tf` original volta** | O resto da linha continua com `/F2`. Sem isso, o operador seguinte herdaria a fonte nova |

### 15.3 O achado da sessão (medido, não presumido)

Em `hard-09 p0/t2`, o retângulo do modelo termina em **407,86 pt** e a tinta
renderizada vai até **428 pt**: **20 pt** de diferença. A causa é a fonte sem
`/Widths` e sem arquivo — o analyzer estima a largura pelo dicionário, o PDFium
usa as métricas da fonte que substituiu. A prova de tinta da S14 **reprovou por
causa disso** (o controle acusou 3,3% de tinta onde devia haver zero), e a
correção foi ancorar a sonda na **tinta renderizada**, não no modelo. Detalhe e
encaminhamento em `PENDENCIAS.md`.

### 15.4 Um defeito real encontrado ao escrever o teste que faltava

Um Form XObject pode **não** declarar `/Resources`: ele não tem `/Parent` e por
especificação herda os `/Resources` **da página** onde é desenhado. A primeira
versão procurava `/Parent` no XObject, não achava, criava um `/Resources` do
zero — e o `/FX` que o próprio XObject usava **deixava de existir**. O arquivo
salvo abriria sem erro e desenharia errado: corrupção silenciosa.

Corrigido com `FindResources` (que sobe a cadeia `/Parent` **e** sabe resolver o
caso do XObject pela página), mais o teste
`FormXObject_SemResourcesProprio_CopiaOsDaPagina`. Detalhe que importa: quando o
`/Resources` vem **herdado**, o writer **copia** o dicionário para o dono em vez
de redefinir o objeto do pai — redefinir o pai alcançaria toda página que o
compartilha.

### 15.5 Evidência (gauntlet)

| Item | Resultado |
|---|---|
| Build | `-c Release -warnaserror` → **0 avisos, 0 erros** |
| Suíte | **381 verdes**, 0 regressão |
| Documento real | `hard-09` ponta a ponta: 1.233 → 571.681 bytes, **prefixo byte-idêntico** |
| `qpdf --check` | *No syntax or stream encoding errors found* |
| `check-pdf-invariants.py` | `ok` (xref, `/Length`, `%%EOF`, referências) |
| PdfPig | lê `ç` no arquivo salvo; nenhum `U+FFFD` |
| **Visual** | `artifacts/analysis/s14/antes.png` / `depois.png` — a linha ganha `çç` com cedilha correta, as outras três ficam idênticas |
| Pixel diff (S13 segue verde) | `PdfSalvo_RestoDaPaginaNaoMuda` ≤ 0,5% fora da região editada |
| Quebra (5 mutações) | todas capturadas, cada uma pelo teste pretendido |

As 5 mutações, para registro — é o que separa "teste que passa" de "teste que
mede":

| Mutação | Teste que pegou |
|---|---|
| Voltar o portão para `/Widths` | `SubsetEstreito_DetectaGlifoAusenteEPlanejaEmbutir` |
| Ignorar o XObject e usar a página como dono | `FormXObject_FonteVaiParaOResourcesDoXObject` |
| Tirar o `/Widths` da fonte nova | `WidthsDaFonteNova_CobremACedilha` |
| Emitir `Tf 0` no trecho | `PdfSalvo_PdfiumDesenhaOGlyfoNovo` (**só ele**) |
| Desligar a herança de `/Resources` do XObject | `FormXObject_SemResourcesProprio_CopiaOsDaPagina` (**só ele**) |

### 15.6 Limitações conhecidas (revisor deve cobrar)

Todas em `SESSOES/PENDENCIAS.md`, com risco escrito: custo da fonte inteira;
detecção de glifo ausente limitada a subset com faixa declarada; caixa do modelo
≠ tinta quando falta `/Widths`; fonte nova é WinAnsi 32..255; fonte já embutida
no PDF não é reaproveitada.

---

## 16. S11b — estilo de texto e inserção de texto novo: **ENTREGUE**

**460 testes verdes** (381 herdados + 79 novos), **0 regressão**. Build
`-c Release -warnaserror` → **0 avisos, 0 erros**.

### 16.1 O que a sessão entrega

Duas capacidades, com a mesma regra de ouro das anteriores (nunca reescrever o
PDF, só anexar):

1. **Trocar fonte, corpo e cor** de um bloco existente. O estilo vive no
   **modelo** (`TextObject.CurrentFontFamily` / `CurrentFontSize` /
   `CurrentFillColor` / `CurrentFontFilePath`) e o plano é **recomputado no
   Save** pelo `EditPlanBuilder` — a mesma divisão do `CurrentText`, e pela
   mesma razão: o `OperatorRange` muda a cada gravação.
2. **Inserir um bloco de texto novo** onde não havia nada. O bloco entra em
   `PageModel.InsertedTextObjects` (lista separada do texto analisado, porque
   ele **ainda não existe no arquivo**) e a gravação cria um **content stream
   novo**, anexado ao `/Contents` da página — nenhum operador do arquivo é
   tocado.

### 16.2 Decisões que custaram medida

| Decisão | Por quê |
|---|---|
| **A volta do estilo é obrigatória** (`RestoreFontResourceName` / `RestoreFillColorOperator`) | `rg` e `Tf` vivem no estado gráfico e **persistem** depois do `ET`. Sem reemitir os originais, trocar a cor de um bloco pintaria todo o texto seguinte do mesmo content stream. Medido: a mutação "não restaurar" foi pega pelo pixel diff. |
| **`StyleAvailableWidth` = `max(avanço do texto original, aresta)`** | É o que faz "aumentei o corpo" **não** forçar reflow. A caixa cresce junto com o texto, que é o que reestilizar significa. Sem o termo do avanço, aumentar o corpo quebra a linha sozinho. |
| **Reduzir a fonte é RECUSA, não aviso** | O reflow da S13 reduz até 80% para fazer caber. Numa troca de corpo **explícita** isso contradiz o pedido: o usuário escreveu 18 pt e receberia 14 pt sem saber. O plano recusa e diz qual corpo caberia. |
| **`DictionaryPatches` virou `Dictionary<int,string>`** | A página que recebe um `/Resources` novo **é a mesma** cujo `/Contents` muda. Com uma lista, dois patches no mesmo objeto produziam duas definições e o xref apontava só para a última — **uma das duas se perdia em silêncio**. |
| **Estado gráfico não neutro é RECUSA** | Os streams de `/Contents` são concatenados e **compartilham** o estado. Uma página que termina com `q` aberto ou `cm` fora de `q`/`Q` faria o texto novo nascer deslocado. O writer varre os tokens (pulando literais, comentários, hexstrings e imagem inline — `IndexOf` daria falso positivo em `(qcmQ)`) e recusa. |
| **Justificação honesta** | `Tw` distribui a sobra nos espaços; linha sem espaço ou com sobra acima de 0,5 em **recua para a esquerda** e marca `JustificationFellBack`, que vira aviso na interface. A última linha do parágrafo nunca se justifica — isso é tipografia, não defeito, e não gera aviso. |
| **Quebras de linha não entram na checagem de WinAnsi** | O `InsertionLayout` consome `\n` ao dividir parágrafos e cada linha é validada depois. Incluir `\n` na checagem recusaria **todo** bloco de duas linhas — o caso que a tarefa 3 existe para atender. |
| **`FontCatalog` só oferece `.ttf`** | `.ttc` (coleção) e `.otf` com CFF não viram `/FontFile2`. Em vez de gravar um dicionário que o leitor pode recusar, a família não é oferecida. |

### 16.3 A armadilha de medição desta sessão

**`Bgra8888`, não `RGBA`.** O render do PDFium usa `SKColorType.Bgra8888`, e o
buffer cru do Skia segue a ordem do tipo. A primeira versão do helper de tinta
lia o byte 0 como **vermelho** — trocando vermelho e azul em silêncio. Um texto
vermelho mediria azul e a prova "a cor mudou" passaria (ou falharia) pelo motivo
errado. O `Differs` do mesmo arquivo nunca sofreu disso porque compara os três
canais entre si. Corrigido, e a ordem está documentada no helper.

**Média não serve numa página com fundo colorido.** `sample-01` tem fundo azul
claro (`0.75 0.85 0.95 rg`) cobrindo quase toda a página: 15% de tinta vermelha
sobre fundo azul ainda dá um tom azulado. A prova passou a **contar** pixels
inequivocamente vermelhos (`RedDominantCount`), em vez de tirar média da caixa.

### 16.4 Evidência (gauntlet)

| Item | Resultado |
|---|---|
| Build | `-c Release -warnaserror` → **0 avisos, 0 erros** |
| Suíte | **460 verdes**, 0 regressão |
| Documento real (estilo) | `hard-09` com a linha do subset em vermelho: 1.233 → 1.814 bytes, **prefixo byte-idêntico**, as outras **três** linhas sem nenhum pixel vermelho |
| Documento real (inserção) | `hard-12` (página **sem texto nenhum**): 3.463 → 574.265 bytes, **prefixo byte-idêntico**, content stream original **byte a byte o mesmo** |
| `qpdf --check` | *No syntax or stream encoding errors found* nos dois |
| `check-pdf-invariants.py` | `ok` nos dois |
| **Visual** | `artifacts/analysis/s11b/estilo-{antes,depois}.png` e `insercao-{antes,depois}.png` — confirmado lendo as imagens |
| Pixel diff | fora da região editada **≤ 0,1%** nos dois casos |
| Quebra (7 mutações) | todas capturadas, cada uma pelo teste pretendido |

As 7 mutações, para registro:

| Mutação | Teste que pegou |
|---|---|
| Não reemitir a volta do `Tf`/cor no trecho | `CorTrocada_NaoAlteraNadaForaDaRegiaoEditada` |
| `StyleAvailableWidth` ignora o avanço do texto | `AumentarOCorpo_NaoForcaReflow` (+2) |
| `PlanInsertion` sem a checagem de WinAnsi | `Insercao_CaractereForaDoWinAnsi_Recusa` (**só ele**) |
| Justificar também a última linha do parágrafo | `Justificado_DistribuiSobraNosEspacosEIgnoraAUltimaLinha` + `Insercao_Justificado_ComEspacoDistribuiTw` |
| `/Contents` substituído em vez de anexado | `Writer_Insercao_NaoTocaNoConteudoOriginalDoArquivo` (+8) |
| Aceitar estado gráfico não neutro | `Writer_Insercao_EstadoGraficoNaoNeutro_Recusa` (**só ele**) |
| Linha de base do bloco novo no fundo da caixa | `InsertionRequestOf_SaiDoTopoDaCaixa` (**só ele**) |

### 16.5 Limitações conhecidas (revisor deve cobrar)

Todas em `SESSOES/PENDENCIAS.md`, com risco escrito: **a interface ainda não
chama os comandos** (painel editável e modo de inserção); bloco novo só com
fonte do host que vire `/FontFile2`; recusa quando a única solução é reduzir o
corpo; catálogo de fontes lido uma vez por processo.

**Achado desta sessão, registrado e não corrigido:** `tools/make-hard-samples.ps1`
formata os operandos de `rg` com a cultura da máquina, então num Windows pt-BR
`hard-12` grava `0,37 0,61 0,23 rg` — que **não é número em PDF**. Os 40
retângulos renderizam **pretos** em vez das cores que o script declara. Não é
regressão da S11b (nenhuma sessão mediu cor por eles), mas um teste futuro de
"cor do vetor" mediria preto e concluiria errado. Correção de uma linha
(`InvariantCulture`, como `make-sample-pdfs.ps1` já faz); regerar o corpus exige
revisar os goldens.

---

A ressalva **R-S08-1** (e antes a **R-S07-2**) dizia que nenhuma sessão tinha
sido testada contra documento real: o corpus era 100% gerado por script. Isso
fechou agora. A máquina tem Word 2016, Excel 2016 e Edge/Chromium, então o corpus
ganhou três PDFs de produtor real, em `tests/corpus/pdf/`:

| Arquivo | Produtor | Páginas | Textos | Fontes |
|---|---|---|---|---|
| `real-01-chromium.pdf` | Skia/PDF (Chromium m153) | 1 | 219 | 5 × Type0, todas `EmbeddedSubset` |
| `real-02-word.pdf` | Microsoft Word 2016 | 1 | 40 | 2 × Type0 + 2 × TrueType, todas `EmbeddedSubset` |
| `real-03-excel.pdf` | Microsoft Excel 2016 | 1 | 52 | 1 × TrueType, `EmbeddedSubset` |
| `real-04-word-2paginas.pdf` | Microsoft Word 2016 | **2** | 51 (todos `TJ`) | 6 × TrueType (`Aptos` e `Aptos,Bold`), todas `EmbeddedSubset` |

Os quatro passam em `qpdf --check` e em `tools/check-pdf-invariants.py`.

> **O `real-04` nasceu na S21**, e por um motivo específico: o corpus real tinha
> Word de **uma** página, e a linha do DoD da S21 ("PDF de 2 páginas do Word →
> DOCX com parágrafos e negrito preservados") **só podia ser presumida** sem uma
> amostra de duas páginas. Ele foi gerado pelo Word 16.0 por COM
> (`artifacts/analysis/s21/make-word-sample.ps1`) e **está versionado** — a sessão
> não podia depender de uma máquina com Word para se reproduzir. Medido: 337
> palavras, 51 objetos de texto em 34 linhas visuais, um título, um parágrafo
> inteiro em negrito e uma quebra de página. A margem direita é **irregular** (é
> o que faz dele o caso que pega o defeito do agrupamento de parágrafos) e a
> segunda página tem só as 3 últimas linhas — o que **basta**: o que se mede ali é
> que a quebra de página chega ao DOCX, e ela chega (1 seção, 1 quebra, 2 páginas
> no Word).

**O que isso destrava:** nenhum PDF sintético do projeto tem `/FontFile` — o
gerador de `hard-09` cria as fontes sem descritor de arquivo de propósito. Ou
seja, `FontInfo.IsEmbedded` e `FontEmbeddingState` **nunca tinham tido um
caminho positivo medido**. Agora têm, e é pré-requisito da S12/S14.

### 11.1 Dois defeitos reais que só um documento real expõe

Colocar os três arquivos no corpus **quebrou a suíte** (1 falha em 223). Era
exatamente para isso que serviam.

**Defeito 1 — a conferência de estado de texto comparava dois espaços.**
`CheckStateAlignment` comparava o operando cru do `Tf` com `Letter.PointSize`.
O Chromium monta a página em 96 dpi e depois a escala para pontos com dois `cm`
aninhados (`0,24` dentro de `3,125` = **0,75**), então um `Tf 26,66` renderiza
`19,99` pt. Medido: `FontSize=26,66`, escala vertical da matriz
texto→página `= 19,995`, `PointSize = 19,99`. O número comparável é a escala
vertical de `TransformMatrix` (que já carrega `Tf` × `Tm` × `CTM`), não o `Tf`.
O corpus sintético nunca teve um `cm` com escala, e por isso o defeito
sobreviveu da S07 à S09.

**Defeito 2 — `/DescendantFonts` indireto fazia o Word virar "fonte ausente".**
O Chromium escreve `/DescendantFonts [ 29 0 R ]` (array direto); o **Word**
escreve `/DescendantFonts 37 0 R` (**referência para um array**).
`PdfTokenNavigator.GetArray` não resolvia a referência, o array saía vazio, e
toda fonte Type0 do Word era classificada como `Missing` — a S14 deixaria de
reescrever texto no produtor de PDF mais comum do planeta. Corrigido resolvendo
a referência; as quatro fontes do Word passaram a `EmbeddedSubset` / `FontFile2`.

**Defeito 3 — a ferramenta de invariantes não lia object streams.**
`tools/check-pdf-invariants.py` só entendia xref tabular e `N 0 obj` solto,
então acusava "referência ao obj 22, que não está definido" no PDF do Word (o
objeto está dentro de um `/ObjStm`). Falso positivo em todo produtor moderno.
Corrigido com leitura de `/ObjStm`; os 21 PDFs sintéticos continuam `ok`.

Regressão: `tests/unit/.../Analysis/RealCorpusTests.cs`, 11 testes, cada um com
**guarda de vacuidade** (se o corpus deixar de conter o caso que o motiva, o
teste falha em vez de passar sem medir).

---

## 17. S14b — editor de imagens: **ENTREGUE** (fecha a Fase 3)

**573 testes verdes** (460 herdados + 113 novos), **0 regressão**, medido com
build **do zero** (`--no-incremental`). Build `-c Release -warnaserror` →
**0 avisos, 0 erros**.

Imagem passa a ser **objeto editável**: trocar, inserir, extrair, remover,
mover e redimensionar — cada um pelo mesmo caminho das sessões anteriores
(journal + incremental update, prefixo byte-idêntico).

### 17.1 O que a sessão entrega

| Operação | Como grava | Recusa por quê |
|---|---|---|
| **Remover** | substitui o range do operador por **nada** (o `q…Q` inteiro sai) | imagem dentro de Form XObject (apagar ali apaga em todas as páginas) |
| **Substituir** | **redefine o XObject** — posição e tamanho vêm de graça | inline (não há XObject), Form XObject, XObject compartilhado, proporção incompatível |
| **Inserir** | **content stream novo** anexado a `/Contents` + `/XObject` novo em `/Resources` | caixa sem área, arquivo inválido, estado gráfico não neutro |
| **Mover / redimensionar** | reescreve os **seis operandos do `cm`** | caixa sem área, CTM degenerada, ajuste que não muda nada |
| **Extrair** | `ImageExtractor` (Analysis) grava PNG/JPEG na **resolução nativa** | `/JPXDecode`, imagem inline, stream declarado que não é o que diz ser |

### 17.2 As duas armadilhas que custaram medida

**1. O `cm` concatena NA CTM, e a conta tem TRÊS fatores.** A primeira versão do
`PlanTransform` gravava `destino × inverso(CTM)`. Parece certo e funciona em
**toda** página cuja CTM externa seja a identidade — e só nela. Como
`cm` **é** concatenado no estado, `state.Ctm` já **contém** o `DrawMatrix` da
própria imagem; faltava dividi-lo de volta. Numa página com `q 2 0 0 2 0 0 cm`
a imagem de 100×50 pt saía com **1×1 pt** no canto. A fórmula correta:

```
novo_cm = destino × inverso(Ctm) × DrawMatrix
```

O sintoma não tinha erro de sintaxe, nem exceção: só a imagem minúscula no
lugar errado. O teste que pega isso (`A_matriz_gravada_esta_no_espaco_da_CTM`)
monta a página com CTM **escalada** e confere o número exato — com CTM 2×, mover
20 pt na página vira `e = 40` no `cm`, não 60. Documentado nos três lugares que
afirmavam o contrário (`ImageObject.DrawMatrix`, `ContentStreamWalker.ImageOperatorSite.Ctm`,
`ModelMatrix`), porque a afirmação errada **era** a causa.

**2. O range de um operador engole o delimitador seguinte.** Medido:
o `cm` de `q 100 0 0 50 20 30 cm /Im1 Do Q` tem range `[2,22)` — o espaço
**final entra no range**. Substituir por um texto que não termina em espaço
cola os tokens: `cm/Im1` (inofensivo, `/` é delimitador) mas `cm5` (quebrado).
Corrigido no ponto único (`ApplyReplacements`), com `RestoreSwallowedDelimiter`:
o delimitador engolido é devolvido. Efeito colateral bem-vindo — a gravação
passou a ser **byte-reversível**: mover e depois mover de volta devolve o
content stream idêntico.

### 17.3 Decisões que custaram medida

| Decisão | Por quê |
|---|---|
| **`PreserveAspectRatio` é pedido, não opt-out** (padrão `false`) | A operação **estica**: a caixa manda. Um teste alheio (`Apagar_uma_de_duas_referencias…`) quebrou quando o padrão era `true` — e o teste estava certo. O padrão descreve o que a operação faz; preservar proporção é a exceção que o usuário pede. |
| **`/Decode`, `/SMask`, `/Interpolate` e `/Mask` são removidos junto com os pixels** | São as chaves que descrevem **os pixels antigos**. Sobreviver à troca é corrupção silenciosa: `/SMask` órfão faz o leitor recortar pelo alfa da imagem que não existe mais, `/Decode` antigo reinterpreta os canais novos noutra escala. |
| **`/Length` do XObject novo é obrigatório** | Stream sem `/Length` é **invisível**: o leitor vê 0 imagens e não dá erro de sintaxe. Um PDF "válido" com a imagem sumida. |
| **JPEG entra **cru** como `/DCTDecode`** | É o único caminho **sem perda**. Decodificar e recomprimir perderia a qualidade que o formato preserva. A contagem de componentes vem do **marcador SOF**, nunca do nome do arquivo — um JPEG chamado `.png` continua sendo JPEG. |
| **CMYK, EXIF orientado e precisão ≠ 8 são RECUSA** | CMYK exige `/Decode` invertendo canais e o marcador APP14 "Adobe" inverte a inversão; EXIF o PDF não tem, então a imagem sairia girada; 12 bits não tem representação. Chutar produz arquivo que abre e está errado. |
| **Alfa sem `/SMask` tratável é RECUSA** | Ignorar o canal alfa deixaria as áreas transparentes **pretas** (o PDF compõe sobre branco, não sobre transparente). A mensagem diz o que fazer (achatar o arquivo). |
| **`AllowShared = false` por padrão** | Redefinir o XObject atinge **todas** as páginas que o desenham — é a semântica do formato. Recusar com "trocar aqui troca em todas. Confirme para prosseguir" é honesto; trocar em silêncio não é. |
| **Mover/redimensionar não reamostra** | É o comportamento de todo editor de PDF: a alca muda a caixa, os pixels não. O dpi efetivo é que muda — quem avisa é `Warning` (`MinRecommendedDpi = 150`). |
| **Aspecto comparado de forma relativa** (`> 1%`) | 1,33 contra 1,34 é a mesma proporção para qualquer efeito visual; 1,33 contra 1,00 é uma foto 4:3 espremida num quadrado. Comparação absoluta recusaria a primeira. |
| **Coalescing só com o **mesmo tipo** e a **mesma imagem**** | Um arrasto são dezenas de ajustes e precisa virar **um** Ctrl+Z (janela de 200 ms, igual à `EditTextCommand`). Mas mover e redimensionar são duas intenções, e mover A e depois B são duas edições — juntar qualquer uma das duas faria um Ctrl+Z desfazer o que o usuário não pediu. |
| **O memento é a **caixa**, não o objeto** | Restaurar o objeto inteiro desfaria junto uma troca de imagem feita no meio do caminho. |

### 17.4 A armadilha de medição desta sessão

**A borda renderizada sangra 1 px para fora da caixa.** A primeira versão da
prova de tinta media "fora da caixa" e reprovou com `0,00029` — 561 pixels
diferentes num anel de **1 px** em volta da caixa (`bbox x 400..720 y 643..883`
contra `rect 400,644..720,884`). É antialiasing na borda, não deslocamento.
Corrigido com uma folga fixa de **2 px** (`BleedPixels`) — pequena e constante;
um writer que reescrevesse a página erraria por uma ordem de grandeza, não por
um pixel.

**Um degradê grande derrota o diff por união.** Medido: mover a imagem 40 pt no
`hard-15` (degradê 4×4 esticado em 400×760) dá só **47,5%** de diferença, porque
a região que as duas posições **compartilham** continua parecida consigo mesma.
Medir as **faixas que cada posição ocupa sozinha** dá **100,0%** nas duas. A
medida que engana foi registrada no teste junto com a que serve.

### 17.5 O defeito no **próprio aparato de verificação**

Na regressão final, **um** teste ficou vermelho com o fonte **correto** no disco:
`Coalescing_nao_junta_imagens_diferentes` (`Expected: 2 / Actual: 1`). A sonda
mostrou `b.TryCoalesce(a) = True` — impossível com o `ReferenceEquals` que
estava no arquivo.

Causa: o harness de mutação guardava o arquivo com `cp` e restaurava com
`mv`. O `mv` **preserva o mtime do backup**, que é anterior à compilação mutada;
o MSBuild vê o fonte mais velho que a DLL, considera o projeto atualizado e
**não recompila**. O `md5sum` do fonte voltava a bater, o relatório dizia
"restauração idêntica" — e a suíte seguia medindo o mutante. O único mutante
vivo era o **M14**, o último da lista: por isso passou por 572 testes verdes.

Correção: `touch` após cada restauração **e** uma verificação final no
`run.sh` — `build --no-incremental` + **suíte completa**. O md5 prova o fonte;
só a reconstrução do zero prova o binário. Registrado em `PENDENCIAS.md` porque
vale para qualquer harness que restaure arquivo em vez de usar controle de
versão.

### 17.6 Evidência (gauntlet)

| Item | Resultado |
|---|---|
| Build | `-c Release -warnaserror --no-incremental` → **0 avisos, 0 erros** |
| Suíte | **573 verdes, 0 falhas** (460 herdados + 113 novos) |
| Documento real — remover | `hard-08` (XObject e inline, **separadamente**), `hard-11` (scan), `hard-15` — imagem sai, **o texto fica**; dentro da caixa **99,5%** de pixels diferentes, fora **0,0%**; prefixo byte-idêntico nos quatro |
| Documento real — substituir | `hard-15`: 1.110 → 1.561 bytes (+451), **prefixo byte-idêntico**, **content stream original byte a byte o mesmo**; 0 → **1.206.067** pixels vermelhos na caixa |
| Documento real — mover | `hard-15`: `cm` gravado `400 0 0 760 60 20 cm`; faixa deixada **100,0%**, faixa nova **100,0%**, fora das duas **0,0%** |
| Documento real — inserir | `sample-01` (página **sem imagem**): 910 → 1.713 bytes, 4 blocos de texto antes e depois, content stream original intacto, **76.800 de 76.800** pixels da caixa pintados |
| `qpdf --check` | *No syntax or stream encoding errors found* nos **7** PDFs salvos |
| `check-pdf-invariants.py` | `ok` nos **7** |
| **Visual** | `artifacts/analysis/s14b/{remover,substituir,mover,inserir}-{antes,depois}.png` — as 4 duplas lidas como imagem |
| **Quebra (14 mutações)** | **14 de 14 capturadas**, cada uma pelo teste pretendido, todas compilando sob `-warnaserror` |

As 14 mutações:

| Mutação | O que desliga | Pega por |
|---|---|---|
| M01 | o fator `DrawMatrix` na matriz do `cm` | 6 testes |
| M02 | a **ordem** da multiplicação (CTM depois do destino) | 6 testes |
| M03 | a checagem de proporção | 1 |
| M04 | a recusa de XObject compartilhado | 1 |
| M05 | a recusa de inline / Form XObject | 2 |
| M06 | o aviso de resolução baixa | 3 (`Resolucao_baixa_gera_aviso`) |
| M07 | a devolução do delimitador engolido | 2 |
| M08 | a remoção das chaves ligadas aos pixels antigos | 1 |
| M09 | o `/Length` do XObject trocado | 3 |
| M10 | a recusa de ajuste que não muda nada | 1 |
| M11 | o memento do ajuste (`Undo` refaz) | 4 |
| M12 | o coalescing de arrasto | 1 |
| M13 | a separação mover × redimensionar | 1 |
| M14 | a separação entre imagens diferentes | 1 |

Mutações pegas por **um** teste são as que provam que aquele teste existe por
um motivo: M03, M04, M08, M10, M12, M13 e M14.

### 17.7 Limitações conhecidas (revisor deve cobrar)

Todas em `SESSOES/PENDENCIAS.md`, com risco escrito:

1. **Nenhum PDF real do corpus tem imagem.** Os 3 reais têm **zero**
   `/Subtype /Image`; as imagens do corpus são 3 sintéticas, **todas com bytes
   crus sem filtro**. Ou seja: `/DCTDecode`, `/SMask`, CMYK e `ICCBased` só
   foram exercitados por arquivos que o **próprio teste sintetiza**. Um JPEG de
   câmera (progressivo, com EXIF, com APP14) nunca passou pelo parser.
2. **Extração recusa `/JPXDecode`** e não extrai imagem **inline**.
3. **A troca é global** quando o XObject é compartilhado — só há "trocar em
   todas", não "trocar nesta página" (fechar exige clonar o XObject, que é o
   copy-on-write da S15).
4. **Mover/redimensionar não reamostra**: só avisa quando o dpi cai.
5. **A interface ainda não chama os comandos de imagem** — mesma lacuna que a
   S11b registrou para texto.
6. **O harness de mutação restaurava o fonte, não o binário** (defeito do
   aparato, corrigido nesta sessão).

**Achado registrado e não corrigido:** `tools/make-hard-samples.ps1` formata
`rg` com a cultura da máquina (`0,37 0,61 0,23 rg` não é número em PDF), o que
já está em `PENDENCIAS.md` desde a S11b e continua valendo — nenhuma medição da
S14b depende de cor de vetor, então não contamina esta sessão.

---

## 18. Fase 3 fechada — o que isso significa

S10 (command stack/journal/workspace), S11 (TextEngine nível 1), **S11b**
(estilo + inserção de texto), S12 (incremental patch writer), **S12b** (Save na
UI), **S13** (reflow + pixel diff), **S14** (reconstrução de fonte) e **S14b**
(imagens) estão entregues. Texto e imagem são objetos editáveis, o undo/redo
cobre os dois, e toda gravação passa pelo mesmo writer incremental com a regra
de ouro verificada byte a byte.

**O que a Fase 3 NÃO fechou**, e o revisor deve cobrar antes da Fase 4:

1. **A fiação de UI de edição.** As duas últimas sessões (S11b e S14b) entregaram
   **Core** completo e verificado, e nenhuma das duas ligou os comandos à
   interface: não há painel de propriedades editável, modo de inserção de texto,
   arrasto de alça de imagem, diálogo de inserir/extrair imagem. É a maior
   distância entre "provado em teste" e "acessível ao usuário" que o projeto já
   teve.
   **→ Tratado em 2026-09-15: virou a Fase 3b** (S11c, S11d, S14c, S14d — ver
   §4.1), por decisão do usuário, antes de a Fase 4 começar.
2. **Anotações continuam sem extração** (S09) — o inspetor não mostra o que
   existe, e o usuário conclui que o editor apagou o comentário dele.
3. **`ModelBounds` × `Core.Pdf.PdfRect` continuam as duas** — previsto para
   S08/S09/S10 e ainda aberto.
4. **Corpus sem scan real** (S19) e **sem imagem real** (S14b): as duas maiores
   lacunas de amostra do corpus, e as duas que só um arquivo de verdade expõe.

---

## 19. S11c — painel de estilo de texto editável: **ENTREGUE**

Primeira das quatro sessões da **Fase 3b** (fiação de UI da edição). A S11b
entregou o Core do estilo e da inserção de texto e **não ligou nada à
interface**; a S11c liga a metade do **estilo** (fonte, corpo e cor de um bloco
de texto existente). A metade da **inserção** é a S11d.

### O que passou a existir

| Peça | Onde | Papel |
|---|---|---|
| `TextStylePlanner` | `Core/Editing` | Decide **sem WPF**: qual o estilo efetivo, qual o delta pedido, se o motor aceita, e o motivo legível quando recusa |
| `TextStylePanelViewModel` | `UI/Viewing` | Só guarda o que o usuário escolheu nos controles e mostra o que o planejador devolveu |
| Seção "Estilo do bloco" | `ObjectInspectorPanel.xaml` | Fonte (combo), Tamanho (pt), Cor (R, G, B) com amostra e hexadecimal, aviso/recusa e "Aplicar estilo" |
| `ApplyTextStyle` | `PdfViewerViewModel` | Empilha `ChangeTextStyleCommand` na pilha da sessão (undo/redo) |

**A regra que definiu a sessão:** o que o painel envia é um **delta**, não o
estado dos três controles. Se os três campos fossem sempre enviados, trocar a
cor de um texto também pediria troca de fonte — e a S14 mediu **570.448 bytes**
de fonte embutida por troca de fonte. Quem calcula o delta é
`TextStylePlanner.DeltaRequest`, no Core, onde há teste.

**Toda a decisão mora no Core.** O projeto de teste de unidade não referencia
`PDFStudio.UI`, então qualquer regra escrita na camada WPF nasce sem teste — é
a armadilha nº 8 da S09, e a S11c não a repetiu: o `TextStylePanelViewModel`
não decide nada.

### Achados (três defeitos, dois corrigidos, um registrado)

1. **CRÍTICO — `EffectiveFamily` devolvia `+ArialMT`.** `FontInfo.SubsetPrefix`
   guarda o prefixo **sem** o `+` (`ABCDEE`), e o `/BaseFont` do arquivo é
   `ABCDEE+ArialMT`. O código cortava só `prefix.Length` e deixava o separador.
   Consequência medida: o painel enchia o campo com `+ArialMT`, comparava com
   `ArialMT` da lista, concluía "a fonte mudou", mandava um pedido de troca de
   fonte **sem arquivo** e o motor **recusava** — ou seja, **não dava para
   trocar a cor de nenhum texto com fonte de subset**, que é a maioria dos PDFs
   reais. Corrigido em `TextStylePlanner.EffectiveFamily`.
   *O teste de unidade não pegou porque o próprio fixture construía um objeto
   que não existe:* montava `BaseFont` sem o `+` e passava `subsetPrefix:
   "ABCDEE+"`. O objeto saía certo por acidente e media um PDF que nenhum
   analisador produz. Fixture corrigido para espelhar o analisador.
   **Lição:** o teste que passa por acidente é pior que o teste que falta.
2. **ALTO — a mensagem de edição nunca aparecia na barra de status.**
   `MainViewModel` tratava a mudança de `EditMessage` com
   `OnPropertyChanged(nameof(StatusText))`, mas `StatusText` é **campo**, não
   propriedade calculada: quem compõe a mensagem é `BuildStatus()`, e ela só era
   chamada na abertura, na busca e no zoom. Medido na evidência visual: depois de
   "Aplicar estilo" a barra continuava sem mensagem — e **a página também não
   muda** (a gravação é a S12), então o usuário aplicava uma cor e não via nada
   acontecer em lugar nenhum. Corrigido: o handler agora **recalcula**
   (`StatusText = BuildStatus()`). Comprovado por captura antes/depois.
3. **ALTO — o reflow empilha as linhas** (defeito da S13/writer, **registrado e
   não corrigido** — fora do escopo da S11c). Medido: 5 linhas de 20 pt refluídas
   caem numa caixa de **20,5 pt** onde eram esperados 124 pt. Causa: `Td` está em
   unidades de texto **não escaladas**; o `LayoutEngine` divide por `vScale` na
   premissa de que um `cm` escala antes do `BT`, e quando a escala vem do `Tf`
   (o caso comum) as linhas ficam uma em cima da outra. Por que a S13 não pegou:
   o teste de pixel dela só afirma "≤0,5% mudou fora da região" e "algo mudou
   dentro" — "algo mudou" não é asserção de layout. Em `BLOQUEIOS.md`.
   A evidência da S11c **afirma que o defeito está presente**
   (`bbox.Height < reflow.BlockHeightPt / 2`), de modo que corrigi-lo **quebra o
   teste** e obriga a atualizar o registro em vez de deixá-lo mentir.

### Verificação

- **Build** `-c Release -warnaserror`: 0 avisos, 0 erros.
- **Suíte:** 573 → **596 aprovados, 0 falhas** (23 testes novos).
- **Documento real** (`hard-09-fontes-std14-subset.pdf`, o caso canônico de
  subset sem `/Widths`): três testes de evidência em `S11cEvidenceTests` medem
  **na tinta renderizada**, não no modelo — cor trocada pelo caminho do painel
  (tinta vermelha > 20 px na caixa alvo, **zero pixels vermelhos nos três
  vizinhos**), reflow com aviso, e a recusa com o modelo intocado.
  `qpdf --check` → *No syntax or stream encoding errors found*;
  `check-pdf-invariants.py` → `ok`; prefixo byte-idêntico asserido nos dois PDFs.
- **Visual** (`ui-verify-ctypes`, janela real, recortado e ampliado):
  `docs/evidencias/S11c-painel-cor.png` (campos editáveis, `#FF0000`, aviso,
  Aplicar habilitado), `S11c-aplicado.png` (Aplicar desabilitado depois de
  aplicar + mensagem na barra de status), `S11c-recusa.png` (recusa de 60 pt com
  o motivo na tela) e `S11c-objeto-selecionado.png` (objeto `p0/t2` selecionado
  com o overlay ligado).
- **Quebra:** 9 mutações na `TextStylePlanner` (T01–T09) — **9/9 pegas**, fontes
  restauradas byte a byte, reconstrução `--no-incremental` limpa e suíte verde.
- **O aparato de captura também foi corrigido** (ver `PENDENCIAS.md`): o driver
  antigo injetava entrada **global** e, com o primeiro plano noutro processo, as
  teclas foram parar no navegador do usuário. O driver novo move o ponteiro de
  verdade (`SetCursorPos`, que não clica) e **posta** os botões só para o HWND do
  app; e há uma guarda que **recupera ou aborta** antes de qualquer entrada.

### O que a S11c não fez

- **Inserir texto novo** — é a S11d (o Core já existe desde a S11b).
- **A página não se redesenha depois de aplicar.** A edição vive no journal e o
  bitmap vem do arquivo; a mensagem na barra de status é o que diz isso ao
  usuário ("use Salvar para gravar no arquivo"). Não é defeito novo, mas é a
  primeira vez que ele fica visível para quem usa — e é o que a S12b/S13 resolve
  ao salvar.
- **O painel oferece famílias que o motor vai recusar** (instaladas no sistema
  cuja métrica diverge). O motor recusa com motivo legível, então é degradação
  aceitável, mas o combo poderia marcar quais são embutíveis.

---

## 20. S11d — modo "inserir texto novo" (arrastar a caixa e digitar): **ENTREGUE**

Segunda das quatro sessões da **Fase 3b**. A S11c ligou a metade do **estilo**
de um bloco que já existe; a S11d liga a metade da **inserção**: o usuário
desenha um retângulo na página, digita, escolhe o estilo e aplica — criando um
bloco de texto que **não existe no PDF**. O Core já existia desde a S11b e
estava **sem chamador**.

### O que passou a existir

| Peça | Onde | Papel |
|---|---|---|
| `TextInsertionPlanner` | `Core/Editing` | Decide **sem WPF**: o que a caixa e o rascunho significam, qual a prévia, o que é recusa e o que é aviso, a próxima sequência de id, e a conversão do arrasto em pontos |
| `TextInsertionPanelViewModel` | `UI/Viewing` | Guarda o que o usuário escolheu nos controles e mostra o que o planejador devolveu |
| `InsertBox` + `Rectangle` no `PdfViewerControl` | `UI/Viewing` | A borracha do arrasto, em DIPs, desenhada sobre a página |
| `InsertTextPanel.xaml` + coluna nova na `MainWindow` | `UI/App` | Texto, fonte, corpo, cor (R/G/B + amostra + hexadecimal), alinhamento, entrelinha, prévia, aviso/recusa e "Aplicar bloco" |
| `IsInsertMode` / `BeginInsertDrag` / `EndInsertDrag` / `ApplyInsertion` | `PdfViewerViewModel` | O terceiro modo do viewer: arrasto **cria**, clique **seleciona** (modo edição) |

**A regra que definiu a sessão:** o arrasto chega em DIPs e a caixa tem de ser
guardada em **pontos da página** — e a única conversora é `PageGeometry`.
`TextInsertionPlanner.BoxFromDrag` é o **único** lugar onde a conversão
acontece, e ela passa por `TextObjectHitTester.DisplayGeometry(page, zoom)`.
Isso não é detalhe: o modelo do projeto vive no espaço **exibido**
(`PageModel.WidthPt/HeightPt` já têm a rotação aplicada, e `TextObject.Quad`
também), enquanto `GetGeometry` monta a geometria do `/MediaBox` com a rotação
**declarada**. Usar a segunda faria a caixa nascer num espaço diferente do que
desenha o texto existente — o arrasto cairia ao lado do que o usuário vê.

**A ordem das checagens é a ordem da conversa com o usuário.** `Preview` checa
**primeiro** a caixa e só depois o texto vazio. A caixa descreve o **gesto**:
um clique sem arrasto tem de responder "arraste pelo menos 24 pt", e não "nada a
inserir" — que é o que o usuário veria se a ordem fosse a outra. Há teste
fixando a ordem (`Previa_CaixaPequenaSemTexto_RecusaPelaCaixaENaoPedeTexto`).

**Nada de regra de negócio na UI.** A UI não decide se a fonte pode, se o texto
cabe ou se a caixa serve: ela entrega o rascunho e mostra o que o Core
respondeu. A sequência do id (`p{page}/new{n}`, maior existente + 1) também é
decisão e mora no Core, com teste — dois blocos com o mesmo id quebrariam o
overlay, a seleção e o journal.

### Achados (um defeito de projeto, corrigido antes de fechar)

1. **CRÍTICO (achado no próprio código novo) — a ordem de `Preview` invertida.**
   A primeira versão checava `draft.IsEmpty` antes da caixa, então a armadilha
   nº 4 da sessão (clique sem arrasto) produzia a mensagem errada. Corrigido e
   fixado por teste.
2. **O harness de mutação deixou o BINÁRIO mutado** — o mesmo defeito já
   registrado em `PENDENCIAS.md`, que **não foi carregado** para o mutador novo
   (Python). O mutador restaurava a fonte, conferia o `md5` e **não
   recompilava**: uma rodada visual inteira mediu a última mutação (a que
   removia a checagem da caixa de `Preview`) e produziu uma captura de recusa
   que não correspondia ao código. Corrigido nos dois mutadores (recompilar +
   rodar a suíte **depois** de restaurar, e abortar dizendo "nao use estas
   capturas" se não ficar verde), seguido de reconstrução `--no-incremental` e
   suíte completa antes de refazer a rodada visual.
3. **Uma afirmação minha, errada, corrigida no comentário.** Eu havia escrito
   que ordenar os cantos **antes** de converter seria obrigatório sob
   `/Rotate 90`. **Não é:** toda componente de `PageGeometry.ToPoints` é função
   afim monótona de **uma** coordenada de dispositivo, então mínimo/máximo
   comutam com a conversão nas quatro rotações. O que de fato discrimina é a
   **rotação** (e o espelho de Y). O comentário passou a afirmar a propriedade e
   a apontar o discriminante real; o teste ganhou `Assert.NotEqual(300,
   caixa.Width)` para discriminar de verdade.
4. **Um teste que passava por acidente, corrigido.** O teste do aviso comparava
   `Notice` com `FullFontBytesMeasured.ToString("N0")` — a constante contra si
   mesma, que continuaria verde se a constante fosse suavizada. Passou a
   afirmar o **literal** `570_448` e o texto `"570,448"`.

### Verificação

- **Build** `-c Release -warnaserror`: 0 avisos, 0 erros.
- **Suíte:** 596 → **637 aprovados, 0 falhas** (41 novos: 37 de
  `TextInsertionPlannerTests` e 4 de `S11dEvidenceTests`).
- **Documento real** (`hard-12-vetorial-sem-texto.pdf`, página sem texto —
  o texto que aparecer só pode ser o novo): arrasto com zoom **1,6** (diferente
  de 1 de propósito) recuperado como caixa `(60, 790) 240x30 pt` exata; id
  `p0/new1`; linha de base `(60, 810.4) pt`; **4048 → 574251 bytes**
  (**+570203**, consistente com os 570.448 bytes da fonte inteira medidos na
  S14); prefixo byte-idêntico **e** o content stream original volta **byte a
  byte o mesmo** (a inserção **anexa** um stream e vira `/Contents` em array);
  **1766 px** de tinta vermelha dentro da caixa contra **0 px** escuros antes;
  ≤0,001 de diferença fora da caixa. `qpdf --check` → *No syntax or stream
  encoding errors found*; `check-pdf-invariants.py` → `ok`.
  Dois blocos na mesma página produzem `p0/new1`/`p0/new2` (asserção explícita)
  e `Ctrl+Z` desfaz **só** o último.
- **Visual** (`ui-verify-ctypes`, janela real, recortado e ampliado) — seis
  capturas em `docs/evidencias/`: `S11d-armado.png` (toggle "Inserir texto"
  azul com o ponteiro **fora** dele, ou seja *checked* e não *hot*),
  `S11d-caixa-arrastada.png` (`Caixa: 200.3 x 27.9 pt em (79.9, 790.1)`),
  `S11d-digitando.png` (**285 px escuros** dentro da caixa — a prova de que o
  texto digitado aparece; 0 px antes e 0 px depois de aplicar),
  `S11d-texto-no-painel.png` (o `Enter` levou o texto para o painel),
  `S11d-aplicado.png` (confirmação "Bloco p0/new1 criado…", texto limpo,
  "Aplicar bloco" desabilitado, caixa preservada) e `S11d-recusa.png`
  (`A caixa tem 6.3 pt de largura: arraste pelo menos 24 pt.`).
- **Quebra:** 20 mutações em duas passadas — 12 na camada herdada (M01–M12) e 8
  no código **novo** desta sessão (N01–N08) — **20/20 pegas**, fontes
  restauradas byte a byte (`md5 a2ee5147…` e `d48c665b…`), reconstrução
  `--no-incremental` limpa e suíte verde antes de refazer a rodada visual.

### O que a S11d não fez

- **O bloco novo não fica selecionado depois de aplicar** (metade da tarefa 6).
  Medido antes de decidir, e o motivo é maior que "faltou tempo": **nenhum
  arquivo de `PDFStudio.UI` lê `InsertedTextObjects`** e
  `TextObjectHitTester.HitTest` varre **só** `page.TextObjects` — ou seja, o
  bloco novo não é encontrável por clique nem desenhável como selecionado.
  Selecioná-lo exigiria ensinar o hit-test e o overlay sobre blocos novos, que é
  outra sessão. A outra metade da tarefa 6 (o comando empilhado, undo
  funcionando) está feita e provada. Registrado em `PENDENCIAS.md`.
- **O editor no lugar é sempre Regular.** `InlineTextEdit` marca `IsBold` e
  `IsItalic` como `required` e o painel da S11d não os oferece: um bloco novo
  nasce Regular. Registrado em `PENDENCIAS.md`.
- **Mover e redimensionar o bloco novo** — não existe gesto para isso; é o
  mesmo trabalho de overlay que a seleção acima exige.
- **A página não se redesenha depois de aplicar.** Mesmo desenho da S11c: o
  bitmap vem do arquivo e a edição vive no journal. Aqui isso é mais visível
  ainda (o usuário digita, aplica e a caixa aparece **vazia**), e é o aviso
  obrigatório do painel que sustenta: *"O desenho da pagina so muda depois de
  Salvar."* A medição confirma: 0 px escuros dentro da caixa depois de aplicar,
  285 px durante a digitação.

---

## 21. S14c — imagem no overlay: selecionar, mover, redimensionar, excluir: **ENTREGUE**

Terceira das quatro sessões da **Fase 3b**. A S14b entregou o **Core** do editor
de imagens completo e sem chamador; esta sessão **liga a imagem à interface**,
do mesmo jeito que a S09 ligou o texto: clicar seleciona, arrastar move, as
alças redimensionam, `Delete` apaga.

### O que passou a existir

| Peça | Onde | Papel |
|---|---|---|
| `ImageObjectHitTester` | `Analysis` | Qual imagem está sob o ponto, pelo **polígono** (não pela caixa alinhada); `DisplayQuad` é a **única** fórmula de geometria de imagem da sessão |
| `PageObjectHitTester` | `Analysis` | Quem está por cima entre texto e imagem, por **ordem de desenho** (`Range.Start` na mesma stream) |
| `ImageDragPlanner` | `Core/Editing` | Decide **sem WPF**: qual alça o ponteiro pegou, que caixa sai do arrasto, o piso de tamanho e o motivo legível de recusa |
| `ModelQuad.FromBoundsTopLeft` | `DocumentModel` | O retângulo alinhado na **ordem do overlay** (P0 topo-esquerda), que é a ordem em que as alças nascem |
| `ResizeHandle` + `ImageHandles` / `ImageOverlays` | `UI/Viewing` | As quatro alças e o polígono da imagem, em pixels de dispositivo |
| Seção de imagem no `ObjectInspectorPanel` | `UI/Viewing` | Id, amostras, dpi efetivo, espaço de cor, filtros, caixa na página, estado pendente, aviso de dpi e motivo da recusa |

**A regra que definiu a sessão: uma única fórmula de geometria.** O polígono que
o overlay **desenha** e o quadrilátero que o clique **testa** saem os dois de
`ImageObjectHitTester.DisplayQuad`. Se cada um tivesse a sua conta, o usuário
clicaria num lugar e selecionaria outro — é a armadilha nº 1 da S09, agora do
lado da imagem. A conta mora no Core e tem teste de conteúdo.

**E ela tem de ler `CurrentBounds`, não `Ctm`.** `ImageObject.Ctm` é
`init`-only e descreve a caixa **do arquivo**: ela não muda quando o gesto muda a
caixa. Um `DisplayQuad` que lesse só o `Ctm` deixaria a moldura parada — e, pior,
a **zona de pega** junto. Medido na captura (ver abaixo): a moldura ficava em
`x[285,1047]` depois de a imagem andar 200 px.

**Um comando por gesto, não por `MouseMove`.** `ImageBoundsCommand.TryCoalesce`
existe e tem janela de 200 ms, mas ela só junta o que chega **dentro** da janela:
um arrasto lento geraria várias entradas de undo. A decisão é empilhar **um**
comando no `MouseUp`, e o `ImageDragPlanner` decide isso antes de o comando ser
construído — porque o construtor de `ImageBoundsCommand` **lança** quando a caixa
de destino é igual à de origem, e a interface não pode descobrir isso por
exceção.

### Achados (quatro defeitos, todos de interface, todos corrigidos)

**Nenhum dos quatro deixou a suíte vermelha** — os quatro só apareceram na
captura da janela real. Vale registrar o padrão: `PDFStudio.UI` está fora do
projeto de teste de unidade (alvo `net10.0` contra `net10.0-windows`), então a
suíte não vê binding, nem geometria desenhada, nem posicionamento em `Canvas`.

1. **As quatro alças empilhavam no canto superior esquerdo da página.** O
   `Canvas.Left`/`Canvas.Top` estava no elemento raiz do `DataTemplate`, e o
   `ItemsControl` **ignora** essas propriedades ali: o filho do `Canvas` é o
   `ContentPresenter` que ele cria por item. O posicionamento tem de ir no
   `ItemContainerStyle` com `TargetType="ContentPresenter"`. **A zona de pega
   continuava certa** (ela vem do modelo), então o teste de unidade passava e só
   a captura mostrou — a armadilha exata que a S11c já tinha registrado.
2. **A moldura e a zona de pega não acompanhavam a imagem.** Causa: o
   `DisplayQuad` lia o `Ctm`. Medido: moldura em `x[285,1047]` **antes e depois**
   de arrastar a imagem de (20,40) para (70,40); o arrasto seguinte na alça nova
   não pegava nada (desselecionava). Corrigido com o desvio para
   `CurrentBounds` quando `IsMovedOrResized`, e a correção está fixada por
   quatro testes novos.
3. **A moldura continuava parada mesmo depois do desvio — e as alças andavam.**
   Este é o mais interessante. `ObjectOverlay.Points` era uma `PointCollection`
   *get-only* mutada com `Clear`/`Add`: o valor da dependência `Polygon.Points`
   era sempre a **mesma instância**, nada avisava o WPF, e o polígono de um
   overlay **reaproveitado** nunca voltava a desenhar. As alças andavam porque
   `ImageHandles` é limpa e repreenchida a cada gesto (o `ItemsControl` recria os
   elementos) e a lista de overlays é reaproveitada **de propósito**. Medido:
   depois de arrastar 200 px, alças em `x[480,491]` e `x[1241,1252]` (novas) com
   a moldura ainda em `x[285,1047]` (velha). O padrão que funciona neste projeto
   é o do `HighlightBox`: propriedade com notificação — aqui a notificação vem de
   **trocar a instância** por uma coleção nova e congelada.
4. **`Delete` escondia a própria confirmação.** `DeleteSelectedImage` chamava
   `ClearObjectSelection()`, e a seção de imagem do inspetor desaparecia junto —
   o usuário apagava e não via o "Use Salvar para gravar no arquivo". Corrigido
   mantendo a seleção, com `ShowsImageTransformWarning` para a imagem apagada
   **não** exibir o motivo errado ("não aceita mover nem redimensionar", que é
   falso para uma imagem apagada).

Um quinto, menor: o aviso de dpi aparecia **duas vezes** no painel, porque
`UpdateImageDrag` repetia num campo o texto que já estava em outro. Cada caixa
passou a ter um trabalho só — `ImageWarning` é o aviso de dpi, `ImageMessage` é
o motivo do gesto ou a confirmação.

### A armadilha de medição desta sessão

**Um teste que espera ausência precisa de um controle positivo no mesmo ponto.**
A mutação **C04** (tirar o `IsDeleted` do hit-test) **sobreviveu** à suíte: o
teste `Imagem_Apagada_Nao_Seleciona` entregava `(50, 50)` como se fosse pixel de
dispositivo, e com o **Y espelhado** isso é o ponto `(50, 792)` da página — fora
da imagem de 100×100. Ele pedia `null` e recebia `null` porque o ponto estava
fora de *tudo*. Corrigido com a conversão por `PageGeometry` **e** um controle
positivo: a mesma imagem, viva, no mesmo ponto, tem de ser encontrada. É a mesma
classe de erro que a S11d pagou com `Assert.NotEqual(300, caixa.Width)`.

O filtro de mutação da sessão cobre as quatro classes que medem as decisões
(`ImageObjectHitTesterTests`, `ImageDragPlannerTests`, `PageObjectHitTesterTests`
e `S14cEvidenceTests`) — e a evidência de documento real entra no filtro de
propósito: se só ela pegasse uma mutação, o relatório diria "SOBREVIVEU" e o
defeito ficaria invisível.

### Verificação

- **Build** `-c Release -warnaserror`: 0 avisos, 0 erros.
- **Suíte:** 685 → **690 aprovados, 0 falhas** (5 novos: 4 de
  `ImageObjectHitTesterTests` — a caixa corrente, a ordem dos cantos, o hit-test
  na caixa nova, a guarda de `b != BoundingBox` — e 1 reconstruído com controle
  positivo).
- **Documento real** (`S14cEvidenceTests`, 2 cenários, tinta renderizada):
  - `hard-15` — redimensionar pelo canto base-direita: `(20,40) 400×760` →
    `(20,540) 550×260`; o `cm` vai de `"400 0 0 760 20 40 cm"` para
    `"550 0 0 260 20 540 cm"`; **1110 → 1728 bytes**; faixa que só a caixa nova
    ocupa **100 %** de tinta, faixa que só a antiga ocupava **100 %** de tinta,
    união 70,2 %, **0,0 % fora das duas caixas**. O content stream reconstruído a
    partir do `cm` volta **byte a byte o mesmo**, e o texto do PdfPig é idêntico.
  - `hard-08` — redimensionar pelo canto superior-esquerdo: `(60,700) 200×80` →
    `(100,700) 160×120`; `"200 0 0 80 60 700 cm"` → `"160 0 0 120 100 700 cm"`;
    **884 → 1313 bytes**; a **imagem inline vizinha não é tocada** (caixa
    `(60,560) 200×80` inalterada); as duas faixas **100 %** e **0,0 %** fora.
    (A primeira versão deste cenário crescia para a **direita** e media 50 % —
    o quadrante inferior-direito da imagem 2×2 do `hard-08` é **branco puro**,
    igual ao fundo da página. Crescer para a esquerda e para cima, onde as duas
    faixas caem em conteúdo colorido, é o que faz o teste medir tinta.)
  - `qpdf --check` limpo e `tools/check-pdf-invariants.py` ok nos dois.
- **Visual** (`ui-verify-ctypes`, janela real, recortado e ampliado) — cinco
  capturas em `docs/evidencias/`:
  - `S14c-imagem-selecionada.png` — moldura e as duas alças de cima no
    `hard-15`; mapeamento medido na própria captura: página em `x[248,1380]` =
    1133 px para 595 pt = **1,9042 px/pt**;
  - `S14c-imagem-movida.png` — **as duas bordas +200 px exatos** (285→485 e
    1047→1247) depois do arrasto;
  - `S14c-alca-ampliada.png` — a alça em 5×, centrada no canto, com a linha da
    moldura passando pelo centro;
  - `S14c-inline-hachurada.png` — a imagem XObject selecionada (moldura laranja,
    quatro alças) com a **inline logo abaixo hachurada e sem alças**;
  - `S14c-inline-na-pagina.png` — a inline **selecionada**: moldura laranja e
    **nenhuma alça**, que é o estado em que a recusa acontece;
  - `S14c-inline-recusa.png` — *"Não foi possível editar p0/i1: a imagem e
    inline: não tem cm proprio para reescrever."*, com o selo
    *"NÃO ACEITA MOVER NEM REDIMENSIONAR"* e `Caixa na página: 200 x 80 pt em
    (60, 560)` — a frase é **do motor** (`ImageEngine.PlanTransform`), a UI só
    mostra.
  - Mais `S14c-imagem-apagada.png` — depois do `Delete`: **zero** pixel laranja
    na página, `Estado: apagada` e *"Imagem p0/i0 apagada. Use Salvar para
    gravar no arquivo."*
- **Quebra:** 10 mutações (C01–C10) no código **novo** desta sessão.
  **8/10 pegas**; as duas sobreviventes são as duas esperadas, e as duas estão
  declaradas:
  - **C04 sobreviveu** → achou um defeito **no meu próprio teste** (a vacuidade
    acima). Corrigido o teste, C04 foi **re-executada e pega** (1 teste
    vermelho: `Imagem_Apagada_Nao_Seleciona`);
  - **C10 sobreviveu** → é o esperado e é o achado: `PDFStudio.UI` está fora do
    projeto de teste, então a falta de notificação de um `PointCollection` não
    tem como ser vista pela suíte. Registrado em `PENDENCIAS.md`.
  - Fontes restauradas byte a byte (`md5 13ae9a54…`, `5c8d25ab…`, `993c40f5…`,
    `ac03ca0c…`), reconstrução `--no-incremental` limpa e **690/0** antes de
    fechar.

### O que a S14c não fez

- **Trocar, inserir e extrair imagem** — é a S14d, que fecha a Fase 3b.
- **A imagem inserida não é selecionável** (`InsertedImageObjects` fora do
  picker) — mesma lacuna que a S11d registrou para o texto novo. Vai para a
  S14d, que é a sessão dos diálogos de arquivo.
- **A tinta só anda depois do Salvar** — a moldura vai para a caixa nova e a
  imagem continua desenhada onde estava. Registrado em `PENDENCIAS.md`.
- **Não mexeu em nada do que existia:** seleção de texto, edição inline (S11),
  painel de estilo (S11c), inserção de texto (S11d) e inspetor (S09) continuam
  sendo os caminhos deles. O `ImageEngine`, o `ImageObject`, o `EditPlanBuilder`
  e o `IncrementalPatchWriter` **não foram tocados** — como o plano exigia.

---

## 22. S14d — trocar, inserir e extrair imagem pelos diálogos de arquivo: **ENTREGUE**

Última das quatro sessões da **Fase 3b**. A S14c ligou o **gesto** sobre imagem
**do arquivo**; esta sessão traz **bytes de fora** (inserir, trocar, extrair) e
faz a imagem **inserida** ser objeto de primeira classe — a lacuna que a S14c
registrou em `PENDENCIAS.md` como "para a S14d carregar explicitamente".

### O que passou a existir

| Peça | Onde | Papel |
|---|---|---|
| `IImageFileDialogs` (`OpenImage`,`SaveImageAs`) | `PDFStudio.UI` | Interface que a UI usa para escolher arquivo de imagem; `PDFStudio.App` implementa, `PDFStudio.UI` não conhece `Microsoft.Win32` |
| `FileDialogService.OpenImage/SaveImageAs` | `PDFStudio.App.Services` | A mesma instância que `IFileDialogService`, registrada pelo `App.xaml.cs` e injetada em `viewer.ImageDialogs` |
| `ImageInsertionPlanner` (`NextSequence`, `BuildCommand`) | `PDFStudio.Core.Editing` | Regra única do id `p{n}/img{m}` (espelha `TextInsertionPlanner.NextSequence`); o construtor de `InsertImageCommand` valida |
| `IsImageInsertMode` + terceiro `ToggleButton` ("Inserir imagem") | `UI/Viewing` | Modo mutuamente exclusivo com `IsInsertMode`; armar um **desarma** o outro |
| Botões "Trocar imagem…" / "Extrair imagem…" + checkboxes "Manter a proporção" / "Trocar também nas outras páginas" | `ObjectInspectorPanel.xaml` | Seção "Arquivo" do inspetor, ligada às duas `IRelayCommand`s do viewer |
| `ReplaceSelectedImage` / `ExtractSelectedImage` | `PdfViewerViewModel` | `CanExecute` lê `CanReplaceInPlace` / `!IsInserted` — **uma** regra de editabilidade, na UI |
| `Bloco novo entra no picker e no overlay` | `ImageObjectHitTester` (`Display`,`HitTest`), `PageObjectHitTester.Pick`, `RefreshImageOverlays` | O bloco novo tem quadrilátero (de `CurrentBounds`), zona de pega, **ganha do texto** (anexado ao `/Contents` no Save), e é desenhado junto com as imagens do arquivo |
| `Bloco novo aceita mover/redimensionar/apagar` | `ImageObject.CanTransform`, `ImageEngine.PlanTransform`, `ImageEngine.PlanDeletion` | Ramos explícitos para `IsInserted`: aplicam sem `cm` próprio, sem operador no arquivo, sem recusa por motivo falso |
| `EditPlanBuilder` pula bloco novo apagado | `Core.Editing` | Guarda de `IsDeleted` na coleta **e** nos avisos — sem isso o bloco voltava para o PDF salvo enquanto o overlay o escondia |

### A regra que definiu a sessão: identidade antes de geometria

`ImageObject.IsInserted` é a chave de tudo. O bloco novo **não tem `Ctm`**, não
tem `Range`, não tem `SourceStreamId`, e `ImageIndex` vale `0` (a primeira
imagem da página no arquivo). Toda função escrita para "imagem do arquivo"
mente para o bloco novo em silêncio, porque **identidade e zero são valores
plausíveis**. Foram quatro defeitos reais, cada um com caminho no código
anterior à sessão:

1. **Extrair um bloco novo extraía a imagem errada.** `ImageExtractor.Plan`
   correlacionava por `images[image.ImageIndex]` e conferia as dimensões.
   `ImageIndex = 0` apontava para a primeira imagem da página: se ela tivesse
   as mesmas dimensões do bloco, a extração devolvia os bytes dela dizendo
   que eram do bloco. Corrigido com um ramo explícito de recusa em
   `ImageExtractor.Plan` ("o bloco ainda não está no arquivo") — e a
   `ImageExtractionTests.Bloco_novo_e_recusado_antes_de_correlacionar_pelo_ImageIndex`
   guarda isso.
2. **`DisplayQuad` do bloco novo era o quadrado unitário.** O quadrilátero saía
   só do `Ctm` quando a imagem não foi mexida; o `Ctm` do bloco novo é a
   **identidade** → `(0,0)-(1,1)`, um ponto no canto da página. Desenhar isso
   era desenhar nada, e a zona de pega ficava no canto. Corrigido com
   `CurrentBounds` quando `IsInserted` (sem `IsMovedOrResized`, porque o bloco
   não foi mexido — ele só foi inserido).
3. **Apagar um bloco novo não o tirava do arquivo.** `DeleteImageCommand`
   marcava `IsDeleted`; `EditPlanBuilder` percorria `InsertedImageObjects`
   chamando `PlanInsertion(inserted)` **sem olhar `IsDeleted`** — o bloco
   continuava indo para o PDF salvo, enquanto o overlay (que filtrava
   `IsDeleted`) o escondia. O usuário apagava, salvava, e a imagem
   reaparecia no arquivo. Corrigido com a guarda de `IsDeleted` na coleta.
4. **Mover/redimensionar um bloco novo era recusado com motivo falso.**
   `CanTransform` era falso (não há `cm` no arquivo) e `PlanTransform`
   respondia *"a imagem é desenhada no quadrado unitário, sem cm próprio — a
   posição vem da CTM"*. Para um bloco que **não está no arquivo** a posição
   vem do modelo, e é `PlanInsertion` que a lê. A recusa estava certa na
   forma e errada no motivo — e o motivo é o que o usuário lê.

E **uma regra que não existia em lugar nenhum**: o id de um bloco novo de
imagem é `p{página}/img{n}`, e não havia `NextSequence` para `img{n}`. Um
`Count + 1` na UI colidia: inserir `img1`, inserir `img2`, apagar `img1`,
inserir de novo daria `img2` outra vez — e o `Id` é a chave da seleção, do
overlay e do journal. `ImageInsertionPlanner.NextSequence` espelha
`TextInsertionPlanner.NextSequence` e é a **única** regra de id.

### A regra de UI: dois modos mutuamente exclusivos

Armar "Inserir imagem" **desarma** "Inserir texto" (e vice-versa). Armar
qualquer um dos dois também arma o modo de edição (sem modo de edição não há
overlay, não há inspetor, não há alça). A regra foi feita no setter da
propriedade — quem arma é responsável por desarmar o outro, e desarmar não
pode desarmar o vizinho (senão `IsInsertMode = false` passado por
`IsImageInsertMode = true` matava o modo que acabou de armar).

### Verificação

- **Build** `-c Release -warnaserror`: 0 avisos, 0 erros.
- **Suíte:** 712 → **714 aprovados, 0 falhas** (2 novos em `S14dEvidenceTests`
  — um para o ciclo inserir/mover/apagar, um para trocar/extrair — mais
  correções nos testes de unidade do Core/Analysis para o bloco novo como
  objeto de primeira classe).
- **Documento real** (`S14dEvidenceTests`, 2 cenários, tinta renderizada em
  `artifacts/analysis/s14d/`):
    - **Ciclo inserir/mover/apagar** (`hard-15`, original 1110 bytes → salvo
      2310 bytes). Insere dois blocos (`p0/img1` 120x320 em `(440,120)
      60x160`; `p0/img2` 120x320 em `(520,120) 60x160`), move o segundo para
      `(520,300) 60x160`, apaga o primeiro. Plano único `p0/img2` na coleta.
      Lendo de volta, **duas** imagens: o fundo `p0/i0` 4x4 intacto, e o
      bloco inserido que virou XObject real `p0/i1` 120x320 em `(520,300)
      60x160`. **Caixa deletada 0,0 % de tinta**; **caixa de origem 0,0 %**;
      **caixa movida 100,0 %** (cor `R=20 G=140 B=60` sobre 38400 px);
      **fora das duas caixas 0,0 %**. Prefixo byte-idêntico e content stream
      original byte-a-byte.
    - **Trocar e extrair** (`hard-15`, 1110 → 5502 bytes). Recusa uma troca
      com proporção incompatível (mensagem contém "proporção"/"preservar
      proporção") e um arquivo inexistente; aceita uma troca com
      `origem-compativel.png` 400x760, salva, mede a caixa inalterada e
      amostras 400x760, e extrai via `ImageExtractor.Plan`/`Write` (lê o
      IHDR do PNG resultante e confirma 400x760). Extrair um **bloco novo**
      é recusa legível contendo "ainda não está no arquivo". Três recusas
      com motivo do motor — a UI só mostra.
  Ambos os PDFs salvos passam `check-pdf-invariants.py` e `qpdf --check`.
- **Visual** (`ui-verify-ctypes`, janela real, recortado e ampliado) — quatro
  capturas em `docs/evidencias/`:
    - `S14d-modo-armado.png` — a barra com `Editar PDF` e `Inserir imagem`
      armados, **`Inserir texto` desarmado**: o terceiro toggle arma os dois
      ao mesmo tempo que desarma o vizinho, e o hover fora do toggle evita a
      armadilha clássica de ler "azul = ligado" quando era só hover;
    - `S14d-borracha.png` — a borracha tracejada no meio do arrasto
      (`B:`/`E:` separam o gesto em "iniciar" e "soltar" para a captura
      acontecer entre os dois, sem hack);
    - `S14d-painel-arquivo.png` — o inspetor com o aviso de dpi, a dica
      "Nada mudou", a nova seção **Arquivo** com `Trocar imagem…` /
      `Extrair imagem…` e os dois checkboxes "Manter a proporção" (marcado) e
      "Trocar também nas outras páginas que usam esta imagem";
    - `S14d-dialogo.png` — o `OpenFileDialog` do Windows abrindo com o título
      `Abrir imagem` e o filtro `Imagens (*.png;...)`.
- **Quebra:** 10 mutações (D01–D10) no código **novo** desta sessão.
  **10/10 pegas**, com os testes certos:
    - D01–D03 → `S14dInsertedBlockTests` (hit-test, picker, ordem de desenho);
    - D04 → `S14dInsertedBlockTests` **e** `S14dEvidenceTests` (a guarda de
      `IsDeleted` na coleta é medida na tinta do arquivo salvo, não no modelo);
    - D05–D08 → `S14dInsertedBlockTests` (motor de apagar/mover e regra do id);
    - D09 → `ImageExtractionTests` (recusa de extrair bloco novo);
    - D10 → `S14dInsertedBlockTests` (prefixo estrito `p{page}/img`).
  Fontes restauradas byte a byte (md5s `2beed01c…`, `2d28498d…`,
  `4ed039d8…`, `4fc625ce…`, `63a0282a…`, `da0a83a9…`, `dd087b40…`),
  `--no-incremental` build limpo e **714/0** antes de fechar.

### O que a S14d não fez (limitações declaradas)

- **A perna visual completa do diálogo ficou pela metade.** O `OpenFileDialog`
  do Windows faz auto-complete **por caractere** enquanto o usuário digita, e o
  mesmo auto-complete **re-escreve** o campo `Nome` quando o caminho não bate
  com nada conhecido. Foi assim que `"D:/editor_pdf/"` foi cortado do
  caminho nesta sessão — o campo mostrava só o sufixo, mesmo a tecla sendo
  entregue. Colar pela clipboard (Ctrl+V) tem o mesmo problema: a OpenFileDialog
  re-escreve o campo depois do paste. Resultado: o diálogo abre (captado) e o
  arrasto da borracha aparece (captado), mas o "Enter com caminho válido → bloco
  desenhado antes do Salvar" não foi provado na janela real. **O ciclo inteiro
  está provado pelo `S14dEvidenceTests`** (inserir dois, mover, apagar, salvar,
  reler — medido na tinta). A limitação fica em `PENDENCIAS.md`
  conforme a armadilha 14 do plano.
- **A imagem inserida fica com a moldura parada até o Salvar** (a tinta só
  anda depois do Salvar) — mesma lacuna que a S09/S14c registraram para o
  resto. `PENDENCIAS.md` foi atualizado.
- **Nenhum PDF do corpus tem imagem JPEG ou PNG com alfa** — as recusas
  correspondentes são exercitadas por fixture (`s14d-com-alfa.png`, gerado por
  `artifacts/make_png.py`), não por arquivo real.
- **Não mexeu no `IncrementalPatchWriter`, no `TextEngine`, no
  `TextInsertionPlanner`, no `ReplacementPlanner`, no `ImageBoundsCommand` ou
  no `ImageBoundsRefusal`.** O overlay continua vindo de `CurrentBounds`, e o
  writer continua sendo incremental — o content stream original é byte-a-byte
  o mesmo depois de qualquer inserção.

### O que essa sessão **da** à Fase 3b

A Fase 3 fechou no Core (S11b + S14b). A Fase 3b fechou a fiação da UI para
essa edição: **S11c** (estilo editável), **S11d** (inserir texto novo),
**S14c** (gesto sobre imagem do arquivo), **S14d** (bytes de fora e bloco
novo como primeira classe). Quatro sessões, quatro entregas medidas.

---

## 23. S15 — Page Manager: **ENTREGUE** (abre a Fase 4)

`S15_PageManager.md` é a primeira sessão da **Fase 4** (Páginas, Merge,
Split, Criar PDF). Entrega reordenar, girar, duplicar, excluir, inserir
em branco e extrair por faixa, com undo/redo e gravação incremental.

### Decisão de design que organizou tudo: **in-place × produtor**

O conflito que a S15 nasceu para resolver — e que medi antes de escrever
código (registrado no spec):

- **in-place** (reordenar, girar, duplicar, excluir, inserir em branco,
  substituir): mexer na **estrutura do documento atual**. Cabe ` incremental update
  (apêndice + xref novo, prefixo byte-idêntico preservado), `PageSequence`
  mutável, journal preservado. **Não chama `qpdf`**.
- **produtor** (extrair faixa, inserir página de outro documento, merge,
  converter): trazer objetos de outro PDF ou montar PDF novo. **Sempre
  `qpdf`** (subprocesso), arquivo novo, workspace e journal zerados.

O limite foi **provado por teste** (`Operacao_inplace_nao_depende_do_qpdf`).
Misturar os dois é o que corromperia o incremental update ou duplicaria o
estado do workspace.

### O que ficou pronto (medido)

| Capacidade | Onde | Prova |
|---|---|---|
| Reordenar (drag, single e multi) | `ThumbnailsPanel.xaml.cs` + `PageDropTarget` | `Reordenar_5_paginas_e_salvar_mantem_a_ordem_no_arquivo`, `Mover_conjunto_mantem_a_ordem_relativa`, table-driven de `PageDropTarget.Compute` |
| Girar 90° (single e multi) | `PageSequence.ApplyRotate` + planner | `Girar_90_graus_grava_Rotate_na_pagina_e_nao_no_Pages`, `Girar_quatro_vezes_devolve_o_dicionario_da_pagina_ao_original`, `Girar_quatro_voltas_volta_ao_delta_zero`, `Girar_tres_voltas_e_o_mesmo_que_uma_para_tras` |
| Duplicar (copy-on-write) | `PageSequence.ApplyDuplicate` + planner | `Duplicar_cria_content_stream_proprio_e_nao_compartilha_nada`, `Duplicar_e_editar_uma_copia_nao_mexe_na_outra` (tinta), `Duplicar_pagina_com_anotacao_nao_compartilha_o_objeto_de_anotacao` |
| Excluir (marca, não remove) | `PageSequence.ApplyDelete` + planner | `Excluir_pagina_reduz_a_contagem_e_corrige_o_Count`, `Excluir_em_documento_real_reduz_a_contagem_e_o_Count` |
| Inserir em branco | `PageSequence.ApplyInsertBlank` + planner | `Inserir_pagina_em_branco_aumenta_a_contagem` |
| Extrair faixa (produtor) | `QpdfTool.ExtractPages` | `Extrair_faixa_produz_documento_novo_com_as_paginas_pedidas` |
| Árvore de páginas aninhada | `PageTree` (BFS) + planner | `Excluir_pagina_reduz_a_contagem_e_corrige_o_Count`, `_Count_/Kids_rewrite` |
| Undo por memento | `PageCommandBase` (não replay inverso) | `Undo_de_girar_devolve_a_rotacao_e_de_mover_devolve_a_ordem`, `Undo_de_girar_devolve_o_valor_intermediario_e_nao_o_zero`, `Snapshot_e_copia_profunda_e_sobrevive_a_mudancas_posteriores` |

**Performance (500 páginas, medido):**
- `mover = 1,9 ms` · `girar = 2,1 ms` · `duplicar = 0,6 ms` · `excluir = 1,3 ms`
- DoD pede `< 1 s` cada. Margem de 500×.

### Armadilhas medidas e fechadas (com o teste que segura cada uma)

| # | Armadilha | Teste |
|---|---|---|
| 1 | Duplicar sem content stream próprio (editou uma, editou as duas) | `Duplicar_cria_content_stream_proprio_e_nao_compartilha_nada` |
| 2 | Duplicar `/Annots` (anotação pertence a uma página) | `Duplicar_pagina_com_anotacao_nao_compartilha_o_objeto_de_anotacao` |
| 3 | Girar 4× acumula 4 em vez de voltar a 0; ou `/Rotate 0` vira rastro | `Girar_quatro_vezes_devolve_o_dicionario_da_pagina_ao_original`, `Girar_quatro_voltas_volta_ao_delta_zero` |
| 4 | `/Count` de ancestrais não acompanha | `Excluir_pagina_reduz_a_contagem_e_corrige_o_Count` |
| 5 | `/Kids []` sobrando | (coberto pelos mesmos testes) |
| 6 | Patch do page tree colide com números do patch do texto | `BuildPageTreePlan` roda **depois** da alocação de fonte/imagem |
| 8 | Editor de string concat. (path com espaço vira flag) | `qpdf` chamado via `ProcessStartInfo.ArgumentList` + `--` |
| 9 | Reordenar remapeia texto | `EditableDocument` continua indexado pelo `SourceIndex` (testes do writer) |
| 10 | Seleção por índice, não por id | `IsSelected` por item, `MoveSelectionTo` por id; testes de multi-seleção |
| 11 | Mover conjunto preserva ordem relativa | `Mover_conjunto_mantem_a_ordem_relativa` |
| 12 | qpdf lê POS `/tmp` | path Windows, ou `-` |
| 13 | Reordenar remapeia EditableDocument | tabela `SourceIndex` (não-teste: armadilha de design) |
| 14 | Substituir página por outra (escopo de S16) | fora; S15 não toca |
| 15 | Delete não preserva undo de rotação | memento de sequência inteira |

### Real defects achados pelos testes durante a entrega

1. **`FindTopLevelKey` retornava posição antes do nome** (`/Count`/`/Kids`
   lidos como 0/vazio). `S12` carregava o bug desde sempre; nenhum corpus
   tinha mais de 3 páginas, então nunca disparou. Corrigido e o autor
   documentou a armadilha.
2. **`ReadDictArray` não consumia o `R` de `N G R`** em `/Kids [3 0 R 4 0 R ...]`
   — só o primeiro page object chegava. Mesmo motivo: corpus curto. Corrigido.
3. **`ApplyMove` calculava o índice de inserção antes de remover** —
   `ArgumentOutOfRangeException` quando o destino era a última posição visível.
   Corrigido.
4. **`/Contents 8 0 R` (referência única, sem array) não era lido** —
   toda página com um único content stream aparecia sem stream. Corrigido.
5. **Planner escrevia o objeto da página duplicada duas vezes** (uma via
   patches, outra via NewObjects) e não materializava herança ao achatar
   árvore aninhada. Corrigido na reescrita antes de compilar.
6. **Guard `declared is null && target == baseRotation` era código morto**
   (com `RotationDelta != 0`, `target` nunca iguala `baseRotation`).
   Mutação P04 sobrevivia por isso. Removido; mutação re-apontada ao
   `continue` do delta zero, agora pega.
7. **`PageEntry.Clone()` perdia `RotationDelta`** (setava 0). Mutação P01
   sobrevivia porque o teste de undo conferia que o undo levava a 0.
   Corrigido: `Clone()` clona o campo; teste novo verifica o **valor
   intermediário** (undo de 2 com snapshot de 1 devolve 1, não 0).
8. **Screenshot reduzida não provaria nada** mesmo se o arrasto visual
   funcionasse: a tinta do render é o que conta. A verificação visual foi
   extraída como função pura (`PageDropTarget.Compute`) e unit-testada
   com `[Theory]` cobrindo single/multi/clamp/self-drop/out-of-range.

### Build, testes, mutação

- `dotnetw build -c Release -warnaserror` → **0/0**.
- `dotnetw test` → **759 aprovados, 0 falhas** (15 testes S15 novos, 27
  testes S15 totais, 0 regressão).
- Mutação `s15` (P01–P11) → **11/11 pegos**. Mutações re-apontadas P01/P04
  na segunda volta; ambas pegas. Harness evoluído: agora aceita
  `run.sh <sessao> "<ids...>"` para re-medir subset sem rodar a sessão
  inteira.

### Pendências que vão para a próxima janela

Registradas em `PENDENCIAS.md` (itens novos desta sessão):

- **Destino de bookmark órfão**: o planner não limpa `/A /D` de
  `/Outlines` quando a página destino é excluída. Nenhum PDF do corpus
  tem `/Outlines`, então o caso não foi exercitado em arquivo real —
  é dívida a recolher com um corpus que tenha marcadores (S19 ou um
  PDF real adicional).
- **Corpus continua com 0 PDFs multipágina grande** — a evidência S15
  usa `sample-02` (3 páginas). A medição de performance usa
  `LargePdfFactory`, mas o arquivo multipágina real ainda não apareceu.

### O que essa sessão **da** à Fase 4

Abre a fase com a decisão de design certa: **in-place × produtor**. O
resto da Fase 4 (S16 merge, S17 split, S18 criar PDF) herda esse limite
e pode ser pensado sem reabrir a questão. O `QpdfTool` já está pronto
para S16/S17 (argumentos via `ArgumentList`, `--` terminador, caminho
Windows). A `PageSequence` é a fundação que `S26` (organizador de
documentos) também vai usar.

---

## 24. S16 — Merge multi-formato: **ENTREGUE**

`S16_Merge.md` é a segunda sessão da **Fase 4** (Páginas, Merge, Split,
Criar PDF). Entrega juntar PDFs, imagens e TXT num único PDF pela tela
`CRIAR PDF`, com drag-and-drop, reordenar (↑↓), remover, e botão
`CRIAR PDF`.

### Decisão de design que reaproveitou tudo: **herdar o limite in-place × produtor da S15**

O merge é, por definição, **produtor**: monta um PDF novo a partir de
objetos de fora. Então reusa o `QpdfTool` da S15 (`ArgumentList` + `--`
terminador + caminho Windows absoluto) e só acrescenta os normalizadores
que convertem cada entrada não-PDF em um PDF temporário antes do qpdf:

- **PDF de entrada** → vai direto pro qpdf (sem reescrever; preserva o
  original).
- **Imagem** → `ImageToPdfNormalizer` (DPI, EXIF orientation, alfa→branco)
  gera um PDF temporário.
- **TXT** → `TextToPdfNormalizer` (quebra por palavra) gera um PDF temporário.
- **Office (DOCX/XLSX/PPTX)** → sem parser local → `LibreOfficeConverter`
  converte em subprocesso (S16a) e o PDF entra no merge; sem LibreOffice, o item
  é recusado com o motivo "não convertido" e o lote segue.
- **RTF / desconhecido** → `Unsupported`, não vira página em branco muda.

O resultado final é **sempre** um `qpdf --empty --pages ... -- <out>`,
arquivo novo, workspace e journal zerados. **Nunca** incremental update.
O limite "nome hostil não vira flag" foi provado de novo aqui
(`Nome_de_arquivo_hostil_nao_vira_flag_do_qpdf`), porque agora o usuário
escolhe os arquivos pela UI.

### O que ficou pronto (medido)

| Capacidade | Onde | Prova |
|---|---|---|
| Junta PDF + imagem + TXT na ordem da lista | `MergePipeline` + `QpdfTool.Merge` | `Merge_de_pdf_imagem_e_txt_respeita_a_ordem_da_lista`, `Inverter_a_lista_inverte_a_ordem_no_resultado`, `Id_do_resultado_e_diferente_do_id_das_entradas` |
| Item Office falha sem derrubar o lote | `MergePipeline` (relatório por item) | `Item_office_falha_sem_derruabar_o_lote` |
| Classifica a extensão (Pdf/Image/Text/Office/Unsupported) | `MergeItem.Classify` | `Classify_reconhece_a_extensao` (12 InlineData) |
| Detecta `/Encrypt` no trailer | `PdfTrailerProbe` | `Probe_detecta_encrypt_no_trailer`, `Pdf_criptografado_aparece_no_relatorio_e_nao_corta_pagina_em_silencio` |
| Detecta `/AcroForm` e `/Outlines` no catálogo | `PdfTrailerProbe` | `Probe_detecta_acroform_e_outlines_no_catalogo` |
| Recusa TIFF com o motivo real | `ImageToPdfNormalizer` | `Tiff_aparece_no_relatorio_com_o_motivo_real` |
| Imagem grande cabe na página (DPI alto) | `ImagePageLayout` | `Imagem_grande_cabe_na_pagina_com_dpi_alto` |
| Imagem pequena ampliada avisa DPI baixo | `ImagePageLayout` | `Imagem_pequena_e_ampliada_e_o_dpi_cai_abaixo_do_minimo` |
| EXIF orientation 8 troca largura/altura | `ImagePageLayout` | `Orientacao_exif_troca_as_dimensoes_quando_gira_90` |
| EXIF orientation 6 sai girada | `ImageToPdfNormalizer` | `Foto_com_exif_orientation_6_sai_girada` |
| PNG transparente → fundo branco (não preto) | `ImageToPdfNormalizer` (3 camadas) | `Png_transparente_vira_fundo_branco_e_nao_preto` |
| Quebra de TXT por palavra | `TextToPdfNormalizer` | `Wrap_quebra_linha_longa_por_palavra` |
| TXT não trunca palavra maior que a linha | `TextToPdfNormalizer` | `Wrap_nao_trunca_palavra_maior_que_a_linha` |
| Gravação atômica do PDF final | `MergePipeline` (`File.Move` overwrite) | 8 testes (X11 abaixo) |
| Rotação de 90° preservada no merge | `MergePipeline` | `Rotacao_de_90_graus_e_preservada_no_merge` |
| Tela `CRIAR PDF`: lista, drag-drop, ↑↓, remover, botão | `CreatePdfWindow`/`CreatePdfViewModel`/`IMergeFileDialog` | fora do projeto de teste (igual S14c/S15) |

**UI/responsividade (50 arquivos de uma vez sem travar a UI):** o
pipeline roda fora da UI thread (`IEnumerable`/async no ViewModel); o
DoD de não-travar a UI é satisfeito por design (o `qpdf` é subprocesso,
não bloqueia o dispatcher). Não há stopwatch de UI medido — a mesma
limitação da S14c/S15 (captura de gesto WPF).

### Armadilhas medidas e fechadas (com o teste que segura cada uma)

| # | Armadilha | Teste |
|---|---|---|
| 1 | Nome de arquivo hostil (`--output=/x.pdf`) vira flag do qpdf | `Nome_de_arquivo_hostil_nao_vira_flag_do_qpdf` |
| 2 | DPI efetivo desligado → imagem grande passa a avisar "abaixo do mínimo" | `Imagem_grande_cabe_na_pagina_com_dpi_alto` |
| 3 | Aviso de DPI baixo desligado → imagem pequena ampliada some do relatório | `Imagem_pequena_e_ampliada_e_o_dpi_cai_abaixo_do_minimo` |
| 4 | Troca largura/altura na EXIF 8 desligada → foto cortada | `Orientacao_exif_troca_as_dimensoes_quando_gira_90` |
| 5 | Detecção de `/Encrypt` desligada → PDF protegido entra no merge e falha no qpdf | `Probe_detecta_encrypt_no_trailer`, `Pdf_criptografado_aparece_no_relatorio_e_nao_corta_pagina_em_silencio` |
| 6 | Corte do nome em `/Encrypt` desligado → casa `/EncryptMetadata` (falso positivo) | `Probe_detecta_encrypt_no_trailer` |
| 7 | Leitura do catálogo desligada → `/AcroForm`/`/Outlines` sempre false, sem aviso | `Probe_detecta_acroform_e_outlines_no_catalogo` |
| 8 | Quebra por palavra desligada → palavra transborda e sume do PDF | `Wrap_quebra_linha_longa_por_palavra` |
| 9 | Quebra por caractere de palavra gigante desligada → palavra truncada no viewer | `Wrap_nao_trunca_palavra_maior_que_a_linha` |
| 10 | Motivo de TIFF não suportado desligado → mensagem genérica esconde a limitação | `Tiff_aparece_no_relatorio_com_o_motivo_real` |
| 11 | Rotação EXIF 90 (orientation 6) desligada → foto deitada/cortada | `Foto_com_exif_orientation_6_sai_girada` |
| 12 | Gravação atômica desligada → PDF final não escrito, usuário abre arquivo inexistente | 8 testes (X11) |
| 13 | Classificação de RTF desligada → RTF vira página em branco muda | `Classify_reconhece_a_extensao` |

### Real defects achados pelos testes durante a entrega

Nenhum defect de runtime do código de produção: os 12 mutants foram
**desenhados para serem pegos** e o único "defect" apareceu em tempo de
especificação, não em runtime:

1. **Mutante X08 original era um *survivor* (lacuna de teste, não de
   código).** A primeira escolha — soltar a condição de quebra por
   caractere (`&& piece.Length > 0` → `|| piece.Length > 0`) — sobrevivia,
   porque `Wrap_nao_trunca_palavra_maior_que_a_linha` confere
   `string.Concat(linhas) == entrada` (ordem-independente: os
   sobreviventes concatenam no mesmo texto). Corrigido **antes de rodar**
   re-apontando X08 para o gatilho da quebra por caractere (`if
   (MeasureText(word) > usableWidth)` → `&& word.Length > int.MaxValue`,
   pego pela mesma igualdade). Regra reforçada: mutação de *loop-continue*
   precisa de um teste que confira a *forma* das linhas, não só a
   concatenação.

2. **Três candidatos de mutação foram descartados em design-time** (evitou
   rodar mutants que não seriam pegos): (a) `Path.GetFileName(item.Path)`
   no pipeline — sobreviveria porque o qpdf recebe caminho absoluto **antes
   do `--`**, nunca como flag; (b) `FlattenOntoWhite`→`Copy` na imagem —
   seria PEGA pelo controle positivo (defesa-em-profundidade de 3 camadas);
   (c) âncora `source,` no `DrawBitmap` — não casa o código real
   (`scaled,`), daria ANCORA-NAO-ENCONTRADA. Substituídos por X09 (mensagem
   TIFF), X10 (EXIF `case 6`), X11 (`File.Move` comentado).

### Build, testes, mutação

- `dotnetw build -c Release -warnaserror` → **0/0**.
- `dotnetw test` → **810 aprovados, 0 falhas** (759 antes da S16; +51 S16:
  39 `S16MergeTests` + 11 `S16EvidenceTests` + 1 `S16ProbeTests`). 0
  regressão.
- Mutação `s16` (X01–X12) → **12/12 pegos**. Restore idêntico (0 byte
  mudou) confirmado por md5 antes/depois. Build final `--no-incremental` +
  suite completa: 810 green.

### Pendências que vão para a próxima janela

Registradas em `PENDENCIAS.md` (itens novos desta sessão):

- **TIFF não decodificado** pelo SkiaSharp 4.x (`SKCodec.Create` → null).
  Recusado com motivo; converter exige outra lib (fora do núcleo, sem AGPL).
- **`/AcroForm` e `/Outlines` só avisados, não mesclados.** Colisão de nome
  de campo / caminho de bookmark órfão fica para S16a ou S17.
- **Imagem recomprimada pelo Skia ao normalizar** (perda). Não há pass-through
  lossless de JPEG nesta versão.
- **Fonte TXT embutida inteira (~284 KB)** — embutir só os glifos usados
  reduziria o arquivo.
- **Verificação de espaço em disco não implementada** (armadilha 17 do
  plano S16): o merge de 50 arquivos grandes pode estourar o temporário.
- **Tela `CRIAR PDF` fora do projeto de teste** (igual S14c/S15): a lógica
  de merge está coberta por 51 testes de evidência no Core; os gestos WPF
  (drag/drop) não foram captados por screenshot (`PrintWindow` 0 após
  `DoDragDrop`, comum). A prova do gesto é o `CreatePdfViewModel` exercitado
  indiretamente pela ordem da lista nos testes de evidência.
- **DOCX/XLSX/PPTX → relatório "conversor ausente"** — resolvido pela **S16a**
  (2026-09-17): com LibreOffice instalado eles convertem e entram no merge; sem
  ele o motivo é explícito e o lote segue. O que **não** foi feito é a **fiação
  de UI** do lembrete de instalação, que mora em `PDFStudio.App`.

### O que essa sessão **da** à Fase 4

Fecha o merge reusando 100% do `QpdfTool` e do limite in-place×produtor da
S15 — nenhuma nova decisão arquitetural, só normalizadores. Abre caminho
para **S17 (Split)** (o `QpdfTool.ExtractPages` já existe) e **S18 (Criar
PDF do zero)** (os normalizadores `ImageToPdf`/`TextToPdf` já são o motor
de "PDF a partir de arquivos"). O `MergePipeline` é o molde que S17/S18
vão copiar para o relatório por item e a gravação atômica.

---

> **Nota de numeração.** As seções §25 a §27 **não existem**: a S17, a S18 e a
> S19 foram executadas e commitadas sem que o mapa ganhasse a seção de cada uma
> (o cabeçalho e a tabela de números foram atualizados, o corpo não). Esta seção
> da S20 leva o número seguinte, **§25**, e a lacuna fica registrada em
> `SESSOES/PENDENCIAS.md` — reconstruir três seções de sessões já fechadas, sem
> os relatórios de entrega em arquivo, seria inventar.

## 25. S20 — Edição de página escaneada (reconstrução de região): **ENTREGUE** (fecha a Fase 5)

Trocar o texto **dentro da fotografia** de uma página escaneada: o valor
`R$ 500,00` impresso na imagem vira `R$ 750,00`, o papel em volta fica igual ao
que era, e a busca passa a achar o valor novo e a **não** achar o antigo — no
mesmo `incremental update`.

### A decisão de design que organizou a sessão: **o Core não conhece pixels**

A sessão precisa de OpenCV (máscara e reconstrução do fundo), SkiaSharp (desenho
do texto novo) e `PDFStudio.Core` (gravação incremental) **ao mesmo tempo** — e
nenhum projeto existente podia referenciar os três. A saída foi um projeto-folha
novo, `PDFStudio.ScannedEdit`, com a fronteira desenhada em três camadas:

| Camada | Projeto | Responsabilidade |
|---|---|---|
| Passos puros de imagem | `PDFStudio.ImageEngine` | `TextMaskBuilder` (máscara da tinta) e `BackgroundReconstructor` (fundo) — sem saber o que é PDF |
| Decisão + desenho | `PDFStudio.ScannedEdit` | planejador, ponte Skia↔OpenCV, desenho, montagem do patch |
| Escrita | `PDFStudio.Core` | `IncrementalPatchWriter.ApplyScannedEdit` — recebe **amostras RGB** e linhas de camada, nunca um bitmap |

O Core continua sem referenciar **OpenCV** nem usar Skia **nesta feature**: o
`ScannedEditPatch` carrega `ImageXObjectStream` (já resolvido) e
`SearchableTextLine`, e nenhum tipo de Skia aparece no código da S20 no Core.
(Precisão, corrigida pela revisão: o `PDFStudio.Core.csproj` referencia
`SkiaSharp` **desde a S11**, por decisão documentada no próprio csproj — medir
largura de string no `TextEngine`. A frase anterior, "o Core continua sem
referenciar OpenCV nem Skia", era falsa ao pé da letra.) A alternativa —
o Core referenciar `ScannedEdit` — inverteria a dependência e arrastaria OpenCV
para dentro do gravador.

### O que ficou pronto (medido)

- **Máscara que é tinta, não caixa.** A caixa do OCR é retangular; pintá-la de
  fundo apagaria a pauta, a sombra e o carimbo atrás do texto. O fundo local sai
  de um **fechamento morfológico 9×9** e a máscara é `|gray − fundo| > 40`,
  dilatada em 2 px para cobrir o antialiasing. Medido em `S20MascaraTests`: a
  máscara marca a tinta toda e fica **abaixo de 75%** da área da caixa (se fosse
  a caixa, seria ~100%).
- **Pauta preservada.** Linha cujo **maior traço contínuo** cobre ≥ 80% da
  largura da região é pauta e sai da máscara — junto com as duas vizinhas (o
  antialiasing da régua). O critério é o traço contínuo, e não a contagem de
  pixels: uma linha de texto densa tem muitos pixels de tinta e nenhum traço
  longo, e contar pixels apagaria a máscara de uma linha inteira.
- **Fundo por medida, não por palpite.** Desvio padrão da luminância da moldura
  ≤ 6,0 → preenche com a **mediana** por canal da moldura (fundo liso: é o que o
  papel é, e o inpaint ali produz mancha); acima disso → `Cv2.Inpaint` Telea
  **restrito ao retângulo**, com `CopyTo` só nos pixels da máscara. Os dois
  números vão no relatório.
- **Cor do papel, não branco fixo.** Num fundo cinza (fotocópia gasta) o
  preenchimento sai cinza: medido, 198 ± 12 em > 95% das amostras de fundo.
- **Texto novo com a geometria do buraco.** A inclinação e a largura saem da
  **aresta de cima do polígono** — a mesma geometria que a máscara usou para
  apagar —, e não de `OCRObject.Angle`; a linha de base é a projeção na normal
  do texto. Corpo, família e negrito vêm do `OcrStyleEstimator` da S19 (a S20
  **consome** a estimativa em vez de criar uma segunda verdade).
- **Compressão horizontal em vez de estouro.** O texto novo raramente tem a
  largura do antigo; a escala (`Tz`/`Scale`) fica limitada a 60%–140% e, fora
  disso, a região sai com **aviso legível** em vez de um borrão.
- **A mesma resolução, exigida.** O bitmap do OCR e o XObject da imagem têm de
  ter as mesmas dimensões (±1 px): com escalas diferentes a caixa do OCR erra o
  alvo por vários pixels e sobra uma fatia do caractere antigo. O planejador
  **recusa** com as **duas** dimensões na mensagem, e o editor recusa de novo
  (última linha de defesa).
- **Uma camada por página, e a antiga sai do `/Contents`.** A camada pesquisável
  da S19 passa a começar com o marcador `%PDFStudio-OCR-Layer`; ao regravar, o
  writer tira o objeto antigo da lista de `/Contents` e põe o novo. Duas regiões
  editadas na mesma página geram **uma** camada (a montagem parte do estado
  final da página). O objeto órfão **fica** no arquivo — apagá-lo exigiria
  reescrever, que o contrato proíbe.
- **Resto da imagem intacto, provado por pixel.** A imagem sai como amostras RGB
  cruas em `/FlateDecode` (sem passar por PNG), então a comparação no arquivo
  salvo é **igualdade exata**: fora da região, 0 pixels diferentes; dentro,
  > 500 pixels mudados.
- **Preview a 400%** (o número do DoD), por vizinho mais próximo — um preview
  suavizado esconderia exatamente o fantasma de 1 px que ele existe para mostrar.

### Armadilhas medidas e fechadas (com o teste que segura cada uma)

| Armadilha | Por que engana | Teste |
|---|---|---|
| **A ordem limpar-pauta × dilatar** | Dilatar **depois** de limpar a pauta a traz de volta: o texto encosta na régua (descendentes) e o kernel de 5×5 alcança duas linhas. A pauta com um buraco é tão visível quanto o fantasma | `TextoEscritoSobreAPauta_MascaraPoupaARegua` (é o **único** que pega: `run-s20.log` → `V04: PEGA por 1 teste`) |
| **Pauta reconhecida por limiar de cinza** | Erra nos dois sentidos: pauta clara de caderno fica de fora e é apagada; linha de texto em negrito entra e é poupada | `PapelPautado_*` |
| **`SKColorType.Bgra8888` é B,G,R,A** | Ler o byte 0 como vermelho troca R por azul. Já pago duas vezes no projeto (S11b, S19) | `TintaColorida_SaiNaCorCertaNoArquivo` |
| **Fixture em tons de cinza esconde a troca de canais** | Com R=G=B, trocar R por B **não muda um pixel** — o defeito passa invisível por todo teste que só use tinta preta. Achado pelo harness: a mutação de ordem de canais sobrevivia | `TintaColorida_SaiNaCorCertaNoArquivo` |
| **Fundo liso com inpaint** | Num fundo liso a propagação da borda não tem o que propagar: sobra mancha e degradezinho, visível a 200% | `FundoLiso_EscolheCorDominante_PelaMedida` |
| **Mediana × média na moldura** | Um fio de pauta ou uma sombra de carimbo que encoste na moldura desloca a média e não a mediana | `FundoCinza_PreencheComACorDoPapel_NaoComBranco` |
| **Inpaint sem recorte** | Rodar na página inteira *deveria* dar o mesmo fora da máscara — "deveria" não é prova por pixel diff | `Reconstrucao_NaoEscreveForaDaMascara` |
| **`Tr 3` sem `q`/`Q`** | O estado gráfico persiste entre content streams: sem restaurar, o texto dos streams seguintes nasce invisível | `S19CamadaPesquisavelTests` (regressão) |
| **Camada velha sobrevivendo no `/Contents`** | A busca acharia os dois valores, e o usuário não teria como saber qual está na imagem | `CamadaPesquisavel_TrocaOTexto_ENaoDeixaOAntigo` |
| **Trocar a linha por posição** | O `Id` (`p0/o12`) é a única chave estável; por posição, a linha editada sai com o texto de outra e a busca acha o valor no lugar errado | `DuasRegioesNaMesmaPagina_GeramUmaCamadaSo` |
| **XObject compartilhado (página duplicada da S15)** | Trocar os pixels trocaria também os da duplicata, e o usuário só descobriria ao imprimir | `RecusaXObjectCompartilhado_PorPadrao` / `AceitaXObjectCompartilhado_QuandoConfirmado` |

### Build, testes, mutação

- `dotnetw build PDFStudioLocal.slnx -c Release -warnaserror` → **0 avisos,
  0 erros**.
- `dotnetw test` → **994 aprovados, 0 falhas** (958 antes; **+36** da S20: 15 de
  edição, 10 de máscara, 10 de gravação — incluindo o caso de tinta colorida — e
  1 de integração com OCR real).
- Evidência em documento real (página sintética de nota fiscal, OCR de verdade):
  `PDFStudioLocal/artifacts/s20/nota-fiscal-400-antes-depois.png` mostra
  `VALOR TOTAL R$ 500,00` → `VALOR TOTAL R$ 750,00` **sem fantasma**;
  `nota-fiscal-depois.png` mostra a página inteira sem remendo visível;
  `relatorio.md` registra confiança 0,996, 7.235 px de máscara, cor dominante com
  desvio 0, sans-serif 37 px, escala horizontal 0,922, inclinação 0,463° e
  **nenhum aviso**. A busca acha `750,00` na página 0 e não acha mais `500,00`.
- Harness de mutação `artifacts/mut/run.sh s20`: **21 mutações**, uma por decisão
  da sessão (mapa de tinta, dilatação, poupança e ordem da pauta, decisão
  liso×estruturado, cor do papel, moldura da medida, guarda de tamanho da
  máscara, só-SCANNED/MIXED, tolerância de resolução, limiar de confiança,
  correlação imagem↔OCR, limite da escala horizontal, zoom do preview, ordem
  RGB, `updateLayer`, troca por `Id`, recusa de lista vazia, remoção da camada
  velha, portão inline/Form e confirmação de compartilhado). Log em
  `artifacts/mut/run-s20.log`; re-medição dos sobreviventes em
  `artifacts/mut/run-s20-fix.log` e `run-s20-v07.log`.
- **O harness achou quatro coisas — três furos de cobertura e uma equivalência —
  e as quatro estão fechadas ou declaradas:**
  1. **A região dos testes de pauta era a página inteira.** `S20Support.Tinta`
     chama de tinta todo pixel que não é branco, e a pauta é tinta: a caixa
     medida era a página, e nessa região o texto nunca chega a 2 px da régua.
     Foi assim que a mutação da **ordem limpar-pauta × dilatar** sobreviveu.
     Fechado com `S20MascaraTests.TextoEscritoSobreAPauta_MascaraPoupaARegua`
     (texto escrito **em cima** da linha, os descendentes cruzando a régua, com a
     faixa como região) — a mutação passou a ser pega.
  2. **O preenchimento com branco fixo se perdia na contagem.** Na mesma região
     degenerada, o fundo de fora já era cinza e a proporção de cinzas continuava
     alta. Fechado com `S20Support.LetraNaFaixa` (mede a tinta **escura**, não o
     "não-branco") e com a asserção de que **não há um pixel branco sequer**
     dentro da região.
  3. **A tolerância de resolução não tinha limite medido.** Com 100 px de
     tolerância os casos de teste (600×800 contra 1200×1600) continuavam
     recusados. Fechado com `Planejador_RecusaResolucaoDiferentePorPoucosPixels`
     (4 px de diferença) e `Planejador_AceitaUmPixelDeDiferenca`, que fixam o
     limite pelos dois lados.
  4. **Mutação equivalente medida e descartada:** trocar
     `corrigido.CopyTo(recorte, recorteMask)` por `CopyTo(recorte)` no fim do
     inpaint não muda um pixel — o `Cv2.Inpaint` (Telea) já devolve a entrada
     intacta fora da máscara, e `Reconstrucao_NaoEscreveForaDaMascara` comparou
     **todos** os pixels fora da máscara sem achar um só diferente. O `CopyTo`
     com máscara fica no código como garantia **estrutural** (não depende do
     comportamento do OpenCV); não é decisão observável, e o id `V07` mede a
     outra decisão da mesma função (a moldura de onde sai a cor do fundo).
  O achado do **fixture em tons de cinza escondendo a troca de canais** (V15) já
  tinha sido fechado **antes** do run, com o teste de tinta vermelha — o run
  confirmou: V15 pega por `TintaColorida_SaiNaCorCertaNoArquivo`.

### Pendências que vão para a próxima janela

1. **A edição de região não está na interface.** Toda a cadeia está no Core/
   `ScannedEdit` e provada por teste, mas **nenhuma janela do WPF chama
   `ScannedRegionEditor.Edit`**. Falta a fiação: modo "editar texto da imagem",
   preview antes/depois na tela, painel de fonte/cor/corpo e o `Aplicar`.
2. **O arquivo cresce ao salvar um scan.** A imagem nova entra como amostras
   cruas em `/FlateDecode`; num scan de 2500×3300 isso é dezenas de MB por
   edição. Não é defeito (é o preço de "resto intacto" por igualdade exata), mas
   é uma decisão a revisitar (S24, compressão).
3. **Texto sublinhado é tratado como pauta.** O sublinhado tem exatamente a
   geometria de uma régua (traço contínuo cobrindo a região) e sobrevive à
   edição. Declarado no código e aqui.
4. **A ponte Skia↔OpenCV está duplicada** com a da S19
   (`PDFStudio.OCR.SkiaInterop`): as duas fazem a mesma conversão, e unificá-las
   exigiria um projeto comum. Dívida registrada, não problema desta sessão.
5. **§25–§27 do mapa não existem** (S17, S18, S19) — ver a nota de numeração
   acima.
6. **O harness de mutação não está versionado.** `PDFStudioLocal/artifacts/mut/`
   (o `apply.py` com as âncoras de todas as sessões, o `run.sh`, o `state.py` e
   os logs) está sob o `artifacts/` ignorado pelo git: `git ls-files` devolve
   vazio. Um clone limpo apaga a ferramenta que o DoD de toda sessão exige. A
   correção (mover para `tools/mut/` ou abrir a exceção `!artifacts/mut/` no
   `.gitignore`) mexe na política de artefatos do projeto e por isso **não** foi
   feita nesta janela — está em `SESSOES/PENDENCIAS.md`.

### Revisão (2026-09-17) — `APROVADO COM RESSALVAS`

`SESSOES/REVISAO_S20.md`. A revisão reproduziu o build (0 avisos/0 erros), a
suíte (994 verdes, 36 da S20) e leu a evidência visual; os 6 itens do DoD foram
marcados no arquivo da sessão. **Um buraco real foi medido por sonda
descartável**, fora do repositório: o portão do planejador confere **dimensão**,
e dimensão não diz nada sobre **orientação**. Numa página com `/Rotate`, o
bitmap do PDFium é a vista **exibida** e o XObject está no espaço do
**conteúdo** — gravando o próprio bitmap renderizado de volta como XObject, sem
editar nada, o resultado sai **100,00 % igual ao giro de 180°** (controle
`/Rotate 0`: 100,00 % idêntico). O caso `/Rotate 90/270` com imagem não quadrada
é recusado **por acidente** de dimensão; com imagem **quadrada**, passa e sai
girado 90°. O prefixo do arquivo continua byte-idêntico em todos os casos: **não
é defeito do gravador**, é do espaço de coordenadas. Mesma causa raiz atinge a
camada pesquisável, herdada da S19 (o `FromOcr` só inverte o Y). Correção como
**S20a**, antes de fiar a interface — `PENDENCIAS.md`. Duas imprecisões deste
mapa foram corrigidas pela revisão: o teste que segura a armadilha da ordem
limpar-pauta × dilatar é `TextoEscritoSobreAPauta_MascaraPoupaARegua` (o
`run-s20.log` mostra `V04: PEGA por 1 teste`), e a frase sobre o Core não usar
Skia ganhou a precisão devida (o `Core.csproj` referencia `SkiaSharp` desde a
S11).

### S20a (2026-09-17) — a ressalva R1 fechada: página com `/Rotate` é **recusada**

`SESSOES/S20a_Correcao_Rotate.md`. Sessão de **correção de revisão** (o padrão da
S03a: "nada de feature nova, só endurecer o que já existe"), tam. P, um commit.
O que ela entrega é **um portão** — e o portão certo.

**O que estava errado.** `ScannedEditPlanner.Plan` aceitava a página quando as
**dimensões** do bitmap reconhecido batiam com as da imagem. Dimensão é condição
**necessária** para "as duas são a mesma grade de amostras" e **não** é
suficiente: não diz nada sobre **orientação**. O bitmap do PDFium é a vista
**exibida** (rotação aplicada) e o XObject está no espaço do **conteúdo**.

**O que mudou.** `Plan` ganhou um quarto parâmetro, `int pageRotation`
(**obrigatório**, não opcional — ver abaixo), e recusa qualquer valor diferente
de zero **antes** do casamento de imagem, com o número na mensagem.

**As duas decisões de desenho, e por que.**

1. **Recusar, não converter.** Levar a região e a máscara do espaço exibido para
   o do XObject é possível (a rotação é múltipla de 90°, então é rotação de grade
   por pixel, sem reamostragem), mas é *feature*: passa a aceitar uma classe de
   documento que hoje é recusada, e a **camada pesquisável da S19** precisaria de
   `Tm` — `SearchableTextLine` só sabe representar texto horizontal. O que não
   podia continuar era o meio-termo: aceitar e **corromper o arquivo do usuário
   em silêncio**. O resto ficou em `PENDENCIAS.md` como dívida explícita.
2. **Parâmetro obrigatório.** Um `pageRotation = 0` com padrão seria um portão
   que o próximo chamador esquece em silêncio — foi exatamente assim que o
   defeito nasceu (a dimensão era "boa o bastante" e ninguém perguntou pela
   orientação). Obrigatório faz o compilador cobrar a decisão de cada chamador.

**O portão vem antes do casamento de imagem**, e isso é observável: com
`/Rotate 90` e imagem retangular a comparação de dimensão **também** recusa, mas
com a mensagem errada (manda renderizar na resolução da imagem, que já estava
certa); com imagem **quadrada** ela **não** recusa. O teste novo fixa os dois.

**Medição que sustentou o desenho** (sonda descartável `%TEMP%\s20rot\ctm`, fora
do repositório — o achado vira teste, não sonda paralela):

| | `/Rotate 0` | `/Rotate 90` | `/Rotate 180` |
|---|---|---|---|
| `ImageObject.Ctm` | `[300 0 0 400 0 0]` | **igual** | **igual** |
| `ImageObject.BoundingBox` | 300×400 | 400×300 | **300×400** |
| `PageModel.Rotation` | 0 | 90 | 180 |

Duas consequências que valem para quem vier depois: **`ImageObject.Ctm` não
carrega o `/Rotate`** (o comentário do campo diz que carrega — está errado, ver
`PENDENCIAS.md`), e **`BoundingBox` dá a mesma caixa** com `/Rotate 0` e
`/Rotate 180` — ou seja, **nenhum** par de caixas do `ImageObject` distingue 180
de 0. É por isso que o portão por dimensão deixava o caso **mais grave** passar, e
é por isso que a rotação **tem** de vir de `PageModel.Rotation`.

**Verificação.** Build `-warnaserror` 0/0; suíte **1002 aprovados, 0 falhas**
(994 + 8); harness de mutação `s20a` com **três mutações, nenhuma sobrevivente** —
`R01` (desliga o portão) e `R02` (tira o número da mensagem) pegas por 5 testes
cada, e `R03` (**inverte** o portão: recusa o que não tem rotação) pega por **36**
— que é a prova de que o controle tem dente, porque "recusar sempre" passaria nos
testes do achado. Restauração byte-idêntica (`md5` igual) e verificação final com
`build --no-incremental` + suíte completa. A evidência em **arquivo real** fecha a
fiação: PDF de verdade com imagem **e** `/Rotate 180` (o corpus não tem nenhum —
gap da S14c) → `PageModel.Rotation == 180` → o planejador recusa com esse número;
o mesmo scan sem `/Rotate`, no mesmo teste, é aceito.

**A medição do achado virou teste, não sonda paralela** (era o pedido registrado
em `PENDENCIAS.md`): gravar a própria grade exibida de volta como XObject — que é
o que o caminho sem portão faz — e comparar com o giro de 180° e com o original.
Medido nesta fixture: **100,0000 %** igual ao giro (exato, os 480 000 pixels) e
**65,0000 %** igual ao original. O prefixo do arquivo continua byte-idêntico.

> **Armadilha de medição que este teste pagou para descobrir.** A primeira versão
> usava a página das outras classes (`S20Support.Desenhar`, quase toda branca com
> uma linha de texto) e **passava sem medir nada**: girar 180° uma página branca
> dá outra página branca — **99,42 %** dos pixels batiam com o original e as duas
> asserções eram satisfeitas por vacuidade. Comparar orientação exige imagem que
> **mude** quando girada: a fixture passou a ser o padrão assimétrico da sonda da
> revisão (barra no topo + blocos em cantos opostos).

**O que ficou de fora, de propósito.** O tratamento completo (aceitar a página
girada): grade de amostras na gravação, `Tm` na camada pesquisável da S19 e teste
de identidade por rotação. Registrado em `PENDENCIAS.md` — é *feature*, não
correção.

### O que essa sessão **da** à Fase 6

Fecha a Fase 5: com a S20, o produto **edita** o que a S18 limpou e a S19
reconheceu. As duas peças reaproveitáveis fora desta sessão são o
`TextMaskBuilder`/`BackgroundReconstructor` (qualquer coisa que precise apagar
tinta preservando o fundo: remover carimbo, assinatura, marca d'água) e o
marcador `%PDFStudio-OCR-Layer` com a substituição de `/Contents` — que é o
padrão para **qualquer** camada que precise ser trocada sem reescrever o
arquivo. A S21 (Layout Engine + DOCX) pode usar a mesma ponte de geometria
(polígono → eixos do texto) para saber o que é linha, e não parágrafo.

---

## 26. S21 — Layout Engine e exportação DOCX: **ENTREGUE** (abre a Fase 6)

PDF → DOCX **editável de verdade**: parágrafos com negrito e itálico, títulos,
tabela que vira tabela do Word, imagens embutidas na posição aproximada, quebras
de página, cabeçalho/rodapé como partes do pacote, margens e tamanho de página do
original — tudo lido do PDF, sem passar por imagem.

### A decisão de design que organizou a sessão: dois projetos-folha, um que **lê** e um que **escreve**

A sessão tem duas metades que não se tocam: reconstruir a **estrutura** de leitura
a partir do `PageModel` e gravar o **pacote** OOXML. Cada uma ganhou o seu
projeto-folha, pelo mesmo motivo da S18/S19/S20 — a dependência pesada não pode
vazar para o `Core`:

| Projeto | Namespace | Papel | Dependência que ele existe para isolar |
|---|---|---|---|
| `PDFStudio.LayoutEngine` | **`PDFStudio.Layout`** | leitura: colunas, linhas, parágrafos, títulos, faixas, tabelas, imagens | nenhuma nova — só o modelo |
| `PDFStudio.Office` | `PDFStudio.Office` | escrita: o pacote `.docx` | `DocumentFormat.OpenXml` **3.3.0** (MIT) |

**Por que o namespace não é o nome do projeto.** Já existe a **classe**
`PDFStudio.Core.Editing.LayoutEngine` (S14). Um namespace `PDFStudio.LayoutEngine`
é membro de `PDFStudio` e é resolvido **antes** dos `using` da unidade de
compilação — dentro de qualquer namespace que comece com `PDFStudio`, o nome
`LayoutEngine` passaria a significar o *namespace*, e o tipo deixaria de ser
achado. Medido: **14 erros `CS0234` em código que a sessão não tocou**. O
precedente é o da S18 (`PDFStudio.ImageEngine` → namespace `PDFStudio.Imaging`);
aqui o namespace é `PDFStudio.Layout` e o projeto mantém o nome.

### Os três defeitos reais que a sessão encontrou

Nenhum deles aparecia no código por inspeção — os três saíram de **medir** o
resultado, e cada um virou um teste.

**1. A folga de uma linha quebrada é uma PALAVRA, não um número fixo.** A regra
"a linha continua no mesmo parágrafo se a folga até a margem direita não passa de
um corpo" é verdadeira só em texto **justificado**. Em texto **alinhado à
esquerda** a folga é a largura da palavra que não coube. Medido no
`real-04-word-2paginas`: **3 dos 16 parágrafos** do Word saíam partidos em dois,
com folgas de **13,6 pt** e **24,5 pt** (o limiar era 12 pt). O caso que fechou o
diagnóstico foi o parágrafo da linha 18: aresta direita **464,17**, medida do
corpo **85,75 … 502,08** (largura **416,33**), folga **39,60 pt** — a regra antiga
dizia "não quebrou" e abria parágrafo novo. O limiar passou a ser **fração da
medida** (`WrappedLineFillRatio`, 0,85 — que **já existia em `LayoutOptions` e
nunca era lido**): preenchido **378,42** contra o limite **353,88** → quebrou. O
resultado no `real-04` foi de **19 para 15 blocos**, que é o número certo (os 16
parágrafos do Word menos a fronteira invisível, abaixo). A medida do corpo vem de
**duas bordas robustas** — percentil 80 das arestas direitas e **percentil 20**
das esquerdas —, e não do mínimo/máximo, que uma linha centralizada ou um recuo
arrastaria.

**2. A ordem dos filhos do OOXML é uma SEQUÊNCIA, e o SDK não reordena.**
`w:rPr` exige `rStyle, rFonts, b, bCs, i, iCs, …, color, …, sz, szCs`. A ordem
"natural de leitura" (tamanho antes da cor) grava um arquivo **inválido**: o
`OpenXmlValidator` acusou **236 erros** no `real-01` (`unexpected child element
'color'`) e o Word ofereceria **reparar** o documento. Corrigido para
`rFonts → b → i → color → sz`, com o comentário dizendo que a ordem é do schema.

**3. O mesmo vale para `w:tblBorders`** — `top, left, bottom, right, insideH,
insideV`. "Baixo antes da esquerda" é a ordem em que se desenha uma caixa, e é a
ordem errada no arquivo. Corrigido, e `BordasDaTabela_SaemNaOrdemDoSchema` pina.

### O que ficou pronto (medido)

- **Ordem de leitura por coluna → linha → x**, com a linha **dividida por
  trecho** entre as colunas. A junção por linha de base atravessa o corredor e
  transforma "fim da coluna da esquerda + início da direita" numa linha só, cuja
  caixa começa na margem esquerda — atribuí-la pelo `Box.Left` mandaria **todo** o
  texto para a coluna 0. Era o "texto embolado" do DoD, medido na fixture
  `S21.TwoColumns`. A detecção de colunas mede **trechos**, não linhas, e o
  portão é em número de **segmentos** (`MinLinesPerColumn * 2`), não em linhas.
- **Tabela antes de coluna.** Uma tabela de 3 colunas *é*, geometricamente, uma
  página de 3 colunas — detectar coluna primeiro transformaria a tabela em três
  colunas de texto. O `TableDetector` roda antes e consome a lacuna entre objetos
  (`CellGapFactor`); as células são cortadas com o **mesmo** `SpanTrimmer` dos
  parágrafos (uma regra de corte, um lugar).
- **Agrupamento de linhas em parágrafos** por continuação: recuo, alinhamento
  (bloco centralizado é **um** parágrafo, não um por linha) e pontuação final.
  O estilo dominante da linha é o do trecho com **mais caracteres**, não o do
  primeiro objeto nem o da maioria dos objetos — o Chromium emite um objeto por
  glifo, e contar objetos daria o mesmo peso a uma letra e a uma palavra.
- **Títulos** por corpo relativo ao corpo do texto (`HeadingSizeFactor`), com
  `NestingLevel` para o segundo nível.
- **Cabeçalho e rodapé** por faixa **repetida**, com a chave normalizando dígitos
  para `#` — "Página 1 de 3" e "Página 2 de 3" são o mesmo rodapé. O que não se
  repete **não** vira cabeçalho: com uma página só, a faixa do topo é corpo.
- **Dois modos.** `Editável` (padrão) e `Fidelidade`, e o segundo **não é código
  morto**: a decisão reusa o `PageClassifier` da S08 e a imagem de fundo sai pelo
  PDFium a 150 dpi, composta sobre branco antes do PNG.
- **Relatório de confiança** ao final: contagem de páginas, blocos, parágrafos,
  títulos, tabelas, imagens, cabeçalhos/rodapés e quantos caíram em Fidelidade.
- **Unidades do OOXML:** twip (1/20 pt) para página e margem, **meio-ponto** para
  corpo de fonte, **EMU** (914 400/pol = 12 700/pt) para imagem. Medido:
  100 × 50 pt → `cx = 1 270 000`, `cy = 635 000`.

### A prova fora do teste: o Word de verdade

Os 26 DOCX exportados foram **abertos no Word 16.0 por COM**
(`artifacts/analysis/s21/word-com.ps1`): **0 falhas de 26**, com contagens
coerentes com o PDF de origem (`real-03` → tabela de 13 linhas, `hard-11` → 2
páginas e 1 figura). É a linha do DoD "abrir sem erro de reparo" medida onde ela
importa — o validador de schema diz que o arquivo é válido, o Word diz que ele
**abre**.

### O golden que não podia ser instável

Três amostras versionadas em `tests/golden/docx/` (`real-04-word-2paginas`,
`hard-14-tabela-grade`, `hard-08-imagens-inline-xobject`), comparadas por
`word/document.xml`. **O `rId` de uma parte de imagem é gerado ALEATORIAMENTE
pelo SDK** — `Rd76411817062483c` numa execução e `R35f618cb0fc34a84` na seguinte,
medido. O golden normaliza **exatamente** esse atributo (`r:(embed|id|link)="R…"`)
e mais nada; e há um teste de guarda
(`Golden_ContemAsMarcasEstruturais`) para que a normalização não possa ser
ampliada até mascarar o que o golden existe para comparar. Um teste separado
prova que a gravação é **determinística** fora do `rId`, e outro que o XML não
carrega caminho absoluto da máquina de quem gravou.

### O harness de mutação: 19 mutações, e quatro que não mediam nada

`L01`–`L10` na leitura de layout, `F01`–`F09` na escrita do DOCX. Primeira
passada: **17 PEGA, 2 SOBREVIVEU, 2 NÃO-COMPILOU**. As quatro foram corrigidas —
e nenhuma delas era lacuna de teste:

| Id | O que o relatório dizia | O que era, de fato |
|---|---|---|
| `L03` | SOBREVIVEU | **Lacuna de teste real.** O teste existente punha o trecho **longo primeiro**, e nessa ordem "o do trecho com mais caracteres" e "o do primeiro trecho" dão a mesma resposta — passava por acidente. Teste novo com o negrito primeiro **e em três objetos**: PEGA. |
| `F05` | SOBREVIVEU | **Mutante equivalente.** `914400.0 / 72.0` trocado por `12700.0` é o **mesmo número** (914400/72 = 12700 exato). Nenhum teste poderia matá-lo. Reancorado para a unidade errada que interessa (twip no lugar de EMU): PEGA por 2. |
| `L09` | NÃO-COMPILOU | Erro de digitação na mutação: `ch` onde a variável do `foreach` é `c` (`CS0103`). Corrigido para `c`: PEGA por 4. |
| `F06` | NÃO-COMPILOU | `var id = 1u;` deixava o campo sem uso (`CS0414` sob `-warnaserror`). Reancorado para "lê o campo sem incrementar": PEGA por 2. |

**19 de 19 letais** depois da correção, com a árvore restaurada byte-idêntica
(`md5` conferido). A lição ficou escrita no cabeçalho do `artifacts/mut/apply.py`:
o `state.py` confere a **âncora**, não a **aritmética** — mutante equivalente é
invisível para o pre-flight e aparece no relatório disfarçado de "falta teste".

### O que ficou de fora, de propósito

Registrado em `PENDENCIAS.md`, não como defeito mas como limite medido: **o corpus
não tem amostra multicoluna** (a detecção foi provada com fixture escrita pelo
mesmo autor); **tabela desenhada num único `TJ` com kerning não é reconhecida**
(`hard-06`: cortar célula dentro do `TJ` exige medir os deslocamentos internos,
que o modelo da S07 não guarda — é trabalho da S22); **cabeçalho de tabela não é
marcado** (`real-01`), porque decidir *qual* linha é cabeçalho precisaria de uma
tabela que atravessasse duas páginas; **a caixa do PDF é TINTA, não avanço**
(`:` mede 1,56 pt de caixa para 6,6 pt de avanço, e declarar `/Widths` não muda
isso — varridas as 109 linhas do corpus, **zero** espaços espúrios, então o caso
só existe na fixture); e **a fronteira de parágrafo pode ser invisível** — no
`real-04` o "O" do parágrafo seguinte ficou no fim da linha anterior com a
**mesma** lacuna vertical de dentro do parágrafo (16,9 pt contra 17,0 pt). Este
último não é limiar mal ajustado: é ausência de informação no arquivo.

### O que essa sessão **dá** à Fase 6

A Fase 6 é exportação, e a S21 construiu a metade que **lê estrutura**: o
`PDFStudio.Layout` entrega colunas, parágrafos, títulos, tabelas e imagens como
um modelo, e a S22 (XLSX) e a S23 (PPTX) **consomem** esse modelo em vez de
reanalisar o PDF — a tabela que a S22 precisa exportar é a mesma que o
`TableDetector` já achou. O `PDFStudio.Office` é o molde do gravador: o
`WordExporter` mostra como montar o pacote, validar o schema e provar a abertura
no aplicativo de verdade, e o `s21probe` (exportar o corpus inteiro, validar,
guardar o XML) é a sonda que a S22 e a S23 herdam. Fica também a lição de
**unidade**: twip, meio-ponto e EMU convivem no mesmo arquivo e trocar dois deles
não dá erro de compilação nem de schema — dá um documento que abre errado.

---

## 27. Revisão da S19 — RapidOCR e camada pesquisável (2026-09-17)

`SESSOES/REVISAO_S19.md` · commit revisado `036cd79` · **`APROVADO COM RESSALVAS`**.

**Reproduzido nesta janela:** build `-c Release -warnaserror` 0 avisos / 0 erros;
suíte **1097 aprovados, 0 falhas**; filtro `~OCR` **40 aprovados** (47 s); log de
mutação **inspecionado, não re-executado** (18 ids, todos letais, `RESTAURACAO:
identica`).

**Escopo — auditado por comando:** os **8 arquivos de teste são novos** (nenhum
teste pré-existente alterado) e o `.csproj` de teste ganhou 1 linha.
`IncrementalPatchWriter.cs` (arquivo da **S12**) recebeu **+125 / −0** — é
**extensão pura** (`ApplySearchableLayer` anexado, reusando os helpers privados),
**não** refatoração; o contrato §6.2 foi respeitado.

**O que está bom:** a regra de ouro está provada **por bytes**
(`CamadaNaoReescreveOPdf_PrefixoByteIdentico`); o teste de busca não pode passar
por vacuidade (o "scan" de entrada **não tem texto**); a invisibilidade é medida
no arquivo (`3 Tr` + `/BaseFont /Helvetica`); e o **leg de mutação é o melhor do
projeto** — 18 mutações com três sobreviventes triadas em **2 furos reais de
cobertura** (consertados com um `MotorFalso`, porque a garantia é do `OcrBatch` e
não do motor) e **1 mutante equivalente** (`RGBA2RGB` ≡ `BGRA2BGR`: os dois "larga
o alfa"). Dois furos foram achados **ao escrever** as mutações, entre eles o
clássico do texto invisível: nada olhava a **posição** da linha da camada, então
remover a inversão do Y deixava "a busca achou" verde com o destaque no pé da
página.

**Ressalvas:** **R1 (ALTO)** — a sessão **nunca rodou em documento real** e **não
gerou evidência visual**: `grep` por `corpus`/`hard-11` nos testes de OCR devolve
zero, `artifacts/analysis/s19/` não existe, e o `hard-11-scan-com-camada-ocr.pdf`
(imagem em **91,6%** da página, feito para esta fase) passou ao largo — a
confiança **0,993** é de página sintética limpa, sem ruído de scanner.
**R2 (MÉDIO)** — a linha do DoD "funciona offline" nunca foi executada nem
registrada; a revisão provou-a por varredura (nenhum `HttpClient`/`System.Net`/
`Socket` em `src/`). **R3 (MÉDIO)** — "erro < 3 px" foi medido **centro a centro**,
não na borda (correto, e o teste explica; mas a redação do DoD engana).
**R4–R6 (BAIXO)** — LF→CRLF no `MAPA_ESTADO.md` (2115 linhas de diff por 1
caractere de controle), contagem 957 × 958 divergente, harness fora do git.

**Proposta:** ~~sessão curta **`S19a`** — rodar o `hard-11` ponta a ponta~~ —
**executada em 2026-09-17** (ver §28), com uma correção importante: **a proposta
original desta revisão estava errada.** O `hard-11` não tem texto na imagem (o
gerador cria um XObject de 8×8 px cinza; o único texto visível é um rodapé de
8 pt), então **o R1 ficou bloqueado** e virou pedido ao usuário em
`SESSOES/BLOQUEIOS.md`. A **S19a** entregou a **R2** (guarda de rede) e a **R3**
(redação do DoD). Registrado em `SESSOES/PENDENCIAS.md`. **Nenhum arquivo de
código, teste ou golden foi tocado pela revisão.**

---


## 28. S19a — correções da revisão S19 (2026-09-17)

`SESSOES/S19a_Correcoes_Revisao.md` · tam. P · **entregue**.

**Build** `-c Release -warnaserror` 0 avisos / 0 erros · **suíte 1107 aprovados,
0 falhas** (1097 antes; +10 da guarda nova).

**R2 entregue — a guarda de rede.** `tests/unit/PDFStudio.Tests.Unit/Contract/
ContractSemRedeTests.cs` varre `src/**/*.cs` (209 arquivos, 12 projetos, sem
`bin/`/`obj/`) recusando `HttpClient`, `System.Net`, `WebRequest`, `WebClient`,
`TcpClient`, `UdpClient`, `SmtpClient` e `Dns.GetHost`. O contrato §5 proíbe
chamada de rede no núcleo; até aqui **nada** verificava isso — a própria revisão
precisou provar por `grep` manual que a linha "funciona offline" era verdadeira,
e a prova morria ali.

Três camadas de prova, porque o defeito clássico de uma varredura é passar sem
medir:

- **Dente** — injetar `using System.Net.Http;` num arquivo de `src/` deixa o teste
  vermelho com arquivo e linha (`SearchableTextLayer.cs:2 [System.Net]`).
  Verificado e **revertido** (`git status` limpo no arquivo).
- **Controle do mecanismo** — entrada sintética conhecida (`new HttpClient()` →
  `HttpClient`) e código limpo que não pode acusar. A primeira versão desta guarda
  provava apenas que a varredura *leu* arquivos; isso não prova que o casamento
  funciona, e uma lista `Proibidos` esvaziada por engano deixaria o teste verde
  para sempre.
- **Guarda de vacuidade** — ≥ 150 arquivos e ≥ 10 projetos varridos.

**Limite declarado:** é varredura de **tokens no fonte**, não análise de fluxo.
Chamada montada por reflexão ou escondida numa dependência NuGet passa por ela.

**R1 bloqueada — e a proposta da revisão estava errada.** A revisão mandou rodar
o OCR no `hard-11-scan-com-camada-ocr.pdf`. Verificado **antes de executar**: o
`hard-11` não tem texto na imagem — `make-hard-samples.ps1:592-602` gera um
XObject de **8×8 pixels** (`0xE0 + (($i * 7) % 0x20)`, xadrez cinza, 64 bytes) e o
único texto visível da página é um rodapé de **8 pt**. Levantados os 25 arquivos
do corpus: **nenhum** serve de entrada para OCR (os 4 `real-*` são digitais, a
S14b mediu zero imagens neles; os `hard-*` são sintéticos). Registrado em
`SESSOES/BLOQUEIOS.md` com o pedido exato ao usuário. Gerar mais uma amostra
sintética **agravaria** a lacuna: o defeito é que a fixture é escrita por quem
escreveu o detector.

**R3 entregue** — a redação da linha 2 do DoD da S19 dizia "erro < 3 px" (erro de
**borda**); passou a dizer "centro da caixa a menos de 3 px do centro da tinta, e
a caixa cobrindo a tinta", que é o que foi medido.

**De fora:** R4 (`.gitattributes` — política de repositório, decisão do usuário),
R5 (contagem 957 × 958 — exige reconstruir o commit `036cd79`), R6 (versionar
`artifacts/mut/` — decisão do usuário).

---


## 29. S22 — tabelas e exportação XLSX: **ENTREGUE** (fecha a Fase 6)

`SESSOES/S22_Tabelas_XLSX.md` · tam. G · **entregue** (commit `ac64277`) ·
revisado em 2026-09-18 (`SESSOES/REVISAO_S22.md`, **APROVADO COM RESSALVAS**) e
fechado em seguida pela sessão curta `S22a`.

### A decisão que evitou duplicar a S21

O `INDICE.md` pós-S21 estabeleceu que a S22 **consome** a `LayoutTable` que o
`TableDetector` da S21 já produziu, em vez de reanalisar o PDF. Por isso o
`PDFStudio.Tables` entregue aqui é um **`TableConverter`**, não um redetector:
ele decide o *tipo* de cada célula, o cabeçalho e as mesclagens a partir do
modelo existente. "Uma tabela, uma fonte de verdade."

| Projeto | Papel | Dependência que ele existe para isolar |
|---|---|---|
| `PDFStudio.Tables` | leitura: tipo por coluna, cabeçalho, mesclagens | nenhuma nova — só o modelo |
| `PDFStudio.Office` (`ExcelExporter`) | escrita: o pacote `.xlsx` | `DocumentFormat.OpenXml` (a mesma da S21) |

### O que ficou pronto (medido)

- **Inferência por COLUNA** (moeda → percentual → data → número → texto), com
  pt-BR de verdade (`1.250,00` = 1250,00). É decisão consciente e documentada,
  não defeito: uma coluna com um texto solto no meio continua numérica (R6 da
  revisão).
- **Valor tipado, não string.** `CellValues.Number` com `double` — é o que faz a
  soma funcionar no Excel. Junto com ele, quatro formatos nativos: **164**
  (`#,##0.00`), **165** (`"R$" #,##0.00`), **10** (percentual) e **14** (data),
  cada um num `CellFormat` com `ApplyNumberFormat`.
- **Sem tabela → aviso e nenhum arquivo.** O caminho "não há tabela" devolve
  `Success = false` e a mensagem `"Nenhuma tabela foi detectada no PDF; nenhum
  arquivo XLSX foi gerado."` em vez de gravar uma planilha vazia — um XLSX em
  branco é pior que um erro, porque parece sucesso.
- **Uma folha por tabela**, com `MergeContinuations` reunindo a continuação de
  quebra de página (mesma largura de coluna) numa só folha, ignorando o
  cabeçalho repetido.
- **Cabeçalho em negrito** (estilo 1, `FontId = 1`). O corpo sai **sem**
  `StyleIndex`: escrever um `0` explícito engordaria o XML sem mudar nada, e o
  teste novo afirma a **ausência** de propósito.

### O que a revisão encontrou

O código passou; **a verificação é que estava incompleta**. Os três achados:

- **R1 (ALTO) — a S22 era a única sessão da Fase 6 sem leg de mutação.**
  `run.sh` tinha `s14b…s26` e **não tinha `s22`**; não existia `run-s22.log`. O
  custo estava localizado: os quatro `NumberFormatId` acima são **declarações
  que nenhum teste afirmava** — as únicas asserções de `StyleIndex` nos 15 testes
  eram `Assert.Equal(1u, a1.Style)` (o negrito do cabeçalho), duas vezes. Trocar
  164↔165, tirar `ApplyNumberFormat` ou apontar a data para o formato 164
  **sobrevivia**.
- **R2 (MÉDIO) — nenhuma evidência em disco.** `artifacts/analysis/s22/` não
  existia e não havia um único `.xlsx` em `artifacts/`; os XLSX dos testes iam
  para `%TEMP%` e eram esquecidos.
- **R3 (MÉDIO) — o relatório dizia 16 testes onde há 15.** O
  `S22TableConverterTests.cs` foi tocado **só** pelo commit `ac64277` e já tinha
  **9** `[Fact]` no próprio commit: o "10" nunca foi verdade. Corrigido no
  arquivo da sessão (9 + 6 = 15).

### O fechamento: S22a (2026-09-18)

`SESSOES/S22a_Mutacao_Evidencia.md` · tam. P · **entregue**. **Nenhum arquivo C#
de produção mudou** — o diff só acrescenta dois arquivos de teste.

**Build** `-c Release -warnaserror` 0/0 · **suíte 1297 aprovados, 0 falhas**
(1291 antes; +6: cinco de formato e um de evidência) · filtro `~S22` **21**
(era 15).

**Mutação — 10 âncoras, 10 mortas** (`artifacts/mut/run-s22.log`), e o relatório
nomeia **qual** teste pegou cada uma: Q01/Q02/Q04 (moeda) e Q03 (data) morrem
pelos testes **novos**; Q05 (negrito) por 3, Q06 (mesclagem) por 1, Q07 (portão
"sem tabela") por 1, Q08 (`MergeContinuations`) por 1, Q09 (precedência
moeda × percentual) por 5, Q10 (guarda de célula vazia do cabeçalho) por 16.
`RESTAURACAO: identica (nenhum byte mudou)` nos dois md5, com
`build --no-incremental` + suíte completa no fim. **Nenhum mutante precisou ser
reescrito.**

**Evidência** em `artifacts/analysis/s22/` (gitignored, de propósito):
`real-03-excel.xlsx` (2578 B, `estilosUsados=[1,2]`), `tabela-40-linhas.xlsx`
(3292 B, `estilosUsados=[1,2,3,5]`) e o `export.txt`. O `real-03` entra pelo
caminho de produção inteiro (`PdfAnalyzer` → `LayoutEngine` → `ExcelExporter`).

**Armadilha medida:** o teste de evidência casa o filtro `~S22`, então **cada
mutante regrava** o diretório — com o Q01 aplicado o `export.txt` chegou a
mostrar `[1,2,5]` e 3227 B. Não é contaminação (o passo final do harness roda a
suíte completa **depois** de restaurar e regrava a evidência correta), mas é uma
regra geral: **um teste que escreve artefato é reescrito por todo mutante que o
filtro alcança** — quem lê o diretório antes do fim do harness lê a saída do
último mutante.

---


## 30. S23 — exportação PPTX: **ENTREGUE** (fecha a Fase 6)

`SESSOES/S23_Export_PPTX.md` · tam. M · **entregue** · revisado em 2026-09-18
(`SESSOES/REVISAO_S23.md`, **APROVADO COM RESSALVAS**) e fechado em seguida pela
sessão curta `S23a`.

### O que ficou pronto

Cada página do PDF vira um slide, em dois modos:

- **Editável.** Texto, imagem e tabela viram elementos independentes posicionados
  pela geometria detectada na S21 — dá para clicar, selecionar e editar. Nada de
  "página vira uma foto": é o que o `Não fazer` da sessão proíbe, e agora o
  **negativo tem teste** (sem fundo, sem `<a:blip>`, sem parte de imagem — e a
  fonte de imagem é passada de propósito para provar que o caminho editável
  **não pergunta** por ela).
- **Fidelidade.** A página rasterizada entra como **fundo** do slide e só os
  elementos de alta confiança ficam editáveis por cima. **Sem fonte de render o
  modo degrada, não mente**: cai para texto e o relatório avisa. Um slide em
  branco no lugar do scan seria pior que o texto ruim.
- **Proporção:** página deitada → 16:9, em pé → 4:3, com o conteúdo escalado e
  centralizado. **EMU**: 1 pt = 12 700 EMU.
- **Tabela** vira `GraphicFrame` com `GraphicData` de tabela.

**Hiperlinks não são preservados** e isso é uma limitação declarada, não um
esquecimento: o `LayoutDocument` não expõe âncoras de link (`PENDENCIAS.md`,
S21→S23).

### O que a revisão encontrou (e a S23a fechou)

O código passou; **a verificação é que estava incompleta**. A S23 tinha 7 testes,
todos lendo o pacote gravado com o SDK — o que é correto —, mas **todos** partiam
de uma fixture sintética: `grep -c "corpus\|CorpusPath"` no arquivo dela devolvia
**0**. A S21 versionou o `real-04` e a S22 roda o `real-03`; a S23 era a única das
três exportações sem documento real. Somado a isso:

- **Nenhum leg de mutação** (`run.sh` sem `s23`, zero `run-s23.log`) — e o custo
  estava localizado: os dois testes de proporção afirmavam **só `Cx`** (12 192 000
  e 9 144 000 EMU) e **nunca `Cy`** — 2 ocorrências de `Cx` e **0** de `Cy` no
  arquivo inteiro. Trocar os eixos, ou fixar a proporção, **sobrevivia**.
- **O modo Fidelidade nunca executou a implementação de produção.** O único teste
  dele injetava um `FakePageImageSource` com um PNG vermelho de 64×64; o
  `PdfiumPageImageSource` **não era usado por nenhum teste**.
- **"Abre no PowerPoint/LibreOffice" provado só pelo SDK** — o `OpenXmlValidator`
  prova que o pacote é válido, não que um programa o abre.
- **Nenhuma evidência em disco** e a tabela não era conferida por dentro (só a
  existência do `GraphicFrame`).

### O fechamento: S23a (2026-09-18)

`SESSOES/S23a_Corpus_ImagemReal.md` · tam. P · **entregue**. **Nenhum arquivo C#
de produção mudou** — o diff só acrescenta dois arquivos de teste.

**Build** `-c Release -warnaserror` 0/0 · **suíte 1307 aprovados, 0 falhas**
(1297 antes; +10) · filtro `~S23` **17** (era 7).

**Mutação — 11 âncoras, 11 mortas** (`artifacts/mut/run-s23.log` +
`run-s23-fix.log`). O `R05` **não compilou** na primeira rodada: a âncora trocava
`_pages is not null` por `_pages is null`, e o compilador passava a enxergar a
desreferência seguinte como possível nula (`CS8602`) — sob `-warnaserror` isso é
erro de build, ou seja, **o mutante não media nada**. Ele foi **reescrito** (a
fonte passa a ser consultada numa página inexistente) e morreu pelo teste de
fidelidade. O md5 `b91c160c…` idêntico nas duas execuções é o que prova que a
correção foi **no mutante, não no código** — sem essa nota os dois casos são
indistinguíveis (a lição da revisão da S21).

**Evidência** em `artifacts/analysis/s23/`: o PPTX editável (6008 B, 3 slides,
`fundo=0/3`), o de fidelidade (128 720 B, `fundo=3/3`, fundo de 1240×1754 px), o
do `real-01-chromium` (5403 B, 225 textos), o `export.txt` e o `libreoffice.txt`.
O fundo é **resolvido pelo relacionamento, decodificado, medido contra o render
de 150 dpi, conferido por tinta e distinto entre páginas** — decodificar não prova
que a página foi desenhada, e um PNG branco do tamanho certo passaria em qualquer
asserção de dimensão.

**Controle independente:** o `LibreOfficeConverter` da S16a — que nunca tinha
sido exercitado com um `.pptx` — abre o PPTX gerado e o converte num PDF de **3
páginas**, lido de volta com o **PdfPig**. Três leitores concordando (SDK,
LibreOffice, PdfPig) num arquivo só. Medido: LibreOffice 26.8.0.3, **3,4 s** numa
execução e **16,2 s** na outra (variação da máquina, ambas muito abaixo do teto de
5 min do conversor).

---

## 31. Addendum 2026-09-19 — o que aconteceu desde o retrato de 2026-09-17

Este mapa parou de ser atualizado no corpo (o §28-§30 cobrem até a S23a). O que
segue é o retrato atual, sem reescrever o corpo — cada item aponta para o
documento dono.

### S20b — UI: OCR da página na interface (entregue 2026-09-18)

`SESSOES/S20b_UI_OCR_Escaneado.md`. Fechou a lacuna que a Fase 5 arrastava:
**nenhum projeto de `src/` referenciava `PDFStudio.OCR`** — o motor nunca era
instanciado no app e o instalador carregava 14 MB de modelos sem consumidor.
Entregou `OcrModelLocator`/`OcrRasterPlan`/`PageOcrService` (30 testes), painel
da S18 hospedado, progresso síncrono com cancelamento, camada gravada no
salvamento via `ApplyScannedEdit` só-de-camada que **substitui** a camada velha
(re-OCR não duplica texto), mutação `s20b` (19 mutantes, 8 do serviço mortos) e
evidência visual dirigida por UIA que pegou **seis defeitos de costura** —
inclusive o lock do Pdfium no `File.Replace` do salvamento ("Salvo:" nunca tinha
aparecido em log). Suíte 1357 verdes na época. **Sem revisão ainda** — é a
revisão em atraso mais antiga. A edição de região (**S20c**) é a próxima sessão
e consome o `OcrPage` que a interface agora produz.

### S26 — fechamento da Fase 7

`PDFStudio.Batch` completo (planejador, validação antes de começar, relatório que
nomeia cada falha, mutação 22/22) + tela Lote fina (`BatchPanel`/`BatchWindow`,
menu Documento → Processar em lote). Três operações do seletor ficam **apagadas
com motivo no tooltip** (OCR, Converter para Office, Mesclar). Empacotamento
self-contained com os modelos de OCR dentro (offline por construção),
`installer/setup.iss` por usuário, `docs/PRIVACIDADE.md`. Correção **S26a**
(`SESSOES/S26a_Publish_Executavel.md`): `publish.ps1` 100% ASCII e idempotente.
Sobra só a **verificação do instalador em máquina limpa**.

### Dois testes flaky consertados (2026-09-17, registrados no INDICE)

`SearchIndexTests` e `S26BatchTests.Paralelismo` mediam a máquina em vez do
código. Ambos consertados com a técnica do projeto (referência medida na mesma
execução; portão que força a sobreposição). O segundo escondia vazamento de
contador no próprio teste — foi assim que a mutação W07 sobreviveu à primeira
tentativa.

### S27 — slot Jev na triagem de OCR (entregue e revisada 2026-09-19)

`SESSOES/S27_Triagem_Jev_Slot.md` · `SESSOES/REVISAO_S27.md`. O padrão System
One (TypeSafe/Jev) entra como **realce opcional** da recomendação de OCR: decisões
type-safe com probabilidade calibrada sobre **features numéricas** da página —
nunca conteúdo. **Postura local-first preservada**: o guardião do contrato §5
rejeitou o primeiro desenho (cliente HTTP no Analysis) e o limite da rede ficou
**fora do processo** (`tools/jev-triage.ps1`, stdin/stdout — padrão qpdf da S16).
Sem `PDFSTUDIO_JEV_TOOL` o comportamento é idêntico ao anterior: heurística da
S08 decide sozinha. 24 testes, suíte **1381/1381**, build 0/0.

**Revisão (mesma data): `APROVADO COM RESSALVAS`.** Reproduzidos nesta janela:
build 0/0, suíte 1381, filtro da sessão **24/24** (contagem medida, regra 7).
Ressalvas: **R1** o doc da sessão descreve outra API (`RecomendarOcrAsync`/
`RecomendacaoOcr` vs. `DecidirAsync`/`PageTriageDecision`; faixa de ambiguidade e
payload também divergentes); **R2** o transporte real (`ConsultarPorSubprocesso`)
não é exercitado por teste nenhum — e no timeout o filho é **abandonado, não
morto** (a lição da árvore de processos da S16a não foi aplicada); **R3** leg de
mutação ausente (`run.sh` sem `s27`); **R4** asserção do payload sensível à
cultura do host; **R5** teto de 1,5 s assumido, não medido. Além disso o
Jev/TypeSafe não foi registrado em `DEPENDENCIAS.md`. Encaminhamento: sessão
curta **S27a**. **Nada disso bloqueia a S20c.**

### S27a — transporte real do slot Jev, leg de mutação e reconciliação (2026-09-19)

`SESSOES/S27a_Triagem_Transporte.md`. Executou o encaminhamento da revisão:
**R1** doc da S27 reconciliado com a API real (correção no lugar, com nota
datada); **R2** `ConsultarPorSubprocesso` endurecido e testado — kill de
**árvore** no cancelamento (chamador ou teto), leitores antes da escrita,
escrita cancelável, dreno de stderr e **exit ≠ 0 vira recusa explícita** com a
mensagem inteira no `Reason` — com +5 testes de PowerShell real (o de teto
lança um **neto** do mesmo executável como controle do kill de árvore);
**R3** leg `s27a` criado (`run.sh` + 13 mutantes U01..U13 no `apply.py`):
**13/13 PEGA**, restauração idêntica; **R4** payload dos testes com cultura
invariante. Jev/TypeSafe **registrado** em `DEPENDENCIAS.md` (tabela + seção
própria). **Adendo do mesmo dia:** build do harness de mutação **escopado ao
grafo do csproj de teste** (armadilha das cópias no `bin` documentada no
`run.sh`; escape `MUT_BUILD_COMPLETO=1`) — medido **−52%** por mutante (10 s
vs 21 s), validado no leg `s27a`: **13/13 PEGA** com assassinos idênticos,
restauração idêntica, suíte **1386/1386**; `state.py` alinhado à leitura do
`apply.py` (o CRLF de checkout deixava U11 INDETERMINADO). Suíte **1386/1386** (1381 + 5), build 0/0. R5 (medir a latência real
do Jev) espera a `TYPESAFE_API_KEY`. Nota honesta registrada: sob host
saturado, a partida do PowerShell pode estourar o teto ou morrer na escrita —
a asserção do teste de exit aceita os três motivos explícitos de fallback e a
invariante que mata o U13 é o `Source` (nenhum voto do Jev após falha de
transporte). **Revisada em modo rápido** (`REVISAO_S27a.md`,
`APROVADO SEM RESSALVAS`, 2026-09-19) antes de abrir a S20c. **Re-medida do
maior leg com o build escopado** (`s26`, W01–W22, 2026-09-19, mesma máquina,
fatias cronometradas): **22/22 PEGA**, restauração idêntica, loop de ~8,1 min
(~22 s/mutante), verificação final 1407/1407 — com correção honesta: na rodada
original **W10 não compilou** (o "22/22" então registrado era 21 PEGA + 1
inválida); hoje a mesma mutação compila e morre por 5 testes. **Economia real
(A/B pareado W01/W05/W06):** escopado 25,9 s vs solution 28,7 s por mutante —
**−10% em árvore quente (~1 min por rodada)**, bem menos que o **−52%** do A/B
de origem (10 s vs 21 s no `s27a`), que refletia um estado de build menos
quente — o valor dominante do escopado segue estrutural (grafo = o que o teste
carrega, bin coerente com o fonte mutado,imune a quebra alheia de App/XAML). Detalhes na seção nova do doc da S26.
**Re-medida do maior leg em nº de mutantes** (`s24`, K01–K26, 2026-09-20,
mesma máquina): **26/26 PEGA**, restauração md5-idêntica, assassinos
idênticos à rodada original; medida limpa **~17 s/mutante**, A/B pareado
K01/K05/K10 escopado 17 s vs solution 26 s (**−35%**) — as fatias sob host
saturado mediram 41–43 s/mutante: carga domina a variância, a amostra pareada
é a honesta. A verificação final da última fatia pegou o teste de tempo do
OCR da S19 (34,7 s > teto 30 s): saturação provada (sozinho, ~4,7 s, padrão
da REVISAO_S27a); na máquina livre o gate fecha verde — build 0/0 (41 s) e
suíte **1417/1417** (1m17s). Detalhes no doc da S24.

### S26b — cópia editável oferecida na abertura (2026-09-21, turno noturno)

**O que mudou para o usuário.** Um PDF com objetos comprimidos (`/ObjStm`) — o
caso do laudo real — abria, deixava editar e **só recusava no `Ctrl+S`**, depois
do trabalho feito. Agora a **abertura** mede o arquivo e oferece preparar uma
cópia editável com o qpdf embarcado: o original não é alterado, a cópia nasce ao
lado dele (`-editavel.pdf`, nunca sobrescrevendo) e é ela que abre. Quem responde
"Não" continua lendo o original, mas a barra de status passa a dizer que o Salvar
vai recusar e por quê.

**Arquitetura.** O veredito "o gravador aceita este PDF?" virou uma medida única
(`SuporteDeGravacao`): o `IncrementalPatchWriter` **delega** a ela em vez de ter a
sua própria lista de marcadores, e a abertura consulta a mesma fonte — a
divergência entre as duas seria a pior possível (a tela prometendo o que o Salvar
recusa). O preparo (`EditableCopyPreparer`) escreve sempre um arquivo **novo** e
**reconfere** o resultado com a mesma medida antes de entregá-lo. Medido no qpdf
12.4.1 da árvore: `--object-streams=disable` resolve `/ObjStm`, xref stream e
`/Linearized`, o `--check` do próprio qpdf aprova, e a reescrita é **neutra em
pixels** (0 pixels diferentes do original).

**Verificação.** Suíte **1452/1452** (22 novos), build 0/0; leg de mutação **novo**
(`s26b`, `S01..S10`, filtro de **33** testes) com **10/10 mortas** e restauração
idêntica; evidência de janela no app **instalado** com o laudo real nas **duas**
respostas; e o fluxo completo (editar + inserir + salvar) rodado **na cópia que o
próprio app preparou** — 474 456 → 574 089 bytes, conferido com o `pdfium.dll`
embarcado (os dois marcadores novos presentes, o título original ausente,
**5612 pixels diferentes, todos nas duas regiões editadas, 0 fora**), zero
`Fatal`. Ver `SESSOES/S26b_Copia_Editavel.md`.

### Estado vivo

| Item | Estado |
|---|---|
| Próxima sessão nomeada | **nenhuma aberta** — **S20c executada** em 2026-09-19 (`S20c_Edicao_Regiao_UI.md`: painel de regiões com preview a 400% e aplicar/desfazer, armazém por página, patch único por página via tip do writer; leg `s20c` **13/13 PEGA**, suíte **1407/1407**) e **revisada** em 2026-09-20 (`REVISAO_S20c.md`, modo rápido — R1 vazamento dos previews promovidos corrigido no `dc5c8e5`, filtro S20c 22/22 pós-fix). **S20d executada** em 2026-09-20 (pendência 1 da S20c: ajustes manuais com parser de cultura invariante + recusa de edição identidade; leg `s20d` **3/3 PEGA**, suíte **1417/1417** — registro no `PENDENCIAS.md`). **Pendência 2 da S20c resolvida** no mesmo dia (`dd7642d`: diálogo de confirmação para XObject compartilhado no save — pergunta antes de fechar o viewer, remonta com `allowShared` ao confirmar; teste de contagem/propagação no store; build 0/0, suíte **1418/1418**). Próximo passo: fora de janela, a verificação do instalador da S26 em máquina limpa e o R5 (latência real do Jev com `TYPESAFE_API_KEY`). **Turno noturno de 2026-09-20:** **S20d revisada** (`REVISAO_S20d.md` — R1 `NaN`/`Infinity` no parser corrigido no `6591bc8`) e **pendência da S17 resolvida** (`d754ab3`, invariante de escala no teste de 500 páginas; filtro Split 83/83, suíte 1419/1419) |
| Revisões em atraso | **nenhuma** — S27, **S20b** (2026-09-19), **S20c** (2026-09-20, `REVISAO_S20c.md`: R1 aplicado na revisão; a nota de edição identidade virou a S20d no mesmo dia), **S20d** (2026-09-20, `REVISAO_S20d.md`: R1 NaN/Infinity corrigido no `6591bc8`) e **S20e** (2026-09-20, `REVISAO_S20e.md`: R1 corrupção de decisão por guarda cego ao Prever sincrono + R5 cópia no worker — época da sessão, `b9eb58f`, suíte 1423/1423) revisadas |
| Dívidas de documentação | corpo deste mapa defasado entre §28 e §30 (só o §31 está vivo); Jev/TypeSafe **registrado** em `DEPENDENCIAS.md` pela S27a |
| `PENDENCIAS.md` | atualizado pela S27 com os três encaixes naturais do slot (lote, perfil da S18, teste de mão com a API real) |

## 32 — Candidato local 1.0.4 — revisão de 11/10/2026

O estado consolidado desta entrega está em [ENTREGA_CANDIDATO_1.0.4_2026-10-11.md](SESSOES/ENTREGA_CANDIDATO_1.0.4_2026-10-11.md). Este addendum atualiza o §31 sem apagar avaliações anteriores.

- Encerramento SQLite coordenado entre sessão, tarefa, operações e conexão; regressões com barreiras.
- Fechamento da compressão coberto com janela WPF real durante estimativa, renderização e compressão. Os 19 testes de identidade foram preservados.
- Publicação recuperável por registro persistente e hashes; processos auxiliares interrompidos em quatro pontos; conflitos preservados e cópia explícita na abertura.
- Correção de rotação em páginas recém-duplicadas/inseridas; duplicação com anotações/campos recusada para impedir perda silenciosa.
- Índice `hits_page` elimina a varredura repetida na substituição das páginas indexadas. O limite original do teste de desempenho foi mantido.
- Ajuda e mensagens explicitam capacidades e limitações. Revisão do PPTX incluiu abertura em consumidor Microsoft, pois validação XML isolada não basta.
- Build estrito, suítes completas, repetições limitadas, roteiro visual, pacote isolado, hashes, diff e fontes novos estão discriminados no relatório.

A entrega é um candidato para revisão. Instalação/desinstalação em VM, Inno Setup e passos visuais ainda não demonstrados permanecem condições de liberação. Não houve commit, push ou substituição da instalação de produção.
