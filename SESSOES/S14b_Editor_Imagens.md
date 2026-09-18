# S14b — Editor de imagens (inserir, substituir, extrair, remover)

**Fase 3 · Tamanho: M · Depende de: S12, S09 · Risco: baixo**

## Objetivo

Tratar imagem como **objeto editável** do documento, não só como entrada de merge ou
fundo de escaneado. "Trocar o logo do documento" é um dos usos mais comuns de um
editor de PDF.

## Tarefas

1. `ImageObject` no Document Model (a S07 já detecta imagens; aqui elas ficam
   editáveis): `XObjectName`, `BoundingBox`, `Width`, `Height` (pixels),
   `ColorSpace`, `Filter`, `BitsPerComponent`, `DpiEfetivo`.
2. Comandos (command stack + journal):
   - `ReplaceImageCommand`: trocar o XObject mantendo **posição e tamanho** na página
     (reamostrar para as dimensões de destino, preservando proporção ou não,
     conforme escolha do usuário);
   - `InsertImageCommand`: inserir imagem nova (arquivo ou clipboard);
   - `DeleteImageCommand`;
   - `MoveImageCommand` / `ResizeImageCommand` (arrastar na overlay).
3. `Extrair imagem`: salvar o XObject como PNG/JPEG na resolução nativa
   (sem reamostrar para cima — nunca inventar pixels).
4. Ao substituir: decidir o filtro (JPEG para foto, PNG/Flate para desenho) e
   registrar no journal.
5. Preview antes de aplicar; avisar se a imagem nova tiver DPI muito menor que o
   espaço ocupado na página (fica borrada).

---

## Estado do terreno (medido antes de executar)

Levantado do código e do corpus em 2026-09-15, antes de escrever qualquer linha:

- **`ImageObject` já existe** com `Id`, `PageIndex`, `BoundingBox`, `ResourceName`,
  `IsInline`, `WidthInSamples`, `HeightInSamples`, `BitsPerComponent`,
  `IsImageMask`, `Filters`, `ColorSpace`, `SourceStreamId`. Falta o que a edição
  exige: **onde** a imagem é desenhada.
- **`ContentStreamWalker` já calcula o byte range de cada operador** (usado pelo
  `TextOperatorSite.Range`) e já registra `ImageOperatorSite(name, streamId, inline)`
  — mas **descarta o range e a CTM**. O comentário do próprio arquivo diz que
  "a S14b precisa do nome para substituir a imagem certa"; precisa também da posição.
- **`IncrementalPatchWriter` já tem** o que a inserção de imagem vai reusar:
  `AddContentReference`, `EnsurePredictableGraphicsState`, `BuildStreamObject`,
  `BuildDictionaryObject`, `ObjectNumberAllocator`, `ApplyReplacements`.
  Mas `ApplyFontResourcesToOwners` é **específico de `/Font`** — `/XObject` não tem
  caminho equivalente hoje.
- **`EditPlanBuilder` já passa as caixas das imagens como obstáculos** para o reflow
  (`Obstacles(page)`), então a inserção de texto da S11b já desvia de imagem.
- **Nenhum PDF real do corpus tem imagem.** `real-01-chromium`, `real-02-word` e
  `real-03-excel` têm **zero** `/Subtype /Image` (conferido por `qpdf --json=2`,
  inclusive dentro de `/ObjStm`). As únicas imagens do corpus são 3 sintéticas, e
  **todas sem `/Filter`** (bytes crus):
  - `hard-08`: XObject RGB 2×2 (`q 200 0 0 80 60 700 cm /Im1 Do Q`) **e** uma inline
    cinza 2×2 (`BI /W 2 /H 2 /BPC 8 /CS /G ID … EI`);
  - `hard-11`: scan cinza 8×8 cobrindo 91,6% da página;
  - `hard-15`: RGB 4×4 em 60,7% da página, com 5 blocos de texto por cima.
  Ou seja: **JPEG (`DCTDecode`), `/SMask`, `ICCBased` e CMYK não têm amostra no
  corpus.** Os casos correspondentes vão para fixture construída **dentro do teste**
  (como a S11b fez com `BuildSyntheticPdf`), e a lacuna fica registrada em
  `PENDENCIAS.md` — não se inventa PDF de corpus.

---

## Armadilhas do editor de imagens

1. **`ImageObject` não sabe *onde* a imagem é desenhada.** `ResourceName` diz *qual*
   XObject; o content stream diz *onde*. Sem o range do operador `Do`, "apagar a
   imagem" viraria "procurar um `Do /Im1` no stream" — e com a mesma imagem
   desenhada duas vezes, apaga a errada. **Capturar o range do `Do`** (e o da
   imagem inline, que é maior: dicionário + dados binários).
2. **Substituir o XObject é uma operação global.** Redefinir o objeto da imagem
   preserva posição e tamanho **de graça** (o content stream não muda), mas atinge
   **toda** página que referencia aquele XObject. Se o mesmo objeto é desenhado em
   duas páginas, trocar o logo de uma troca o da outra. Tem de ser **decisão
   informada**, não surpresa: contar as referências antes de aplicar.
3. **`/SMask` órfão é corrupção silenciosa.** Ao substituir a imagem base por uma de
   dimensões diferentes, deixar o `/SMask` (ou `/Mask` em colorkey, ou `/Decode`, ou
   `/Interpolate`) da imagem **antiga** faz o leitor aplicar uma máscara com as
   dimensões erradas — a imagem sai invisível ou como lixo, e nada acusa erro de
   sintaxe. Descartar ou substituir esses quatro campos, explicitamente.
