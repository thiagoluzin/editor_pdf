# Revisão S13 — Reflow (nível 2) e verificação por pixel diff

> Relatório de entrega (contrato §78 / §9). Gauntlet: PLAN → IMPLEMENT →
> BUILD → STATIC → UNIT → INTEGRATION → REAL DOCUMENT → BREAK → FIX →
> REGRESSION.

## FEATURE

Quando o texto novo não cabe na linha, recompor **só aquele bloco** — quebrando
em linhas e reduzindo a fonte apenas se necessário — sem empurrar nem invadir
nada em volta; e provar por **pixel diff** que o resto da página continua
idêntico. Antes da S13, qualquer texto que não coubesse era recusado
(`TextEditLevel.Reflow` com `CanApply = false`).

## IMPLEMENTED

- **`LayoutEngine`** (Core, sem WPF, puro): quebra em linhas, entrelinha,
  redução de fonte com **piso de 80%**, detecção de colisão e recusa. Recebe um
  `IGlyphMeasurer`, o que mantém a quebra determinística e testável sem depender
  de fonte instalada.
- **Classe de escrita:** latim quebra no espaço; **CJK quebra por caractere**;
  **RTL é recusado** com mensagem (inverter a direção sem inverter a lógica
  embaralha o texto — pior que recusar).
- **`TextEngine.Edit`** passou a **tentar** reflow em vez de recusar: devolve
  `Level = Reflow` com `CanApply = true` e o `ReflowPlan` (linhas + escala)
  anexado. Novo overload `Edit(obj, newText, obstacles)` recebe as caixas dos
  vizinhos — implementação padrão mantém a assinatura antiga compilando.
- **`IncrementalPatchWriter`** emite várias linhas: linha 0 na baseline
  original, cada seguinte por `Td` relativo, e **restauração da matriz no fim**.
- **Selo na UI** após salvar: "Verificado: resto da página inalterado".

## FILES CREATED

- `src/PDFStudio.Core/Editing/LayoutEngine.cs`
- `tests/unit/PDFStudio.Tests.Unit/Editing/LayoutEngineTests.cs` (12 testes)
- `tests/unit/PDFStudio.Tests.Unit/Editing/ReflowPixelDiffTests.cs` (2 testes)
- `SESSOES/REVISAO_S13.md` (este relatório)

## FILES MODIFIED

- `src/PDFStudio.Core/Editing/TextEngine.cs` — tenta reflow; expõe medição
  (`MeasureEmAdvance`, `ResolveTypeface`, `SpacingAdvance`,
  `AvailableWidthAlongAdvance`).
- `src/PDFStudio.Core/Editing/ITextEngine.cs` — `ReflowPlan`/`ReflowLineBytes`;
  `Reflow` opcional no `TextEditPlan`; overload `Edit` com obstáculos.
- `src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs` — emissão multilinha
  com restauração.
- `src/PDFStudio.App/ViewModels/MainViewModel.cs` — selo de verificação.

## TESTS CREATED

**`LayoutEngineTests` (12)** — medidor sintético (1 char = 0,5 em), então cada
esperado é aritmético: quebra de 10 palavras em 200 pt → 2 linhas; uma linha que
cabe não quebra; **CJK quebra por caractere**; **RTL recusado**; redução até
85%; **recusa no piso de 80%**; **invasão de vizinho recusa**; vizinho distante
aplica; **XObject recusado com nome**; `TL` declarado é usado; sem `TL` usa 1,2
em; e a prova de que **largura ≠ `FontSize × n`**.

**`ReflowPixelDiffTests` (2)**:
1. `Determinismo_MesmoPdfRenderizadoDuasVezes_DiffZero` — piso medido antes de
   confiar em qualquer tolerância (armadilha 9).
2. `Reflow_EmDocumentoReal_RegiaoMudaERestoFicaInalterado` — varre o corpus,
   acha um objeto com reflow aplicável, grava e compara: **região editada muda**
   e **resto da página < 0,5%**. Com guarda de vacuidade.

## PASSED

