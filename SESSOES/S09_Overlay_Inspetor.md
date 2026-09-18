# S09 — Overlay de objetos e inspetor de propriedades

**Fase 2 · Tamanho: M · Depende de: S08 · Risco: médio**

## Objetivo

Modo "Editar PDF" que desenha as caixas dos objetos sobre a página, com painel de
propriedades. **Ainda sem salvar edição** — só inspecionar.

## Tarefas

1. Botão `Editar PDF` alterna modo de visualização ↔ edição.
2. No modo edição: overlay WPF sobre o bitmap da página com a bounding box de cada
   `TextObject` (borda fina, hover destacado, clique seleciona).
   Overlay precisa acompanhar zoom e scroll.
3. Painel direito de propriedades do objeto selecionado:
   texto, fonte (nome + se é subset + se está embutida), tamanho, cor, encoding,
   `EditCapability` prevista (NATIVE/REFLOW/REBUILT/OCR/VECTOR) e confiança.
4. Marcar visualmente objetos que **não** poderão ser editados nativamente
   (ex.: hachura cinza + tooltip explicando o motivo).
5. Navegar entre objetos com `Tab`.

## Armadilhas que fazem o overlay mentir

1. **Nenhuma fórmula de coordenada fora de `PageGeometry`.** O overlay é a
   primeira superfície interativa do projeto; se ele recalcular zoom/rotação por
   conta própria, teremos duas fórmulas de rotação e elas vão divergir. O
   controle recebe retângulos **já** no espaço de dispositivo e não conhece
   rotação nenhuma.
2. **Bounding box de texto rotacionado é o AABB do quadrilátero transformado**,
   e o **hit-test tem que ser no quadrilátero** (point-in-quad), não no AABB.
   Em texto a 90° o AABB cobre muito mais área do que os glifos, e o clique
   seleciona o objeto vizinho. O `TextObject` precisa guardar os 4 cantos.
3. **Borda e hit-test em unidades de dispositivo.** A borda de 1 px tem que ser
   `1 / zoom` em unidades de página, senão em zoom 200% ela vira 2 px e o
   "erro < 2 px" do DoD fica ambíguo. Fixar no relatório: erro medido em
   **pixels de dispositivo a 100%**.
4. **A ordem do `Tab` é a de leitura, não a do content stream.** Topo→base,
   esquerda→direita no espaço da página **sem rotação**, e só então aplicar a
   rotação. E o `Tab` não pode roubar o foco quando o usuário está num campo do
   painel de propriedades (que precisa de `Tab` normal).
5. **Virtualização recicla o controle da página.** Se o estado de seleção/hover
   morar no controle da página, ele se perde ao rolar. Estado vive no
   ViewModel, indexado por objeto.
6. **Não criar um elemento WPF por objeto de todas as páginas.** Só a página
   visível (e no máximo as adjacentes). Sem isso, 500 páginas com 200 objetos
   cada = 100 mil elementos.
7. **Hover não pode re-renderizar o PDF.** Se o destaque do hover disparar
   render no PDFium, a rolagem engasga. Hover é só camada WPF.
8. **`EditCapability` é uma previsão, e tem que vir da mesma função que a S11
   vai consultar.** Se o inspetor calcular por conta própria, ele vai dizer
   "editável" onde a S11 recusa — e o usuário perde a confiança na UI. Uma
   única `IEditCapabilityEvaluator`, consumida por S09 e S11.
9. **Texto dentro de Form XObject aparece no espaço da página.** O overlay
   compõe a CTM até a página (mesma recursão da S07) e o `Reason` de
   não-editável cita o XObject. Sem isso, o objeto é desenhado no lugar errado.
10. **Cor pode não ser RGB.** Se o preenchimento vier de `/Pattern`, ICCBased com
    N componentes ou `scn` com espaço separado, **não inventar RGB**: mostrar o
    operador original e marcar como "cor não resolvida".
11. **"Fonte embutida" tem três estados, não dois:** embutida, subset
    (`ABCDEE+ArialMT`), referenciada mas **ausente**, e Standard-14 não embutida.
    O painel precisa mostrar qual é — é isso que explica por que a edição nativa
    vai ou não funcionar.
12. **Seleção limpa ao clicar no vazio e com `Esc`.** Sem isso o usuário fica
    preso num objeto selecionado e não sabe como sair.
13. **Fonte Type3 e CID sem `/ToUnicode` são não-editáveis** — o painel mostra
    `EditCapability = NONE` com o motivo, em vez de mostrar o texto extraído do
    nome de glifo como se fosse conteúdo real (ver `hard-03` e `hard-04`).

## Medição herdada — a caixa do modelo já serve (feita antes de abrir a sessão)

Medido nesta janela (sonda temporária sobre o corpus, render a 1 pt = 1 px, depois
apagada), para responder a uma pergunta que o DoD deixa ambígua: **a
`TextObject.BoundingBox` está justa o bastante para o overlay, inclusive em página
rotacionada?**

O teste de corpus que já existe (`Corpus_Inteiro_CaixasDeTextoVisivelSobreTinta`)
prova só que a caixa **contém** tinta — não prova que ela é justa. A sonda mediu a
folga entre a borda da caixa e os extremos da tinta dentro dela:

| Caso | Caixa | Tinta | Folgas (esq, topo, dir, base) | tinta/caixa |
|---|---|---|---|---|
| `sample-01` (rot 0) | 269×30 | 268×22 | (0, **7**, 1, 1) | 1,00 × 0,73 |
| `hard-06` linha de tabela (rot 0) | 211×13 | 209×13 | (1, 0, 1, 0) | 0,99 × 1,00 |
| `hard-10` texto girado por `Tm` (rot 90) | 20×224 | 16×222 | (0, 1, **4**, 1) | 0,80 × **0,99** |
| `sample-03` (rot 90) | 25×257 | 17×256 | (1, 0, **7**, 1) | 0,68 × **1,00** |

