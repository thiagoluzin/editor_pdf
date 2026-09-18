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

## Não fazer

- Não reescrever o `TextInsertionPlanner` (código aprovado).
- Não prometer "mutação perfeita": se um mutante sobreviver, ele vira achado novo, não
  abaixamos o limite.
- Não rodar `git init` se `.git-quebrado-*` já existir (convenção do incidente 2026-09-18).
