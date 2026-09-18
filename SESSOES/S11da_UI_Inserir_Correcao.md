# S11da — Correções da revisão da S11d (UI: inserir texto novo)

Sessão curta, escopo fechado nos 3 achados de `REVISAO_S11d.md`. Não toca no código
de feature da S11d (que está aprovado); só fecha as **lacunas de prova** que a
revisão apontou. Depende de S11d (revisada em `REVISAO_S11d.md`).

## Achados a fechar

| ID | Severidade | O que é | Correção |
|----|-----------|---------|----------|
| R1 | MÉDIO | Filtro `~S11d` casa 4/41 (só `S11dEvidenceTests`; `TextInsertionPlannerTests` fica fora) | Registrar o filtro explícito em `run.sh` + doc |
| R2 | MÉDIO | Sem leg de mutação (`run.sh` não tem caso `s11d`) | Adicionar caso `s11d` com âncoras T01–T0n |
| R3 | BAIXO | `qpdf --check` / `check-pdf-invariants.py` documentado, nunca assertido | Teste xUnit que executa `qpdf --check` no PDF salvo e faz assert do exit 0 + ausência de erros |

## Tarefas

1. **Filtro (R1).** No `run.sh`, acrescentar o caso `s11d` apontando para o mesmo filtro
   explícito da reprodução:
   `FullyQualifiedName~S11dEvidenceTests|FullyQualifiedName~TextInsertionPlannerTests`.
   Registrar em `INDICE.md` (linha `S11da`) que o filtro da S11d **não é** `~S11d`.
   - **Não fazer:** confiar em `~S11d` (já se provou que pega 4/41 e sai verde).

2. **Mutação (R2).** No `run.sh`, caso `s11d` com âncoras sobre `TextInsertionPlanner`:
   - `T01` recusa ignorada (o mutante que "insere mesmo recusado");
   - `T02` normalização de arrasto invertido (x1>x2 ou y1>y2);
   - `T03` cálculo de sequência (`p0/new{n}` hardcoded em `1`);
   - `T04` `BoxFromDrag` de caixa vazia (largura/altura ≤ 0);
   - `T05` content stream original reescrito (perde byte-identidade).
   Esperado: **5/5 PEGA**, `RESTAURACAO: identica`.
   - **Não fazer:** ancorar em `S11dEvidenceTests` (lento, precisa de qpdf/arquivo).

3. **Invariants (R3).** Novo `S11dInvariantsTests` (ou anexar a `S11dEvidenceTests`) que,
   após gravar, roda `qpdf --check <arquivo>` via `Process` e faz **assert** de
   `exitCode == 0` e de que a saída **não** contém `error`/`WARNING`. Assim a regressão de
   invariants do PDF salvo não passa despercebida na suíte.
   - **Guard:** pular com `Assert.Skip` (derivar de `FactAttribute`) se o `qpdf` não
     estiver no PATH — evita verde por vacuidade em máquina sem qpdf, mas não mascara.

## DoD

- [x] `run.sh` tem caso `s11d` (filtro explícito + âncoras I01–I05).
- [x] `bash artifacts/mut/run.sh s11d` → **5/5 PEGA**, restauração idêntica (md5 registrado abaixo).
- [x] Suíte `S11dEvidenceTests | TextInsertionPlannerTests` → 41/41 verde.
- [x] `S11dInvariantsTests` (ou equivalente) **asserta** `qpdf --check` no PDF salvo.
- [x] `INDICE.md`: linha `S11da`, prosa da revisão, dívida de revisão atualizada.
- [x] Commit separado (`S11da: …`); **não** `git add -A` (o S20b do vizinho está solto).

## Estado em 2026-09-18 — interrompida por queda de energia

*(Registro da janela interrompida — o mapeamento dela foi executado na seção
“Execução em 2026-09-18”, abaixo.)*

**Nenhum código foi tocado.** A janela chegou até o mapeamento e parou. Árvore
conferida limpa: HEAD `e6bcb0e`, `refs/heads/master` intacta, nenhum `.mutbak`,
suíte verde. O que fica pronto para a próxima janela:

