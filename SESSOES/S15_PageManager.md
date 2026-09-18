# S15 — Page Manager

**Fase 4 · Tamanho: M · Depende de: S10 · Risco: médio**

## Objetivo

Gerenciar páginas: reordenar, duplicar, excluir, girar, extrair, inserir, substituir.

## Tarefas

1. Painel de miniaturas passa a aceitar **drag-and-drop** para reordenar.
2. Operações (cada uma um comando do command stack, com undo):
   `InsertPage` (em branco / de outro PDF / de imagem), `DeletePage`, `RotatePage`
   (90° em 90°, preservando rotação acumulada no `/Rotate`), `DuplicatePage`,
   `ExtractPages` (faixa 32–74 → novo documento), `ReplacePage`, `MovePage`.
3. Seleção múltipla (Ctrl/Shift) e ações em lote.
4. Menu de contexto na miniatura com as operações.
5. Extração e inserção usam **qpdf** (subprocesso) para cópia estrutural de páginas.
6. Rotação: preferir alterar `/Rotate` (sem reescrever conteúdo).

## Conflito a resolver antes de escrever código

A tarefa 5 ("extração e inserção usam qpdf para cópia estrutural") **contradiz o
invariante do projeto**. O qpdf produz um documento **novo** (reescreve o
arquivo); o journal de edições e os patches incrementais são relativos aos bytes
do original. Misturar os dois no mesmo workspace corrompe o salvamento.

A separação correta:

| Tipo | Operações | Como salva | Journal |
|---|---|---|---|
| **In-place** (mesma identidade) | reordenar, excluir, duplicar, girar, mover | **incremental update** no arquivo atual | preservado |
| **Produtor** (documento novo) | extrair faixa, inserir páginas de outro PDF, merge (S16) | qpdf → arquivo novo | **reiniciado** (novo workspace, novo SHA-256) |

