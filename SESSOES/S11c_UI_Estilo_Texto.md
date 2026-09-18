# S11c — UI: estilo de texto editável (fonte, corpo, cor)

**Fase 3b · Tamanho: M · Depende de: S11b, S09, S12b · Risco: médio**

## Por que esta sessão existe

A S11b entregou o **Core** de estilo de texto completo e verificado —
`ChangeTextStyleCommand`, `TextEngine.EditWithStyle`, `FontCatalog`,
`RestyleLayout` e a gravação pelo `IncrementalPatchWriter` — e registrou em
`PENDENCIAS.md` que **a interface ainda não chama nada disso**. O inspetor da
S09 **exibe** o estilo; não deixa **editar**.

O mesmo vale para a S14b (imagem) e para a inserção de texto. Esta é a primeira
de quatro sessões de fiação de UI, e é a mais barata das quatro porque o painel
já existe e já tem os valores na tela — falta transformá-lo de leitura em
edição. Ela também estabelece o **padrão** que as outras três vão repetir:
painel → motor decide → comando → aviso ou recusa legível → pilha de undo.

| Sessão | Escopo | Estado |
|---|---|---|
| **S11c** (esta) | painel de estilo editável: família, corpo, cor | executando |
| S11d | modo "inserir texto novo" (arrastar caixa e digitar) | pendente |
| S14c | imagem no overlay: seleção, mover, redimensionar, excluir, aviso de dpi | pendente |
| S14d | trocar, inserir e extrair imagem pelos diálogos de arquivo | pendente |

## Objetivo

Permitir que o usuário **mude a cor, o corpo e a família** de um bloco de texto
selecionado pela aplicação, com prévia do que vai acontecer, aviso quando o
motor aceita com ressalva, recusa com motivo legível quando o motor não aceita,
e undo/redo funcionando.

## Tarefas

1. **Painel de propriedades editável.** No `ObjectInspectorPanel` (ou num
   `TextStylePanel` ao lado), para o `SelectedObject` de texto:
   - **Família**: `ComboBox` alimentado por `IFontCatalog.BuildChoices(...)`,
     agrupando as famílias do documento com as instaladas no host.
   - **Corpo**: campo numérico **em pontos**.
   - **Cor**: paleta de cores + campo RGB.
2. **Prévia sem tocar no modelo.** Ao mudar um campo, a UI chama o motor
   (`ITextEngine.EditWithStyle`) e mostra: o nível que ele calculou, se haverá
   reflow, e o **aviso** (`Plan.Warning`). **Nada** é escrito no modelo nesta
   fase.
3. **Aplicar** → `ChangeTextStyleCommand` empilhado na `CommandStack` (undo
   funciona de graça). Botão desabilitado quando o estilo pedido é igual ao
   atual.
4. **Recusa com motivo legível.** O comando recusa **no construtor**
   (`InvalidOperationException`). A UI captura e mostra a mensagem — e o modelo
   **não** pode ficar meio-editado.
5. **Aviso honesto de "ainda não está no arquivo".** Aplicar muda o modelo; o
   bitmap da página continua o do arquivo até o **Salvar** (S12b). O painel
   diz isso, como a edição inline da S11 já faz.