**Filtro, medido.** O explícito casa **41** e está **41/41 verde**;
`~S11d` casa **4** (só o `S11dEvidenceTests`) e sai verde — a medição que a
revisão fez, confirmada.

```
FullyQualifiedName~S11dEvidenceTests|FullyQualifiedName~TextInsertionPlannerTests
```

**Os ids NÃO podem ser `T01`–`T05` como a tarefa 2 pede.** `T01`–`T09` já são as
âncoras da S11c no `apply.py`, e a regra 4 exige chave única no dicionário
**inteiro** — chave repetida não dá erro, o Python fica com a última definição e
o `apply.py` passa a mutar o arquivo da outra sessão (foi o que cegou a S20a).
Usar **`I01`–`I05`** (letra livre; conferido no commit `e6bcb0e`).

**Âncoras candidatas, já localizadas** (`TextInsertionPlanner.cs`):

| id | onde | mutação |
|----|------|---------|
| I01 | `Preview` (linha 431 e 444) | devolver `CanApply: true` em vez da recusa |
| I02 | `NormalizeBox` (linha 147) | **não** trocar os cantos entre si: `FromEdges` ordena, então o mutante é equivalente e sobrevive. Tirar a ordenação — construir a caixa com `x1 - x0` sem `FromEdges` |
| I03 | `NextSequence` (linha 331) | `return maior + 1;` → `return 1;` |
| I04 | `BoxProblem` (linhas 278 e 285) | mínimos de 24 × 8 pt. **`BoxFromDrag` não clampeia** — é `BoxProblem` que recusa; conferir qual dos dois o teste de caixa vazia exercita antes de ancorar |
| I05 | `IncrementalPatchWriter` | byte-identidade do stream original (a âncora ainda não foi escolhida) |

**Próximos passos, nesta ordem:**
1. `apply.py`: constante do arquivo + as 5 entradas `I01`–`I05`.
2. `run.sh`: caso `s11d` com `IDS`, o `FILTER` acima e as 5 entradas no `ARQUIVO`
   (sem o `ARQUIVO` o run morre em `unbound variable` antes de mutar nada).
3. `bash artifacts/mut/run.sh s11d` → esperado 5/5, registrar o md5.
4. `S11dInvariantsTests`: `qpdf --check` no PDF salvo, assert de `exit 0` e de
   ausência de `error`/`WARNING`; pular com `Assert.Skip` se o `qpdf` não estiver
   no PATH.
5. `INDICE.md`: linha `S11da` para `[x]`, prosa da revisão e dívida atualizada.

**Lembrar:** durante um `run.sh`, não editar `src/`, `tests/` **nem o próprio
`run.sh`** — o bash relê o script enquanto executa (S11ca).

## Execução em 2026-09-18 — 5/5 PEGA, invariants assertado

**Filtro (R1), medido.** O explícito casa **41** e está 41/41 verde no baseline;
`~S11d` casa **4** (só `S11dEvidenceTests`) e sai verde — a medição da revisão,
confirmada. Registrado no caso `s11d` do `run.sh`:

```
FullyQualifiedName~S11dEvidenceTests|FullyQualifiedName~TextInsertionPlannerTests
```

**Os ids são I01–I05**, não `T01`–`T05` como o rascunho pedia — `T01`–`T09` já
são as âncoras da S11c e a regra 4 (id único no dicionário inteiro) abortaria o
apply. Constante nova no `apply.py`: `INSERT_PLANNER =
"src/PDFStudio.Core/Editing/TextInsertionPlanner.cs"`.

**Âncoras aplicadas e o resultado de cada uma** (`artifacts/mut/run-s11d.log`):

