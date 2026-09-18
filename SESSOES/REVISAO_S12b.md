# Revisão S12b — Save/Save As na UI conectado ao IncrementalPatchWriter

> Relatório de entrega (contrato §78 / §9). Micro-passo que fecha o ciclo
> S11 → S12: o plano que o motor calcula agora **chega ao arquivo** pela UI.
> Gauntlet completo: PLAN → IMPLEMENT → BUILD → STATIC → UNIT → INTEGRATION →
> REAL DOCUMENT → BREAK → FIX → REGRESSION.

## FEATURE

Conectar os comandos **Salvar** (Ctrl+S) e **Salvar como...** da UI ao
`IncrementalPatchWriter` (S12), para que a edição de texto feita no viewer seja
gravada no PDF por incremental update — sem reescrever o arquivo, preservando a
byte-identidade do que não foi editado (regra de ouro, contrato §2).

Antes da S12b o `IncrementalPatchWriter` existia e era testado, mas **nenhum
caminho da UI o chamava**: o usuário editava e não havia como gravar.

## IMPLEMENTED

- **`EditPlanBuilder`** — helper de domínio (**sem WPF**) que varre as
  `PageModel`s e devolve os `TextEditPlan` aplicáveis dos objetos modificados
  (`CurrentText != OriginalText` **e** `plan.CanApply`). Também expõe
  `HasUnsavedEdits`. É o **ponto único** da regra "só grava o que o motor
  consegue aplicar" — a UI e os testes consomem o mesmo código.
- **`PdfViewerViewModel`** — `GetDirtyEditPlans()` e `HasUnsavedEdits` delegam
  ao `EditPlanBuilder`, varrendo **todas** as páginas do modelo de análise (não
  apenas as realizadas/visíveis).
- **`MainViewModel`** — `SaveCommand` e `SaveAsCommand`
  (`AsyncRelayCommand`), habilitados somente quando há edição não gravada;
  `Ctrl+S` ligado nos `InputBindings` da `MainWindow`. `SaveAsync` grava no
  próprio arquivo; `SaveAsAsync` abre o `SaveFileDialog` e grava em novo arquivo.
  Ambos passam por `WriteAndReloadAsync`.
- **`WriteAndReloadAsync`** — aplica os planos e **reabre** o arquivo salvo.
  Não é cosmético: os offsets do content stream mudam a cada gravação, então o
  `OperatorRange` do modelo em memória fica defasado e um segundo Save
  **corromperia o arquivo**. Reabrir reanalisa e devolve um modelo fresco.
- **Guarda de zero planos** — um objeto não-Native pode estar "sujo"
  (`CurrentText != OriginalText`, o que habilita Salvar) e ainda assim produzir
  **0** planos aplicáveis; o writer lançaria `ArgumentException`
  (`plans.Count == 0`). Os comandos recusam antes, com
  "Nenhuma edição aplicável para salvar".

## FILES CREATED

- `src/PDFStudio.Core/Editing/EditPlanBuilder.cs`
- `tests/unit/PDFStudio.Tests.Unit/Editing/EditPlanBuilderTests.cs`
- `SESSOES/REVISAO_S12b.md` (este relatório)

## FILES MODIFIED

- `src/PDFStudio.UI/Viewing/PdfViewerViewModel.cs` — `GetDirtyEditPlans()`,
  `HasUnsavedEdits`, `EnumeratePageModels()`; mensagem de commit corrigida
  (dizia "a gravação vem na S12").
- `src/PDFStudio.App/ViewModels/MainViewModel.cs` — `SaveCommand`,
  `SaveAsCommand`, `HasUnsavedEdits`, `SaveAsync`, `SaveAsAsync`,
  `WriteAndReloadAsync`; notificação de `CanExecute` em Undo/Redo e na
  conclusão de edição.
- `src/PDFStudio.App/Services/IFileDialogService.cs` — `SavePdfAs`.
- `src/PDFStudio.App/Services/FileDialogService.cs` — `SaveFileDialog`.
- `src/PDFStudio.App/MainWindow.xaml` — itens "Salvar"/"Salvar como..." ligados
  aos comandos; `KeyBinding` Ctrl+S.
