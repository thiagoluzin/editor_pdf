# S14c — imagem no overlay: selecionar, mover, redimensionar, excluir

**Fase 3b · Tamanho: G · Depende de: S14b, S09 · Risco: médio**

## Por que esta sessão existe

A S14b entregou o **Core** do editor de imagens completo e verificado —
`ImageObject` com a geometria de desenho (`Range`, `MatrixRange`, `DrawMatrix`,
`Ctm`, `GraphicsStateDepth`), `ImageEngine.PlanDeletion/PlanReplacement/
PlanTransform/LowResolutionWarning`, os comandos (`DeleteImageCommand`,
`MoveImageCommand`, `ResizeImageCommand`) e a gravação incremental — e registrou
em `PENDENCIAS.md` que **a interface ainda não chama nada disso**.

Medido antes de começar: **nenhum arquivo de `PDFStudio.UI` ou
`PDFStudio.App` menciona `ImageObject`** (grep vazio, só DLLs compiladas). O
overlay de objetos da S09 existe e funciona, mas é **exclusivo de texto**:
`RefreshObjectOverlays` varre `page.TextObjects` e monta os polígonos por
`TextObjectHitTester`. E **não existe hit-tester de imagem** — em
`PDFStudio.Analysis` o único é `TextObjectHitTester`.

| Sessão | Escopo | Estado |
|---|---|---|
| ~~S11c~~ | painel de estilo de texto editável | **entregue** (`MAPA_ESTADO.md` §19) |
| ~~S11d~~ | modo "inserir texto novo" | **entregue** (`MAPA_ESTADO.md` §20) |
| ~~S14c~~ (esta) | imagem no overlay: selecionar, mover, redimensionar, excluir | **entregue** (`MAPA_ESTADO.md` §21) |
| S14d | trocar, inserir e extrair imagem pelos diálogos de arquivo | pendente |

## Objetivo

Fazer a imagem da página ser **objeto de primeira classe no overlay**, do mesmo
jeito que o texto é desde a S09: clicar seleciona, arrastar move, as alças
redimensionam, `Delete` apaga, com prévia do resultado, aviso de resolução
quando a imagem ficar borrada, recusa com motivo legível quando o motor não
aceita o gesto, e undo/redo funcionando.

## Tarefas

1. **Hit-test de imagem, no Core.** Um `ImageObjectHitTester` em
   `PDFStudio.Analysis` (ao lado do de texto), com o **polígono** da imagem e
   não a caixa alinhada — ver armadilha 1. Precisa devolver a imagem **de cima**
   quando duas se sobrepõem, e **ceder para o texto** quando o texto foi
   desenhado depois (armadilha 2).
2. **Seleção de imagem no modo edição.** A seleção da S09 passa a considerar
   imagem **e** texto. Um clique num ponto escolhe o objeto que está **por cima
   na ordem de desenho**, seja ele texto ou imagem.
3. **Overlay de imagem.** Retângulo com as alças de redimensionamento, no
   espaço de dispositivo, desenhado **abaixo** dos polígonos de texto (a mesma
   ordem em que o PDF desenha). Tem de seguir `CurrentBounds` — não
   `BoundingBox` — senão o arrasto não acompanha o ponteiro.
4. **Mover por arrasto.** Um `MoveImageCommand` por gesto (não por
   `MouseMove`), empilhado na `CommandStack` no fim do arrasto.
5. **Redimensionar por alça.** Quatro alças de canto; um `ResizeImageCommand`
   por gesto, empilhado no fim.
6. **Excluir.** `Delete` (e um botão no inspetor) empilha `DeleteImageCommand`;
   a imagem apagada **some do overlay**.
7. **Aviso de resolução.** Antes/depois de redimensionar, o dpi efetivo do
   **espaço novo** (armadilha 5) tem de aparecer quando cair abaixo de
   `ImageEngine.MinRecommendedDpi` (150). O aviso é do motor
   (`LowResolutionWarning`), não uma conta do painel.
8. **Recusa com motivo legível.** Imagem inline, imagem sem `cm` próprio, `cm`
   fora de `q`/`Q` e dentro de Form XObject: o overlay mostra a imagem e
   **recusa o gesto** com o motivo de `ImageEngine.PlanTransform` — não um
   gesto que não faz nada.
