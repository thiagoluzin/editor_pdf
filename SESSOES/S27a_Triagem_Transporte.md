# S27a — Transporte real do slot Jev, leg de mutação e reconciliação

> **Estado:** entregue (2026-09-19). +5 testes de transporte real (PowerShell
> como adaptador), leg `s27a` **13/13 PEGA**, suíte **1386/1386**, build
> Release 0/0, guardião do contrato §5 verde.
>
> **Adendo (mesmo dia) — build escopado do harness:** o leg `s27a` foi o
> instrumento da comparação para escopar o build por mutante ao csproj de
> teste (grafo completo via `ProjectReference`; a armadilha das **cópias** no
> `bin` do projeto de teste está documentada no `run.sh` — escopar a menos
> deixaria DLL velha e mutante falso-sobrevivente). Medido: **10 s vs 21 s**
> por mutante (**−52%**). Validação: **13/13 PEGA** com assassinos idênticos
> teste por teste, restauração idêntica, suíte final **1386/1386**.
> `MUT_BUILD_COMPLETO=1` devolve o build da solution. Efeito colateral medido:
> o `git checkout` da comparação A/B regravou CRLF (autocrlf) e o `state.py`
> lia bytes exatos — U11 (âncora de 2 linhas) ficava INDETERMINADO; o
> `state.py` agora lê como o `apply.py` (universal). O teto fixo de 3 s do
> teste do neto quebrou medido sob saturação (5734 ms) e virou 15 s — o
> discriminador real é «bem menos que os 30 s de sono do filho».

## Por que esta sessão existe

Encaminhamento da **revisão da S27** (`REVISAO_S27.md`, veredito APROVADO COM
RESSALVAS). As ressalvas e o que a S27a fez com cada uma:

- **R1 (doc ≠ API real):** o doc da S27 descrevia `RecomendarOcrAsync`/
  `RecomendacaoOcr` e "ambígua < 0,5" — API e limiar que não foram os
  entregues. **Reconciliado no próprio doc da S27**, com o contrato real
  (`DecidirAsync`/`PageTriageDecision`, faixas por tipo da S08) no lugar.
- **R2 (transporte sem teste, filho abandonado):** o único caminho de
  produção (`ConsultarPorSubprocesso`) não era exercitado por teste nenhum e,
  no teto, o filho era **abandonado**, não morto. **Resolvido**: transporte
  endurecido + 5 testes com PowerShell real (abaixo).
- **R3 (leg inexistente):** a S27 não deixou caso no harness. **Resolvido**:
  leg `s27a` no `run.sh` + 13 mutantes no `apply.py`.
- **R4 (asserção sensível à cultura):** o teste do payload agora constrói o
  payload com cultura **invariante** (`ComRespostaReal`), independente do
  locale do host.
- **Jev/TypeSafe fora de `DEPENDENCIAS.md`:** **registrado** — linha na
  tabela (slot opcional, licença comercial, nada embutido) + seção própria.
- **R5 (teto de 1,5 s assumido, não medido):** fica para o teste de mão da
  API real — precisa de `TYPESAFE_API_KEY`.

## O que foi entregue

### 1. Transporte de produção (`ConsultarPorSubprocesso`)

- **Kill de ÁRVORE no cancelamento** — chamador ou teto: um registro no token
  dispara `Process.Kill(entireProcessTree: true)` (a lição medida da S16a:
  matar só o launcher deixa filho órfão). O Kill não relança; quem sai é o
  OCE do token e o filtro de `DecidirAsync` distingue chamador (propaga) de
  teto (vira fallback).
- **Leitores antes da escrita**: stdout e stderr em `ReadToEndAsync` **antes**
  do `WriteAsync` — um adaptador que responde antes de consumir o stdin não
  pode travar num pipe cheio.
- **A escrita leva o token**: cancelamento durante a escrita sai OCE (o filtro
  distingue), não `IOException` de pipe quebrado.
- **Dreno de stderr**: stack trace do adaptador não enche o buffer e não
  mascara a queda como "timeout".
- **Exit ≠ 0 é recusa explícita**: `InvalidOperationException` com o stderr
  na mensagem ("adaptador saiu 3: explodiu") — stdout de processo que saiu com
  erro pode carregar resposta parcial e o `JsonException` disfarçaria o
  motivo. A mensagem **inteira** da falha vai ao `Reason` da decisão (antes
  ia só o tipo da exceção).

### 2. Testes do transporte real

Padrão de skip da S11d: `[PowerShellRequiredFact]` pula sem
`powershell.exe` (sempre presente no Windows; `pwsh` não é).

- payload cruza o stdin e a resposta sai no stdout (0,87 → `RequiresOcr`,
  `Source = "jev"`);
- payload **íntegro** no filho (eco do último caractere do stdin dentro do
  papel — payload truncado muda o papel e a asserção cai);
- exit ≠ 0 → heurística com o motivo (resposta parcial **não** ganha voto);
- **teto mata o filho de verdade**: o script lança um **neto do mesmo
  executável** antes de dormir — sem kill de árvore a contagem de processos
  não volta ao basal (controle positivo da S16a); o teste é quem mata U12;
- guarda do filtro do catch (o OCE do chamador atravessa, o do teto vira
  fallback) — é quem mata U11.

### 3. Leg de mutação `s27a`

`IDS="U01..U13"`, filtro `FullyQualifiedName~S27TriagemTests` — contagem
medida (regra 7): **29 testes** (24 da S27 + 5 da S27a). Resultado: **13/13
PEGA**, restauração idêntica, verificação final com build `--no-incremental`
e suíte completa verde. Log: `artifacts/mut/run-s27a.log`.

Descartadas com nota no `apply.py` (regra 1 — equivalentes/imortais):
encoding UTF-8 do stdout (só distinguível com code page do host não-UTF-8),
`ThrowIfCancellationRequested` pós-`WhenAll` (micro-corrida sem teste
determinístico), `WriteAsync` sem o token (só distinguível cancelando durante
a escrita), `Kill(false)` (sem o **neto** do teste de teto, seria equivalente
ao kill de árvore).

## Verificação

- Build `-warnaserror` → **0 avisos, 0 erros**.
- Suíte completa → **1386/1386** (1381 + 5).
- Filtro da sessão → **29/29**.
- Leg `s27a` → **13/13 PEGA**; re-medido o U13 sozinho com o teste final
  (a asserção relaxada não deixou o mutante sobreviver).

## Notas de execução (honestidade)

- **Primeira rodada do leg**: U11 e U13 não compilaram (âncora escrita errada
  — mutação inválida). Corrigidos e o leg re-executado **inteiro**: o log
  final é único e limpo; a rodada defeituosa ficou preservada em
  `run-s27a-previa-U11U13.log`.
- **Teste de exit ≠ 0 sob host saturado**: medido 3× — na suíte completa em
  paralelo, a partida do PowerShell pode estourar o teto (fallback "excedeu")
  ou morrer na escrita ("pipe está sendo fechado" → família "indisponível").
  A asserção aceita os três motivos **explícitos** e protege a invariante que
  importa (nenhum voto do Jev depois de uma falha de transporte — `Source`;
  é isso que mata o U13). O motivo específico "saiu 3" é a garantia no caso
  normal (sempre que a máquina respira, o teste mostra "saiu 3").

## O que a S27a **não** faz (intencional)

- Não consulta a API real (R5 — precisa de `TYPESAFE_API_KEY`).
- Não mede a latência real do Jev (idem: o teto de 1,5 s continua sendo a
  hipótese do post do herdr-jev, agora com transporte que a respeita).
