# S11d — UI: modo "inserir texto novo" (arrastar a caixa e digitar)

**Fase 3b · Tamanho: M · Depende de: S11c, S11b, S09 · Risco: médio**

## Por que esta sessão existe

A S11b entregou o **Core** da inserção de texto completo e verificado —
`TextInsertionRequest`, `InsertionLayout.Layout`, `ITextEngine.PlanInsertion`,
`InsertTextCommand.NewBlock` e a gravação pelo `IncrementalPatchWriter` — e
registrou em `PENDENCIAS.md` que **a interface ainda não chama nada disso**.
`InsertTextCommand` e `InsertionLayout` continuam **sem chamador na UI**.

A S11c ligou a metade do **estilo** (mudar um bloco que já existe) e estabeleceu
o padrão que esta sessão repete: painel → motor decide → comando → aviso ou
recusa legível → pilha de undo. A diferença é que aqui **não há objeto de
origem**: o usuário desenha a caixa, e é isso que define onde o texto vai.

| Sessão | Escopo | Estado |
|---|---|---|
| ~~S11c~~ | painel de estilo editável: família, corpo, cor | **entregue** (`MAPA_ESTADO.md` §19) |
| **S11d** (esta) | modo "inserir texto novo": arrastar a caixa, digitar, escolher estilo | executando |
| S14c | imagem no overlay: seleção, mover, redimensionar, excluir, aviso de dpi | pendente |
| S14d | trocar, inserir e extrair imagem pelos diálogos de arquivo | pendente |

## Objetivo

Permitir que o usuário **crie um bloco de texto que não existe no PDF**:
arrastar um retângulo na página, digitar o texto, escolher família, corpo, cor,
alinhamento e entrelinha, com prévia do que vai acontecer, aviso quando o motor
aceita com ressalva, recusa com motivo legível quando não aceita, e undo/redo
funcionando.

## Tarefas

1. **Modo de inserção.** Uma forma explícita de armar o modo (botão/toggle na
   barra ou no painel), que **não** pode ser confundida com o modo "Editar PDF"
   da S09: no modo edição um clique **seleciona** um objeto; no modo inserção um
   **arrasto** define a caixa. O modo tem de ser visível (o cursor muda e o
   painel diz o que fazer) e cancelável com `Esc`.
2. **Arrastar a caixa.** Captura de mouse no viewer já existente
   (`OnPreviewMouseLeftButtonDown/Move/Up`), convertendo os dois cantos para o
   espaço da página com `PageGeometry.ToPoints` — **e não** com conta própria.
   O arrasto tem de ser normalizado (arrastar da direita para a esquerda ou de
   baixo para cima produz o **mesmo** retângulo) e ter **tamanho mínimo**.
3. **Digitar o texto.** Caixa de edição no lugar (o mesmo padrão da edição
   inline da S11, `InlineTextEdit` + `InlineEditLayout`), aberta ao terminar o
   arrasto. `Enter` commita, `Esc` cancela — e aqui `Enter` **não** pode quebrar
   linha: o texto novo é de uma linha por enquanto, e a quebra automática é do
   `InsertionLayout`.
4. **Estilo do bloco novo.** Família, corpo, cor, alinhamento e entrelinha. A
   família vem do mesmo `IFontCatalog.BuildChoices(...)` do painel da S11c.
   **Alinhamento e entrelinha são novos** em relação à S11c: um bloco novo tem
   os dois, e `TextInsertionRequest` já os aceita.
5. **Prévia sem tocar no modelo.** Ao mudar um campo, a UI chama
   `ITextEngine.PlanInsertion` e mostra o que ele devolveu: quantas linhas,
   altura do bloco, se a justificação recuou e o **aviso**. **Nada** entra em
   `PageModel.InsertedTextObjects` nesta fase.
6. **Aplicar** → `InsertTextCommand` empilhado na `CommandStack` (undo funciona
   de graça), e o bloco novo fica **selecionado** depois de inserir (o
   `InsertTextCommand.Block` existe exatamente para isso).
7. **Recusa com motivo legível.** O comando recusa **no construtor**
   (`InvalidOperationException`). A UI captura e mostra — e o modelo **não**
   pode ficar meio-editado.
8. **Aviso honesto de duas coisas.** (a) o bitmap da página continua o do
   arquivo até o Salvar (mesmo aviso que a S11c já dá); (b) a fonte vai
   **inteira** para o arquivo — a S14 mediu **570.448 bytes** por família nova.
9. **Registrar a lacuna que sobrar** em `PENDENCIAS.md` — inclusive o que esta
   sessão não fizer.

## Estado do terreno (medido antes de executar)

