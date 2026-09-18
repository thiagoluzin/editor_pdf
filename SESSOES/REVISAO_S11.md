# Revisão S11 — TextEngine nível 1 (Native Edit)

**Fase:** 3 · Edição (crítica) · **Tamanho:** G · **Risco:** ALTO
**Veredito provisório:** **APROVADO COM RESSALVAS** (aguarda revisão humana e S12)
**Build:** 0 Aviso(s), 0 Erro(s), `-warnaserror`
**Testes:** 318 / 318 verde (38+ novos na S11)

---

## FEATURE

`ITextEngine.Edit(TextObject, string) → TextEditPlan` decide **Native / Reflow /
FontReconstruction / Reconstruction** e devolve o estado preservado do operador
para que a S12 reescreva o PDF por incremental update. Acompanha um
**editor in-place** (TextBox sobre o quadrilátero do objeto) no modo
"Editar PDF" — duplo clique abre a caixa, Enter commita, Esc cancela.
A S12 grava no arquivo; esta sessão **só produz o plano**.

## IMPLEMENTED

- `TextEditLevel { Native=1, Reflow=2, FontReconstruction=3, Reconstruction=4 }`.
- `TextEditPlan` com `Level, CanApply, NewText, State, MissingGlyphs, Warning,
  Confidence, EncodedBytes, EncodingKind, MeasuredWidthPt, AvailableWidthPt,
  DropKerning`.
- `TextEditState` preserva `ObjectId, SourceStreamId, OperatorRange, FontBaseFont,
  FontWeight, FontIsItalic, FontSize, HorizScale, Rise, RotationDegrees,
  BaselineX, BaselineY, FillColor, FillColorUnresolved`.
- Pré-condições recusadas com motivo:
  `Confidence<0.999`, `Tr>=3`, `WritingMode!=Horizontal`,
  Identity-H sem `/ToUnicode`, `Unsupported` encoding, `!IsNativelyEditable`.
- Medição no **espaço da matriz** (não da página): `hScale=hypot(A,B)`,
  `vScale=hypot(C,D)`, rotação do **quad** (não da matriz — `TransformMatrix`
  está em PAGE space, `Quad` em DISPLAYED space).
