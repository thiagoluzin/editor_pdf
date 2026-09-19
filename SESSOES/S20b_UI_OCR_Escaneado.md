# S20b — UI: OCR da página na interface

**Fase 5 · Tamanho: M · Depende de: S19, S20/S20a, S18 · Risco: ALTO**

## Por que esta sessão existe

A Fase 5 entregou o **motor** inteiro e nenhuma linha de interface — o mesmo
buraco que a Fase 3 deixou e a Fase 3b teve de fechar depois. Aqui o buraco é
maior que "falta o painel": **o projeto de OCR não tem consumidor nenhum no
código que vai para o usuário** (medido, §1 do terreno). O `RapidOcrEngine`
nunca é instanciado no aplicativo, `PDFStudio.OCR.dll` não sai no `publish`, e o
instalador da S26 carrega **14 MB de `models/`** que nada lê.

Esta é a primeira de duas sessões de fiação do fluxo escaneado. Ela vem antes
porque é o **pré-requisito**: sem um `OcrPage` em mãos o `ScannedEditPlanner` não
tem o que planejar, e a edição de região (S20c) não começa.

| Sessão | Escopo | Estado |
|---|---|---|
| **S20b** (esta) | modelo localizado, OCR da página rodando pela tela, camada pesquisável gravada | pendente |
| S20c | edição de região: painel, preview a 400% e aplicar/undo | pendente |

## Objetivo

Permitir que o usuário mande rodar o OCR da página atual pela interface, na
**resolução da imagem**, com progresso e cancelamento, gravando a camada
pesquisável no mesmo `incremental update` — e, quando não der, **recusar com o
motivo na tela** em vez de desabilitar o botão em silêncio.

## Estado do terreno (medido em 2026-09-18, antes de executar)

1. **Nenhum projeto de `src/` referencia `PDFStudio.OCR`.**
   `grep -rln "PDFStudio.OCR" --include=*.csproj src/` devolve só o próprio
   projeto. `PDFStudio.UI.csproj` referencia Core, DocumentModel, Rendering,
   Analysis, Storage, ImageEngine, Batch e Compression; `PDFStudio.App.csproj`
   não referencia OCR nem ScannedEdit. Só o **projeto de teste** referencia os
   dois (`tests/unit/.../PDFStudio.Tests.Unit.csproj:27`).