**Conclusões (medidas, não presumidas):**

1. **A caixa já está no espaço exibido e já está orientada certo na rotação.** Em
   `sample-03`/`hard-10` ela sai **alta e estreita** (25×257), acompanhando o texto
   vertical — não é o AABB "deitado" que a armadilha nº 2 teme. O eixo do texto
   fica com razão **0,99–1,00**: a caixa encosta no texto na direção em que ele corre.
2. **A folga que sobra é a caixa tipográfica, não desalinhamento.** O eixo
   perpendicular ao texto fica em 0,68–0,80 porque a caixa inclui **ascendente e
   descendente**; a folga de 3–7 px é sempre desse lado. Em texto horizontal a
   maior folga é em cima (7 px); em texto girado 90° é à direita (7 px) — a mesma
   aresta, girada.

### ⚠️ Isso muda como o DoD do "< 2 px" pode ser medido

O item *"Caixas alinhadas com o texto (erro < 2 px em 100%)"* **não pode** ser
verificado medindo a distância da borda da caixa até a tinta: isso dá 3–7 px por
construção (é a ascendente) e a sessão seria reprovada sem estar errada — o mesmo
tipo de achado falso que já custou uma sessão neste projeto.

Medir o erro de alinhamento assim, em pixels de dispositivo a 100%:

- comparar a caixa do modelo com uma **caixa de fonte calculada de forma
  independente** (ex.: baseline exata + tamanho de fonte, como o
  `PdfPigTextExtractor` da S06 faz), ou
- verificar que a **tinta está contida** na caixa e que a caixa **não cobre
  vizinho** (o que a armadilha nº 2 quer dizer com "cobrir muito mais área").

### O que continua faltando de verdade: os 4 cantos

A caixa guardada é um **AABB** (união das caixas das letras). Para o *hit-test*
isso não basta, e a armadilha nº 2 continua valendo: em texto a 90° o AABB é
correto, mas nas **diagonais** o retângulo e o quadrilátero divergem, e o clique
pega o objeto vizinho. `TextObject` precisa ganhar os 4 cantos no espaço exibido —
é trabalho desta sessão, não um defeito da S07.

### Segundo pré-requisito: anotações

A tarefa 3 e a armadilha nº 8 precisam do `EditCapability` do objeto, que já existe
em `TextObject.EditCapability` (produzido por `PdfAnalyzer.Classify`). O que **não**
existe é a extração de **anotações** — hoje o `PageModel` só conta widgets
(`FormWidgetCount`). O overlay da S09 é o primeiro consumidor de anotações de
verdade; registrar em `PENDENCIAS.md` se ficar de fora.

### `EditCapability` não tem valor `NONE` — o mapeamento real

A armadilha nº 13 escreve `EditCapability = NONE`, mas o enum
(`TextRenderMode.cs`) é `Unknown · Native · Reflow · Rebuilt · Ocr · Vector`.
Não inventar um membro novo sem necessidade: o `Classify` da S07 **já** devolve o
valor certo para os dois casos, e o inspetor deve **ler**, não recalcular
(armadilha nº 8):

| Caso | `Classify` devolve | Motivo (`ConfidenceReason`) |
|---|---|---|
| Type3 (`hard-03`) | `Vector` | `fonte-type3` — "os glifos são desenho, não há texto editável" |
| CID sem `/ToUnicode` (`hard-04`) | `Unknown` | `cid-sem-tounicode` — o texto não pode ser lido |
| fonte não resolvida | `Unknown` | `fonte-nao-resolvida` |

Ou seja: **"não editável" = `Vector` ou `Unknown`**, e o painel mostra o motivo
legível que já vem em `ConfidenceReason`. O que a sessão precisa garantir é que
**nenhum** desses apareça como `Native`/`Rebuilt` (isso seria prometer edição que a
S11 vai recusar).

## Definição de pronto

- [ ] Caixas alinhadas com o texto (erro < 2 px em 100%)
- [ ] Overlay correto em zoom 50%, 100%, 200% e com rotação de página
- [ ] Painel mostra fonte/cor/tamanho coerentes com o que se vê
- [ ] Objeto não-editável claramente sinalizado
- [ ] 500 páginas: overlay não degrada a rolagem

## Definição de pronto — complemento

- [ ] Teste de clique em texto rotacionado (`hard-10`): o objeto selecionado é o
      que está sob o cursor, não o vizinho do AABB
- [ ] Teste de clique nas **bordas** da caixa em 0/90/180/270 (a armadilha do
      AABB aparece exatamente na diagonal)
- [ ] Erro de alinhamento medido e registrado como pixels de dispositivo a 100%
      (não "parece alinhado")
- [ ] `PageGeometry` é a única fonte de transformação: nenhuma conta de zoom ou
      rotação dentro do controle de overlay (verificável por grep)
- [ ] `IEditCapabilityEvaluator` é uma só, usada por S09 e S11
- [ ] `hard-03` (Type3) e `hard-04` (CID sem `/ToUnicode`) aparecem como
      não-editáveis **com motivo legível**
- [ ] Rolagem de 500 páginas com o overlay ligado: tempo por quadro medido e
      registrado (comparar com overlay desligado)
- [ ] Estado de seleção sobrevive a rolar para longe e voltar
- [ ] `Esc` e clique no vazio limpam a seleção

## Não fazer

- **Nenhuma edição de texto** (S11).
- Nenhum comando de undo/redo (S10).
- Não salvar nada no PDF.

## Commit

`git commit -m "S09: overlay de objetos e inspetor de propriedades"`
