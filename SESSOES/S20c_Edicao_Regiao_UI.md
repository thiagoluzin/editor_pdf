# S20c — Edição de região na interface: painel de regiões, preview a 400%, aplicar/desfazer

**Fase 5 · Tamanho: G · Depende de: S20, S20b (e da S20a para `/Rotate`) · Risco: ALTO**
**Estado: especificação endurecida (2026-09-19), ainda não executada.**

## Objetivo

Fechar o ciclo da Fase 5 **pela janela**: o usuário roda o OCR (S20b), escolhe
uma região no painel, vê o preview a 400%, ajusta fonte/corpo/cor/posição,
aplica — acumulando regiões — e salva com a imagem trocada e a camada
pesquisável atualizada **no mesmo patch incremental**. A biblioteca da S20 está
inteira e **ninguém a chama**: nada disso existe em `PDFStudio.UI` hoje.

## Terreno medido (2026-09-19, antes de escrever as armadilhas)

O que existe, onde, e o que falta — verificado no código, não no doc:

| Peça | Onde | Estado |
|---|---|---|
| Planejador de regiões | `ScannedEditPlanner.Plan(classification, OcrPage, images, pageRotation)` | **Pronto.** `pageRotation` é **obrigatório** (portão da S20a); recusa `/Rotate ≠ 0` com motivo; `LowConfidenceThreshold = 0.85` gera `Warning` por região; portão de resolução (tolerância **1 px**, não 1%) exige OCR na resolução da imagem |
| Regiões | `ScannedEditRegion { Text: OCRObject, Image, Polygon, Bounds, Capability, Warning }`, `IsEditable => Capability == Ocr` | Pronto. `ScannedPagePlan { Kind, SupportsRegionEditing, Reason, Regions }` |
| Edição | `ScannedRegionEditor.Edit(page, region, newText, options, ct)` | Pronto. Máscara → fundo → estilo → redesenho, **nessa ordem** (é a garantia contra fantasma); entrada nunca alterada; recusa região não editável e bitmap de resolução errada (`RequireSameResolution`) |
| Ajuste manual | `ScannedEditOptions { FontFamily, FontSize, Color, OffsetX/Y, Min/MaxHorizontalScale 0,60–1,40, UpdateSearchableText }` | Pronto — a UI só não oferece |
| Preview a 400% | `ScannedTextRenderer.PreviewZoom = 4.0`; `CropZoom`/`CompareZoom` | **Pronto e sem chamador** (medido na S20b) — o DoD da S20 pede e ninguém mostra |
| Resultado | `ScannedRegionEdit { Image, PreviewBefore, PreviewAfter, PreviewComparison, UpdatedText, Report }` — **`IDisposable` dono de 4 bitmaps** (~33 MB cada num scan 2500×3300) | Pronto; ciclo de vida é problema da UI |
| Patch de gravação | `ScannedEditWriter.BuildPagePatch(OcrPage, [ScannedRegionOutcome...], larguraPt, alturaPt, updateLayer, sharedRef, allowShared)` → `ScannedEditPatch { PageIndex, Images, Layer COMPLETA }` | Pronto. `BuildPatch` é o caso de 1 região |
| Gravação | `IncrementalPatchWriter.ApplyScannedEdit(source, output, patches)` | Pronto. Recusa lista vazia; `RejectUnsupportedFeatures`; substitui a camada pela marca `LayerMarker` |
| Fluxo de salvar | `MainViewModel` (linhas ~505–565): fecha viewer **antes** de gravar (lock do Pdfium no `File.Replace`, medido), grava, `OpenFileAsync` reabre, **undo é zerado** ("salvar cristaliza") | Pronto — mas hoje grava **só camada** (`Images: []`) |
| Fonte de regiões | `PageOcrOutcome { Ok, Motivo, Ocr, Camada }` — a VM guarda **só a `Camada`** (`_viewer.SetPendingScannedLayer`) e **descarta o `OcrPage`** | **Buraco R2 da revisão da S20b**: o painel não tem de onde vir |
| Undo de documento | `CommandStack` (Core, testado) + `UndoCommand` na VM | Pronto — mas é para **objetos do documento**, que a S20c não toca até salvar |