- `MAPA_ESTADO.md` (§12 título, contagem de testes, §12.4 e novo §12.6).

## TESTS CREATED

4 em `EditPlanBuilderTests.cs`:

| Teste | Quebra |
| --- | --- |
| `CollectDirtyPlans_DeObjetoModificado_RetornaPlanoAplicavel` | coleta de plano de objeto modificado |
| `CollectDirtyPlans_IgnoraObjetoNaoAplicavel` | **guarda**: objeto não-Native editado → 0 planos |
| `DocumentoReal_ColetaESalva_PdfPigEPdfiumLeem` | ponta a ponta no corpus: PdfPig + PDFium leem, prefixo byte-idêntico |
| `SaveEncadeado_ComReanalise_NaoCorrompe` | 2 saves com reanálise entre eles (prova o `WriteAndReloadAsync`) |

Todos com **guarda de vacuidade** (`Assert.True(found, …)`) em vez de
`SkipTestException` — se o corpus deixar de conter o caso motivador, o teste
falha em vez de passar sem medir.

## PASSED

4/4 S12b; **333/333** no total (329 herdados + 4 novos). Build `-c Release
-warnaserror` **0 Aviso(s) 0 Erro(s)**.

## FAILED

0.

## REAL PDFs TESTED

- `EditPlanBuilderTests` varre o corpus, edita o primeiro arquivo compatível
  (xref tradicional + objeto Native top-level) e grava de verdade: **PdfPig lê o
  novo texto, PDFium abre e renderiza**, e o prefixo do original permanece
  byte-idêntico.

## KNOWN LIMITATIONS

- **Teste visual de WPF não executável** neste ambiente headless. A lógica de
  gravação é exercitada headless (coleta de planos, gravação, reanálise,
  encadeamento); o que fica sem cobertura direta é só o clique no item de menu.
- As limitações do writer continuam as da S12 (`/ObjStm`, xref stream,
  `/Encrypt`, `/Sig`, `/Linearized` recusados) — ver `REVISAO_S12.md`.

## REGRESSIONS FOUND

Nenhuma. 329 testes herdados seguiram verdes.

## FIXED

1. **`SkipTestException` não existe** neste projeto (não é primitiva do xUnit
   aqui). Reescrito como guarda de vacuidade `Assert.True(found, …)` — que
   também satisfaz a regra do contrato contra teste vazio.
2. **Nome errado de arquivo do corpus** (`sample-01.pdf`): o corpus usa nomes
   descritivos (`sample-01-texto-1pagina.pdf`).
3. **Zero planos aplicáveis** (achado do break-test): defendido com a guarda em
   `SaveAsync`/`SaveAsAsync`.

## NEXT STEP

**S13 — Reflow nível 2 + verificação por pixel diff.**

---

## §9 — itens exigidos pelo contrato

1. **O que foi feito:** `EditPlanBuilder` (ponto único de coleta de planos),
   `SaveCommand`/`SaveAsCommand`/Ctrl+S na UI, diálogo "Salvar como", e
   `WriteAndReloadAsync` que grava por incremental update e **reabre** o arquivo
   para manter o modelo fresco.
2. **Arquivos:** listados em FILES CREATED / MODIFIED.
3. **Decisões:** a regra de coleta de planos vive no **Core, sem WPF**, e é
   compartilhada por UI e testes (evita divergência entre o que a UI grava e o
   que o teste grava); reabrir depois de salvar é obrigatório, não opcional
   (offsets mudam); recusar antes de chamar o writer com 0 planos.
4. **Riscos:** o reload reinicia a pilha de undo e a seleção (comportamento a
   confirmar na revisão); o teste visual segue sem cobertura headless; as
   recusas do writer (`/ObjStm` etc.) chegam à UI como `NotSupportedException`
   tratada.
5. **Pendências:** cobertura visual do fluxo Salvar; `/ObjStm`/cripto/assinatura
   seguem para S16/S15/S25.
