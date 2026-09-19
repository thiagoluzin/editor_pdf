# Revisão S27 — Triagem da recomendação de OCR com slot Jev (System One)

Data: **2026-09-19** · Janela: **revisão** (não é execução de sessão)
Commit revisado: `ecff421` — *S27: slot Jev na triagem de OCR (decisao type-safe, rede fora do processo)*
(8 arquivos: 3 A código + 1 A docs + 2 M App + 2 M SESSOES) · HEAD: `ecff421`

## Veredito: **APROVADO COM RESSALVAS**

O **código está certo**, a decisão de arquitetura é a mais bem fundamentada das
sessões recentes, e a **Definição de pronto está cumprida** — build 0/0, suíte
completa verde e commit limpo, todos **reproduzidos nesta revisão**. As ressalvas
não são de implementação: são de **verificação** e de **documento**. O transporte
real (`ConsultarPorSubprocesso`) é código de produção que nenhum teste executa;
o leg de mutação não existe; e o documento da sessão descreve um contrato de API
que **não é o que foi entregue** (`RecomendarOcrAsync`/`RecomendacaoOcr` vs.
`DecidirAsync`/`PageTriageDecision`), com a faixa de ambiguidade e o payload
também divergentes.

Nenhuma das ressalvas bloqueia a **S20c**.

---

## 0. O que esta revisão **reproduziu** por conta própria

| Verificação | Resultado |
|---|---|
| `dotnet build -c Release -warnaserror` | **0 avisos, 0 erros** (7 s) |
| `dotnet test` (suíte completa) | **1381 aprovados, 0 falhas, 0 ignorados** (59 s) |
| `dotnet test --filter "FullyQualifiedName~S27"` | **24 aprovados, 0 falhas** — contagem medida (regra 7 do contrato) |
| `git show --name-status ecff421` | 8 arquivos — **nenhum teste existente alterado** (3 arquivos de código/teste são `A`) |
| Guardião do contrato §5 (`ContractSemRedeTests`) | verde, dentro da suíte; o único padrão de rede do commit está em `tools/jev-triage.ps1`, **fora de `src/` e fora do processo** |
| Nomes citados no doc (`RecomendarOcrAsync`, `RecomendacaoOcr`) | **0 ocorrências em `src/` e `tools/`** — ver R1a |
| `git status` | limpo (só `nettest.txt` e `.freebuff/`, pré-existentes e fora da sessão) |

Os 24 testes conferem com o afirmado no documento. A contagem 1357 + 24 = 1381 fecha.

---

## 1. Escopo

- [x] **Fez só o que a sessão pedia.** Cinco arquivos de código: o serviço no
      `PDFStudio.Analysis`, a fiação em `MainViewModel`/`App.xaml.cs`, o adaptador
      em `tools/` e a suíte. Nada de lote (S26), nada de perfil da S18, nada de
      chamada real à API — as três exclusões estão declaradas no próprio doc.
- [x] **Não refatorou módulos de outras sessões.** As mudanças em
      `MainViewModel.cs` são acréscimos comentados como S27
      (`DescribeOcr`, `DespacharTriagemDaPaginaCorrente`, cancelamento no
      `CloseViewer`) — a fiação que o doc declara.
- [x] **Não alterou teste nem golden.** O arquivo de teste é `A`; nenhum golden
      é usado pela sessão.
- [x] **"24 testes novos" é verdade** — contado pelo filtro, não acreditado.

## 2. Arquitetura — o ponto forte da sessão

- [x] **A decisão subprocesso-em vez-de-HTTP é a decisão certa e foi tomada do
      jeito certo.** O doc relata que o guardião (`ContractSemRedeTests`)
      rejeitou a primeira tentativa (cliente HTTP injetável) — e a sessão **obedeceu
      ao guardião em vez de enfraquecê-lo**, reaproveitando o padrão já validado
      da S16a: porta no núcleo (`IPageTriageService`), implementação fora do
      processo, e **ausência = estado legítimo** (sem `PDFSTUDIO_JEV_TOOL`, zero
      subprocesso, zero mudança de comportamento — provado pelo teste
      `Sem_Adaptador_Nao_Consulta_E_Sai_Igual_A_Heuristica`, cujo transporte lança
      se for consultado).
- [x] **Privacidade do payload é verificada, não só afirmada.** O corpo carrega
      só features medidas (`image_coverage`, contagens de blocos/imagens/vetores/
      widgets, `heuristic_confidence`) e o teste afirma `DoesNotContain("R$")` —
      um sinal concreto de conteúdo. A confiança que entra no payload é a razão
      medida da S08 (`PageClassifier.cs:216`: fração de blocos decodificados com
      confiança máxima), não um número escolhido.