- **O Core da inserção está inteiro e testado** (`TextInsertionTests`, 12+
  testes, e `S11bEvidenceTests`). O que falta é só o chamador.
- **`TextInsertionRequest(PageIndex, BaselineX, BaselineY, BoxWidthPt, Text,
  Family, FontSizePt, FillColor, Alignment, LineSpacingPt = 0)`.**
- **`InsertionLayout.Layout(request, IGlyphMeasurer)`** →
  `InsertionLayoutResult(CanApply, Reason, Lines, LineStepPt,
  JustificationFellBack, BlockWidthPt, BlockHeightPt)`. Constantes:
  `DefaultLineHeightFactor = 1.2`, `MaxJustifyExtraEm = 0.5`.
- **`ITextEngine.PlanInsertion(request, measurer = null)`** → `TextEditPlan` com
  `Insertion` preenchido e nível `FontReconstruction` (o bloco novo é sempre
  reconstrução: a fonte vai inteira como `/FontFile2`).
- **A linha de base sai do topo da caixa**, e quem calcula é
  `EditPlanBuilder.InsertionRequestOf`:
  `baseline = box.Top - size × LayoutEngine.AscentFactor`. A UI **não** calcula
  a linha de base — ela entrega a caixa.
- **`InsertTextCommand.NewBlock(pageIndex, box, text, family, fontSizePt,
  fillColor, alignment = Left, lineSpacingPt = 0, sequence = 1)`** → id
  `p{page}/new{sequence}`.
- **`Execute()`** põe o bloco em `PageModel.InsertedTextObjects`; **`Undo()`**
  tira (memento é a própria referência, então a identidade sobrevive ao
  desfazer/refazer). `TryCoalesce` devolve `false`.
- **O Salvar já pega o bloco**: `EditPlanBuilder.CollectDirtyPlans` varre
  `page.InsertedTextObjects` (linha 74) e emite o plano de inserção. Nada a
  fazer no writer.
- **`PlanInsertion` NÃO consulta obstáculos.** Inserir texto por cima de texto
  existente é **permitido por desenho** — o bloco novo é um overlay. A UI não
  pode inventar uma regra de "está por cima".
- **Recusas que `PlanInsertion` já produz** (medidas no código): texto vazio;
  família em branco; família não instalada / sem arquivo localizável; licença
  (`fsType`) que proíbe embutir; arquivo ilegível; arquivo sem contornos
  TrueType (CFF/TTC); caractere sem byte em `/WinAnsiEncoding`; glifo ausente
  (GID 0 → `.notdef`); medidor inutilizável; e a recusa do `InsertionLayout`
  quando uma **palavra indivisível não cabe** na caixa.
- **`PageGeometry.ToPoints(xPx, yPx)` e `ToPoints(PdfRect)`** são a única
  conversão pixels→pontos, e já tratam `/Rotate`.
- **Nada no projeto calcula a sequência do bloco novo.** Todo chamador de
  `NewBlock` passa `sequence` na mão (os testes passam 1). Duas inserções na
  mesma página com `sequence: 1` produziriam **dois objetos com o mesmo id**
  (`p0/new1`), e o id é a identidade do overlay e do journal (armadilha nº 5 da
  S09).
- **O projeto de testes de unidade não referencia WPF.** Toda decisão testável
  tem de morar fora de `PDFStudio.UI` (ou num arquivo sem dependência de WPF).
- **A edição inline (S11) e o painel de estilo (S11c) já funcionam** e têm de
  continuar verdes: `BeginInlineEdit` / `CommitInlineEdit` / `CancelInlineEdit`,
  `InlineEditLayout.Build`, `TextObjectHitTester.DeviceCorners`,
  `TextStylePlanner` e `ApplyTextStyle`.
- **O driver de captura tem de ser o novo** (`artifacts/drive_s11c_safe.py`):
  o `drive_s11.py` injeta entrada **global** e vazou para a janela do usuário
  quando o `SetForegroundWindow` foi recusado (ver `PENDENCIAS.md`).

## Armadilhas

1. **Pontos × pixels de dispositivo.** O arrasto chega em DIPs; a caixa tem de
   ser guardada em **pontos da página**. Duas conversões na mesma sessão, em
   direções opostas, e a S11c já pagou por confundir as duas. `PageGeometry` é a
   única conversora; nada de `zoom × dpi` na mão.
2. **`ModelBounds` × `Core.Pdf.PdfRect`: mesma forma, Y invertido.** É a
   pendência aberta desde a S08. O arrasto tem de converter uma vez só.
3. **Arrasto invertido.** Arrastar de baixo para cima produz `Top > Bottom` se
   os cantos não forem ordenados — e aí `box.Width`/`box.Height` saem negativos,
   o `InsertionLayout` recusa por "caixa sem largura" e o motivo não faz sentido
   para o usuário.
