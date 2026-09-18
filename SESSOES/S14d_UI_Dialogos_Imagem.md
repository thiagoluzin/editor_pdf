# S14d — trocar, inserir e extrair imagem pelos diálogos de arquivo

**Fase 3b · Tamanho: M/G · Depende de: S14b, S14c · Risco: médio**

## Por que esta sessão existe

A S14b entregou o **Core** do editor de imagens e a S14c ligou o **gesto** sobre
imagem **do arquivo** (selecionar, mover, redimensionar, excluir). Falta o que
traz bytes de fora — **inserir**, **trocar** e **extrair** — e falta o que faz a
imagem **inserida** existir para a interface.

Medido antes de começar (2026-09-15, com sonda em teste antes de escrever
qualquer linha):

**O que já existe, inteiro e testado, e a interface não chama:**

| Peça | Onde | Teste |
|---|---|---|
| `InsertImageCommand(page, box, caminho, sequence)` | `Core.Editing.Commands` | `ImageInsertionTests` |
| `ReplaceImageCommand(image, ImageReplacement, sharedCount)` | `Core.Editing.Commands` | idem |
| `ImageStreamBuilder.Build(caminho)` → `ImageXObjectStream` | `Core.Editing` | `ImageStreamBuilderTests` |
| `ImageExtractor.Plan(...)` / `Write(plan, destino)` | `Analysis` | `ImageExtractionTests` |

**O que a interface NÃO tem:** grep em `src/PDFStudio.UI` por
`ImageExtractor`, `ReplaceImageCommand`, `InsertImageCommand`,
`InsertedImageObjects` e `ImageStreamBuilder` devolve **zero** ocorrências. O
único serviço de diálogo é `PDFStudio.App.Services.IFileDialogService`, com
`OpenPdf()` e `SavePdfAs(...)` — **não há** diálogo de imagem, e `PDFStudio.UI`
não pode referenciar `PDFStudio.App` (é o App que referencia a UI).

**Quatro defeitos reais, achados ao medir o terreno** (não são teoria — cada um
tem o caminho no código abaixo):

1. **Extrair um bloco novo extrairia a imagem ERRADA.** `ImageExtractor.Plan`
   correlaciona por `images[image.ImageIndex]` e confere as dimensões. Um bloco
   novo (`InsertImageCommand.NewBlock`) **não seta `ImageIndex`** → vale `0`, que
   é *a primeira imagem da página no arquivo*. Se ela tiver as mesmas dimensões
   do bloco, a extração devolve os bytes dela e diz que é o bloco.
2. **`DisplayQuad` de um bloco novo é o quadrado unitário.** `DisplayQuad` só sai
   do `Ctm` quando a imagem não foi mexida; o `Ctm` de um bloco novo é a
   **identidade** → o quadrilátero é `(0,0)-(1,1)`, um ponto no canto da página.
   Desenhar isso é desenhar nada, e a zona de pega fica no canto.
3. **Apagar um bloco novo não o tira do arquivo.** `DeleteImageCommand` marca
   `IsDeleted`; `EditPlanBuilder` percorre `page.InsertedImageObjects` e chama
   `PlanInsertion(inserted)` **sem olhar `IsDeleted`** → o bloco continua indo
   para o PDF salvo, enquanto o overlay (que filtra `IsDeleted`) o esconde. O
   usuário apaga, salva, e a imagem reaparece no arquivo.
4. **Mover/redimensionar um bloco novo é recusado com motivo FALSO.**
   `CanTransform` é falso (não há `cm` no arquivo) e `PlanTransform` responde
   *"a imagem e desenhada no quadrado unitario, sem cm proprio — a posicao vem da
   CTM"*. Para um bloco que **não está no arquivo** a posição não vem da CTM: vem
   do modelo, e é `PlanInsertion` que a lê (`var box = image.CurrentBounds`).
   A recusa está certa na forma e errada no motivo — e o motivo é o que o
   usuário lê.

E **uma regra que não existe em lugar nenhum**: o id de um bloco novo de imagem é
`p{pagina}/img{n}`, e não há `NextSequence` para `img{n}` — o único que existe é
`TextInsertionPlanner.NextSequence`, que lê ids `new{n}`. Um `Count + 1` na UI
colide: inserir `img1`, inserir `img2`, apagar `img1` (undo ou delete) e inserir
de novo daria `img2` outra vez, e o `Id` é a chave da seleção, do overlay e do
journal.

