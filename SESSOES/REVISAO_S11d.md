# REVISAO_S11d — UI: modo "inserir texto novo" (arrastar caixa e digitar)

Revisado em 2026-09-18, **depois** da reconstrução do `.git` (objetos/packs perdidos em
2026-09-18). O commit original da S11d não existe mais neste repo; a revisão avalia o
**estado atual do código e dos testes**, que está íntegro no working tree. O check
"teste existente modificado" (diff contra o commit da sessão) é **N/A** — não há commit
para comparar. Atenção a isso ao reler esta revisão.

## Veredito: **APROVADO COM RESSALVAS**

## Escopo e contexto

- Sessão **M**, Fase 3b, depende de S11c / S11b / S09. Entregou o modo de inserção de
  texto novo: arrastar a caixa → digitar → escolher estilo → aplicar, com prévia, aviso e
  recusa legíveis, e undo/redo. Repete o padrão da S11c (painel → motor decide → comando
  → aviso/recusa → pilha de undo), mas **sem objeto de origem** (o usuário desenha a caixa).
- Documentação de sessão **exemplar**: 12 armadilhas nomeadas, terreno medido antes de
  executar, e um DoD de 7 itens. Mesma família de qualidade da S11c.

## Reprodução

- Build `-c Release -warnaserror`: **0 avisos / 0 erros** (ambiente restaurado pelo rebuild).
- Filtro ingênuo `FullyQualifiedName~S11d`: **4 testes** (só `S11dEvidenceTests`), todos verdes.
- Conjunto explícito `S11dEvidenceTests | TextInsertionPlannerTests`: **41 testes**, **0 falhas**.
- Mutation harness (`artifacts/mut/run.sh`): **não há caso `s11d`**. A lista suportada é
  `s14b, s11c, s14c, s14d, s15, s16, s17, s18, s19, s20, s21, s22, s23, s24, s25, s26` —
  a S11c ganhou âncora T01–T09, mas a S11d (entregue logo depois) **ficou de fora**.

| Comando | Resultado |
|---|---|
| `dotnetw test -c Release --no-build --filter "FullyQualifiedName~S11d"` | **4/4 verde** (só evidência) |
| `… --filter "FullyQualifiedName~S11dEvidenceTests\|FullyQualifiedName~TextInsertionPlannerTests"` | **41/41 verde** |
| `bash artifacts/mut/run.sh s11d` | **inexistente** (sem caso no `run.sh`) |

## O que a sessão fez bem (prova forte)

- **Unidade testável no Core, sem WPF.** `TextInsertionPlanner` (`BoxFromDrag`,
  `Preview`, `BuildBlock`) concentra a decisão; a UI só chama. Respeita a armadilha 10
  ("nenhuma regra de negócio na UI; quem decide é o motor").
- **`Gerar_Evidencia_Do_Arrasto_Ate_A_Gravacao`** — cadeia completa gesto-em-pixels →
  arquivo, em documento real (`hard-12-vetorial-sem-texto.pdf`), com **zoom 1,6 de
  propósito** (expõe erro de escala que em zoom 1 se camufla). Asserções:
  - caixa recuperada do arrasto (com guarda de vacuidade: `page.TextObjects` vazio);
  - **prefixo byte-idêntico** E **content stream original byte-a-byte igual** ao salvo;
  - tinta vermelha na caixa `> 20 px` com `0 px` antes, e `DiffRatio` fora da caixa `<= 0,001`;
  - regra de ouro documentada: o prefixo sozinho não prova (um writer que redesenhasse a
    página também o manteria) — por isso compara o stream original decodificado.
- **`Duas_Insersoes_ProduzemDoisIds_E_UndoDesfazSoAUltima`** — a promessa central da
  sessão: ids `p0/new1` e `p0/new2` **distintos** (sequência calculada no Core, não
  hardcoded em `sequence: 1`), e `Ctrl+Z` desfaz só a última. Vacuidade: até a S11d
  nenhum chamador calculava a sequência.
- **`Recusa_NaoDeixaNadaParaGravar`** — recusa por palavra indivisível → `IsRefused`, e
  asserção **explícita** de que `InsertedTextObjects`, `CollectDirtyPlans` **e**
  `HasUnsavedEdits` ficam vazios/falsos. O próprio comentário do teste diz: *"Sem esta
  asserção o teste passaria com a recusa ignorada e o bloco inserido."*
- **`Clique_Sem_Arrasto_Nao_Cria_Bloco`** — caixa vazia → `IsRefused` com "largura" na
  mensagem; nada criado.
- **Evidência em disco regenerada pelo teste** (`artifacts/analysis/s11d/`), não
  versionada — o que fica versionado é o teste e suas asserções. Padrão disciplinado,
  idêntico ao da S11c.

## Achados (3)

1. **R1 (MÉDIO) — filtro da sessão incompleto, na mesma família de S11b/S11c.** `~S11d`
   casa **4 dos 41** testes da sessão (só `S11dEvidenceTests`); `TextInsertionPlannerTests`
   (37 métodos) fica de fora porque o nome **não contém "S11d"**. S11b casava 2/79, S11c
   2/79, S11d 4/41 — três sessões com o mesmo defeito. Quem rodar `~S11d` e ver verde está
   validando ~10% da sessão. **Não é bug do código, é o filtro da revisão que não existe.**

2. **R2 (MÉDIO) — sem leg de mutação.** `run.sh` tem `s11c` mas **não tem `s11d`**. Logo, a
   cobertura de mutação do `TextInsertionPlanner` — recusa ignorada, normalização de arrasto
   invertido, cálculo de sequência (`p0/new{n}`), `BoxFromDrag` de caixa vazia — é **não
   verificada**. Mesma lacuna de S10 / S11b / S12 / S13 (todas anteriores ao harness ou fora
   dele). O que falta é exatamente medição de mutação; o código em si parece sólido.

3. **R3 (BAIXO) — `qpdf --check` / `check-pdf-invariants.py` documentado, não assertido.**
   O DoD pede os dois "limpos no arquivo salvo"; o `S11dEvidenceTests` **escreve os comandos
   no relatório** (`arrasto-levantamento.md`) mas **nenhum teste xUnit os executa como
   asserção**. Grep em `tests/` não encontrou asserção de `qpdf --check` em nenhum teste de
   inserção. Risco: uma regressão de invariants do PDF salvo passa despercebida na suíte.

## Ressalvas

- **Histórico perdido (2026-09-18).** Não foi possível diff contra o commit original da
  S11d; a revisão atesta o estado atual. Se o `.git-quebrado-20260918` ou um backup externo
  restaurar o histórico, re-rodar o diff de `TextInsertionPlanner.cs` /
  `S11dEvidenceTests.cs` para confirmar que nenhum `Assert` foi afrouxado.
- **Sem mutação (R2).** A prova de que os mutantes do planner morrem não existe.

## Decisão

**APROVADO COM RESSALVAS.** O código e os testes são dos mais sólidos da Fase 3b, e a prova
de evidência (arrasto→arquivo em documento real, tinta renderizada, recusa que não deixa
rastro) é exemplar. O que falta — leg de mutação, filtro nomeado e asserção de invariants —
é o mesmo padrão das sessões anteriores e **não bloqueia o uso**. Correção em `S11da`.