Pendências herdadas já registradas: R1 da S20b ("escala do raster vem da
largura" — scans com imagem mais larga que a página recusam no OCR, antes do
painel) em `PENDENCIAS.md`; `/Rotate ≠ 0` recusado pela S20a, conversão é outra
sessão.

## Tarefas

1. **Armazém unificado por página** (resolve R2): guardar o par
   (`OcrPage`, camada) — e o plano raster (`Escala`/`LarguraEsperada`) — num
   único lugar, substituindo o uso solto de `SetPendingScannedLayer`. O save
   continua lendo daí; o painel passa a ler o `OcrPage` da mesma mão.
2. **Painel de regiões**: lista as regiões de `ScannedPagePlan` (texto atual,
   confiança, aviso), com o `Reason` do plano quando a página não suporta
   edição. Sem região selecionada, nada acontece — sem modal no meio do fluxo
   (lição da evidência da S20b).
3. **Preview a 400% antes de aplicar**: `CropZoom`/`CompareZoom` em
   `PreviewBefore`/`PreviewAfter`/`PreviewComparison` do resultado — lado a
   lado, antes de qualquer gravação. Ajustes manuais (fonte/corpo/cor/offset)
   re-executam o `Edit` com novas `ScannedEditOptions`.
4. **Aplicar acumula em memória**: N regiões por página passam por
   `BuildPagePatch` **num único patch por página** (imagem + camada completa
   junto). Salvar usa o **mesmo** fluxo da S20b (fechar viewer → gravar →
   reabrir), agora com `Images` preenchido.
5. **Desfazer visível** ("Não fazer" da S20): desfazer a última região
   aplicada (ou k regiões) **antes** de salvar, com o preview recomposto
   consistente. Salvar cristaliza e zera, como hoje.
6. **Avisos e recusas na tela**: confiança < 0,85 (o `Warning` da região),
   página rotacionada (motivo da S20a), XObject compartilhado (confirmação
   `AllowShared`, padrão S14b), classificação ainda não chegada (o mesmo
   portão do `OcrPaginaAtualAsync`).

## Armadilhas (medidas, com o teste que as mata)

1. **O `OcrPage` morre no outcome (R2).** A VM descarta o `O` do outcome; um
   painel escrito em cima do estado atual não teria de onde tirar regiões.
   Teste: o armazém unificado devolve o par e o save não muda de comportamento
   (patch so-de-camada continua idêntico byte a byte).
2. **Re-render em escala diferente entre o OCR e o `Edit`.** O
   `RequireSameResolution` recusa com 1 px de diferença — e renderizar "na
   medida certa de olho" produz o fantasma em 400%. O bitmap da edição tem de
   vir da `Escala` **do plano raster guardado na tarefa 1**, não de um novo
   cálculo.
3. **N regiões → N patches → N imagens inteiras.** Um `BuildPatch` por região
   grava a imagem do scan N vezes (~24 MB cada) e substitui a camada N vezes.
   Um patch **por página** com todos os outcomes (`BuildPagePatch`) grava uma.
   Teste: duas regiões na mesma página produzem **um** patch e um XObject novo,
   com as duas linhas na camada.
4. **~130 MB por edição esquecidos em aberto.** `ScannedRegionEdit` é dono de
   4 bitmaps; o painel que guarda preview e imagem sem `Dispose` vaza por
   edição. Teste/revisão: nenhum `ScannedRegionEdit` sobrevive ao fechar do
   painel ou à substituição por nova edição.
5. **Desfazer ingênuo encadeia bitmaps.** Se cada `Edit` consome o bitmap do
   anterior, desfazer a região k exige re-executar 1..k−1. Desenho: guardar o
   bitmap **original** + a lista de decisões (região, texto, opções) e
   recompor de forma determinística — `Edit` é função pura da entrada. O DoD
   exige: desfazer k regiões deixa preview e patch consistentes.