2. **Onde os modelos moram e onde o app procura são dois lugares diferentes.**
   `AppPaths.ModelsDirectory` = `%LOCALAPPDATA%\PDFStudioLocal\models` e **nunca
   é lido** (só criado em `EnsureCreated()`). O `tools/publish.ps1` copia
   `models\` para **ao lado do executável** e o `installer/setup.iss` confirma
   ("incluindo native\ e models\"). Disco: `models/ocr/` tem os 4 arquivos
   (`ch_PP-OCRv4_det_mobile.onnx`, `ch_ppocr_mobile_v2.0_cls_mobile.onnx`,
   `latin_PP-OCRv3_rec_mobile.onnx`, `latin_dict.txt`). Os testes acham em
   `<repo>/models/ocr` (`OcrTestSupport.ModelDirectory`). O precedente a copiar
   é o `QpdfTool` (linhas 333–347): sobe a partir de `AppContext.BaseDirectory`
   procurando `native/qpdf/qpdf.exe`.
3. **`OcrModelSet.TryFromDirectory(dir, out set, out reason)`** já dá a
   degradação honesta — é o que a UI deve usar, não o `FromDirectory` (que lança).
4. **`IOcrEngine` existe** (`PDFStudio.OCR/IOcrEngine.cs`), com
   `Recognize(SKBitmap, int pageIndex, PreprocessOptions?, CancellationToken)`.
   O contrato da interface declara que nenhuma implementação pode falar com a rede.
5. **`OcrPage`** (`PDFStudio.DocumentModel/OcrPage.cs`) traz `PageIndex`,
   `BitmapWidth/Height`, `Objects`, `MeanConfidence`, `Elapsed`, `Warning`.
   `BitmapWidth/Height` é a grade em que o OCR rodou — é contra ela que o
   planejador confere a resolução (tolerância de **1 px**, `TolerancePx`).
6. **`ScannedEditPlanner.Plan(classification, page, images, pageRotation)`** —
   `pageRotation` é **obrigatório** (S20a) e a recusa por `/Rotate != 0` vem com o
   número na mensagem. O plano (`ScannedPagePlan`) tem `SupportsRegionEditing`,
   `Reason` (sempre preenchido) e `Regions`.
7. **O que o planejador precisa já está no `PageModel`**: `Rotation`,
   `ImageObjects`, `WidthPt/HeightPt`. `IPageObjectProvider` (Analysis) expõe só
   `GetPageModel(i)` e `PageCount` — **não** expõe classificação nem OCR.
   `PageClassificationIndex.Get(PageModel)` existe em Analysis e **não é usado
   fora de Analysis**: o App roda `DocumentOpenPipeline.Run(path)`
   (`MainViewModel.cs:984`), que devolve `report.Classifications` e
   `report.Model`, e publica o modelo no viewer em
   `_viewer.ObjectProvider = new PdfDocumentObjectProvider(model)`
   (`MainViewModel.cs:1009`). A classificação **não** é publicada — é a costura
   que falta.
8. **Não existe caminho de produção que renderize a página na resolução da
   imagem.** `IPdfDocument.RenderPage(pageIndex, scale, ct)` com
   `scale = 1.0 → 72 DPI`. Os testes da S20 **nunca renderizam**: desenham o scan
   sintético (`S20Support.Desenhar`). A escala certa é
   `imagem.WidthInSamples / page.WidthPt` — e o erro aparece como **recusa** do
   planejador (1 px de tolerância), não como distorção silenciosa.
9. **`PdfiumLibrary.Gate` serializa todo acesso ao PDFium** (`PdfiumDocument.
   RenderPage` chama `Gate.Wait`). Renderizar 2500×3300 entra na mesma fila das
   miniaturas e da rolagem (risco R1a).
10. **`PageBitmapCache`** (projeto UI, `BitmapSource`) é indexado por
    `(pageIndex, scale)` com teto de **192 MB / 64 entradas**.
11. **`ScannedRegionEditor.Edit(...)`** devolve um `ScannedRegionEdit`
    **dono de 4 bitmaps** e `IDisposable` (~33 MB cada num scan 2500×3300).
    `ScannedTextRenderer.PreviewZoom = 4.0` e `CropZoom`/`CompareZoom` já
    produzem o par antes/depois a 400% — o preview que o DoD da S20 pede já
    existe pronto.
12. **`ImagePreprocessPanel` (S18) é órfão**: `ImagePreprocessPanel.xaml`,
    `.xaml.cs` e `ImagePreprocessViewModel` existem e **nenhum** arquivo os
    hospeda (só auto-referências). `ImagePreprocessViewModel.SetSource(Mat)` é a
    costura. E o `IOcrEngine.Recognize` já aceita `PreprocessOptions?` — ou seja,
    o pré-processamento tem dois caminhos possíveis e nenhum fiação.
13. **`PDFStudio.UI` é `net10.0-windows` e está fora do projeto de teste**:
    nada que fique na tela tem teste. As decisões desta sessão moram em
    `PDFStudio.OCR` ou `PDFStudio.ScannedEdit` — os dois **são** referenciados
    pelo projeto de teste.
14. **A busca reindexa sozinha depois de salvar**: `WriteAndReloadAsync` chama
    `OpenFileAsync`, que chama `StartSearchIndex` (`MainViewModel.cs:764`) com
    `DocumentFingerprint.Compute` (caminho + tamanho + mtime). Ou seja, gravar a
    camada pesquisável é suficiente para a busca da tela achar o texto novo —
    **não** é preciso reindexar à mão. *(Verificado: era o contrário do que a
    leitura apressada sugeria.)*

## Tarefas

1. **Costura de projeto e localizador de modelos.** Referência de
   `PDFStudio.OCR` (e de `PDFStudio.ScannedEdit`) de onde o consumidor está, e
   um localizador **testável** no próprio `PDFStudio.OCR` — sobe a partir de
   `AppContext.BaseDirectory` procurando `models/ocr`, cai para
   `AppPaths.ModelsDirectory`, e devolve um `OcrAvailability` com
   `Disponivel`, `Caminho` e `Motivo` (padrão do `BatchCatalog` e do
   `LibreOfficeConverter` da S16a).
2. **Plano de raster testável** em `PDFStudio.ScannedEdit`: dado o `PageModel` e
   o `ImageObject` escolhido, devolve a **escala** do render, o tamanho esperado
   em pixels e o motivo quando não há imagem que sirva. É aritmética pura e é o
   que o teste pode conferir sem subir janela.
3. **Serviço de OCR da página**, também no motor: render → `Recognize` → devolve
   o `OcrPage` com o `Elapsed` e o `MeanConfidence`. A UI só chama e mostra.
4. **Barra de progresso e cancelamento** na janela: OCR de uma página em 300 dpi
   leva segundos e renderizar 2500×3300 é ~33 MB. `async`, `CancellationToken`,
   botão que vira **Cancelar**, e progresso por `IProgress` **síncrono** (S19:
   `Progress<T>` posta fora de ordem).
5. **Camada pesquisável gravada no mesmo patch** (`ApplySearchableLayer` /
   `ApplyScannedEdit`), com o mesmo `incremental update` de sempre — nunca
   reescrever o arquivo.
6. **Recusa com motivo na tela**, sempre: sem modelos (com o caminho procurado),
   página sem imagem, página com `/Rotate != 0` (com o número), OCR que não
   reconheceu nada. Nenhuma dessas vira botão invisível.
7. **Hospedar ou remover o `ImagePreprocessPanel`** — o que não pode continuar é
   um painel que existe, compila e ninguém alcança. Se ficar, o
   `PreprocessOptions` escolhido tem de ser o mesmo que entra no `Recognize`.
8. **Registrar em `PENDENCIAS.md`** o que sobrar, inclusive a S20c.

## Armadilhas

1. **A grade do OCR tem de ser a grade da imagem.** O planejador recusa com as
   duas dimensões na mensagem (`SemImagemCorrespondente`). A UI **não** escala a
   máscara para "resolver": renderiza na resolução da imagem e entrega **esse**
   bitmap ao `Recognize`. Dois renders separados (um para o OCR, outro para
   comparar) divergem por 1 px e é justamente o que a tolerância pega.
2. **Os modelos moram onde o instalador põe, não onde o `AppPaths` aponta.**
   Numa máquina limpa, `%LOCALAPPDATA%\PDFStudioLocal\models` está vazia e
   `<appdir>\models\ocr` está cheio. Um localizador que só olha o primeiro
   reporta "OCR indisponível" **exatamente** na máquina que o instalador
   provisionou — e o teste nunca vê, porque o teste usa o repo.
3. **Ausência de modelo é item desabilitado com motivo, não item que desaparece.**
   É a regra do `BatchCatalog` (operação apagada com o motivo no tooltip) e do
   conversor da S16a. Botão que some faz o usuário concluir que a versão não tem
   OCR.
4. **Uma instância de motor, criada fora da thread de UI.** Construir
   `RapidOcrEngine` carrega três `.onnx`; na S19, 10 construções somaram ~400 MB
   de alocação nativa. Criar um por página trava a janela e encarece o GC de
   tudo. `Lazy`, única, descartada com a janela.
5. **`Progress<T>` posta fora de ordem** (medido na S19): usa a thread pool.
   Barra que anda para trás é defeito de thread, não de UI.
6. **O render de OCR não entra no `PageBitmapCache`.** O cache é por
   `(pageIndex, scale)` com teto de 192 MB/64 entradas; um bitmap de 33 MB
   pedido para o OCR **despeja** o que a rolagem está usando e a tela pisca. O
   caminho do OCR tem bitmap próprio, descartado no fim do uso — e o dono é quem
   chamou (`RenderPage` documenta isso).
7. **PDFium é serializado por processo.** Renderizar a página na resolução da
   imagem disputa o `Gate` com miniaturas e rolagem (R1a). Barra de progresso e
   cancelamento existem para isso; "a janela travou" é sintoma de render longo
   sem os dois.
8. **Confiança é propagada, não filtrada.** Região com OCR ruim continua
   editável e sai com `Warning`; esconder a região é o defeito que a S20 proibiu
   ("o usuário veria o texto na tela e não entenderia por que não dá para
   clicar").
9. **`/Rotate != 0` é recusa com o número na mensagem, não botão apagado.**
   `ScannedPagePlan.Reason` já traz a causa, a consequência e o número. O item
   continua alcançável para o usuário ler o motivo.
10. **Nenhuma regra de editabilidade na UI.** Quem decide é o
    `ScannedEditPlanner` (e o `IEditCapabilityEvaluator` da S09 para o resto). Um
    `if (pageKind == Scanned)` no code-behind reintroduz o defeito que a S09
    fechou.
11. **Não criar um terceiro caminho de pré-processamento.** O painel da S18 já
    existe e está órfão; o `Recognize` já aceita `PreprocessOptions`. Escolher
    um e amarrar o outro.
12. **Não subir janela WPF para testar.** Toda asserção desta sessão roda em
    `PDFStudio.OCR`/`PDFStudio.ScannedEdit`. O que só a tela mostra (progresso,
    moldura, preview) entra como **evidência visual**, não como teste.
13. **Evidência de tela não é captura da tela inteira** (S11c): ~6–8 s até a
    primeira página; reposicionar, recortar no retângulo da janela e **ampliar**
    antes de ler.
14. **O filtro do harness tem de ser medido, não presumido.** A S11ba mostrou
    que `~S11b` casava **2 de 79** e saía verde — pior que casar zero. Nomear as
    classes com o prefixo da sessão e **contar** antes de confiar no relatório.

## Definição de pronto

- `PDFStudio.OCR` e `PDFStudio.ScannedEdit` são alcançáveis da UI, e o
  `publish` do App lista `PDFStudio.OCR.dll` na saída (o que hoje não acontece).
- Rodar o OCR em `hard-11-scan-com-camada-ocr.pdf` pela interface: barra de
  progresso andando, botão Cancelar funcionando, e ao fim a página mostra a
  camada reconhecida com a **confiança média** na tela.
- Sem modelos em disco: item desabilitado com o **caminho procurado** no
  tooltip e o motivo legível na barra de status — **não** um botão que sumiu.
- Página com `/Rotate != 0`: recusa com o **número** na mensagem (o `Reason` do
  plano), sem tocar no arquivo.
- `OcrPage` produzido entra no `ScannedEditPlanner.Plan` e o plano volta com
  regiões — medido, não presumido: contar as regiões e comparar com o que o
  `OcrPage` tem.
- Camada pesquisável gravada no mesmo `incremental update`: depois de salvar, a
  busca da **tela** acha o texto novo (o reíndice vem do `OpenFileAsync`, §1.14).
- Decisões (localizador, plano de raster, disponibilidade) cobertas por teste de
  unidade nos projetos referenciados — asserção de conteúdo, não "não derrubou".
- Leg de mutação `s20b` no `run.sh`, com o filtro **provado não-vazio** antes de
  rodar e `RESTAURACAO: identica` no fim.
- `build -c Release -warnaserror` 0/0 e suíte completa verde.
- Evidência visual da janela real (`ui-verify-ctypes`), recortada e ampliada.

## Não fazer

- **Não** fiar a edição de região (S20c): sem painel, sem preview a 400%, sem
  gesto de arrasto sobre a região.
- **Não** implementar OCR em lote pela interface (o `BatchCatalog` já declara a
  operação indisponível com motivo; habilitá-la é outra sessão).
- **Não** reescrever o PDF: a camada pesquisável entra por `incremental update`.
- **Não** alterar testes existentes nem golden files.
- **Não** criar um segundo `IEditCapabilityEvaluator` nem uma segunda regra de
  "o que é editável".
- **Não** unificar `SkiaBitmapBridge` com `SkiaInterop` (pendência de
  arquitetura registrada, decisão que não é de sessão).

## Execução parcial (2026-09-18) — o lado do motor

Feitas as **tarefas 1 e 2**, que são as que têm teste. A regra da casa vale
aqui: *a decisão vai para o motor, a tela só liga e notifica* — porque
`PDFStudio.UI`/`App` são `net10.0-windows` e a suíte é `net10.0`, nada na tela
tem teste.

**1. Localizador de modelos** — `src/PDFStudio.OCR/OcrModelLocator.cs`
(namespace `PDFStudio.OCR`, dentro do projeto certificado pelos testes). Sobe de
`AppContext.BaseDirectory` testando `<dir>/models/ocr` em cada ancestral, e
depois os extras (o `AppPaths.ModelsDirectory` legado). Devolve
`OcrAvailability(Disponivel, Caminho, Motivo, Procurados)`; o `Motivo` é sempre
preenchido e, quando não acha, **lista os caminhos procurados**. Não confere
SHA256 de propósito: `OcrModelSet.Verify` hasheia 14 MB e não entra em caminho
quente (modelo truncado passa e falha depois, dentro do ONNX — registrado em
`PENDENCIAS.md`).

**2. Plano de raster** — `src/PDFStudio.ScannedEdit/OcrRasterPlan.cs`.
`Escolher(PageModel, IReadOnlyList<ImageObject>)` devolve a maior imagem
**redefinível** da página (`CanReplaceInPlace`), a escala do render
(`amostras / larguraPt`), o tamanho esperado em pixels, e recusa **antes** do
render quando a grade não fecha (a diferença passa da tolerância de 1 px do
planejador). Renderizar um scan de 300 dpi custa segundos e dezenas de MB:
descobrir no fim que o planejador vai recusar por 8 px é o pior desenho
possível. Este tipo é o elo que faltava na Fase 5 — nada no sistema dizia em que
escala renderizar, e os testes da S20 nunca sentiram falta porque **desenham** o
scan (`S20Support.Desenhar`) e nunca renderizam um PDF de verdade.

**Testes** — `OCR/OcrModelLocatorTests.cs` (8) e
`ScannedEdit/S20bRasterPlanTests.cs` (13), 21 no total. Os "modelos" dos testes
são quatro arquivos com os nomes certos num diretório temporário: o localizador
só confere existência, e hashear 14 MB por teste não mediria nada que ele
decidiu.

**Mutação** — leg `s20b` no `run.sh`: 11 mutantes do motor (`N01..N11`) + **8 do serviço** (`H01..H08`, segunda passada). O prefixo `B` foi descartado porque **já é da S18** (`SkewStep`) — colisão de prefixo entre arquivos é exatamente o silêncio que `_ids_repetidos()` impede dentro de um arquivo. As entradas `N01..N11` do mapa `ALVO` também ficaram de fora da primeira passada e foram completadas.

**Defeito do harness achado no caminho:** `apply.py` tinha `R01/R02/R03`
declarados **duas vezes** — na S20a (portão da rotação, `ScannedEditPlanner`) e
na S23a (proporção do slide, `PowerPointExporter`). Em Python a última definição
ganha, então `apply.py R01` mutava o arquivo **errado**; e como as chaves da S20a
não tinham entrada no mapa `ARQUIVO` do `run.sh`, `run.sh s20a` morria em
`ARQUIVO[$id]: unbound variable` **antes de mutar qualquer coisa** — ou seja, a
leg da S20a estava morta desde a S23a e ninguém viu. Corrigido: as três da S20a
viraram `Y01..Y03` (com entrada no mapa), e `apply.py` ganhou a guarda
`_ids_repetidos()`, que lê o próprio fonte com `ast` e aborta — conferir as
chaves depois de construído o dict não vê a colisão, porque o Python já a
resolveu em silêncio.

**O que falta** (tarefas 3 a 8): o serviço de OCR da página, a barra de
progresso e o cancelamento na janela, a camada pesquisável no mesmo patch, a
recusa com motivo na tela, o destino do `ImagePreprocessPanel` órfão e o
registro em `PENDENCIAS.md`. Tudo isso é fiação de UI e se prova por
**screenshot** (`ui-verify-ctypes`).

## Execução (2026-09-18) — tarefas 3 a 8, a costura

**3. Serviço** — `src/PDFStudio.ScannedEdit/PageOcrService.cs` (namespace
`PDFStudio.ScannedEdit`, projeto de teste certificado). `Executar(pagina,
classificação, render, ct)` devolve `PageOcrOutcome(Ok, Motivo, Ocr, Plano,
Camada)`: **recusas são resultado, não exceção**. Portões em ordem de custo —
classificação ausente, raster (`OcrRasterPlan.Escolher`) e grade
(`BateComAGrade`) ANTES do render; OCR vazio e o plano do `ScannedEditPlanner`
(página digital e `/Rotate != 0` com o número) DEPOIS, porque a regra de
editabilidade é do planner (S09), num lugar só. O render entra por **delegado**
(`RenderPage(escala, ct)`) — o ScannedEdit não referencia Rendering; em produção
é o `IPdfDocument.RenderPage` do documento aberto, em teste é um lambda que
registra a chamada. **Um render só**: o bitmap devolvido é o que vai ao
`Recognize`. O `PreprocessOptions` chega ao motor amarrado (T7, testado com
`Assert.Same`).

**Testes** — `ScannedEdit/S20bPageOcrServiceTests.cs`, 9 testes: um render só na
grade certa; recusa antes do gasto (sem classificação, sem imagem, grade torta —
`Assert.Empty(renders)`); OCR vazio com o dpi no motivo; sucesso com plano,
camada em pontos (60 px × 0,5 = 30 pt) e confiança no motivo; `/Rotate 90` com
imagem quadrada recusada PELO PLANNER; amarração do pré-processamento;
cancelamento antes do render. O falso registra dimensões **na chamada** — o
serviço descarta o bitmap (é dono, como o contrato de `RenderPage` manda) e ler
`Width` depois do dispose é access violation nativo, medido no primeiro run.

**4/5/6. Fiação** — `MainViewModel`: disponibilidade medida a cada abertura
(`OcrModelLocator.Localizar()` fora da UI); item "Documento → Reconhecer texto
da página" com `CanExecute` lendo o que foi medido e tooltip com os caminhos
procurados (armadilha 3: desabilitado com motivo, não sumido); botão OCR na
barra; motor em `Lazy<IOcrEngine>` único, construído dentro do `Task.Run`
(armadilha 4) e descartado com a janela; progresso por **fases** com
`IProgress` síncrono próprio (`Progress<T>` posta fora de ordem — S19);
cancelamento (menu Cancelar OCR + `CancellationToken` nos portões e no render).
Recusas saem na barra de status com o `Motivo` do serviço — o mesmo texto que os
testes assertam. **T5:** a camada vai para o armazém do viewer
(`SetPendingScannedLayer`, substitui por página — rodar o OCR de novo não
acumula) e o `WriteAndReloadAsync` grava **depois** do update principal, via
`ApplyScannedEdit` com patch **só-de-camada** (`Images: []`): o gravador
substitui a camada OCR velha pela marca `LayerMarker`, então re-OCR não duplica
texto; a busca da tela reindexa sozinha no `OpenFileAsync` (§1.14).

**7. Painel da S18** — `ImagePreprocessWindow` (App) hospeda o
`ImagePreprocessPanel`, aberto por **"Documento → Pré-processamento da
página"** (entrada própria, como os outros diálogos); o perfil escolhido vira
`PreprocessOptions.FromProfile` e entra no `Recognize` — uma amarração só, sem
terceiro caminho. O rodapé da janela avisa que deskew/perspectiva podem custar a
recusa de grade (a caixa sai deslocada da imagem gravada). O OCR **não** abre o
painel sozinho: roda com o perfil corrente (uma janela modal no meio do fluxo
travava a automação e a operação — medido na evidência).

**Costura de projeto** — `PDFStudio.App` referenciou `PDFStudio.OCR` e
`PDFStudio.ScannedEdit` (T1); o `ScannedEdit` referenciou `OCR` e `Analysis`
(o serviço usa `IOcrEngine` e `PageClassification`). Com isso **`PDFStudio.OCR.dll`
sai no publish** — o buraco que o DoD apontou.

**Mutação (H01..H08)** — 19/19 PEGA no total (N01..N11 + H01..H08),
restauração idêntica. O primeiro run oficial deu 17/19: o **H06 SOBREVIVEU**
(o ternário desligado nunca é falso no caminho testado — mutante equivalente
desenhado errado) e o **H07 NAO-COMPILOU** (a análise de nullable do
compilador com `-warnaserror` protege o portão: qualquer inversão da condição
`classificacao is null && ...` rebaixa `classificacao` para null e o `is { }`
dentro do `if` vira aviso). Redesenho medido de novo (caso temporário
`s20bh`, depois removido): **H06** troca `Camada = novaCamada(...)` por
`Camada = null` — pego por `Sucesso_Traz_Plano_Camada_E_Confianca_No_Motivo`;
**H07** vaga a MENSAGEM da recusa sem classificação (padrão D03: o motivo de
ser recusa não é propriedade do compilador) — pego por
`Sem_Classificacao_Recusa_Antes_Do_Render`. Lição registrada: contra o
compilador não há mutante de portão; contra a mensagem, há.

O **H01 ficou mutado na árvore** durante uma validação manual (o backup copiou
o arquivo já mutado) e a suíte completa pegou 5 testes do serviço com
dimensões IGUAIS na mensagem — o mutante é letal e a suíte o provou antes do
run oficial. Lição de processo: validar mutante à mão copiando arquivo
duplica o estado; o caminho seguro é deixar o próprio `run.sh` fazer o
ciclo.

**Verificação** — build Release `-warnaserror` 0/0; suíte completa 1357/1357
(21 da S20b: 8 localizador + 13 raster da primeira passada, +9 do serviço =
30 no filtro); publish lista `PDFStudio.OCR.dll` e `PDFStudio.ScannedEdit.dll`.

## Verificação final (2026-09-19) — evidência visual e consertos que ela revelou

A evidência visual (dirigida por **UI Automation**, sem SendInput: expandir o
submenu e `InvokePattern.Invoke` no item — teclado de menu caiu na armadilha da
S24 de pular itens desabilitados) rodou o ciclo completo no publish
self-contained e **pegou seis defeitos de costura** que a suíte de unidade não
alcanga:

1. **Botão OCR congelado desabilitado** com documento aberto — o
   `NotifyCanExecuteChanged` da abertura disparava com `_viewer` ainda `null`
   (`Viewer = viewer` vem depois). Item de menu se recuperava (abrir menu força
   requery do WPF); botão parado, não. Conserto: notify movido para depois de
   `Viewer = viewer`, com `_ocrDocumento` definido após o `CloseViewer()` (que
   o anulava).
2. **Salvar desabilitado após o OCR** — `HasUnsavedEdits` do viewer ignorava as
   camadas pendentes; e o portão de entrada do `SaveAsync`/`SaveAsAsync`
   ("Nenhuma edição aplicável") também. Ambos consultam agora.
3. **Save travado: lock do Pdfium no `File.Replace`** — provado com probe
   externo (console chamando o gravador sobre o caminho real com o app vivo:
   IOException; e `grep "Salvo:"` nos logs: **nunca tinha acontecido**). O
   `WriteAndReloadAsync` agora **fecha os leitores antes de gravar**
   (`CloseViewer()`: cancela OCR/índice/análise, solta o documento) e o
   `OpenFileAsync` reabre o arquivo salvo; em falha, o `finally` reabre o
   original. No gravador, `SubstituirComReRetentativa` cobre leitores
   TRANSITÓRIOS (S06/S08) com 6 tentativas decrescentes — não cobre lock
   persistente (antivírus), onde o erro segue correto.
4. **Camada duplicada** — o save encadeado usou `ApplySearchableLayer` (S19),
   que só **anexa**: 131 chars viraram 262 na segunda gravação (medido). Voltou
   para `ApplyScannedEdit` com patch **só-de-camada** (`Images: []`), que
   substitui pela marca `LayerMarker` — provado no probe: sobre arquivo com
   camada, grava só o texto novo (19 chars).
5. **Mensagem 0-based** — "OCR da pagina 0" no status; serviço agora fala
   `PageIndex + 1`.
6. **Painel modal no meio do OCR** — o `OpenPreprocessRequested` dentro do
   fluxo travava a operação; painel ficou na entrada própria (item 7 acima).

**Ciclo provado de ponta a ponta** (escaneado 300 dpi gerado por
`artifacts/gera_escaneado_s20b.py`, texto extraível vazio): abrir → classificar
("OCR recomendado, confiança 100%") → OCR (4 linhas, confiança média 99%) →
salvar → reaberto → **texto pesquisável no disco** (131 chars, sem duplicação),
`qpdf --check` sem erros de sintaxe ou streams, status final
"Salvo: … — Verificado: resto da página inalterado" (primeira ocorrência em log
de máquina). Suíte 1357/1357 após os consertos; publish lista `PDFStudio.OCR.dll`.

**Evidência visual** — `artifacts/evidencia-s20b/`: `01-abertura.png` (status da
classificação), `02-ocr-concluido.png` (status do OCR), `03-salvo-reaberto.png`
(pós-save), mais os recortes da barra de status ampliados 2×
(`*-status-2x.png`). Driver: `artifacts/uia_evidencia_s20b.ps1`.

## Commit

`git commit -m "S20b: OCR da pagina na interface (modelos, progresso, camada pesquisavel)"`
