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

- [ ] `run.sh` tem caso `s11d` (filtro explícito + âncoras T01–T05).
- [ ] `bash artifacts/mut/run.sh s11d` → **5/5 PEGA**, restauração idêntica (md5 registrado).
- [ ] Suíte `S11dEvidenceTests | TextInsertionPlannerTests` → 41/41 verde.
- [ ] `S11dInvariantsTests` (ou equivalente) **asserta** `qpdf --check` no PDF salvo.
- [ ] `INDICE.md`: linha `S11da`, prosa da revisão, dívida de revisão atualizada.
- [ ] Commit separado (`docs S11da: …`); **não** `git add -A` (o S20b do vizinho está solto).

## Estado em 2026-09-18 — interrompida por queda de energia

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

## Não fazer

- Não reescrever o `TextInsertionPlanner` (código aprovado).
- Não prometer "mutação perfeita": se um mutante sobreviver, ele vira achado novo, não
  abaixamos o limite.
- Não rodar `git init` se `.git-quebrado-*` já existir (convenção do incidente 2026-09-18).
