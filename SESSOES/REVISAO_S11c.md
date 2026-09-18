# Revisão S11c — UI: painel de estilo de texto editável

Data: **2026-09-18** · Janela: **revisão** (não é execução de sessão)
Commit revisado: `9916e07` — *S11c: painel de estilo de texto editável (fonte, corpo, cor)*
(18 arquivos, **9 A** / **9 M**, +2787/−33) · HEAD: `461529b` · 87 commits

## Veredito: **APROVADO COM RESSALVAS**

**A sessão mais bem documentada do projeto.** O arquivo da sessão abre com uma
seção **"Estado do terreno (medido antes de executar)"** — sete parágrafos que
mediram onde o código estava *antes* de escrever a primeira linha —, lista **10
armadilhas** e termina com um DoD de 7 itens. O commit registra **três achados
próprios**, um deles crítico. E o achado mais importante da sessão não é um bug da
S11c: é um **defeito do writer** que a perna "documento real" expôs e que a suíte
inteira não pegava.

**A arquitetura é a certa, e é a que a S09 exigiu.** Toda a decisão mora em
`TextStylePlanner` (Core, puro, com teste): `EffectiveFamily`, `DeltaRequest`,
`FamilyChanged`, `SizeChanged`, `ColorChanged`, `Preview`, `Describe`. O
`TextStylePanelViewModel` é um adaptador — `CanApplyNow`, `IsRefused` e `Preview`
**delegam**, e a mensagem de recusa que a UI mostra é **a mesma string** que o motor
devolveu (`Assert.Equal(recusa.Reason, erro.Message)`). A armadilha 5 ("nenhuma regra
de negócio na UI") está respeitada, e a armadilha 3 ("recusa não pode sujar o
modelo") é provada: depois da recusa, `CurrentFontSize`/`CurrentFontFamily`/
`CurrentFillColor` são **todos `null`** e `CollectDirtyPlans` está **vazio**.

**A perna de mutação existe e foi verificada nesta janela:** 9 âncoras `T01`–`T09`
em `apply.py`, caso próprio no `run.sh` **com comentário de projeto**, e — como não
havia log — **re-executada**: **9/9 PEGA**, `RESTAURACAO: identica`, suíte
**1307/1307**. O `9/9` que o commit afirmava era verdade; era apenas
**inverificável** (R1).

As ressalvas são de **evidência e de herança**, não de execução: o log de mutação
não existia, um teste de evidência **assere um defeito existente** (e vai ficar
vermelho quando ele for corrigido), e o **defeito de reflow continua aberto** com a
suíte incapaz de vê-lo.

---

## 0. O que esta revisão **reproduziu** por conta própria

| Verificação | Resultado |
|---|---|
| `dotnetw build PDFStudioLocal.slnx -c Release -warnaserror` | **0 avisos, 0 erros** (reproduzido nesta janela, mesmo HEAD) |
| `dotnetw test` (suíte completa) | **1307 aprovados, 0 falhas, 0 ignorados** |
| `--filter "FullyQualifiedName~S11c"` | **3 aprovados** — só o `S11cEvidenceTests` (ver R4) |
| Filtro explícito da sessão (2 nomes) | **23 aprovados, 0 falhas, 0 ignorados** (2 s) |
| `git show --name-status 9916e07` | 18 arquivos: **9 A**, **9 M** — **nenhum teste existente alterado** (os 2 de teste são `A`) |
| Log de mutação da S11c | **não existia** (`ls artifacts/mut/ \| grep s11c` → vazio). **Re-executado nesta janela** |
| `bash artifacts/mut/run.sh s11c` (re-execução) | **9/9 PEGA** · `RESTAURACAO: identica` (md5 `3743ca75…`) · build final 0 erros · suíte **1307/1307** (2 m 25 s) |
| Âncoras no `apply.py` | **existem** — `T01`–`T09` (linhas 111–159), todas em `TextStylePlanner.cs` |
| `s11c` no `run.sh` | **existe** (linha 37), com `FILTER` das 2 classes e comentário explicando por que a evidência entra no filtro |
| Evidência visual | **4 PNGs versionados** em `docs/evidencias/`, recortados e ampliados |
| `artifacts/analysis/s11c/` | **existe** — PDFs salvos, PNGs antes/depois, levantamentos |
| Testes com dente? | **sim, medido** — 9/9 mutantes mortos |

---

## 1. Escopo

- [x] **Fez só o que a sessão pedia.** `TextStylePlanner` + `TextStylePanelViewModel`
      novos, painel virou edição, aviso e recusa ligados, comando empilhado.
- [x] **Não refatorou módulos de outras sessões.** Os 9 `M`: 5 de produção no caminho
      da sessão (`MainViewModel`, `EditPlanBuilder`, `InlineTextEdit`,
      `ObjectInspectorPanel.xaml`, `PdfViewerViewModel`) e 4 de documentação
      (`MAPA_ESTADO`, `BLOQUEIOS`, `INDICE`, `PENDENCIAS`).
- [x] **Não alterou teste existente nem golden.** Os 2 arquivos de teste são `A`. A
      tarefa 9 ("não quebrar a edição inline existente") foi respeitada — `InlineTextEdit`
      foi **modificado só para corrigir o comentário obsoleto** (tarefa 6), e os testes
      da S11 continuam verdes.
- [x] **O "Não fazer" foi respeitado:** não mexeu em undo/redo nem no writer. O
      `IncrementalPatchWriter` **não aparece** no `--name-status`, apesar de a sessão
      ter encontrado um defeito nele — e é exatamente isso que o `BLOQUEIOS.md`
      registra.
- [x] **Um segundo `IEditCapabilityEvaluator` não nasceu.** A lista de famílias vem do
      `IFontCatalog` e a aplicabilidade vem do motor; a UI só mostra.

## 2. Arquitetura

- [x] **Decisão no Core, apresentação na UI.** `TextStylePlanner` é `static` e puro
      (recebe `TextObject`, devolve `TextStylePreview`/`TextStyleRequest`); o
      view-model é adaptador. É o padrão que a S09 estabeleceu e que as três sessões
      seguintes de UI vão repetir.
- [x] **O pedido é um DELTA, não o estado dos três controles.** Este é o ponto central
      da sessão e está provado por quatro `Assert.Null` em `previa.Request.FontFamily` /
      `FontFilePath` / `FontSizePt` com `FillColor` preenchido. O comentário do teste
      diz por quê: sem o corte, trocar a cor pediria reescrita de fonte (**570 KB
      medidos**) ou o motor recusaria por falta de arquivo.
- [x] **Uma única fonte para a mensagem.** A UI não reescreve o motivo:
      `Assert.Equal(recusa.Reason, erro.Message)`. Isso é o que impede a mensagem do
      motor e a da tela divergirem.
- [x] **A lista de fontes é preguiçosa** (armadilha 6) — `EnsureFamilies` é chamado no
      ponto de uso, não no construtor.

## 3. A evidência visual é de verdade — e é o que a UI tinha de provar

Os 4 PNGs estão **versionados** (`docs/evidencias/`, `A` no commit) e são **recortes
ampliados do painel**, não capturas de tela inteira — que é o que a armadilha 10 exige
("capturar tela inteira não é evidência — reposicionar, recortar no retângulo da janela
e ampliar antes de ler"). Li `S11c-recusa.png` como imagem: mostra o objeto `p0/t2`, a
fonte `ArialMT` (já **sem** o `+` do subset — o achado nº 1 corrigido), corpo 60 pt, a
caixa vermelha com a mensagem **legível** (*"Com o estilo pedido o texto não cabe:
recompor o bloco invadiria um objeto vizinho (tentado até 80% do corpo original). Edite
manualmente."*), o botão **"Aplicar estilo" desabilitado** e o painel ainda mostrando o
estilo antigo. É o item 3 do DoD, na tela.

Os três itens do DoD que dependem de medição estão medidos do jeito certo:

- **"zero pixels da cor nova"** é `Assert.Equal(0, EditPixelSupport.RedDominantCount(depois, vizinho.BoundingBox))`
  para **cada** vizinho — **contagem, não média**, como o DoD exige — e o teste
  **afirma que existem vizinhos** (`Assert.True(vizinhos.Count >= 3, "a pagina precisa
  de vizinhos para a prova de nao-vazamento")`), o que impede o teste de passar por
  vacuidade. Ainda há o controle positivo no mesmo ponto:
  `Assert.Equal(0, RedDominantCount(antes, …))` prova que o bloco não já era vermelho.
- **a contagem de operadores** fecha por álgebra:
  `Assert.Equal(ContarTj(streamOriginal) - 1 + reflow.Lines.Count, ContarTj(stream))`.
- **o par de pixel diff** tem os dois lados (`fora <= 0.005` **e** `dentro > 0`).

## 4. Dependências e licença

- [x] Nenhum pacote novo. Nenhuma chamada de rede, nada de OCR, nenhuma AGPL.

## 5. Build e testes

- [x] `dotnetw build -c Release -warnaserror` → **0 avisos, 0 erros**, reproduzido.
- [x] `dotnetw test` → **1307/1307**, reproduzido.
- [x] Filtro da sessão → **23/23**, reproduzido (com filtro explícito — R4).
- [x] Critérios do DoD **executados**, não presumidos — §7.
- [x] `git status` limpo e commit com o padrão `S11c: ...`.
- [x] **O teste tem dente? SIM — 9/9 mutantes mortos, verificado nesta janela.**

---

## 6. Ressalvas

### R1 — O `9/9` da mutação era verdade, mas **não havia log** para provar — MÉDIO

O commit afirma *"9/9 mutacoes T01-T09 pegas"*. As âncoras **existem**
(`apply.py:111-159`) e o caso **existe** no `run.sh` (linha 37, com comentário de
projeto). Mas `ls artifacts/mut/ | grep s11c` devolvia **vazio**: **não havia
`run-s11c.log`**.

O protocolo de revisão manda **ler** o log, não reexecutar — mas aqui não havia o que
ler. Então re-executei: **9/9 PEGA**, `RESTAURACAO: identica`, build final 0 erros,
suíte **1307/1307**. A afirmação do commit **se sustenta**.

**O achado não é da S11c — é do processo.** `artifacts/` é **ignorado pelo git**
(decisão registrada no `MEMORY.md`), e o harness **não escreve log sozinho**: os logs
existem por **redirecionamento manual**. Resultado medido — das **17 sessões** com
caso no `run.sh`, **5 não têm log nenhum**: `s11c`, `s14b`, `s17`, `s18`, `s25`. Para
essas cinco, "N/N mortas" é uma afirmação **sem evidência durável**, e a revisão fica
sem o que inspecionar.

**O que fazer:** entra na S11ca (curta) — decidir uma das duas: (a) o harness passa a
**gravar o próprio log** com nome determinístico (uma linha no `run.sh`, resolve as 5
de uma vez); ou (b) o **resultado** da mutação passa a ser escrito **dentro do
documento da sessão** (que é versionado) — *N âncoras, N mortas, md5 de restauração*.
A opção (a) é a melhor; a (b) é a rede de segurança. Não é trabalho de execução, é de
infraestrutura.

### R2 — Um teste de evidência **assere um defeito existente** — vai ficar vermelho quando ele for corrigido — MÉDIO

`S11cEvidenceTests.Evidencia_Corpo_Maior_Reflui_Com_Aviso` mede o reflow e o
levantamento afirma, com número, que **a tinta ficou errada**. O `BLOQUEIOS.md` diz
que isso é deliberado:

> *"o teste de evidência carrega uma asserção que **falha se o defeito for corrigido**
> — para que a próxima janela seja obrigada a atualizar este registro em vez de deixar
> o texto mentindo."*

A intenção é **boa** e o argumento é honesto. Mas o efeito prático é uma **mina**:
quem corrigir o reflow (sessão do writer) vai ver a suíte ficar **vermelha** e pode
gastar tempo achando que quebrou algo. O teste **não diz isso no nome** e não há
`Skip`/comentário no ponto da asserção que explique "isto é esperado ao corrigir".

**O que fazer:** entra na S11ca — deixar a asserção **nomeada** e comentada no ponto
(*"este teste falha de propósito enquanto o defeito do `BLOQUEIOS.md` existir"*), e
registrar na sessão do writer que **este teste é parte do escopo** da correção.
Alternativa mais limpa: mover a asserção do defeito para um teste próprio
(`Defeito_Aberto_ReflowEmpilha…`) — assim quem corrige apaga um teste, não "conserta"
um que estava certo.

### R3 — O defeito de reflow está **aberto** e a suíte não o vê — ALTO (herança, não da S11c)

Não é defeito da S11c: ela o **achou** e o entregou do jeito certo. Mas é o item de
maior gravidade que esta revisão encontrou no projeto, e por isso fica registrado aqui.

**Medido:** pedir corpo 20 pt num bloco de 16 pt em `hard-09` produz um arquivo
**estruturalmente válido** (`qpdf --check` limpo, prefixo byte-idêntico, reflow de 5
linhas, `FontScale` 1,0, aviso presente) com a **tinta errada**: as 5 linhas são
desenhadas dentro de **20,5 pt** quando o bloco tem **124 pt** — **uma em cima da
outra**. O usuário recebe um borrão em vez de cinco linhas.

**Causa-raiz (do `BLOQUEIOS.md`, e é precisa):** `Td` traduz a matriz de linha em
**unidades de texto não escaladas** — o `Tf` escala os glifos, não o sistema de
coordenadas; quem escala é o `cm`. O `LayoutEngine` calcula
`LineStepTextUnits = LineStepPt / vScale` supondo que *"1 unidade de texto na vertical
vale `vScale` pontos"* — o que só é verdade **quando existe um `cm` antes do `BT`**. No
PDF comum a escala vem do `Tf`, então `0 -1.2 Td` desce 1,2 pt em vez de 24 pt. E o
modelo **não distingue os dois casos**: o analyzer dobra o `Tf` dentro de
`TransformMatrix`, então `vScale` é 16 nos dois.

**Por que a S13 não pegou — e isto é uma lição de teste, não de writer:**
`ReflowPixelDiffTests` assere (1) fora do bloco ≤ 0,5 % mudou e (2) dentro do bloco
**algo** mudou (`DiffRatioInside > 0`). A região é a caixa do bloco mais
`BlockHeightPt` para baixo — generosa o bastante para **engolir as cinco linhas
empilhadas**. **"Algo mudou na região" não é uma asserção de layout.** Falta a
asserção de **separação** (a altura da caixa da diferença ≥ `BlockHeightPt` menos uma
linha), que é o que torna o defeito visível.

**O que fazer:** sessão própria (o `BLOQUEIOS.md` nomeia o dono: o **writer**, não a
UI). Duas exigências: corrigir o reflow **nos dois caminhos** (`Tf` e `cm` — a
correção ingênua "trocar `LineStepTextUnits` por `LineStepPt`" conserta o `hard-09` e
**quebra** todo arquivo que escala por `cm`), e cobrar de `ReflowPixelDiffTests` a
asserção de separação. Enquanto isso, R2 é parte do escopo dessa correção.

### R4 — `~S11c` casa 3 dos 23 testes — a variante "parece que passou" — BAIXO

Reproduzido: `--filter "~S11c"` → **3 aprovados** (só o `S11cEvidenceTests`); o filtro
explícito das 2 classes → **23**. Mesma família da R1 da revisão da S11b, e a
observação vale: **um filtro que roda 3 testes e sai verde é mais perigoso que um que
roda zero**, porque o zero é visível. O `run.sh` já usa o filtro **correto** para esta
sessão (as 2 classes) — o que falta é a **convenção** de que "o filtro da sessão" não
é `~SXX`.

**O que fazer:** entra na S11ca — registrar no `run.sh` (ou no `CONTRATO.md`) que o
filtro de sessão é **a lista de classes**, e não `~SXX`. Vale para as 5 sessões que já
têm caso no harness.

---

## 7. Definição de pronto — conferida e **marcada**

Os 7 itens já estavam `[x]`; conferi cada um contra um teste nomeado. **Nenhum foi
desmarcado.**

| Item do DoD | Situação |
|---|---|
| Trocar a **cor** pelo painel e salvar: cor nova no PDF, e as **outras linhas com zero pixels** da cor nova (**contagem**, não média) | **cumprido, com rigor exemplar** — `Evidencia_Cor_Trocada_Pelo_Caminho_Do_Painel`: `RedDominantCount == 0` **por vizinho**, com `vizinhos.Count >= 3` afirmado (impede vacuidade) e controle positivo (`antes == 0`) |
| Trocar o **corpo** para maior: reflow + **aviso** no painel; arquivo reabre sem erro estrutural | **cumprido com a ressalva R3** — `Evidencia_Corpo_Maior_Reflui_Com_Aviso` prova `Level == Reflow`, `HasWarning` e `Warning == Message`; `qpdf --check` + `check-pdf-invariants.py` limpos no levantamento. **Mas a tinta está errada** (defeito do writer, `BLOQUEIOS.md`) |
| Troca **recusada**: mensagem legível, **nenhum byte** muda, painel mostra o estilo antigo | **cumprido** — `Evidencia_Da_Recusa_E_Do_Nada_A_Mudar`: `IsRefused`, `Reason` contém "vizinho", `Assert.Throws<InvalidOperationException>` com `erro.Message == recusa.Reason`, `CurrentFontSize/Family/FillColor` **`null`** e `CollectDirtyPlans` **vazio**. E a tela: `S11c-recusa.png` |
| Pedir a troca **do estilo atual**: botão desabilitado (ou recusa com motivo) | **cumprido** — `Diferenca_ComTudoIgual_SaiVazio` (`IsNoOp`, `Request.IsEmpty`) e o comando lança "Nada a mudar"; na tela, `Aplicar estilo` desabilitado |
| `Ctrl+Z` desfaz e o painel volta aos valores anteriores | **cumprido** — o comando é empilhado (`Comando_AplicarEDesfazer_VoltaAoEstiloDeAntes`, da S11b) e o painel relê via `Load`/`Refresh`; `Efetivo_UsaOCorrenteQuandoExiste` prova que o painel abre no valor **corrente**, não no do arquivo |
| A decisão do painel é testável **sem subir janela WPF**, com asserção de conteúdo | **cumprido** — `TextStylePlannerTests` (20 testes) roda no projeto `net10.0` sem WPF; as asserções são de conteúdo (`Assert.Null(request.FontFamily)`), não "não derrubou" |
| Evidência visual da janela real, recortada e ampliada | **cumprido** — 4 PNGs **versionados**; li `S11c-recusa.png` como imagem e a mensagem é legível |

**Tarefas 1–7:** todas entregues. A tarefa 6 (corrigir o comentário obsoleto do
`InlineTextEdit`) aparece como `M` no `--name-status`; a tarefa 7 (registrar a lacuna)
rendeu **sete** entradas de `PENDENCIAS.md` marcadas `S11c` — inclusive "O que a S11c
não fez".

**Achados próprios da sessão, todos com teste:** (1) `EffectiveFamily` devolvia
`"+ArialMT"` — o `SubsetPrefix` é `ABCDEE` **sem** o `+` e o `/BaseFont` é
`ABCDEE+ArialMT`, e o código cortava só `prefix.Length`, deixando o separador; efeito
medido: **não dava para trocar a cor de nenhum texto com fonte de subset**, e o teste
não pegava porque **o fixture montava um objeto que nenhum analisador produz**
(`Diferenca_ComOFamiliaDoSubset_NaoPedeTrocaDeFonte` + `Efetivo_FamiliaTiraOPrefixoDeSubset`
fecham isso). (2) A mensagem de edição **nunca** aparecia na barra de status —
`OnPropertyChanged(nameof(StatusText))` num campo cujo texto é composto por
`BuildStatus()`. (3) O defeito de reflow — R3.

---

## 8. O que esta janela mudou nos documentos

| Arquivo | Mudança |
|---|---|
| `SESSOES/REVISAO_S11c.md` | este documento |
| `SESSOES/S11ca_UI_Estilo_Evidencia.md` | **novo** — a sessão curta que fecha R1–R4 |
| `SESSOES/S11c_UI_Estilo_Texto.md` | nota apontando para esta revisão e para a S11ca |
| `SESSOES/INDICE.md` | a S11c sai da dívida de revisão; a S11ca entra na tabela; o `Próxima:` passa para a próxima mais antiga (S11d) |

Nenhum arquivo de código foi tocado. Nenhum teste ou golden foi alterado. O log de
mutação da S11c **foi re-executado** nesta janela (não existia) e o resultado está
neste documento — que é versionado, ao contrário de `artifacts/`.

---

## 9. Riscos para quem abrir a próxima janela

1. **A correção do reflow vai deixar a suíte vermelha de propósito** (R2). Se você
   abrir uma sessão para consertar o `BLOQUEIOS.md`, o vermelho em
   `Evidencia_Corpo_Maior_Reflui_Com_Aviso` **é esperado** — atualize o teste, não
   procure regressão.
2. **Não troque `LineStepTextUnits` por `LineStepPt`.** Conserta o `hard-09` e quebra
   todo arquivo que escala por `cm`. O defeito é uma **ambiguidade do modelo** (o
   analyzer dobra o `Tf` em `TransformMatrix`), não um fator errado.
3. **Esta é a régua das três sessões de UI que faltam** (S11d, S14c, S14d). O padrão
   que a S11c estabeleceu — **plano no Core com teste, view-model adaptador, mensagem
   do motor sem reescrita, captura recortada e ampliada** — é o que elas devem seguir,
   e o `run.sh` já tem o caso `s14c`/`s14d` preparado com o mesmo formato.
4. **A lacuna de log de mutação é sistêmica** (R1): 5 das 17 sessões do harness não
   têm log. Se você abrir a S11ca, resolva isso no `run.sh` — vale para todas.
5. **`artifacts/` não é versionado.** Todo número que só vive lá (levantamentos,
   logs) **desaparece** e volta como afirmação sem prova. O `MAPA_ESTADO.md` e os
   arquivos de sessão são o único lugar durável.