9. **Inspetor de imagem.** Uma seção no `ObjectInspectorPanel` com o que a
   imagem é (dimensões em amostras, dpi efetivo, espaço de cor, filtros) e o
   que está pendente (mover/redimensionar/apagar), no mesmo padrão da seção de
   estilo da S11c.
10. **Registrar a lacuna que sobrar** em `PENDENCIAS.md` — inclusive o que esta
    sessão não fizer.

## Estado do terreno (medido antes de executar)

Levantado do código e do corpus em 2026-09-15, com sonda em teste antes de
escrever qualquer linha.

**O Core está inteiro.** `ImageObject` tem tudo o que o gesto precisa:
`BoundingBox` (espaço **exibido**, mesma convenção do `TextObject`),
`CurrentBounds` (a caixa depois de mexer; vale `BoundingBox` enquanto ninguém
mexeu), `IsMovedOrResized`, `IsDeleted`, `EffectiveDpi`, `Clone()`, e a
geometria de desenho `Range`, `MatrixRange`, `DrawMatrix`, `Ctm`,
`GraphicsStateDepth`, `InsideFormXObject`.

**O portão de editabilidade já existe e é uma linha:**
`ImageObject.CanTransform => !IsInline && MatrixRange.IsValid &&
GraphicsStateDepth > 0`. Ele é a **única** regra de "essa imagem aceita gesto" —
a UI não pode ter uma segunda (armadilha nº 8 da S09).

**`ImageEngine` recusa com motivo pronto:** `PlanTransform` devolve
`"a imagem e inline: nao tem cm proprio para reescrever."`,
`"a imagem e desenhada no quadrado unitario, sem cm proprio — a posicao vem da
CTM."` e `"o cm da imagem esta fora de um q/Q e vaza para o resto da pagina."`.
A UI **mostra**, não reescreve.

**Os comandos já coalescem:** `ImageBoundsCommand.CoalesceWindow = 200 ms`;
`TryCoalesce` exige `previous.GetType() == GetType()` (mover × redimensionar
**não** se juntam) e a mesma referência de imagem; quem absorve é o
**anterior**. `ImageBoundsCommand.Warning` já é
`Plan.Warning ?? ImageEngine.LowResolutionWarning(_image)`.

**`page.ImageObjects` é `IReadOnlyList<ImageObject>` (init-only)**;
`page.InsertedImageObjects` é `List<ImageObject>`.

**Geometria do corpus (sonda, 4 casos com imagem):**

| Arquivo | Imagem | Amostras | `BoundingBox` | `cm` | `gsDepth` | `CanTransform` | dpi |
|---|---|---|---|---|---|---|---|
| `hard-08` | `p0/i0` XObject | 2×2 RGB | (60, 700) 200×80 | `[200 0 0 80 60 700]` | 1 | **true** | 0,7 |
| `hard-08` | `p0/i1` **inline** | 2×2 | (60, 560) 200×80 | `[200 0 0 80 60 560]` | 1 | **false** | 0,7 |
| `hard-15` | `p0/i0` XObject | 4×4 RGB | (20, 40) 400×760 | `[400 0 0 760 20 40]` | 1 | **true** | 0,4 |
| `hard-11` | `p0/i0` XObject | 8×8 gray | (15, 15) 565×812 | `[565 0 0 812 15 15]` | 1 | **true** | 0,7 |

**`hard-15` é o caso que discrimina a ordem de desenho** — medido: a imagem
`p0/i0` tem `Range` `[23..31)` e os cinco textos `p0/t1..t5` têm `Range`
`[56..91)`, `[117..151)`, `[177..223)`, `[249..286)` e `[312..344)`, **todos na
mesma stream `p0/c0`**; e **as cinco caixas de texto caem dentro da caixa da
imagem**. Ou seja: a imagem é desenhada **primeiro** e o texto por cima. Um
clique sobre o texto tem de escolher o **texto**; um clique na imagem **fora**
das caixas de texto tem de escolher a **imagem**. A ordem de desenho é
derivável comparando `Range.Start` dentro do mesmo `SourceStreamId`.

**Três coisas que o corpus NÃO consegue medir** (vão para fixture construída
dentro do teste, como a S11b fez com `BuildSyntheticPdf`, e a lacuna fica
registrada):