- [x] **O detalhe fino do cancelamento está certo e está provado.** O catch de
      `OperationCanceledException` tem filtro
      `when (cancellationToken.IsCancellationRequested)` com rethrow explícito:
      o OCE **do chamador** atravessa; o **do timeout** vira fallback. É exatamente
      o tipo de erro que um catch genérico engole em silêncio — e o teste
      `Cancelamento_Do_Chamador_Propaga` existe para esse canto.
- [x] **O roteamento "só a ambígua" é justificado e os limiares batem com a
      heurística que alimenta o slot.** A faixa SCANNED [0,70; 0,95) abraça o
      limiar 0,80 da S08; o DIGITAL < 0,95 tem fundamento real na semântica do
      classificador (confiança = fração de blocos confiáveis, que de fato cai
      abaixo de 0,95); UNKNOWN e MIXED sempre ambíguos; FORM/VECTOR/BLANK/
      TABLE_HEAVY nunca. A theory cobre os 11 casos.
- [x] **A fiação da UI é defensiva nos cantos certos:** a decisão só sobrescreve
      a barra se a página **ainda é a mesma** (`decisao.PageIndex ==
      classification.PageIndex` + `cancellation.IsCancellationRequested`), o
      `CloseViewer` cancela e limpa `_triagemAtual`, e a barra distingue a origem
      ("Jev, 87%" vs. "confiança 92%").
- [x] **DI consistente com a casa:** singleton em `App.xaml.cs` com
      `JevOptions.DoAmbiente()`; o `MainViewModel` sem serviço injetado cai no
      `JevOptions.Desativado` — o test-double não é exigido.

## 3. O que os testes provam — e o que não provam

**Provado** (24 testes): parsing do envelope de answers (incl. `noul >= 0.5`
pelos dois lados da fronteira, com 0,49/0,50), fallback por exceção, stdout
vazio, JSON inválido e timeout **no nível do serviço** (transporte que respeita o
token), roteamento ambígua/confiante, parsing de `PDFSTUDIO_JEV_TOOL` com caminho
com espaços entre aspas, e o cancelamento do chamador.

**Não provado — o transporte real.** `ConsultarPorSubprocesso` é o único caminho
de produção da classe e **nenhum teste o executa**: os 24 testes passam por um
lambda. O cano é fino (`ProcessStartInfo` + `ArgumentList`, que evita injeção de
argumento — a lição da S16 aplicada por construção), mas três coisas só um teste
com processo de verdade mede: (1) o payload cruza o stdin e a resposta sai no
stdout; (2) **exit ≠ 0 vira fallback**; (3) no timeout, o filho é **abandonado,
não morto** — `ReadToEndAsync`/`WaitForExitAsync` com o token cancelado devolvem
a chamada, mas não há `Kill`, então um `pwsh` pendurado (o adaptador tem teto
próprio de 5 s) sobrevive ao teto de 1,5 s do app. Num fluxo de páginas com o
adaptador travado, os filhos se acumulam até o teto deles. A lição da S16a
("matar só o launcher deixa o `soffice.bin` órfão — kill é de árvore") **não foi
aplicada aqui**. Detalhe em R2.

## 4. Dependências e licença

- [x] **Nenhum pacote NuGet novo** — `System.Text.Json` já é in-box e é usado
      pelo `PdfAnalysisJson` da mesma assembly desde antes.
- [x] Nenhuma AGPL; a única rede do commit está fora de `src/`.
- [ ] **A dependência externa opcional não foi registrada** — ver R1c. A TypeSafe
      (API `systemone`, chave de ambiente) é da mesma família da entrada do
      LibreOffice ("programa do usuário, detecção em runtime, opcional, sem
      embutir nada") e merece a mesma linha em `DEPENDENCIAS.md`.

## 5. Build e testes

- [x] Build `-warnaserror` → **0/0**, reproduzido.
- [x] Suíte completa → **1381/1381**, reproduzida.
- [x] Filtro da sessão → **24/24**, contagem medida e registrada aqui (a regra 7
      manda escrever a contagem; o doc da sessão não a escreveu — esta revisão
      escreve).
- [x] Commit com o padrão `S27: ...`; `git status` limpo.
- [ ] **Leg de mutação: não existe** — ver R3.

## 6. Ressalvas

### R1 — O documento da sessão descreve outra API — MÉDIO

O §"Contrato do serviço" diz `RecomendarOcrAsync(PageClassification)` devolvendo
`RecomendacaoOcr { RecomendaOcr, Confianca, Origem, Motivo }`. O que existe é
**`DecidirAsync`** devolvendo **`PageTriageDecision`** (com `PageIndex`, `Kind`,
`Source`, `JevConsultado`) — confirmado por busca: zero ocorrências dos nomes do
doc em `src/` e `tools/`. No mesmo parágrafo, "página ambígua (confiança
heurística < 0,5)" contra a implementação por **faixas por tipo**
([0,70; 0,95) para SCANNED etc.), e "largura/altura … temTexto" no payload, que
na verdade carrega cobertura e contagens, sem largura/altura. Quem ligar o lote
ou a S18 lendo o doc vai escrever contra uma API que não existe. O doc também
afirma fallback testado para "exit ≠ 0" e "sem comando" — modos que vivem no
transporte real, não exercitado (R2). **Reconciliar o documento** (nomes, faixas,
payload, modos de fallback de fato provados).