- Encoding: WinAnsi via tabela Windows-1252 explícita (0x80–0x9F correto:
  €=0x80, ’=0x92), Identity-H → hex `<....>` (2 bytes BE), escapes
  `( ) \` e controles nomeados.
- `TJ` com array de operandos → `DropKerning=true` (nunca reaproveitar kerning).
- `Tc`/`Tw` em **unidades de texto, não escalados pelo font size** (medido em
  hard-06: 54 pt, não 600).
- `InlineEditLayout` (UI-agnóstico) e `InlineTextEdit` (WPF binding).
- Duplo clique na página abre a caixa; Enter / LostFocus commitam;
  Esc / clique fora cancelam.
- Veredito do **motor**, não da UI: `box.CanApply` + `box.Warning` dirigem
  o status bar. Nenhuma referência a `EditCapability.` em `PDFStudio.UI`
  (regra S09, validada por `OverlaySourceInvariantTests`).

## FILES CREATED

| Caminho | Função |
|---|---|
| `src/PDFStudio.Core/Editing/ITextEngine.cs` | contrato `ITextEngine.Edit`, `IPatchWriter.Apply` (stub S12), records `TextEditState`/`TextEditPlan`/`TextEncodingKind` |
| `src/PDFStudio.Core/Editing/TextEngine.cs` | implementação: medição SkiaSharp 4.x (`SKFont`), encoding, decisão de nível |
| `src/PDFStudio.Core/Editing/InlineEditLayout.cs` | layout do TextBox (UI-agnóstico, testável) |
| `src/PDFStudio.UI/Viewing/InlineTextEdit.cs` | wrapper WPF para binding XAML |
| `tests/unit/PDFStudio.Tests.Unit/Editing/TextEngineTests.cs` | 38+ testes (DoD 01–11, encoding, recusas, layout, corpus real) |
| `artifacts/drive_s11.py` | driver ctypes para o teste visual (baseado em `drive_s09.py`, passo `dd:` para duplo-clique) |
| `artifacts/analysis/textedit/textedit-levels.txt` | evidência: distribuição de níveis por arquivo do corpus |
| `artifacts/analysis/textedit/mesmo-texto.txt` | evidência: "mesmo texto cabe" por arquivo (vai para 0 após correção de available-width) |

## FILES MODIFIED

| Caminho | Mudança |
|---|---|
| `src/PDFStudio.Core/PDFStudio.Core.csproj` | `SkiaSharp 4.152.0` + `SkiaSharp.NativeAssets.Win32 4.152.0` (medição apenas — Rendering já referencia Core) |
| `src/PDFStudio.UI/Viewing/PdfPageViewModel.cs` | `InlineTextEdit? InlineEdit { get; set; }` (sobrevive ao recycle do container) |
| `src/PDFStudio.UI/Viewing/PdfViewerViewModel.cs` | `BeginInlineEdit` / `CommitInlineEdit` / `CancelInlineEdit`; `ITextEngine TextEngine`; `CommandStack? Stack`; `IsEditingObject`, `EditMessage`; usa `InlineEditLayout.Build` (veredito vem do motor) |
| `src/PDFStudio.UI/Viewing/PdfViewerControl.xaml` | `DataTemplate DataType=InlineTextEdit` (TextBox com `Loaded`/`LostFocus`/`PreviewKeyDown`, `RotateTransform`); `ContentControl` + `DataTrigger` mostrando/escondendo o editor |
| `src/PDFStudio.UI/Viewing/PdfViewerControl.xaml.cs` | `OnPreviewMouseLeftButtonDown`: `ClickCount>=2` em edit mode → `BeginInlineEdit`; `OnInlineEditorLoaded` (Focus+SelectAll); `OnInlineEditorKeyDown` (Enter/Esc); `OnInlineEditorLostFocus` (Commit) |
| `src/PDFStudio.App/ViewModels/MainViewModel.cs` | `viewer.Stack = _stack;` em `OpenFileAsync`; `OnViewerPropertyChanged` agora reage a `EditMessage`/`IsEditingObject`; `BuildStatus` anexa `EditMessage` |

## DEPENDENCIES

- **SkiaSharp 4.152.0** + **SkiaSharp.NativeAssets.Win32 4.152.0** (medição
  de glifos em `SKFont` — SkiaSharp 4.x moveu métricas do `SKPaint` para o
  `SKFont`).
- Sem dependência de runtime nova no usuário; o WPF já carrega PresentationCore.

## TESTS CREATED (`tests/unit/PDFStudio.Tests.Unit/Editing/TextEngineTests.cs`)

**DoD 01–11 do contrato S11:**
01. Simples (string curta) → Native.
02. Acento / cedilha (ção, ação, coração) → Native + escape WinAnsi correto.
03. Faixa alta Win1252 (0x80–0x9F) → mapeamento explícito, não `(byte)ch`.
04. Parênteses / barra invertida → escapados para `\(` `\)` `\\`.
05. Negrito (`Bold`) → mede mais largo, cabe no quad.
06. Rotacionado (sample-03, `/Rotate 90`) → rotação vem do **quad**, não da matriz.
07. Escalado (`Tz` 80%) → `Tz` entra **uma vez** na conta de largura.
08. Sobrescrito (`Ts` 6 pt) → rise preservado.
09. Cor → `FillColor` no `State`, `FillColorUnresolved` quando não resolvida.
10. `TJ` com kerning → `DropKerning=true`, plano descarta os números do original.
11. Glifo faltando → `MissingGlyphs>0` → `FontReconstruction`, `CanApply=false`.

**Encoding e recusas:**
- Identity-H gera `<hexstring>` válido; sem `/ToUnicode` recusa
  (`HexString && !HasToUnicode`).
- Encoding não-verificável (Standard14 não-embed sem resolver) → recusa.
- `Tr>=3` (clip / invisível) → Reconstruction.
- Vertical (`WritingMode!=Horizontal`) → Reconstruction.
- `Confidence<0.999` → Reconstruction.

**Espaçamento e geometria:**
- `Hard06_TcETw_ContribuemExatamenteComoOContentStreamDiz` — 54 pt
  (2 Tc em 19 intervalos + 4 Tw em 4 espaços), sem multiplicar por font size.
- `PaginaRotacionada_MatrizEstaNoEspacoDaPaginaEQuadNoExibido` —
  medida em sample-03 (matriz 0°, quad −90°).
- `Rotacionado_CaixaQueOAabbSubestimaria_AindaAssimCabe` — AABB subestima
  texto diagonal; o quad não.

**Layout (`CaixaDeEdicao_*` — 6 testes):**
- Cobre quadrilátero com `PaddingPx=3`.
- Fonte e escala vêm do objeto / zoom.
- Cor do texto vai para `ForegroundBrush`.
- Glifo único recebe `MinimumWidthPx=48`.
- **Objeto não editável → `CanApply=false` + `Warning` ("Tr 3")** —
  veredito vem do motor.
- Rotação vem do quadrilátero, não da matriz.
- Sem cantos (`ArgumentException`) em vez de desenhar no canto errado.

**Corpus real:**
- `Real_Word_ProduzPlanoNativoParaAlgumObjeto` — `real-02-word.pdf`
  tem pelo menos um Native.
- `Real_TrocarValorMonetario_GeraPlanoNativo` — `TOTAL: R$ 950,00` →
  `TOTAL: R$ 1.250,00` produz Native preservando fonte/encoding.
- `Corpus_MesmoTexto_SempreCabe` — 0 falhas após a correção de
  available-width.
- `Corpus_EngineNaoLancaEmNenhumObjeto` — varre o corpus inteiro,
  escreve `artifacts/analysis/textedit/textedit-levels.txt`.
- `Undo_RestauraTextoOriginal` — `EditTextCommand` reverte ao original.

## TESTS PASSED

**318 / 318** (build `-c Release -warnaserror`). 0 falhas, 0 ignorados.

## TESTS FAILED

**0.**

## REAL PDFs TESTED

| Arquivo | Resultado |
|---|---|
| `tests/corpus/pdf/real-01-chromium.pdf` | `Corpus_EngineNaoLancaEmNenhumObjeto`, `Corpus_MesmoTexto_SempreCabe` — todos os objetos produzem plano ou recusa com motivo |
| `tests/corpus/pdf/real-02-word.pdf` | idem; `Real_Word_ProduzPlanoNativoParaAlgumObjeto`, `Real_TrocarValorMonetario_GeraPlanoNativo` |
| `tests/corpus/pdf/real-03-excel.pdf` | idem |
| `tests/corpus/pdf/sample-01..04` | baseline |
| `tests/corpus/pdf/hard-01..17` | armadilhas (Tr3, Identity-H sem ToUnicode, Type3, TjArray kerning, página rotacionada, etc.) |

**Visual test (`artifacts/drive_s11.py` + ctypes SendInput):**
- App + `real-02-word.pdf`, janela 1800×1000 @ (10,10).
- Clique no toggle "Editar PDF" → modo edição ativa (overlay S09 visível).
- Duplo clique na linha com `publico,` → **TextBox in-place aparece sobre
  o quadrilátero** (geometria alinhada com o texto, fonte/tamanho/cor
  aproximados). Evidência: `artifacts/s11_run3_inline.png`,
  `artifacts/s11_run6_committed.png`.
- Limitação do teste visual: o `SendInput` via ctypes **não consegue
  entregar digitação ao TextBox dentro de um `ContentControl.DataTemplate`**
  neste ambiente WPF (foco cai em outro lugar). O caminho
  *Enter → `CommitInlineEdit` → `EditMessage`* é coberto pelos testes
  unitários (`Undo_RestauraTextoOriginal`, `DoD_*`).

## KNOWN LIMITATIONS

1. **Reflow (Nível 2), FontReconstruction (3) e Reconstruction (4)
   não implementados** — `CanApply=false` com motivo nesta sessão.
   S13 / S14 / S20 conforme contrato.
2. **Não grava no PDF.** `IPatchWriter.Apply` lança
   `NotImplementedException` com mensagem apontando para S12.
3. **Editor in-place não tem undo/redo visual próprio** — undo via Ctrl+Z
   reverte o `CurrentText` no modelo (sem highlight no UI).
4. **Coalescing do `EditTextCommand`** é por `objectId` + 200 ms; editar
   rapidamente dois objetos diferentes faz dois comandos separados.
5. **Visual test da digitação+commit** não automatizável por `SendInput`
   no WPF DataTemplate deste host — coberto por testes unitários.

## REGRESSIONS FOUND

1. **`OverlaySourceInvariantTests.UI_NaoTemRegraPropriaDeEditabilidade`
   falhou** durante a S11 — `BeginInlineEdit` referenciava
   `text.IsNativelyEditable` e `EditCapability.` direto. Fix:
   `InlineEditBox.CanApply`/`Warning` vêm do **motor**; UI não tem regra
   própria.
2. **`Corpus_MesmoTexto_SempreCabe` falhou em 229 objetos** antes da
   correção de available-width (ver "REGRESSIONS FIXED").

## REGRESSIONS FIXED

1. **Page-space vs displayed-space na rotação.** `TransformMatrix` está
   em PAGE space; `Quad` está em DISPLAYED space (com `/Rotate`).
   Medido em `sample-03-rotacionado-90.pdf`: matriz diz 0°, quad diz −90°.
   Fix: rotação lida do **quad**, available-width = lado P0→P1 do quad.
2. **Tamanho disponível subestimado pela ink extent.** `Quad` é a
   bounding box de **tinta** (sem side bearings). Em `real-01`, "l" tem
   2.74 pt de tinta mas 5.55 pt de advance (erro de 102%); "." tem 1.30
   vs 3.00 (130%). Fix: `AvailableWidth = max(advance do texto original
   medido com a mesma typeface, lado do quad)` — o erro de substituição
   cancela.
3. **`Tc`/`Tw` multiplicados pelo font size** (12× sobrecontagem).
   `2 Tc 4 Tw` em `12 Tf` produzia 600 pt em vez de 54 pt. Fix:
   `SpacingAdvance = LetterSpacing*(n-1) + WordSpacing*spaces`,
   sem multiplicar.
4. **Direção do advance na convenção row-vector.** `(A,C)` (segunda linha
   da matriz) em vez de `(A,B)` (primeira coluna). Silencioso em texto
   eixo-alinhado; espelha em texto rotacionado. Fix: `hScale=hypot(A,B)`,
   `vScale=hypot(C,D)`, `RotationDegrees=Atan2(B,A)`.
5. **`using TextEngineType = ...` alias morto** removido de
   `PdfViewerViewModel.cs`.

## PERFORMANCE

- Decisão de nível: O(1) por objeto (sem I/O). Medição SkiaSharp é O(n)
  onde n = comprimento da string (até ~250 chars no corpus).
- `Corpus_MesmoTexto_SempreCabe` no corpus inteiro: < 1 s.
- `Corpus_EngineNaoLancaEmNenhumObjeto` (gera `textedit-levels.txt`):
  < 2 s para todos os 21 arquivos.

## MEMORY

- `MEMORY.md` atualizado: S11 invariants (plan-only, `TextEditLevel`,
  pré-condições, `TJ` kerning descartado, `Tz` uma vez, encoding
  WinAnsi byte map, medida no espaço da matriz não da página).
- Memória do dia (`2026-09-15.md`) — a ser atualizada pela janela.

## NEXT STEP

**S12 — Incremental Patch Writer** (`S12_PatchWriter.md`, Tamanho G).
Consumir `TextEditPlan` + `TextEditState` e reescrever o `Tj`/`TJ` no
PDF por **incremental update** (append do operador novo + xref novo).
Preservar byte-identidade do que não foi editado (regra de ouro do
contrato §2). `IPatchWriter.Apply` é o ponto de entrada.

---

## §9 do contrato — Relatório final

### 1. O que foi feito

- `ITextEngine` produz `TextEditPlan` com decisão de nível, encoding,
  medição e estado preservado.
- `InlineEditLayout` + `InlineTextEdit` + binding XAML: TextBox in-place
  no modo "Editar PDF".
- `Begin/Commit/CancelInlineEdit` no viewer, com `Stack?.Push` em commit
  bem-sucedido.
- Veredito de editabilidade vem **só do motor** (regra S09).
- 5 defeitos reais encontrados e corrigidos pela evidência do corpus.

### 2. Arquivos criados/alterados

Ver tabelas "FILES CREATED" e "FILES MODIFIED".

### 3. Decisões técnicas

- **Plano, não patch.** `IPatchWriter.Apply` lança `NotImplementedException`
  com mensagem explícita — a escrita fica para a S12 (regra de ouro:
  nunca reescrever o PDF).
- **Medição SkiaSharp 4.x** via `SKFont` (não `SKPaint`).
- **WinAnsi via tabela** (não `(byte)ch`): 0x80–0x9F divergem de Unicode.
- **Drop kerning do `TJ`**: nunca reaproveitar os ajustes do original.
- **Available-width = max(advance do original, lado do quad)**: o quad
  subestima tinta de glifos estreitos; o advance do original, medido com
  a mesma typeface, cancela o erro de substituição.
- **Rotação do quad, não da matriz**: `TransformMatrix` está em PAGE
  space; `Quad` em DISPLAYED space (com `/Rotate`).
- **`SpacingAdvance` sem ×font size**: `Tc`/`Tw` estão em unidades de
  texto, não escalados pelo `Tf`.

### 4. Riscos / pontos que o revisor deve olhar

- **A medição depende da typeface do `BaseFont` estar instalada** no
  host. Se não estiver (`IsFamilyInstalled=false`), a medição cai para
  a typeface padrão do SkiaSharp, o que pode superestimar a largura e
  recusar edições legítimas. Ver `Real_Word_ProduzPlanoNativoParaAlgumObjeto`
  — passou porque `TimesNewRoman` está instalada no Windows.
- **`TextObject.BoundingBox` ainda é AABB** (decisão da S07). Em texto
  diagonal o AABB diverge do quadrilátero (testado em `hard-16`); a S11
  usa o quad via `DeviceCorners`, não o AABB.
- **A S12 vai precisar** de `TextEditState.SourceStreamId` e
  `OperatorRange` para reescrever **só** o operador alvo sem tocar no
  resto do content stream. Validar que esses ranges batem com o que o
  PdfPig devolve.

### 5. Pendências

- S12 (incremental patch writer) — desbloqueia a gravação no arquivo.
- S11b (estilo de texto e inserção de texto novo) — herda o motor.
- S13 (Reflow nível 2) — Nível 2 desta sessão.
- S14 (Reconstrução de fonte) — Nível 3.
- S20 (Reconstruction) — Nível 4 (vetorial/curvas).
- Teste visual da digitação+commit não automatizável via `SendInput` neste
  host — considerar UI Automation API (UIA) ou um harness WPF dedicado
  para a S11b/S12.