1. **Nenhum arquivo do corpus tem imagem E rotação de página.**
   `sample-03-rotacionado-90` e `hard-10-rotacionado-misto` são rotacionados e
   têm **zero** imagens; os três arquivos com imagem são todos sem rotação.
2. **Toda imagem do corpus é alinhada aos eixos:** nos quatro casos a sonda
   deu `quad pela CTM == BoundingBox` (a diferença é < 0,5 pt). Ou seja, o
   corpus **não distingue** hit-test por caixa alinhada de hit-test por
   polígono — que é justamente a armadilha 1. Precisa de um `cm` com rotação
   ou cisalhamento.
3. **Toda imagem do corpus é de dpi baixíssimo** (0,4 a 0,7): o aviso de
   resolução **sempre** dispara. O caso "sem aviso" precisa de uma imagem com
   amostras de sobra para o espaço que ocupa.

Também não há no corpus **duas imagens sobrepostas**, então "escolher a de
cima" entre duas imagens também é fixture.

## Armadilhas

1. **A caixa do modelo não é o polígono desenhado.** A imagem é o quadrado
   unitário transformado por `Ctm`; com `cm` rotacionado ou cisalhado a área
   desenhada é um **paralelogramo** e a caixa alinhada o cobre por fora. É a
   mesma classe de erro que a S09 fechou no texto, onde o AABB de um texto
   diagonal media **4,29×** a área do bloco. Hit-test **por polígono**, e o
   teste tem de provar a diferença com um `cm` rotacionado — o corpus não tem
   um.
2. **Ordem de desenho, não ordem de lista.** `TextObjects` e `ImageObjects` são
   listas separadas e `ImageIndex` é a ordem do **leitor**, não
   necessariamente a de desenho. Escolher "o primeiro que contém o ponto"
   escolheria a imagem embaixo do texto no `hard-15`. Ordenar por
   `Range.Start` dentro do mesmo `SourceStreamId`.
3. **`CurrentBounds` é a fonte da verdade depois do gesto.** O overlay que
   desenha `BoundingBox` mostra a caixa velha durante o arrasto: a imagem anda
   e o retângulo fica. Quem desenha é `CurrentBounds`.
4. **Um comando por `MouseMove` explode a pilha de undo.** `TryCoalesce`
   **existe** e tem janela de 200 ms, mas ela só junta o que chega **dentro**
   da janela: um arrasto lento gera várias entradas. A decisão desta sessão é
   **um comando por gesto**, empilhado no `MouseUp` — o mesmo desenho da S11d
   (um comando no Aplicar, não por tecla).
5. **O aviso de dpi é do espaço NOVO.** Redimensionar não reamostra: só o `cm`
   é reescrito, as amostras são as mesmas. Encolher **aumenta** o dpi, esticar
   **diminui**. O aviso tem de ser calculado com a caixa de destino — por isso
   `LowResolutionWarning(widthInSamples, heightInSamples, box)` existe em vez
   de só a sobrecarga que lê o objeto.
6. **`CanTransform` falso é recusa, não gesto morto.** A imagem inline do
   `hard-08` (`p0/i1`) **é desenhada e selecionável**, mas não pode ser movida.
   Mostrar a alça e não fazer nada é pior que recusar com o motivo do motor.
7. **Apagar não pode deixar o overlay na tela.** `DeleteImageCommand` marca
   `IsDeleted` e o Salvar deixa de desenhar a imagem (`EditPlanBuilder.Obstacles`
   já a exclui dos obstáculos). O overlay tem de sumir junto — senão o usuário
   apaga, salva, e o retângulo continua lá sobre um vazio.
8. **A geometria do overlay de imagem e a do hit-test são a MESMA.** A S09
   registrou isto como armadilha nº 1: se o polígono desenhado sair de uma
   fórmula e o hit-test de outra, o clique erra o objeto que está na tela. A
   conta mora no Core, num lugar só.
9. **Não inventar uma segunda regra de editabilidade.** Quem decide se a
   imagem aceita o gesto é `ImageObject.CanTransform` e quem recusa é
   `ImageEngine.PlanTransform`. Um `if` no code-behind decidindo "essa imagem
   não dá" é o defeito que a S09 fechou.