6. **Página muda com pendências abertas.** Trocar de página, re-rodar OCR com
   outro pré-processamento ou fechar sem salvar não pode deixar pendência de
   página A aplicada à página B (a mesma família de transições medida na R2 da
   revisão da S20b). Pendências são **chaveadas por `PageIndex`** e
   invalidadas nos mesmos ganchos do armazém de camadas.
7. **XObject compartilhado sem pergunta.** O mesmo scan desenhado em duas
   páginas troca nas duas. O writer já carrega `sharedReferenceCount`/
   `allowShared` — a UI tem de mostrar a contagem e pedir confirmação.
8. **Segundo caminho de gravação.** O save da S20b fecha o viewer **antes** do
   `File.Replace` (lock medido com probe externo). A S20c grava **pelo mesmo
   fluxo** — nenhum novo caminho que pule o `CloseViewer`.
9. **Painel abre antes da classificação.** S08 roda em pano de fundo; painel
   aberto sem classificação não é "página não editável" — é "ainda não sei".
   Mesmo portão e mesma mensagem do OCR (medido em `OcrPaginaAtualAsync`).
10. **Números do painel na cultura do host.** Tamanho de fonte/offset digitados
    na UI vão para o motor como número, não como texto formatado — cultura
    invariante na fronteira (lição R4 da S27a).

## Definição de pronto

- [ ] Painel lista as regiões do `OcrPage` corrente com texto, confiança e o
      aviso de confiança baixa (< 0,85) visível
- [ ] Preview a 400% (antes/depois/comparação) **antes** de aplicar; nenhum
      byte do PDF muda até o Salvar (regra de ouro — edição é só memória)
- [ ] Ajustes manuais de fonte/corpo/cor/posição chegam ao `Edit` por
      `ScannedEditOptions`
- [ ] N regiões na mesma página → **um** patch por página; salvar grava
      imagem + camada completa no mesmo `ApplyScannedEdit`; a busca acha o
      texto novo (herança do DoD da S20)
- [ ] Desfazer visível e consistente (k regiões); salvar cristaliza e zera
- [ ] `byte-identity`: prefixo byte-idêntico e pixels fora da região intactos
      — o patch montado **pela sessão da UI** é igual ao montado pelos testes
      da S20 (`S20Support.Patch` como oráculo)
- [ ] Recusas com motivo na tela: `/Rotate` (S20a), resolução, classificação
      ausente, XObject compartilhado sem confirmação
- [ ] Evidência visual UIA em `artifacts/evidencia-s20c/` (painel, preview,
      aviso, undo, salvar) — o padrão que pegou seis defeitos de costura na
      S20b
- [ ] Leg de mutação `s20c` no harness (`apply.py` + `run.sh`, contagem do
      filtro medida — regra 7)
- [ ] Guardião do contrato §5 verde; build `-warnaserror` 0/0; suíte completa
      verde com o filtro da sessão contado no doc

## Não fazer

- Não reescrever o PDF durante a edição do painel — só no Salvar (regra de
  ouro do contrato; o preview vive em memória).
- Não usar o `CommandStack`/`ICommand` do documento para o undo de regiões
  pendentes: o documento **não mudou** até salvar; o undo é da lista de
  pendências da sessão de edição.
- Não criar uma segunda fonte de verdade para a camada pesquisável — o
  armazém unificado da tarefa 1 é o único dono do par (`OcrPage`, camada).
- Não aceitar página com `/Rotate ≠ 0` (a S20a recusa com motivo; converter é
  outra sessão, já registrada).
- Não aplicar em página inteira (proibição estrutural no `ScannedRegionEditor`).
- Não prometer perfeição: aviso de confiança + desfazer visível são o DoD, não
  um extra.

## Commit

`git commit -m "S20c: edicao de regiao na interface (painel, preview 400%, aplicar/desfazer)"`
