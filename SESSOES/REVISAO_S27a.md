# Revisão S27a — transporte real do slot Jev, leg e harness escopado

Revisão em **modo rápido** (CONTRATO §6b) executada em 2026-09-19,
imediatamente após a sessão e **antes de abrir a S20c** — regra da casa:
revisar antes de avançar. Formato enxuto de propósito; o escaneamento
completo (terreno, costura, UIA) fica para as sessões do plano.

## Veredito: **APROVADO SEM RESSALVAS**

## 0. Evidência de verificação (fresca, da própria janela)

A revisão **não re-executou nada** — §6b.1 manda um ciclo por janela, e a
evidência abaixo é da janela da S27a (logs em `artifacts/mut/`):

- Leg `s27a` completo com build escopado: **13/13 PEGA**, com assassinos
  idênticos **teste por teste** em duas rodadas independentes (a segunda já
  com o teste do teto endurecido).
- Restauração **md5-idêntica**; build final `--no-incremental` 0 erros;
  suíte completa **1386/1386**. A única falha intermediária foi o teto fixo
  de 3 s do teste do neto sob host saturado (5734 ms) — corrigido com o
  porquê medido no commit `e81107a`, re-validada por run inteiro.
- Comparação A/B do build escopado: 10 s vs 21 s por mutante (−52%).

## 1. O que a revisão leu

`git show 75f2f3e` (serviço + testes + docs + Jev em `DEPENDENCIAS.md`) e
`e81107a` (harness escopado + `state.py` + teto); o doc da sessão contra as
claims; o código em disco, que contém as correções pós-commit da janela.

## 2. O que a sessão acertou (o que vale registrar)

- **Ordem do transporte, cada decisão com porquê comentado**: Register →
  leitores → escrita cancelável → `WaitForExitAsync` → `ThrowIf` → checagem
  de exit. O stderr é drenado **sem** token (dreno incondicional — exatamente
  o que se quer); o `Kill` não relança e a distinção chamador/teto mora no
  filtro de `DecidirAsync`, não no transporte.
- **O neto como controle positivo**: U12 (`Kill(false)`) é morto por um teste
  que constrói o cenário real da lição da S16a — sem o neto, o mutante seria
  imortal e o leg mentiria "13/13".
- **Recusa explícita como invariante, não como literal**: U13 é morto pelo
  `Source` (nenhum voto do Jev após falha de transporte), não pelo motivo
  específico — a asserção sensível a carga foi degradada com honestidade e a
  invariante forte ficou.
- **R4 com as DUAS culturas** (`Current` + `Default`): os formatadores async
  reescrevem a cultura da thread após o `await` — só travar `CurrentCulture`
  deixaria o mutante de cultura vivo em host en-US.
- **O doc diz o que não fez**: o teste do stdin declara em comentário que
  não prova a escrita sozinho (quem prova é o eco) — honestidade que evita
  falsa confiança na próxima manutenção.

## 3. Observações (sem ação; nenhuma com defeito medido)

1. **Contagem de processos é global**: `GetProcessesByName` conta qualquer
   PowerShell da máquina — um interpretador alheio nascido entre o basal e o
   `depois` daria falso vermelho no teste do teto. Nunca ocorreu em nenhuma
   rodada de hoje; só endurecer (contar por PID/linha de comando) se o flake
   aparecer medido.
2. **`Kill` no callback do Register só trata `InvalidOperationException`**
   (processo já saiu). Uma `Win32Exception` de falha da API (raro — filho
   elevado) escaparia do callback. Teórico, não medido; quem mexer no
   transporte pela próxima vez amplia o catch **junto com um teste**.
3. **R5 segue em pé** (latência real do Jev não medida —
   `TYPESAFE_API_KEY`): pendência já registrada do slot, não é dívida da
   S27a.

## 4. Encaminhamento

Nada a encaminhar. A dívida de revisão segue **zerada** e a **S20c está
desbloqueada** (`S20c_Edicao_Regiao_UI.md`, spec endurecida com oráculo de
byte-identity e 10 armadilhas com teste).
