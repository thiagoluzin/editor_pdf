# Revisão S14 — Reconstrução de fonte (nível 3): **PARCIAL**

> Relatório de entrega (contrato §78 / §9). **Sessão incompleta e honesta**,
> conforme §6.5: a tarefa 3 (embutir a fonte) não coube nesta janela e está
> registrada em `SESSOES/BLOQUEIOS.md`. Não foi improvisada meia-solução.

## FEATURE

Permitir digitar caracteres que não existem no subset embutido do PDF. A S14
entrega aqui a **camada de decisão**: descobrir qual fonte cobre os glifos que
faltam, comparando **métricas medidas**, e decidir se a licença permite embutir
— recusando quando não permite.

## IMPLEMENTED

- **`IFontResolver` / `FontResolver`** (Core, sem WPF): cadeia de candidatas —
  família original instalada → equivalente métrica → mesma classe tipográfica →
  fallback genérico. A escolha é por **métrica medida**, nunca pelo nome
  (armadilha 4).
- **Cobertura por glifo com NFC** (armadilhas 5 e 10): o texto é normalizado
  para NFC e cada caractere precisa ter glifo (`.notdef` rejeita a candidata).
  Nunca se digita com glifo faltando.
- **`FontEmbeddingPolicy`** (armadilha 3): lê `fsType` da tabela `OS/2` do
  arquivo da fonte. `fsType` 2 (restrito), 4 (preview & print) ou bitmap-only
  → **recusa**. Sem arquivo ou sem conseguir ler → **recusa** (não há como
  afirmar que a licença permite).
- **`FontSubstitution`** registrada no `EditPlan` com métricas e motivo, para a
  escolha ser **reprodutível** entre sessões (armadilha 12).
- **`TextEngine`** passa a consultar o resolvedor quando faltam glifos e
  carrega a substituição no plano (com resolvedor injetável, para teste não
  depender das fontes do host).

## FILES CREATED

- `src/PDFStudio.Core/Editing/FontResolver.cs`
- `src/PDFStudio.Core/Editing/FontEmbeddingPolicy.cs`
- `tests/unit/PDFStudio.Tests.Unit/Editing/FontResolverTests.cs` (16 testes)
- `SESSOES/BLOQUEIOS.md` (registro do que travou)
- `SESSOES/REVISAO_S14.md` (este relatório)

## FILES MODIFIED

- `src/PDFStudio.Core/Editing/ITextEngine.cs` — `Substitution` opcional no
  `TextEditPlan`.
- `src/PDFStudio.Core/Editing/TextEngine.cs` — construtor com `IFontResolver`;
  `FamilyFromBaseFont`; branch de glifo ausente resolve e registra.

## TESTS CREATED

16 em `FontResolverTests.cs`:

| Grupo | Testes |
|---|---|
| Métrica (nº 4) | distância zero / relativa / acima da tolerância |
| Licença (nº 3) | `fsType` 2, 4 e bitmap-only **recusam**; 0 e editável permitem; sem arquivo recusa |
| `ReadFsType` | lê de **sfnt sintético** montado no teste; `ttcf` devolve nulo |
| Cobertura/NFC (nº 5, 10) | 'ç' resolve; precomposto == composto; resolução repetida escolhe a mesma |
| Integração | glifo ausente carrega a substituição no plano (resolvedor stub) |

## PASSED

16/16 S14; **363/363** no total (347 herdados + 16). Build `-c Release
-warnaserror` **0 Aviso(s) 0 Erro(s)**.

## FAILED

1 (na primeira rodada) — aritmética do **teste**, não do código: a distância
relativa usa o maior dos dois como denominador (medida simétrica), então
500→550 é 50/550 = 9,09%, não 10%. Corrigido com o cálculo explícito no teste.

## NOT DONE — tarefa 3 (embutir a fonte)

**"Embutir a nova fonte (ou novo subset) no patch incremental, como recurso
novo" não foi implementada.** Sem ela o plano segue `CanApply = false`: o motor
resolve e informa, mas não grava. Registrado em `BLOQUEIOS.md` com a causa
técnica: o `IncrementalPatchWriter` só reusa o número do content stream e
**nunca cria objetos novos** — embutir fonte exige `/FontFile2`,
`/FontDescriptor`, `/Font` e redefinir `/Resources` (da página ou do XObject),
o que reintroduz a cascata que a S12 evitou de propósito.

## REAL PDFs TESTED

O resolvedor roda sobre fontes reais do host (cobertura de 'ç'), mas **nenhum
PDF foi gravado com fonte nova** — a gravação é justamente o que falta.

## KNOWN LIMITATIONS

1. **Embedding não implementado** (acima). DoD "digitar 'ç' e o caractere
   aparece" **não** cumprido.
2. **Candidatas são uma lista curada**, não todas as fontes instaladas
   (varredura completa exigiria criar centenas de typefaces por edição).
3. **`WindowsFontFileLocator` varre a pasta de fontes** e não foi validado em
   teste real — os testes usam localizador stub.
4. **Substituição não recalcula posições** da linha (armadilha 1): quando a
   métrica diverge, o plano é recusado, que é o comportamento seguro.
5. **`EditCapability = REBUILT`** (tarefa 5) não foi adicionado: sem a gravação,
   um valor novo no enum não teria comportamento associado.

## REGRESSIONS FOUND

Nenhuma. 347 testes herdados seguiram verdes.

## NEXT STEP

Estender o `IncrementalPatchWriter` para criar objetos novos (`/FontFile2`,
`/FontDescriptor`, `/Font`) e redefinir `/Resources`, mantendo o pixel diff da
S13 verde; decidir a política de subset (fonte inteira × subset, lembrando que
a especificação proíbe `fontTools` em runtime).

---

## §9 — itens exigidos pelo contrato

1. **O que foi feito:** resolvedor de fonte por métricas medidas, cobertura por
   glifo com NFC, gate de licença `fsType` que recusa, e registro reprodutível
   da substituição no plano.
2. **Arquivos:** listados em FILES CREATED / MODIFIED.
3. **Decisões:** comparar **métricas medidas** e não o nome; recusar `.notdef`;
   `fsType` é **recusa**, não aviso; sem poder verificar a licença, recusa;
   resolvedor injetável para teste não depender do host.
4. **Riscos:** embedding ausente (DoD não cumprido); candidatas curadas;
   localizador de arquivo não validado em teste real.
5. **Pendências:** tarefa 3 (embedding) — detalhada em `BLOQUEIOS.md`; tarefa 5
   (`EditCapability = REBUILT`); aviso na UI com ícone/tooltip (tarefa 4) além
   do texto no `Warning`.