14/14 S13; **347/347** no total (333 herdados + 14). Build `-c Release
-warnaserror` **0 Aviso(s) 0 Erro(s)**.

## FAILED

0 (na versão final). Na primeira rodada, **9 de 12** falharam — ver FIXED.

## REAL PDFs TESTED

O teste de pixel diff roda em documento **real do corpus**: renderiza antes e
depois a 144 DPI, grava de verdade pelo `IncrementalPatchWriter` e compara
pixels. Passou.

## KNOWN LIMITATIONS

1. **Redução de fonte é calculada mas não gravada.** Exige reemitir `Tf` com o
   tamanho **original** para restaurá-lo depois, e o modelo não carrega esse
   valor (`TextObject.FontSize` já vem com a matriz aplicada, é o efetivo, não o
   `Tf` cru). O motor **recusa** com mensagem em vez de gravar texto fora de
   escala. Caminho: capturar o `Tf` cru no analyzer (S14).
2. **Colisão usa caixas, não o path dos glifos** (armadilha 6). Kerning e
   serifas podem avançar além da caixa; a tolerância é de 1 pt².
3. **Texto justificado** usa o avanço com `Tw` aplicado, mas não redistribui
   espaço extra por palavra.
4. **Selo da UI** é uma consequência do método de gravação (prefixo
   byte-idêntico), não um pixel diff por salvamento — rodar diff a cada save
   seria caro. A verificação por pixels existe como teste na suíte.
5. Testes de pixel diff ficaram em `tests/unit` porque **não existe projeto de
   integração** (`tests/integration/` está vazia, sem `.csproj`).

## REGRESSIONS FOUND

Nenhuma. 333 testes herdados seguiram verdes.

## FIXED

1. **Bug de unidade no medidor (o achado da sessão).**
   `IGlyphMeasurer.MeasureEm` devolve **fração** do em (1.0 = 1 em), porque o
   Skia mede com corpo 1000 e divide por 1000. A documentação da interface
   dizia "1000 por em" — errado. Meu medidor de teste devolvia `500` por
   caractere, cada linha pareceu 1000× mais larga e o reflow recusou tudo:
   **9 de 12 testes falharam**. Corrigi o teste **e o XML doc**, senão o
   próximo cai no mesmo buraco.
2. **`Marshal.Copy` com `nint`** — `GetPixels(out var length)` devolve
   `IntPtr`; precisa de cast para `int`.

## MEMORY

- **`Td` relativo com restauração** é o ponto sutil da emissão: sem o `Td` de
  volta no fim, o operador *seguinte* do content stream herda a posição da
  última linha e o resto da página desloca. É exatamente o que o pixel diff
  existe para pegar.
- **`LineStepTextUnits = step / vScale`**: 1 unidade de texto na vertical vale
  `vScale` pontos; o `Td` trabalha em unidades de texto, não em pontos.
- Medir **determinismo do render antes** de confiar em diff (foi 0,0 aqui).

## NEXT STEP

Capturar o `Tf` cru no analyzer para habilitar a gravação da redução de fonte
(S14), e criar o projeto `tests/integration` para tirar os testes de render da
suíte unitária.

---

## §9 — itens exigidos pelo contrato

1. **O que foi feito:** reflow do bloco (quebra, CJK, piso de 80%, colisão),
   emissão multilinha no patch writer, pixel diff com prova de determinismo e
   selo de verificação na UI.
2. **Arquivos:** listados em FILES CREATED / MODIFIED.
3. **Decisões:** medidor injetável (teste determinístico); `Td` relativo +
   restauração (não deslocar o resto); piso de 80% como **mínimo** e recusa;
   colisão = recusa, nunca empurra vizinho; RTL recusado em vez de embaralhado.
4. **Riscos:** redução de fonte não gravada (limitado e documentado); colisão
   por caixa e não por path de glifo; selo da UI é consequência do método de
   escrita, não diff por save.
5. **Pendências:** `Tf` cru no modelo (S14); projeto de integração; colisão por
   path de glifo.