### R2 — `ConsultarPorSubprocesso` é código de produção sem exercício — MÉDIO

Detalhado no §3. **Encaminhamento:** um teste com filho real (ex.:
`pwsh -NoProfile -Command "Start-Sleep 30"`, morto no fim) provando os quatro
caminhos — payload→stdin, resposta→stdout, exit≠0→fallback, e **o teto realmente
reclama o filho** (contagem de processos, padrão do controle positivo da S16a).
E no transporte: `Kill(entireProcessTree: true)` no caminho de cancelamento.

### R3 — Leg de mutação ausente — MÉDIO

`artifacts/mut/run.sh` não tem caso `s27`. A classe é densa de decisão e barata
de mutar: inverter `Ambigua`, derrubar o filtro `when` do OCE (o mutante sobrevive
só se o teste de cancelamento não for do filtro — é o teste de dente), trocar o
corte `>= 0.5` por `> 0.5`, trocar `Corpo` para cultura corrente (neste host
pt-BR a asserção `image_coverage=0.910` pega; **em host en-US sobreviveria** —
ver R4), trocar `Source`/`JevConsultado` da resposta. 6–8 âncoras bastam, com o
filtro por nomes de classe e a contagem escrita no doc (regras 7 e 8). O commit
**não afirma** mutação — omissão honesta, mas o padrão da casa desde a S14b é
exigi-la.

### R4 — Menor: a asserção do payload depende da cultura do host — BAIXO

`Corpo` formata com `InvariantCulture` (correto), e a asserção
`image_coverage=0.910` pega o mutante "cultura corrente" **apenas em host pt-BR**.
O padrão já usado no projeto (probe/set de cultura no teste) fecha o buraco em
qualquer host.

### R5 — Menor: timeout declarado, não medido — BAIXO

"1,5 s — o post declara 70–500 ms": o post é um placeholder de terceiro e o
número não foi medido. O orçamento é plausível (cobre a partida do `pwsh`), mas
é assumido, não medido — e o primeiro teste de mão com a API real deve medir a
latência ponta a ponta antes de alguém "otimizar" o teto para baixo.

### Estado da documentação de estado — BAIXO

`MAPA_ESTADO.md` parou na S21 e o carimbo de "Estado real do projeto" no
`INDICE.md` parou em 2026-09-17 (1097 testes; hoje são 1381). Não é dívida da
S27 sozinha — é a terceira sessão seguida entregue sem atualizar o mapa (S20b,
S26a/S26, S27). Cada revisão nova custa mais reconstituir o estado em documentos
defasados.

## 7. DoD do doc, item a item

| Afirmado | Medido nesta revisão |
|---|---|
| 24 testes novos, todos sem rede | ✓ — filtro casa 24; nenhum teste abre processo, socket ou arquivo |
| Payload montado (features, cultura invariante) | ✓ — asserção sobre o payload gravado |
| Parsing do envelope de answers | ✓ — theory do `noul` com fronteira |
| Fallback: exceção, stdout vazio, JSON inválido, timeout | ✓ no nível do serviço; **exit ≠ 0 e "sem comando" não exercitados** (R2) |
| Roteamento ambígua/confiante | ✓ — 11 casos |
| Cancelamento do chamador atravessa o catch | ✓ — teste dedicado |
| Suíte 1381/1381, guardião §5 verde | ✓ reproduzido |
| Build Release 0/0 | ✓ reproduzido |
| Commit, `git status` limpo | ✓ |

## 8. Encaminhamento

Sessão curta **S27a** (ou itens absorvidos pela janela que ligar o Jev ao lote):
1. **Doc reconciliado** — nomes reais da API, faixas reais de ambiguidade,
   payload real, modos de fallback de fato provados (R1).
2. **Teste do transporte real** com controle positivo de processo + `Kill` de
   árvore no cancelamento (R2).
3. **Leg `s27` no `run.sh`** — 6–8 âncoras, filtro por classe, contagem escrita
   (R3, R4).
4. **Registro do Jev/TypeSafe em `DEPENDENCIAS.md`** — dependência externa
   opcional, mesmo molde da entrada do LibreOffice (§4).
5. **Medir a latência real** no primeiro teste de mão antes de mexer no teto (R5).

Nada disso bloqueia a **S20c** — o slot é opcional por construção e a interface
dele não muda com nenhuma das correções.