| Sessão | Escopo | Estado |
|---|---|---|
| ~~S11c~~ | painel de estilo de texto editável | **entregue** (`MAPA_ESTADO.md` §19) |
| ~~S11d~~ | modo "inserir texto novo" | **entregue** (`MAPA_ESTADO.md` §20) |
| ~~S14c~~ | imagem no overlay: selecionar, mover, redimensionar, excluir | **entregue** (`MAPA_ESTADO.md` §21) |
| S14d (esta) | trocar, inserir e extrair imagem pelos diálogos de arquivo | em execução |

**Sobre o tamanho.** O índice diz **M**. Medido, é **M/G**: as três operações são
fiação, mas a imagem **inserida** nunca foi ligada ao modelo, ao picker nem ao
overlay (a S14c declarou a lacuna em `PENDENCIAS.md` e registrou "para a S14d
carregar isto explicitamente"). Sem isso a inserção grava um bloco que **não
aparece na tela antes de salvar** — e um bloco que não aparece não pode ser
ajustado, o que transforma "inserir imagem" em "inserir no escuro".

## Objetivo

As três operações de imagem que trazem ou levam **bytes de fora** passam a ter
caminho na interface, pelos diálogos de arquivo, e a imagem **inserida** passa a
ser objeto de primeira classe como as outras: aparece, seleciona, move,
redimensiona e some quando apagada — **antes** de salvar.

## Tarefas

1. **Diálogo de imagem, atrás de interface.** `IImageFileDialogs` em
   `PDFStudio.UI` (`OpenImage()`, `SaveImageAs(nomeSugerido)`), implementada por
   `PDFStudio.App.Services.FileDialogService` — que já implementa
   `IFileDialogService`. Registro no `App.xaml.cs` (a mesma instância nas duas
   interfaces) e injeção no `PdfViewerViewModel` pelo mesmo caminho de
   `viewer.Stack`: `viewer.ImageDialogs = _imageDialogs`. **Nenhuma** referência a
   `Microsoft.Win32` entra na UI.
2. **Regra do id em Core.** `ImageInsertionPlanner` em `PDFStudio.Core.Editing`,
   espelhando `TextInsertionPlanner`: `NextSequence(PageModel)` (lê `img{n}` dos
   blocos existentes e devolve o próximo livre) e `BuildCommand(PageModel, box,
   caminho)` → `InsertImageCommand`. É a **única** regra de id; a UI não conta
   nada.
3. **Modo "Inserir imagem".** `IsImageInsertMode` no viewer, com o terceiro
   toggle na `ToolBar`; armar um modo **desarma o outro** (arrastar é o mesmo
   botão, e duas borrachas ao mesmo tempo não têm significado).
4. **Arrasto define a caixa; o diálogo traz o arquivo.** O arrasto reusa a
   borracha que já existe (`PdfPageViewModel.InsertBox`) e a conversão
   `TextInsertionPlanner.BoxFromDrag` — que é geometria pura (dois cantos de
   dispositivo → `ModelBounds.FromEdges`) apesar do nome. Ao soltar: abre o
   diálogo, monta o comando e **empilha um** `InsertImageCommand`; cancelar não
   empilha nada e limpa a borracha.
5. **A imagem inserida passa a existir para a interface** — as quatro correções
   medidas acima, cada uma com teste:
   - `ImageObjectHitTester.DisplayQuad`: bloco novo sai de `CurrentBounds`
     (nunca do `Ctm`, que para ele é a identidade);
   - `ImageObjectHitTester.HitTest`: varre também `page.InsertedImageObjects`;
   - `PageObjectHitTester.Pick`: o bloco novo **ganha** do texto quando os dois
     estão sob o ponto (ele é anexado ao `/Contents` no Save, logo é pintado por
     último);
   - `RefreshImageOverlays` (UI): desenha os blocos novos, junto com as imagens
     do arquivo.
6. **Mover, redimensionar e apagar um bloco novo** — com motivo **verdadeiro**:
   - `ImageObject.CanTransform`: bloco novo aceita o gesto (a caixa dele vive no
     modelo, não há `cm` para reescrever);
   - `ImageEngine.PlanTransform`: ramo explícito para `IsInserted` — aplica, sem
     range e sem operador (não há operador no arquivo para substituir);
   - `ImageEngine.PlanDeletion`: ramo explícito para `IsInserted` — aplica;
   - `EditPlanBuilder`: **pula** bloco novo apagado, em `CollectDirtyPlans` **e**
     em `CollectImageWarnings`.
7. **Trocar.** Botão "Trocar imagem…" no inspetor, habilitado **só** quando
   `ImageObject.CanReplaceInPlace` (a regra do Core, não uma segunda regra na
   UI). `ReplaceImageCommand` com `PreserveAspectRatio` (checkbox) e
   `AllowShared` (checkbox "trocar também nas outras páginas que usam esta
   imagem") — a confirmação do XObject compartilhado é **controle explícito**, e
   não diálogo modal: a recusa do motor já diz o que fazer
   (*"o mesmo XObject e desenhado N vezes no documento: trocar aqui troca em
   todas. Confirme para prosseguir."*).
8. **Extrair.** Botão "Extrair imagem…" no inspetor, habilitado só quando a
   imagem está no arquivo (`!IsInserted`); `ImageExtractor.Plan(FilePath, image)`
   → `SaveImageAs(plan.SuggestedFileName)` → `ImageExtractor.Write`. E o **ramo
   que falta** em `ImageExtractor.Plan`: bloco novo é recusa legível ("ainda não
   está no arquivo"), senão o defeito 1 acima extrai a imagem errada.
9. **Recusa com motivo legível** em todos os caminhos: arquivo inexistente, PNG
   com alfa, JPEG CMYK, EXIF orientado, proporção incompatível, inline, Form
   XObject, XObject compartilhado sem confirmação, `/JPXDecode`. O motivo é
   **sempre** o do motor; a UI mostra.
10. **Registrar em `PENDENCIAS.md`** o que sobrar — inclusive o que esta sessão
    não fizer.

## Estado do terreno (medido antes de executar)

Levantado do código em 2026-09-15, com sonda em teste antes de escrever qualquer
linha.

**Pontos de fiação já existentes (não inventar outro caminho):**

- `PdfViewerViewModel` é quem tem o modelo (`_objectProvider`), a seleção
  (`_selectedImage`), a pilha (`Stack`) e a mensagem (`ImageMessage`). As três
  operações moram lá, como a inserção de texto da S11d mora lá.
- O inspetor (`ObjectInspectorPanel`) tem `DataContext = Viewer` — os botões de
  imagem ligam direto nas propriedades do viewer, sem `RelativeSource` para a
  janela (que acoplaria o painel ao shell).
- A `ToolBar` já hospeda dois toggles de modo; o terceiro entra ao lado.
- `MainViewModel` cria o viewer e injeta `Stack`; é o mesmo lugar onde o
  diálogo entra.
- `ImageExtractionPlan.SuggestedFileName` já existe (`p0-i0.png`) — o nome
  sugerido do "Salvar como" não é conta da UI.

**Padrão a repetir (S11d, o mais próximo):** painel/modo → pedido montado no
Core → comando validado **no construtor** → `Stack?.Push` **uma vez** →
mensagem. Recusa **não** empilha (o comando nem chega a existir).

**O que o corpus consegue medir:** `hard-15` (uma imagem XObject + cinco blocos
de texto dentro dela) é o caso de "inserir numa página que já tem imagem e
texto"; `hard-11` (scan cinza 8×8 cobrindo 91,6%) é o caso de "inserir sobre
página cheia". Nenhum arquivo do corpus tem **duas** imagens sobrepostas, nem
imagem com rotação de página — as fixtures continuam construídas dentro do teste,
como a S14b e a S14c fizeram.

**O que o corpus NÃO consegue medir (vai para fixture, e a lacuna fica
registrada):**

1. **Nenhum arquivo do corpus tem imagem JPEG** (`/DCTDecode`) — o caminho "JPEG
   entra cru" só é exercitado por fixture.
2. **Nenhum arquivo do corpus tem PNG com alfa, CMYK ou EXIF orientado** — as
   recusas correspondentes são fixture.
3. **Nenhum arquivo tem duas imagens que se sobreponham** — "escolher a de cima"
   entre duas imagens, e "bloco novo por cima de imagem do arquivo", são fixture.

## Armadilhas

1. **O bloco novo não tem `Ctm` nem `Range`.** `ImageIndex = 0`,
   `SourceStreamId = ""`, `Range = Empty`, `MatrixRange` inválido e `Ctm`
   identidade. Toda função que hoje assume "imagem do arquivo" mente para ele —
   e mente **em silêncio**, porque identidade e zero são valores plausíveis. Foi
   assim que nasceram os defeitos 1, 2 e 3 do terreno.
2. **Identidade é a chave, e `Count + 1` colide.** O `Id` é o que o overlay, a
   seleção e o journal usam. A sequência tem de ser "o maior `img{n}` da página
   mais um" — a mesma conta de `TextInsertionPlanner.NextSequence`, e no Core
   pelo mesmo motivo: é regra, não formatação.
3. **Um comando por gesto.** O arrasto da caixa é **um** comando, empilhado no
   botão solto (o desenho da S11d e da S14c). Empilhar por `MouseMove` encheria o
   undo de entradas sem efeito.
4. **Recusa não pode ser gesto morto.** Inline, Form XObject, arquivo inválido,
   proporção incompatível: o usuário vê o motivo do motor. Um botão que não faz
   nada e não diz por quê é o defeito que a S09 fechou e a S14c repetiu.
5. **A ordem do picker é a ordem de desenho, não a da lista.** O bloco novo é
   anexado ao `/Contents` no Save, então é pintado **depois** de tudo o que está
   no arquivo. Quem decide isso é `PageObjectHitTester`, num lugar só.
6. **Apagar um bloco novo não pode deixá-lo no arquivo.** `EditPlanBuilder`
   percorre `InsertedImageObjects` sem olhar `IsDeleted`: o overlay esconde e o
   arquivo grava. O teste tem de ser "salvou e **não** está lá", medido na tinta.
7. **O diálogo é modal e o comando é validado DEPOIS dele.** Não há como saber se
   o arquivo serve antes de o usuário escolhê-lo — então a recusa aparece
   **depois** do diálogo, e cancelar não é recusa: é cancelamento, e não gera
   mensagem de erro.
8. **`PreserveAspectRatio` e `AllowShared` são decisões do usuário, não padrões.**
   O primeiro é *checkbox* (desmarcado por padrão, como no Core); o segundo é a
   confirmação de uma operação **global** — trocar um XObject atinge toda página
   que o desenha.
9. **Extrair não inventa pixel.** `/DCTDecode` sai cru; o resto sai PNG nas
   dimensões declaradas; e as dimensões são conferidas contra o modelo. Um
   arquivo gerado com tamanho diferente do modelo é recusa, não "quase".
10. **Não inventar uma segunda regra de editabilidade.** Quem decide se a imagem
    aceita gesto é `CanTransform`, se aceita troca é `CanReplaceInPlace`, e quem
    recusa é `ImageEngine`. Um `if` no code-behind decidindo "essa imagem não dá"
    é o defeito que a S09 fechou (armadilha nº 8).
11. **Não mexer no que existe.** A seleção de texto, a edição inline (S11), o
    painel de estilo (S11c), a inserção de texto (S11d) e o gesto de imagem do
    arquivo (S14c) continuam sendo os caminhos deles. O modo novo **desarma** o
    outro em vez de conviver com ele.
12. **A janela não abre em <3 s** e o documento só fica inspecionável depois da
    classificação em segundo plano (~8–10 s medidos na S11c). Capturar tela
    inteira não é evidência: reposicionar, recortar no retângulo da janela e
    **ampliar** antes de ler. Driver: `artifacts/drive_s11c_safe.py` (o
    `drive_s11.py` injeta entrada **global** e vazou para a janela do usuário).
13. **Contar tinta prova o que a captura reduzida esconde.** Para "a imagem
    entrou na posição da caixa", medir a **tinta na faixa que só a caixa nova
    ocupa** e a ausência dela fora; um diff por união dá número bonito e não
    prova nada (a S14b mediu 47,5% de "diferença" numa região parecida consigo
    mesma).
14. **O diálogo modal não é dirigível por teclado sintético com confiança.**
    Plano da perna visual: provar sem ele (toggle armado, borracha do arrasto,
    painel com os botões e o estado do Core, recusa legível) e, se o diálogo
    aceitar o caminho digitado, capturar também o ciclo completo. O que não for
    dirigível **não** vira "passou": vira limitação declarada em `PENDENCIAS.md`,
    com o ciclo completo provado pelo teste headless do item 5 da Definição de
    pronto.

## Definição de pronto

- **Inserir**: arrastar uma caixa, escolher um arquivo → o bloco aparece **na
  tela antes de salvar**, no lugar da caixa; depois de salvar, a imagem está no
  PDF, medida **na tinta renderizada** na faixa que só a caixa ocupa.
- **Inserir duas vezes** na mesma página gera `img1` e `img2`; apagar `img1` e
  inserir de novo gera `img3` (**nunca** reaproveita `img2`).
- **Apagar um bloco novo** antes de salvar: some da tela **e** não vai para o
  arquivo salvo (tinta ausente na faixa).
- **Mover/redimensionar um bloco novo** antes de salvar funciona, e o PDF salvo
  mostra a imagem **na caixa nova** — e a recusa por "sem `cm` próprio" **não**
  aparece para bloco novo (era motivo falso).
- **Trocar**: a imagem nova aparece na mesma posição e tamanho no PDF salvo,
  medido por tinta; as amostras mudam, a caixa não.
- **Trocar em XObject compartilhado** sem a confirmação marcada → recusa com o
  motivo do motor; com a confirmação marcada → aplica.
- **Extrair**: arquivo gerado com as dimensões **nativas** do XObject (lidas do
  cabeçalho do arquivo gerado), e extrair um **bloco novo** é recusa legível
  ("ainda não está no arquivo"), **não** os bytes da primeira imagem da página.
- **Recusa legível, modelo intocado**, para: arquivo inexistente, PNG com alfa,
  proporção incompatível com a caixa, imagem inline (trocar), Form XObject,
  bloco novo (extrair).
- **Um** `Ctrl+Z` desfaz **um** gesto/uma operação (não um por `MouseMove`), e
  `Ctrl+Y` refaz — inserir, trocar, extrair e apagar incluídos.
- Prefixo byte-idêntico **e** content stream original intacto nas operações que
  só acrescentam (inserir) e nas que só redefinem o XObject (trocar).
- A decisão é testável **sem subir uma janela WPF**, com teste de unidade de
  verdade (asserção de conteúdo, não "não derrubou"), incluindo um **teste de
  evidência** (`S14dEvidenceTests`) que roda o ciclo completo em documento real e
  grava os PNGs antes/depois.
- Evidência visual da janela real (`ui-verify-ctypes`), recortada e ampliada:
  modo armado, borracha do arrasto, painel de imagem com os botões de trocar e
  extrair, e a recusa legível de uma imagem que não aceita a operação.

## Não fazer

- Não mexer no `IncrementalPatchWriter`, no `TextEngine`, no `TextInsertionPlanner`
  nem no `ReplacementPlanner`. Se algum deles precisar mudar, é sinal de que o
  plano está errado: **pare** e registre em `BLOQUEIOS.md`.
- Não editar pixels (recorte, filtro, redesenho, reamostragem) — isso é editor de
  imagem, não de PDF.
- Não implementar "trocar o arquivo de um bloco novo" (o caminho é apagar e
  inserir de novo): a recusa do Core já é legível e é o comportamento desta
  sessão.
- Não criar uma segunda regra de "o que é editável" nem de "o que pode ser
  trocado" na UI.
- Não mexer na precedência visual do overlay (a S14c registrou a decisão em
  `PENDENCIAS.md`).
- Não alterar testes existentes nem golden files.
- Não resolver o defeito de reflow (`BLOQUEIOS.md`) por conta própria.
- Não criar diálogo modal de confirmação para o XObject compartilhado: a
  confirmação é controle explícito no painel.

## Commit

`git commit -m "S14d: trocar, inserir e extrair imagem pelos dialogos de arquivo"`