6. **Corrigir o comentário obsoleto** de `InlineTextEdit` ("Enquanto a S12 não
   existir, commitar troca o `CurrentText`... mas **não** redesenha a página").
   A S12b existe e o save re-renderiza. Comentário que mente é armadilha para a
   próxima janela.
7. **Registrar a lacuna que sobrar** em `PENDENCIAS.md` — inclusive o que esta
   sessão não fizer.

## Estado do terreno (medido antes de executar)

- **`ObjectInspectorPanel` existe e é só leitura.** O cabeçalho do próprio
  arquivo diz: "O DataContext é o PdfViewerViewModel; todos os campos vêm de
  `Description`, que é um `TextObjectDescription` produzido no MODELO. Não há
  regra de negócio neste arquivo: se houvesse, as armadilhas nº 10 (cor não
  resolvida) e nº 11 (estado de fonte) ficariam sem teste, porque o projeto de
  teste de unidade **não referencia WPF**."
- **`ChangeTextStyleCommand` já valida no construtor** e expõe
  `Plan`/`Warning`/`Description`. `TryCoalesce` devolve `false` (cada troca é
  discreta). O memento guarda `double?`/`ModelColor?` **nulos** — "igual ao
  original" — e não valores resolvidos.
- **`IFontCatalog.BuildChoices(IEnumerable<string>? documentFamilies)`** já
  monta a lista (documento + host) e `FontChoice.CanEmbed` diz se a família
  pode virar `/FontFile2`. `WindowsFontCatalog.Installed` é `Lazy` **por
  processo**.
- **Undo/redo já está fiado**: `MainWindow.xaml` tem `Ctrl+Z`/`Ctrl+Y` e o
  `MainViewModel` já notifica `CanExecute`. Esta sessão **não** mexe nisso.
- **A edição inline de texto (S11) já funciona** por
  `PdfViewerViewModel.BeginInlineEdit` / `CommitInlineEdit`, com a caixa
  posicionada por `InlineEditLayout.Build` + `TextObjectHitTester.DeviceCorners`.
  Os testes dessa sessão têm de continuar verdes.
- **O projeto de testes de unidade não referencia WPF.** Toda decisão testável
  tem de morar fora de `PDFStudio.UI` (ou num arquivo sem dependência de WPF).
- **Zero referências a `ImageObject` na UI** (conferido por `grep` em
  `PDFStudio.App` e `PDFStudio.UI`) — é o assunto das S14c/S14d, não desta.

## Armadilhas

1. **Pontos × pixels de dispositivo.** `InlineTextEdit.FontSizePx` é
   `pontos × escala do zoom`. O `Tf` gravado é em **pontos**. O campo do painel
   é em **pontos**; converter para pixels em algum lugar e não voltar produz um
   texto 3× maior a 300% de zoom. Usar `PageGeometry` como única conversora.
2. **Cor do WPF × cor do modelo.** `System.Windows.Media.Color` (Bgra32) e
   `ModelColor` (R/G/B) não são a mesma coisa, e o nome da cor não é a cor.
   Converter por componente, nunca por nome, e **não** assumir sRGB linear.
3. **Recusa não pode sujar o modelo.** O comando recusa **antes** de tocar em
   qualquer campo (armadilha que a S11b documentou). A UI tem de capturar a
   exceção e mostrar o motivo — deixar escapar derruba a janela; engolir deixa
   o usuário achando que aplicou.
4. **Um comando por tecla digitada explode a pilha de undo.** `TryCoalesce`
   devolve `false`; então o painel só emite comando no **commit** (Enter, perda
   de foco ou botão Aplicar), nunca a cada `TextChanged`.
5. **Nenhuma regra de negócio na UI** (armadilha nº 8 da S09). Quem decide se a
   troca é aplicável é o **motor**. Um `if` no code-behind decidindo "essa
   fonte não pode" é o defeito que a S09 fechou, reintroduzido pela porta dos
   fundos.
6. **A lista de fontes não pode travar a UI.** `WindowsFontCatalog` abre ~130
   arquivos `.ttf` na primeira chamada. Chamar isso no construtor da janela
   congela a abertura; a lista é `Lazy`, então tem de ser pedida **quando o
   seletor abre**.
7. **Família trocada não é família disponível.** `FontChoice.CanEmbed == false`
   significa que a família aparece na lista mas **não** pode virar `/FontFile2`.
   A UI pode oferecê-la como "a fonte do documento" e o motor recusa a troca se
   não houver arquivo — a recusa é do motor, e a UI só a mostra.
8. **O bitmap da página não muda ao aplicar.** O PDFium desenha o arquivo em
   disco. Sem dizer isso, o usuário conclui que a cor não mudou. Mesmo
   comportamento (e mesmo aviso) que a edição inline da S11 já tem.
9. **Não quebrar a edição inline existente.** `BeginInlineEdit` /
   `CommitInlineEdit` / `CancelInlineEdit` e o `InlineEditLayout` são da S11 e
   continuam sendo o caminho do duplo-clique. Esta sessão acrescenta um segundo
   caminho, não substitui o primeiro.
10. **A janela não abre em <3 s.** Evidência visual de WPF: ~6–8 s até a
    primeira página renderizar. E capturar tela inteira não é evidência —
    reposicionar, recortar no retângulo da janela e **ampliar** antes de ler.

## Definição de pronto

- Trocar a **cor** de um bloco pelo painel e salvar: o PDF salvo tem a cor nova
  e as **outras linhas da página com zero pixels** da cor nova (contagem, não
  média — armadilha da S11b).
- Trocar o **corpo** para maior: o motor reflowa e o **aviso** aparece no
  painel; o arquivo salvo reabre sem erro estrutural (`qpdf --check` +
  `check-pdf-invariants.py`).
- Pedir uma troca que o motor **recusa** (ex.: corpo que só caberia reduzindo):
  mensagem legível na UI, **nenhum byte** do arquivo muda, e o painel continua
  mostrando o estilo antigo.
- Pedir a troca **do estilo atual**: o botão Aplicar está desabilitado (ou a
  ação recusa com motivo) — não se empilha um comando vazio.
- `Ctrl+Z` desfaz a troca de estilo e o painel volta aos valores anteriores.
- A decisão do painel é testável **sem subir uma janela WPF**, com teste de
  unidade de verdade (asserção de conteúdo, não "não derrubou").
- Evidência visual da janela real (`ui-verify-ctypes`), recortada e ampliada,
  mostrando o painel com os campos editáveis e o aviso/recusa na tela.

## Não fazer

- Não mexer em undo/redo, no writer, no `EditPlanBuilder` nem no modelo.
- Não fiar inserção de texto (S11d) nem imagem (S14c/S14d).
- Não alterar testes existentes nem golden files.
- Não criar um segundo `IEditCapabilityEvaluator` nem uma segunda regra de
  "o que é editável" na UI.
- Não reimplementar quebra de linha ou layout na UI — isso é `InsertionLayout`
  e `RestyleLayout`, no Core.

## Mutação — resultado medido (S11ca, 2026-09-18)

**9 âncoras (`T01`–`T09`), 9 mortas.** Nenhuma sobrevivente. Escrito aqui porque
`artifacts/` é ignorado pelo git e o log do harness não é durável — é a rede de
segurança da tarefa 1 da S11ca.

| | |
|---|---|
| âncoras / mortas | **9 / 9** |
| md5 antes = depois | `3743ca7587feba4a036aad9447a96ac0` (`TextStylePlanner.cs`) |
| restauração | `RESTAURACAO: identica` |
| build final | 0 erro(s) |
| suíte | **1346/1346** |
| filtro da sessão | as 2 classes → **24** testes (`~S11c` casa 3 e sai verde) |

Quem mata cada uma: T01 → 6 testes · T02 → 4 · T03 e T04 →
`Efetivo_UsaOCorrenteQuandoExiste` · T05 → `Diferenca_CorNaoResolvida_*` ·
T06 → 2 · T07 → 2 · T08 → 3 · T09 → `Descricao_UsaCulturaInvariante`.

**O log não existia.** O commit afirmava "9/9 mutações pegas" e não havia como
conferir: o harness não gravava log nenhum (os logs vinham de redirecionamento
manual) e 5 das 17 sessões com caso no `run.sh` não tinham log — `s11c`, `s14b`,
`s17`, `s18`, `s25`. O `run.sh` agora grava `artifacts/mut/run-<sessao>.log`
sozinho.

**A asserção do defeito de reflow saiu da evidência.** Estava dentro de
`Evidencia_Corpo_Maior_Reflui_Com_Aviso` (um nome que promete que o reflow
funciona) e ia ficar vermelha de propósito quando o reflow fosse corrigido:
uma mina. Agora é `Defeito_Aberto_ReflowEmpilhaAsLinhas` — nome dizendo o que é,
comentário mandando **apagar o teste** e atualizar o `BLOQUEIOS.md`.

## Commit

`git commit -m "S11c: painel de estilo de texto editável (fonte, corpo, cor)"`