4. **Caixa minúscula.** Um clique sem arrasto dá uma caixa de ~0 pt. Recusar
   com motivo legível ("arraste uma caixa com pelo menos N pt"), não criar um
   bloco vazio.
5. **Não calcular a linha de base na UI.** `EditPlanBuilder.InsertionRequestOf`
   é o único lugar que sabe que a primeira linha assenta em
   `Top - size × AscentFactor`. Duplicar isso na UI é a armadilha nº 8 da S09
   com outro nome.
6. **Um comando por tecla digitada explode a pilha de undo.** `TryCoalesce`
   devolve `false`: a UI só emite comando no **Aplicar**, nunca a cada
   `TextChanged`.
7. **Id do bloco novo.** `sequence` tem de ser `maior existente + 1` naquela
   página, e essa conta é **decisão**, não formatação — mora no Core, com teste.
   Dois blocos com o mesmo id quebram o overlay, a seleção e o journal.
8. **A fonte inteira vai para o arquivo.** Medido na S14: **570.448 bytes** por
   família nova. Inserir três blocos com três famílias custa ~1,7 MB. É aviso
   obrigatório, não rodapé.
9. **O bitmap da página não muda ao aplicar.** O PDFium desenha o arquivo em
   disco. Sem dizer isso, o usuário conclui que a inserção não aconteceu — foi
   exatamente o defeito que a S11c encontrou na barra de status.
10. **Nenhuma regra de negócio na UI.** Quem decide se o bloco é gravável é o
    **motor** (`PlanInsertion`). Um `if` no code-behind decidindo "essa fonte não
    pode" ou "esse texto não cabe" é o defeito que a S09 fechou.
11. **Não quebrar o que existe.** O modo edição (clique seleciona objeto), o
    duplo clique que abre a edição inline e o painel de estilo da S11c
    continuam sendo os caminhos deles. Esta sessão acrescenta um terceiro modo.
12. **A janela não abre em <3 s** e o documento só fica inspecionável depois da
    classificação em segundo plano (~8–10 s medidos na S11c: clicar antes disso
    cai no caminho de seleção de texto, não no de objetos). Capturar tela
    inteira não é evidência: reposicionar, recortar no retângulo da janela e
    **ampliar** antes de ler. E `ToggleButton` do WPF pinta igual em *hot* e
    *checked* — só concluir com o ponteiro fora.

## Definição de pronto

- Arrastar uma caixa na página, digitar um texto e aplicar: o PDF salvo tem o
  texto novo **na posição e no corpo pedidos**, medido **na tinta renderizada**
  (contagem de pixels escuros dentro da caixa, não média), e as linhas que já
  existiam na página continuam com **zero pixels** dentro da caixa nova.
- O content stream original do arquivo volta **byte a byte idêntico** depois de
  salvar (a inserção **anexa** um stream novo e vira `/Contents` em array) — o
  prefixo byte-idêntico sozinho não prova isso, porque um writer que
  reconstruísse a página também o manteria.
- `qpdf --check` e `check-pdf-invariants.py` limpos no arquivo salvo.
- Duas inserções na mesma página produzem **dois ids distintos** (asserção
  explícita), e `Ctrl+Z` desfaz a última sem mexer na primeira.
- Pedir uma inserção que o motor **recusa** (ex.: palavra que não cabe na
  caixa): mensagem legível na UI, **nenhum byte** do arquivo muda, e nenhum
  objeto entra em `InsertedTextObjects`.
- Pedir com **texto vazio** ou **caixa minúscula**: recusa legível, sem criar
  bloco.
- A decisão do painel é testável **sem subir uma janela WPF**, com teste de
  unidade de verdade (asserção de conteúdo, não "não derrubou").
- Evidência visual da janela real (`ui-verify-ctypes`), recortada e ampliada,
  mostrando o modo de inserção armado, a caixa arrastada e o painel com o aviso
  ou a recusa na tela.

## Não fazer

- Não mexer no writer, no `EditPlanBuilder`, no `InsertionLayout`, no
  `LayoutEngine` nem no modelo. Se algum deles precisar mudar, é sinal de que o
  plano está errado: **pare** e registre em `BLOQUEIOS.md`.
- Não fiar imagem (S14c/S14d).
- Não alterar testes existentes nem golden files.
- Não reimplementar quebra de linha, justificação ou medição de glifo na UI —
  isso é `InsertionLayout`, no Core.
- Não criar uma segunda regra de "o que é editável" na UI.
- Não resolver o defeito de reflow (`BLOQUEIOS.md`) por conta própria.

## Commit

`git commit -m "S11d: modo inserir texto novo (arrastar caixa e digitar)"`