10. **Não mexer no que existe.** A seleção de texto, a edição inline (S11), o
    painel de estilo (S11c), a inserção de texto (S11d) e o inspetor (S09)
    continuam sendo os caminhos deles. Esta sessão acrescenta imagem ao mesmo
    modo de edição.
11. **A janela não abre em <3 s** e o documento só fica inspecionável depois da
    classificação em segundo plano (~8–10 s medidos na S11c). Capturar tela
    inteira não é evidência: reposicionar, recortar no retângulo da janela e
    **ampliar** antes de ler. E o driver tem de ser o `artifacts/
    drive_s11c_safe.py` (o `drive_s11.py` injeta entrada **global** e vazou
    para a janela do usuário — ver `PENDENCIAS.md`).
12. **Contar tinta prova o que a captura reduzida esconde.** A S11d perdeu um
    ciclo lendo imagem encolhida: o texto digitado aparecia **285 px** escuros
    na contagem e **nada** na imagem reduzida. Para "a imagem mudou de lugar",
    medir a diferença **na faixa que só a posição nova ocupa** (a S14b mediu
    que um diff por união dá só **47,5%** quando a região compartilhada é
    parecida consigo mesma).

## Definição de pronto

- Selecionar uma imagem com um clique: o overlay mostra a moldura e as alças,
  e o inspetor descreve a imagem (amostras, dpi efetivo, espaço de cor).
- Arrastar move a imagem; no PDF salvo ela aparece **na posição nova**, medido
  **na tinta renderizada** (contagem na faixa que só a posição nova ocupa), e a
  faixa que só a posição antiga ocupava fica **vazia**.
- Redimensionar por alça muda o tamanho no PDF salvo, medido por tinta; as
  amostras **não** mudam (não há reamostragem).
- `Delete` apaga: a imagem some do PDF salvo e o resto da página fica intacto
  (≤0,1% de pixels fora das duas caixas).
- **Um** `Ctrl+Z` desfaz **um** gesto (não um por `MouseMove`), e `Ctrl+Y`
  refaz.
- Recusa legível, com o modelo **intocado**, para: imagem inline
  (`hard-08 p0/i1`), imagem sem `cm` próprio, `cm` fora de `q`/`Q`.
- Aviso de resolução baixa aparece quando o espaço novo der dpi < 150, e
  **não** aparece quando der ≥ 150 (fixture com amostras de sobra).
- Hit-test por **polígono** provado com `cm` rotacionado (fixture): um ponto
  dentro da caixa alinhada mas **fora** do paralelogramo **não** seleciona a
  imagem.
- Clique sobre texto que está **por cima** de imagem (`hard-15`) seleciona o
  **texto**; clique na imagem fora do texto seleciona a **imagem**.
- Prefixo byte-idêntico **e** content stream original intacto nas operações que
  só reescrevem o `cm` (mover/redimensionar).
- A decisão é testável **sem subir uma janela WPF**, com teste de unidade de
  verdade (asserção de conteúdo, não "não derrubou").
- Evidência visual da janela real (`ui-verify-ctypes`), recortada e ampliada,
  mostrando a imagem selecionada com as alças, o resultado de um movimento e a
  recusa de uma imagem inline na tela.

## Não fazer

- Não mexer no writer, no `EditPlanBuilder`, no `ImageEngine`, no
  `ImageObject` nem no `IncrementalPatchWriter`. Se algum deles precisar mudar,
  é sinal de que o plano está errado: **pare** e registre em `BLOQUEIOS.md`.
- Não fiar imagem (S14d: trocar, inserir, extrair pelos diálogos de arquivo).
- Não editar pixels (recorte, filtro, redesenho) — isso é editor de imagem, não
  de PDF.
- Não alterar testes existentes nem golden files.
- Não reimplementar a conta de dpi, de matriz ou de posição na UI — isso é
  `ImageEngine`/`ImageObject`, no Core.
- Não criar uma segunda regra de "o que é editável" na UI.
- Não resolver o defeito de reflow (`BLOQUEIOS.md`) por conta própria.

## Commit

`git commit -m "S14c: imagem no overlay — selecionar, mover, redimensionar, excluir"`