4. **Os campos declarados são um contrato com os bytes.** `/Width`, `/Height`,
   `/BitsPerComponent`, `/ColorSpace` e `/Length` têm de casar com o stream.
   Declarar `/Width 2` para dados de 4 pixels **desalinha a imagem** (ela "torna-se"
   outra coisa, sem erro de sintaxe). Validar
   `esperado = ceil(Width × Componentes × BPC / 8) × Height` e **recusar** quando
   não bater — é também o teste que pega um reamostrar errado.
5. **JPEG: os bytes originais entram como `/DCTDecode`, e a cor sai do marcador SOF.**
   Embutir o JPEG cru é o único caminho sem perda. O número de componentes
   (`/DeviceGray` 1, `/DeviceRGB` 3, `/DeviceCMYK` 4) vem do `SOF0`–`SOF15`
   (`0xFFC0`–`0xFFCF`, **exceto** `C4`/`C8`/`CC`), nunca do nome do arquivo. Um JPEG
   CMYK exige `/Decode [1 0 1 0 1 0 1 0]` (o APP14 da Adobe inverte os valores);
   sem isso as cores saem negativas. Se não der para validar o caso CMYK, **recusar**.
6. **EXIF `Orientation` não existe em PDF.** Um JPEG com `Orientation=6` aparece
   girado no Explorer e **reto** no PDF se os bytes forem embutidos crus — o usuário
   vê uma coisa e o documento mostra outra. Assar a orientação (reamostrar) ou
   recusar com motivo legível.
7. **Alfa de PNG não vira transparência sozinho.** PDF não tem canal alfa numa
   imagem comum: transparência exige um **segundo** objeto `/SMask` em tons de cinza.
   Ignorar o alfa deixa as áreas transparentes **pretas** — o sintoma clássico de
   "o logo veio com fundo preto".
8. **O `cm` está no espaço da CTM, não no da página.** A matriz efetiva é
   `cm × CTM`. Para posicionar em coordenadas de página:
   `novo_cm = desejado × inverso(CTM)`. Sem isso a imagem se move pelo valor errado —
   é a mesma classe de erro do `Tf` cru × efetivo da S14.
9. **O `cm` pode não existir, e pode estar fora de `q`/`Q`.** Imagem desenhada no
   quadrado unitário (`/Im1 Do` sem `cm`) escala pela CTM; um `cm` fora de `q`/`Q`
   **vaza** para o resto da página. Recusar mover/redimensionar quando não há `cm`
   próprio, em vez de inserir um que mude o desenho seguinte.
10. **Imagem inline não tem objeto nem nome.** `BI … ID … EI` não tem XObject para
    redefinir; substituir é recusa registrada. Apagar exige remover dicionário **e**
    dados binários — o range do site cobre os dois, e é por isso que a armadilha 1
    vale também para inline.
11. **Imagem dentro de Form XObject é compartilhada.** O `Do` está no stream do
    XObject, usado por todas as páginas que o invocam. Editar ali muda todas; a S14
    já mostrou que o XObject **não tem `/Parent`** e herda `/Resources` da página.
    Detectar e recusar.
12. **Apagar só o `Do` é a edição mínima e correta.** `q … cm … Q` sem `Do` é um
    no-op que restaura a CTM sozinho. **Não** remover o `q`/`Q`: desbalancear a pilha
    muda todo o resto da página. O `cm` que vazava já vazava antes — remover só o
    `Do` não piora nada.
13. **Extrair não inventa pixel.** `/DCTDecode` → os bytes crus **são** o JPEG, não
    decodificar. Raw/`FlateDecode` → montar PNG com as dimensões **declaradas**.
    Nunca reamostrar para cima. Um stream truncado (menos bytes que
    `Width × Height × …`) produziria imagem parcial: validar antes.
14. **Medir por tinta renderizada, nunca pelo dicionário.** A caixa do modelo pode
    não coincidir com a tinta (medido na S11b: 407,86 pt de modelo × 428 pt de
    tinta no `hard-09`). E o buffer do Skia é **B,G,R,A**: ler o byte 0 como
    vermelho troca vermelho e azul em silêncio.

---

## Definição de pronto

- [ ] Substituir uma imagem: a nova aparece na mesma posição e tamanho no PDF salvo
- [ ] Inserir imagem em página sem imagem: funciona e não altera o texto existente
- [ ] Extrair imagem: arquivo gerado com as dimensões nativas do XObject
- [ ] Remover imagem: some, e o resto da página fica intacto
- [ ] Undo/redo de todas as operações
- [ ] Pixel diff nas regiões não tocadas
- [ ] Prefixo byte-idêntico **e** content stream original intacto nas operações que
      só acrescentam (armadilha 1 do contrato, na forma da S11b)
- [ ] Recusa com motivo legível para: inline (substituir), Form XObject, XObject
      compartilhado, campos declarados que não casam com os bytes, alfa sem `/SMask`
      tratável, EXIF orientado, `cm` ausente ou vazado

## Não fazer

- Não editar pixels da imagem (recorte, filtro, redesenho) — isso é editor de imagem,
  não de PDF.
- Não reconstruir imagem de página escaneada (S20).
- Não aumentar resolução artificialmente ao extrair.

## Commit

`git commit -m "S14b: editor de imagens — inserir, substituir, extrair, remover"`
