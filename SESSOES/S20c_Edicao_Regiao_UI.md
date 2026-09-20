# S20c — Edição de região na interface: painel de regiões, preview a 400%, aplicar/desfazer

**Fase 5 · Tamanho: G · Depende de: S20, S20b (e da S20a para `/Rotate`) · Risco: ALTO**
**Estado: executada (2026-09-19) — 6 marcos commitados, leg `s20c` 13/13 PEGA, suíte 1407/1407.**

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

## Execução (2026-09-19) — modo rápido §6b

**Desenho que o terreno impôs**: o projeto de teste não referencia App nem UI,
então o cérebro da sessão vive em `PDFStudio.ScannedEdit` (testável e leg-ável)
e o App fica fino — o mesmo recorte da S20b ("decisão que fica na tela não tem
teste").

**Descoberta medida que afiou a armadilha 3**: o `BuildOutput` do
`IncrementalPatchWriter` escreve um corpo por entrada — N outcomes da mesma
página anexariam N streams do mesmo XObject (N−1 mortos no arquivo, ~24 MB
cada, xref no último). O patch da sessão sai do **tip da cadeia**
(`BuildPagePatchTip`, sobrecarga nova no writer com o porquê medido no
comentário): um bitmap só — que já contém todas as edições —, um patch, um
stream. A montagem de camada continua sendo feita pelo writer (fonte única de
verdade); a sessão só entrega o estado recomposto.

Marcos (commit a cada marco, §6b.3):

- `b767916` **marco 1** — `ScannedEditSession` (motor headless: dono do par
  Ocr+bitmap corrente; `Prever` sem posse — o `ScannedRegionEdit` da prévia é
  descartável pelo chamador sem tocar o estado; `Aplicar` promove a prévia
  aprovada, **nunca re-executa** o Edit; desfazer = bitmap original + decisões,
  recomposição determinística) + `BuildPagePatchTip` + 11 testes com o oráculo
  de byte-identity (`S20Support.Patch`).
- `8d97422` **marco 1b** — `ScannedEditStore`: fonte única do save por página
  (tarefa 1; R2 da revisão da S20b resolvida), decisões em estado pequeno
  (**sem bitmap** — o bitmap existe só na sessão transitória do painel ou do
  save, o que mata a armadilha 4 estruturalmente), re-OCR substitui e descarta
  as decisões antigas (elas apontam para o par anterior).
- `159edea` **marco 2** — fiação da VM: o armazém registra o par INTEIRO no
  fluxo do OCR (com `SharedReferenceCount` medido na hora do registro); o save
  monta os patches **antes** do `CloseViewer` (o render precisa do documento
  aberto — sequenciamento medido) e grava imagem+camada no MESMO fluxo da
  S20b (armadilha 8); salvar cristaliza no reabrir.
- `7a77acc` **marco 3** — integração de ponta a ponta com render REAL do
  Pdfium: patch montado pela sessão ≡ oráculo da S20 sobre render de produção
  (prefixo incremental, busca acha o texto novo) + prova da armadilha 3 (duas
  regiões na mesma página → **um** patch com **um** stream).
- `8309faf` **marco 4** — painel de regiões (F9): lista com texto/confiança,
  seleção, texto novo, preview a 400% (`Prever` → `PreviewBefore/After/Comparison`),
  aplicar/desfazer; dois conversores novos; fecha nas transições de página e
  documento; portão herdado do OCR (classificação ainda não chegada = "ainda
  não sei", armadilha 9).
- `1091e37` **marco 4b** — testes do armazém que faltavam para os mutantes do
  save/undo: desfazer sai do armazém e não há segundo desfazer, save por
  página (armadilha 6 no save), camadas de todas as páginas no save.

**Evidência UIA** (`artifacts/evidencia-s20c/`, driver
`uia_evidencia_s20c.ps1`, PDF sintético gerado no ato): abertura → OCR (99%) →
painel (F9) → seleção da linha → preview 400% → aplicar → salvar → reaberto.
Prova material no disco: gravação incremental (2 `%%EOF`, 8421→35251 bytes) e
a camada do arquivo salvo traz `VALOR TOTAL R$ 750,00` na decompilação do
stream — a edição feita na UI chegou pesquisável ao PDF. Um falso alarme
medido no caminho: a primeira rodada do driver digitou no "Ir para:" (primeiro
Edit da árvore) e produziu uma edição identidade — o mecanismo funcionou de
ponta a ponta; o driver aprendeu a escolher o Edit pelo valor pré-preenchido.

## Verificação final (2026-09-19)

- Leg `s20c` no harness (`apply.py` C21–C33 + caso no `run.sh` com arrays
  `ALVO`/`ARQUIVO` registrados): **13/13 PEGA**, restauração md5-idêntica em
  todas as rodadas. Assassinos: C21 o guarda-do-par da sessão; C22/C23/C24/C33
  o oráculo de byte-identity (+ integração e busca); C25–C32 os testes do
  armazém. **C28 sobreviveu ao filtro do armazém e morreu pelas duas
  integrações com render real** — a escala do render do save só é medida pelo
  oráculo sobre Pdfium; re-rodado com o filtro completo antes de declarar o
  assassino, como o gate do próprio run.sh manda.
- Filtro por nomes de classe (convenção S11ca, R4): `S20cSessaoTests` +
  `S20cStoreTests` + `S20cIntegracaoTests` = **21 testes** (11+8+2, medidos —
  regra 7).
- Rodada executada **em fatias** (este ambiente não mantém processo de fundo;
  gates `SKIP_FINAL`/`FILTER_OVERRIDE` adicionados ao run.sh com esse porquê
  comentado) — a última fatia prova a árvore restaurada do zero.
- Build completo `-c Release -warnaserror --no-incremental`: **0 avisos /
  0 erros** (25s).
- Suíte completa: **1407/1407** (1386 + 21 da sessão), 2m23s.

## O que a S20c não faz (registrado, não escondido)

- **Ajustes manuais de fonte/corpo/cor/posição**: a UI não expõe campos — o
  painel edita o texto e usa `ScannedEditOptions.Default`. O motor, a sessão e
  o armazém carregam as opções por decisão (testado); falta só a tela. Também
  não se materializou a armadilha 10 (cultura): nenhum número viaja como
  texto formatado.
- **Confirmação de XObject compartilhado**: a contagem chega ao registro e o
  save chama `MontarPatches` com o padrão `allowShared: false` — o writer
  **recusa com motivo** (caminho seguro: nunca troca em silêncio o scan nas
  duas páginas); o diálogo de confirmação é pendência.
- Pendências herdadas (R1 da S20b — fileira além do crop) seguem em
  `PENDENCIAS.md`; o painel não as agrava.

## Commit

`git commit -m "S20c: edicao de regiao na interface (painel, preview 400%, aplicar/desfazer)"`