Regra: operação in-place **nunca** chama qpdf. Operação produtora **nunca**
grava por incremental no arquivo de origem — ela abre um workspace novo.
A UI precisa deixar claro qual das duas aconteceu ("Páginas extraídas para
`relatorio_parte.pdf`" ≠ "documento alterado").

## Armadilhas do gerenciamento de páginas

1. **Página duplicada compartilha o content stream — editar uma edita as duas.**
   Duplicar é barato justamente porque as duas apontam para o mesmo objeto de
   conteúdo. No momento em que o usuário editar o texto de uma delas, é preciso
   **copy-on-write** do stream (e de `/Resources`, se a edição adicionar
   recurso). Sem isso, a edição aparece nas duas páginas e o usuário perde o
   documento.
2. **`/Annots` da duplicada tem que ser clonado.** Uma anotação pertence a uma
   página; duas páginas apontando para o mesmo objeto de anotação é inválido.
   Clonar o array e os objetos de anotação (e ajustar `/P`/`/Parent`).
3. **`/Rotate` pode ser herdado de `/Pages`.** Rotacionar 4 vezes tem que voltar
   ao estado original **exatamente** — inclusive "não havia `/Rotate`". Se o
   valor calculado for igual ao original, **remover** a chave em vez de gravar
   um valor redundante; senão o objeto da página muda sem motivo e a
   fidelidade byte-a-byte da página não editada é perdida.
4. **`/Count` de todos os ancestrais `/Pages` tem que ser atualizado** em
   excluir/duplicar/inserir. PDFs do Word têm árvore de páginas **aninhada**;
   mexer só no `/Kids` do pai imediato deixa a árvore inconsistente (leitores
   rigorosos recusam).
5. **Prunar nós `/Pages` que ficaram vazios** ao excluir, senão sobra um nó com
   `/Kids []` — o Acrobat reclama.
6. **Excluir página deixa links e destinos pendurados.** `/Outlines` e
   `/Names /Dests` que apontavam para ela passam a apontar para nada. Limpar ou
   reapontar; nunca deixar o destino quebrado.
7. **Undo de `DeletePage` tem que restaurar a página na posição exata e com as
   anotações** — não basta reinserir no fim.
8. **`InsertPage` de imagem/em branco** cria objeto de página novo: se a página
   de referência está em `ObjStm`, criar estrutura nova em vez de editar a
   comprimida (mesma regra da S12).
9. **500 páginas e a resposta < 1 s:** a operação altera o **modelo**; a árvore
   de páginas é recalculada no salvamento. Se cada operação reconstruir a lista
   de miniaturas, o DoD não é atingido.
10. **A seleção múltipla sobrevive à reordenação** — depois de mover, os itens
    selecionados são os mesmos objetos, não os mesmos índices. Índice como
    identidade de seleção é o bug clássico.
11. **Drag-and-drop com seleção múltipla** move o conjunto inteiro mantendo a
    ordem relativa, não só o item arrastado.
12. **Substituir página (`ReplacePage`)** troca o objeto de página — e a página
    nova pode ter MediaBox, `/Rotate` e recursos diferentes. O overlay (S09) e
    a geometria (S06) têm que ser recalculados para ela.

## Terreno medido em 2026-09-16 (antes de escrever código)

Medir antes de desenhar mudou quatro decisões. Números conferidos, não estimados.

1. **Não existe estrutura mutável de páginas.** `PdfViewerViewModel.Pages` é
   `ObservableCollection<PdfPageViewModel>` — cascas de render, sem modelo. O
   `PageModel` é buscado sob demanda (`_objectProvider.GetPageModel(i)`) e
   descartado. `EditableDocument` guarda **só** `List<List<TextObject>>`.
   → **Decisão:** a S15 cria a estrutura mutável que falta (`PageSequence`), e o
   `EditableDocument` **continua indexado pela página de origem** (ordem do
   arquivo), não pela ordem exibida. Reordenar páginas não pode remapear texto,
   senão uma edição de texto feita antes do reorder cai na página errada.
2. **Só `sample-02` tem mais de uma página (3).** Os outros 24 arquivos do corpus
   têm **1**. Nenhum tem `/Outlines` (grep = 0 em todos). `LargePdfFactory`
   (`tests/unit/.../Support/`) gera N páginas A4 com **árvore plana**
   (`/Kids[3 0 R …] /Count N`, objetos 1=catalog 2=pages 3..2+N=páginas).
   → **Decisão:** todo caso multipágina (reorder, nested tree, bookmark órfão)
   precisa de **fixture construída**; o corpus não mede nada disso. O teste de
   500 páginas usa `LargePdfFactory.Create(500)`.
3. **O writer já tem 90% do que a árvore precisa.** `BuildOutput` +
   `BuildDictionaryObject` + `ObjectNumberAllocator` + `PdfDictionaryText`
   (`InsertEntry`/`RemoveEntry`/`ReadReference`) cobrem "redefinir dicionário" e
   "criar objeto". O que **não** existe: leitura da árvore (`/Kids`, `/Count`,
   `/Type /Pages`) e escrita dela. `ResolvePageObjectNumber` já lê
   catalog→`/Pages`→`/Kids`, mas é read-only e só para achar o content stream.
   → **Decisão:** a S15 acrescenta um leitor de árvore e **um** método de
   escrita novo (`ApplyPageTree`), reusando os helpers. Não mexe no `Apply`
   existente (contrato §6.2 — não refatorar sessão alheia).
4. **Não existe wrapper de subprocesso nenhum** (zero `Process` em `src/`). O
   qpdf está em `native/qpdf/qpdf.exe` (v12.4.1) e só aparece em comentário.
   → **Decisão:** criar `IQpdfTool`/`QpdfProcess` com a regra do contrato
   (argumentos como **lista**, caminho do usuário vira flag `--output=...`).

### Armadilhas acrescentadas depois da medição

13. **Reordenar não pode remapear texto (achado da medição 1).** Se o reorder
    reindexasse o `EditableDocument`, um `CurrentText` editado antes do arrasto
    seria gravado na página que agora ocupa aquele índice. A identidade do texto
    é (índice de origem, id do objeto); a ordem exibida é do `PageSequence`.
14. **Identidade de página é id, não índice (armadilha 10, agora com dono).** A
    seleção múltipla guarda `PageEntry.Id`. Como o delete **marca** em vez de
    remover, o id sobrevive e o `Undo` restaura a posição exata sem precisar
    guardar o índice antigo — é o mesmo truque do memento da S10.
15. **Duplicar é barato e por isso compartilha o content stream** — e é aí que
    mora a armadilha 1. A saída desta sessão é **copy-on-write no plano**: a
    cópia recebe um **novo objeto de content stream** com os mesmos bytes (não
    um compartilhado). Custa o tamanho do stream e compra a garantia de que
    editar uma nunca mexe na outra. `/Resources` pode continuar compartilhado:
    recurso só é **acrescentado**, e acrescentar nas duas é inofensivo.
16. **`/Rotate` não é herdável pela especificação, mas aparece em `/Pages`.**
    Ler: o da página se existir; senão o do ancestral mais próximo; senão 0.
    Escrever: sempre na **página** (nunca no ancestral), e se o valor final for
    igual ao original **remover a chave** em vez de gravar valor redundante
    (armadilha 3).

## Definição de pronto

- [x] Reordenar 5 páginas por drag e salvar mantém a ordem (conferido em outro leitor)
- [x] Girar 90° quatro vezes volta à orientação original
- [x] Extrair páginas 32–74 gera PDF com 43 páginas e conteúdo correto
- [x] Undo de cada operação restaura o estado anterior
- [x] Documento de 500 páginas: operações respondem em < 1 s cada (exceto salvar)

## Definição de pronto — complemento

- [x] Girar 4× devolve o objeto da página ao estado original (comparar o dicionário
      no PDF salvo — `/Rotate` ausente continua ausente)
- [x] Duplicar uma página e **editar o texto de uma das cópias**: a outra
      permanece intacta (teste de copy-on-write)
- [x] Duplicar página com anotação: as duas têm anotações próprias (não o mesmo
      objeto)
- [x] Excluir página em documento com árvore de páginas **aninhada**: `/Count`
      de todos os ancestrais correto e nenhum `/Kids []` sobrando
- [ ] Excluir página que era destino de um bookmark: o destino é limpo ou
      reapontado, e o PDF abre sem aviso no Acrobat
      (registrado em `PENDENCIAS.md` — corpus sem `/Outlines`)
- [x] Undo de excluir restaura a página na posição original e com as anotações
- [x] Operação in-place não invoca qpdf (verificável por log/teste do
      subprocesso)
- [x] Operação produtora (extrair) **não** grava por incremental no arquivo de
      origem
- [x] Seleção múltipla permanece nos mesmos objetos depois de reordenar
- [x] Tempo por operação medido e registrado em documento de 500 páginas

## Não fazer

- Sem merge de vários arquivos (S16).
- Sem edição de conteúdo.
- Não reescrever o PDF inteiro para girar uma página.

## Commit

`git commit -m "S15: Page Manager — reordenar, girar, extrair, inserir"`

## Entregue em 2026-09-16

Sessão executada sob o contrato §9. Mapa de estado atualizado: `MAPA_ESTADO.md`
§23. Pendências novas: `PENDENCIAS.md` (itens S15). Mutação
`artifacts/mut/run.sh s15` 11/11 pegos; P01 e P04 re-apontadas na
segunda volta e re-medidas. Visual: `artifacts/s15-01-inicial.png`
(panel de miniaturas com 3 páginas numeradas, página 1 selecionada).

**Performance medida (500 páginas):** mover 1,9 ms · girar 2,1 ms ·
duplicar 0,6 ms · excluir 1,3 ms (DoD: < 1 s cada).

**Real defects achados pelos testes durante a entrega:** ver
`MAPA_ESTADO.md` §23 ("Real defects achados pelos testes"). Em resumo:
`FindTopLevelKey` retornava posição antes do nome, `ReadDictArray` não
consumia o `R` de `N G R` (só carregava o primeiro page object), guard
morto de rotação, `Clone()` perdia `RotationDelta`.
