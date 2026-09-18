# S11ca — evidência, filtro e a mina do teste de reflow (S11c)

**Fase 3b (fechamento) · Tamanho: P · Depende de: S11c · Risco: baixo**
**Achado em 2026-09-18** na revisão da S11c (ver `SESSOES/REVISAO_S11c.md`).

## Objetivo

Fechar as lacunas que a revisão da S11c mediu. A S11c é a **sessão mais bem
documentada do projeto** — terreno medido antes de executar, 10 armadilhas, 3 achados
próprios (um crítico), 7 pendências registradas, 4 capturas versionadas e **9/9
mutantes mortos**. O que falta é **durabilidade da evidência** e **clareza de uma
mina**.

O código de produção **não precisa mudar**. Nada de UI nesta sessão.

## Os achados, medidos

1. **R1 (MÉDIO) — o `9/9` da mutação era verdade, mas não havia log.** O commit
   afirma "9/9 mutacoes T01-T09 pegas"; as âncoras existem (`apply.py:111-159`) e o
   caso existe no `run.sh` (linha 37), mas `ls artifacts/mut/ | grep s11c` devolvia
   **vazio**. Re-executado na revisão: **9/9 PEGA**, `RESTAURACAO: identica`
   (md5 `3743ca75…`), suíte **1307/1307**. **O achado é do processo, não da S11c:**
   `artifacts/` é ignorado pelo git e o harness **não escreve log sozinho** (os logs
   vêm de redirecionamento manual). Medido: das **17** sessões com caso no `run.sh`,
   **5 não têm log nenhum** — `s11c`, `s14b`, `s17`, `s18`, `s25`.
2. **R2 (MÉDIO) — um teste de evidência assere um defeito existente.**
   `S11cEvidenceTests.Evidencia_Corpo_Maior_Reflui_Com_Aviso` vai ficar **vermelho
   quando o reflow for corrigido** — de propósito, para forçar a próxima janela a
   atualizar o `BLOQUEIOS.md`. A intenção é boa; o efeito é uma **mina** sem aviso no
   ponto da asserção.
3. **R3 (ALTO, herança) — o defeito de reflow está aberto e a suíte não o vê.** Pedir
   corpo 20 pt num bloco de 16 pt em `hard-09` gera arquivo **válido** com a **tinta
   errada**: 5 linhas desenhadas em **20,5 pt** num bloco de **124 pt**. Causa: `Td`
   traduz em **unidades de texto não escaladas** (`Tf` escala glifos, `cm` escala
   coordenadas), e o modelo **não distingue** os dois casos porque o analyzer dobra o
   `Tf` em `TransformMatrix`. **A S13 não pegou** porque `DiffRatioInside > 0` ("algo
   mudou na região") **não é asserção de layout** — falta a de **separação**.
4. **R4 (BAIXO) — `~S11c` casa 3 dos 23 testes** (só o `S11cEvidenceTests`). O
   `run.sh` já usa o filtro **correto** (as 2 classes); falta a **convenção**.

## Tarefas

1. **O harness passa a gravar o próprio log (R1).** Nome determinístico
   (`run-<sessao>.log`) escrito pelo `run.sh`, sem depender de redirecionamento
   manual. Resolve as 5 sessões sem log de uma vez. **Rede de segurança:** o
   **resultado** (N âncoras, N mortas, md5 de restauração) passa a ser escrito
   **dentro do documento da sessão**, que é versionado — `artifacts/` não é.
2. **Tirar a mina do teste de reflow (R2).** Mover a asserção do defeito para um teste
   próprio e nomeado (`Defeito_Aberto_ReflowEmpilhaAsLinhas`), de modo que quem corrigir
   o reflow **apague um teste** em vez de "consertar" um que estava certo. Se a
   asserção ficar onde está, o nome tem de dizer que ela falha de propósito, e a
   sessão do writer tem de listar este arquivo como **parte do escopo**.
3. **Registrar a convenção de filtro (R4)** no `run.sh`/`CONTRATO.md`: o filtro de
   sessão é **a lista de classes**, nunca `~SXX`. Vale para as 5 sessões já no harness.
4. **NÃO corrigir o reflow aqui (R3).** O dono é o **writer** (`IncrementalPatchWriter`),
   nomeado pelo `BLOQUEIOS.md`, e a correção é uma sessão própria. Esta sessão só
   garante que a **evidência** do defeito sobreviva (tarefa 2). Se a janela tiver folga
   e o writer estiver livre, **abrir a sessão do reflow** — não fazer de carona.
5. **Evidência:** `artifacts/analysis/s11c/` já existe e é boa; acrescentar o
   `export.txt` com os números que hoje só vivem no levantamento **não versionado**
   (as medidas do reflow, a contagem de pixels, o md5).

## Definição de pronto

- [ ] `run.sh` grava `run-<sessao>.log` sozinho, e rodar `s11c` de novo produz o log
      **sem** redirecionamento manual
- [ ] O resultado da mutação da S11c está escrito no documento da sessão
      (9 âncoras, 9 mortas, md5 `3743ca75…`) — não só em `artifacts/`
- [ ] A asserção do defeito de reflow está num teste **nomeado** e comentado, ou o
      teste existente diz no nome/ponto que falha de propósito
- [ ] A convenção do filtro de sessão está registrada
- [ ] `build -c Release -warnaserror` 0/0 e suíte completa verde
- [ ] Evidência atualizada em `artifacts/analysis/s11c/`

## Não fazer

- **Não** corrigir o reflow nesta sessão: é do writer e tem sessão própria (o
  `BLOQUEIOS.md` já nomeia o dono). **Não** trocar `LineStepTextUnits` por
  `LineStepPt` — conserta o `hard-09` e quebra todo arquivo que escala por `cm`.
- **Não** tocar em `PDFStudio.UI`/`App` nem na UI do painel: a fiação está entregue e
  provada por captura.
- **Não** mexer em undo/redo, no writer nem no `EditPlanBuilder` (o "Não fazer" da
  S11c continua valendo).
- **Não** alterar testes existentes nem golden.

## Commit

`S11ca: log de mutacao do harness + teste de reflow nomeado + convencao de filtro`