| id | desliga | testes que pegaram |
|----|---------|--------------------|
| I01 | a recusa da caixa pequena (`Preview` passa a ignorar o problema quando a largura é positiva) | 2 — `Previa_CaixaPequena_NaoConsultaOMotor` e `Previa_CaixaPequenaSemTexto_RecusaPelaCaixaENaoPedeTexto`, com o `MotorProibido` provando que a recusa não consulta o motor |
| I02 | **a normalização dos cantos** — não a troca entre eles | 1 — `Caixa_ArrastoInvertido_DaOMesmoRetangulo` |
| I03 | `maior + 1` (a segunda inserção reusa `p0/new1` e os ids colidem) | 5 — incluindo a evidência `Duas_Insersoes_ProduzemDoisIds_E_UndoDesfazSoAUltima` |
| I04 | o piso de largura (`MinimumBoxWidthPt` → 0) | 5 |
| I05 | a referência original no array de `/Contents` (o stream original fica órfão) | 1 — `Gerar_Evidencia_Do_Arrasto_Ate_A_Gravacao`, a byte-identidade do stream 0 no hard-12 |

Duas decisões de âncora que o rascunho não previa:

- **I02 NÃO é a troca dos cantos entre si.** `NormalizeBox` delega para
  `ModelBounds.FromEdges`, que ordena com `Math.Min`/`Math.Abs` — um mutante que
  trocasse x0↔x1 produziria a MESMA caixa (mutante equivalente, regra 1) e
  sobreviveria sem lacuna nenhuma. A mutação **tira a ordenação**: constrói a
  caixa com `x1 - x0` direto, e o arrasto invertido sai com largura negativa.
- **I05 fica no `AddContentReference` do writer**, não no planner: o ramo
  `existing.StartsWith('[')` é quem monta o array — e sem a referência original
  o leitor vê só o bloco novo. O planner não monta array nenhum; a âncora do
  rascunho estava no arquivo errado.

**Prova da restauração** (md5 antes = md5 depois, e build `--no-incremental` +
suíte completa no fim do run):

```
38be3d6a55d77e0a8f88ce9209fbc840  src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs
d48c665b49eac96cda2b85d52879ee98  src/PDFStudio.Core/Editing/TextInsertionPlanner.cs
RESTAURACAO: identica (nenhum byte mudou)
build final: 0 erro(s) — suíte completa: 1346 aprovados, 0 falhas
```

**Invariants (R3).** Novo `tests/unit/.../Editing/S11dInvariantsTests.cs`, dois
testes:

1. **Positivo:** refaz a cadeia da S11d no `hard-12` (análise → bloco → comando →
   `CollectDirtyPlans` → `IncrementalPatchWriter.Apply`) e roda
   `qpdf --check` no PDF salvo via `Process` com `ArgumentList`. Asserções:
   `exitCode == 0`, o veredito `"No syntax or stream encoding errors found"` no
   stdout e **nenhum** `WARNING` em stdout/stderr.
2. **Controle negativo:** um PDF quebrado (página apontando para `/Contents 99 0 R`
   inexistente) tem de ser REPROVADO pelo qpdf (`exitCode != 0` e sem o veredito
   limpo). Sem ele, um leitor de saída errado passaria pelo positivo sem provar a
   leitura.

Duas lições medidas que o rascunho não podia saber:

- **A frase de sucesso do qpdf contém "errors"** — "…errors that qpdf cannot
  detect". A asserção `!Contains("error")` sugerida pelo rascunho recusaria
  arquivo saudável; a asserção certa é a frase de veredito + ausência de
  `WARNING`.
- **O DoD pedia `Assert.Skip`, que o xUnit 2.9 não tem.** O skip é um
  `FactAttribute` próprio (`QpdfRequiredFactAttribute`) que preenche `Skip` quando
  o `QpdfTool` não encontra o executável — aparece como IGNORADO no runner
  (visível, não um Fact verde por vacuidade). O qpdf mora em `native/qpdf/`, não
  no PATH como o rascunho presumia; a detecção usa o mesmo `IsAvailable` da S15.

Build `-c Release -warnaserror` 0/0; suíte completa **1348 aprovados, 0 falhas**
(1346 do run + os 2 testes de invariants).

## Não fazer

- Não reescrever o `TextInsertionPlanner` (código aprovado).
- Não prometer "mutação perfeita": se um mutante sobreviver, ele vira achado novo, não
  abaixamos o limite.
- Não rodar `git init` se `.git-quebrado-*` já existir (convenção do incidente 2026-09-18).
