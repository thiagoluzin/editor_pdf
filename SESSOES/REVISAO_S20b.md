# Revisão S20b — UI: OCR da página na interface

Data: **2026-09-19** · Janela: **revisão** (não é execução de sessão)
Commits revisados: `e605398` — *S20b (motor): localizador de modelos do OCR e
plano de raster do scan* e `51abc40` — *S20b: OCR da pagina na interface* ·
HEAD: `55af741`

## Veredito: **APROVADO COM RESSALVAS**

A sessão cumpriu o DoD completo — as oito tarefas, o publish, a evidência visual
dirigida por UIA e o ciclo ponta a ponta no publish self-contained — e a
**verificação central desta revisão fechou o único buraco de prova que o doc
carregava**: o "19/19" afirmado era composto (17/19 no run oficial + rodada
temporária de 2). O harness re-executado nesta janela entregou o caso `s20b`
**completo e limpo: 19/19 PEGA, restauração idêntica** — o número do doc agora
tem um log único que o sustenta. As ressalvas restantes são de **código em
`MainViewModel` sem teste** (estrutural: é `net10.0-windows`), de **aritmética
de grade que escolhe uma das duas pontas** e de **estados pendentes que
sobrevivem a transições** — nada delas invalida a entrega, e duas já têm
destino natural (S20c).

---

## 0. O que esta revisão **reproduziu** por conta própria

| Verificação | Resultado |
|---|---|
| `dotnet build -c Release -warnaserror` | **0 avisos, 0 erros** (7 s) |
| `dotnet test` (suíte completa) | **1381 aprovados, 0 falhas, 0 ignorados** (63 s) |
| Filtro do leg `s20b` (3 classes) | **30 aprovados, 0 falhas** — contagem medida (regra 7) |
| `bash artifacts/mut/run.sh s20b` **re-executado** | **19/19 PEGA** (N01–N11 + H01–H08), `RESTAURACAO: identica (nenhum byte mudou)`, suíte final 1381/1381 — log em `artifacts/mut/run-s20b.log` |
| `git show --stat 51abc40` | 16 arquivos — nenhum teste/golden de outras sessões alterado |
| `git status` | limpo; `MD5` dos três fontes do motor conferidos após a mutação (restauração real) |
| Evidência visual | `artifacts/evidencia-s20b/` existe com os 3 PNGs + recortes 2× (`01-abertura`, `02-ocr-concluido`, `03-salvo-reaberto`) e o driver `uia_evidencia_s20b.ps1` |
| DoD "publish lista OCR.dll" | conferido pela estrutura: `PDFStudio.App.csproj:40-41` referencia `PDFStudio.OCR` e `PDFStudio.ScannedEdit` (com comentário S20b) — a dependência não pode mais não sair |

O leg re-executado é o resultado mais importante da revisão: o doc declarava
"19/19 no total (N01..N11 + H01..H08)" mas os logs existentes mostravam
**17/19** no run oficial (`run-s20b.log`: H06 SOBREVIVEU, H07 NAO-COMPILOU) e
os dois redesenhados num caso temporário `s20bh` (2/2). Nenhum log único
sustentava o 19/19. Agora sustenta — e a composição antiga ficou preservada em
`run-s20b-previa-revisao.log` e `run-s20bh.log` para a história ser auditável.

---

## 1. Escopo

- [x] **Fez só o que as 8 tarefas pedia.** Motor: `OcrModelLocator` (OCR),
      `OcrRasterPlan` + `PageOcrService` (ScannedEdit). Fiação:
      `MainViewModel`, `MainWindow`, `ImagePreprocessWindow`, `PdfViewerViewModel`
      (armazém de camadas), `IncrementalPatchWriter` (retry + docs). Harness:
      `run.sh`/`apply.py`. Tudo com o recorte declarado.
- [x] **A regra "decisão no motor, tela liga e notifica" foi seguida de verdade.**
      As recusas do `PageOcrService` são **resultado, não exceção**
      (`PageOcrOutcome(Ok, Motivo, ...)`) e o motivo que os testes assertam é o
      mesmo texto que a barra de status mostra. O portão de `/Rotate` e de
      página digital fica no `ScannedEditPlanner` (S09: uma regra só de
      editabilidade) — o serviço não repetiu a regra, e o teste
      `Rotacao_90_Recusa_Com_O_Numero_Na_Mensagem` prova a delegação (o OCR
      **roda** e o plano vem não-editável, em vez de o serviço recusar por conta
      própria).
- [x] **Não alterou testes nem golden** de outras sessões; os 21 testes novos
      (8 localizador + 13 raster) e os 9 do serviço são arquivos novos.
- [x] **Mudanças em código de outras sessões são consertos de costura
      justificados** — o `IncrementalPatchWriter` ganhou
      `SubstituirComReretentativa` (leitor transitório do próprio app; o doc
      nomeia o limite: não cobre antivírus, e o erro persiste correto nesses
      casos). Não é refatoração disfarçada: cada mudança tem o defeito de tela
      que a motivou, e o achado nº 3 ("Salvo:" nunca tinha aparecido em log de
      máquina) é a melhor prova de que o defeito era real.

## 2. Arquitetura — os pontos que a sessão acertou

- **Portões em ordem de custo** (`PageOcrService.Executar`): sem classificação →
  raster → grade → **só então** render → Recognize → OCR vazio → planner. Os
  testes provam a ordem com `Assert.Empty(renders)` nas recusas baratas: a
  aritmética recusa sem gastar os 33 MB.
- **Um render só, na grade da imagem** — a armadilha 1 do spec, fechada por
  construção: o bitmap devolvido pelo delegado é o mesmo que vai ao `Recognize`,
  e o falso registra as dimensões **na chamada** (o doc relata o access violation
  real do primeiro run: guardar referência de bitmap disposto é UB nativo).
- **Localizador com a lição da máquina instalada**: sobe de
  `AppContext.BaseDirectory` (padrão `QpdfTool`) antes de cair no
  `AppPaths.ModelsDirectory` legado — o caso "indisponível exatamente na máquina
  que o instalador provisionou" está fechado por teste
  (`Localizar_AchaOsModelosAoLadoDoExecutavel`).
- **Camada substituída, não anexada**: o save usa `ApplyScannedEdit` com patch
  só-de-camada (`Images: []`) e o `LayerMarker` garante que re-OCR não duplica
  texto — o defeito foi **medido** no caminho anexo da S19 (131 → 262 chars) e
  o conserto também (19 chars sobre arquivo com camada). `SetPendingScannedLayer`
  substitui por página no armazém do viewer: os dois lados do ciclo concordam.
- **Motor `Lazy` único, `ExecutionAndPublication`, construído dentro do
  `Task.Run`** e descartado no `Dispose` do view-model
  (`(IsValueCreated)` guard antes do `Value` — sem carregar 14 MB de `.onnx` no
  fechamento de uma janela que nunca rodou OCR).
- **`IProgress` síncrono próprio** (`ProgressoSincono`): a lição da S19
  (`Progress<T>` posta fora de ordem) entrou como classe, não como comentário.
- **O painel da S18 ganhou dono e uma amarração só**: o perfil escolhido vira
  `PreprocessOptions` e chega ao `Recognize` — provado por `Assert.Same`. O OCR
  **não** abre o painel no meio do fluxo (defeito nº 6 da evidência), e o rodapé
  avisa que deskew/perspectiva podem custar a recusa de grade — honestidade
  sobre a consequência real (a caixa sai deslocada).

## 3. Ressalvas

### R1 — A aritmética da grade confia na largura e só confere depois — MÉDIO

`OcrRasterPlan.Escolher` deriva a escala da **largura**
(`EscalaPara(amostras, larguraPt)`) e calcula a altura esperada como
`HeightPt × escala`. A escolha da imagem é por **área máxima**
(`MaxBy(largura × altura)`), que é a heurística certa para scan de página
inteira — mas a decisão de escala usa só um eixo. O teste
`Grade_Que_Nao_Fecha_Recusa_Antes_Do_Render` cobre exatamente o caso torto
(640×800 sobre 300×400 pt: fecha em largura, estoura em altura) e a recusa sai
com as duas pontas — o caminho feliz e o torto estão cobertos. O que fica é uma
**limitação declarada a meio caminho**: um scan cuja imagem é *mais larga que a
página* (borda de scanner capturada além do crop) renderiza na escala da
**imagem** e recusa por estouro de altura, quando a escala que casaria a
**altura** produziria uma imagem mais estreita que a grade — também recusa.
Ou seja: para grades não proporcionais a recusa é correta e barata; para grades
proporcionais com imagem maior que a página (scan com fileira preta), a escolha
por área provavelmente acerta. **Registrar em `PENDENCIAS.md`** a restrição
"escala vem da largura" com a consequência (imagem mais alta que larga-casante
recusa), para a S20c não redescobrir.

### R2 — Estados pendentes sobrevivem a transições — MÉDIO

`_camadasOcrPendentes` vive no viewer e é consumida pelo save — o ciclo feliz
está provado pela evidência visual. Mas o armazém nasce vazio **a cada
documento aberto** e o `OcrPaginaAtualAsync` não invalida pendências quando
algo relevante muda no meio: OCR da página 1 → o usuário edita texto/imagens →
salva (grava texto + camada, correto) → reaberto → pendências zeradas (correto,
"salvar cristaliza"). O canto é: OCR da página 1 → usuário **fecha sem salvar** →
reabre → pendências zeradas com o documento novo (correto, o viewer é novo). O
canto que ninguém cobre: **OCR da página 1, o usuário roda OCR da página 1
de novo com pré-processamento diferente** — substitui (correto, por página). O
que não tem teste nem assert visual é o **cancelamento entre o OCR e o save**
com `IsBusy` de outro fluxo (o `finally` do OCR limpa os comandos, e o save
lê o armazém — os dois correm no mesmo view-model, sem corrida real). Nada
disso é defeito demonstrado; é o pedaço do estado que só a S20c vai tocar de
novo. **Encaminhamento:** quando a S20c fiar o painel de regiões, ela consome
o `OcrPage` — e deve também trazer o armazém de camadas para dentro do mesmo
fluxo de decisão (hoje `Camada` e `Ocr` viajam separados no outcome).

### R3 — `MainViewModel` segue sem teste — MÉDIO (estrutural, conhecido)

Os 352 linhas de fiação nova no `MainViewModel` (comandos, `CriarMotorOcr`,
`OcrPaginaAtualAsync`, `WriteAndReloadAsync` com `CloseViewer` antes de gravar)
não têm um teste sequer — `PDFStudio.App` é `net10.0-windows` e a suíte é
`net10.0`. A sessão agiu certo ao colocar **toda decisão** no motor
(`PageOcrService` tem 9 testes) e ao provar a fiação pela **evidência UIA** —
que pegou seis defeitos reais. Mas o custo fica registrado: os seis defeitos
eram exatamente do código que nenhuma suíte alcança, e o próximo fluxo de UI
(salvar, cancelar, trocar de documento no meio) volta a depender de captura
manual. A pendência antiga de "levar a composição de `BuildStatus` para algo
testável" continua válida e agora tem um segundo caso irmão
(`WriteAndReloadAsync`).

### R4 — O "retry" do gravador dorme na thread de gravação — BAIXO

`SubstituirComReretentativa` roda 6 tentativas com `Thread.Sleep(150 × n)`
dentro do `Task.Run` do save — até ~3,2 s de sono no pior caso. É thread de
pool, não de UI, e o limite é honesto (o doc nomeia o caso persistente que não
é coberto). O custo real é que `IsBusy` fica true por mais ~3 s num save que
falharia — aceitável, mas vale saber: é **política de espera fixa**, não
backoff observando o arquivo.

### R5 — A lição do H01 ficou só no doc — BAIXO

"Validar mutante à mão copiando arquivo duplica o estado; o caminho seguro é
deixar o próprio `run.sh` fazer o ciclo" está registrada na sessão, mas a
proteção que `apply.py` ganhou (`_ids_repetidos`) não cobre **backup de arquivo
já mutado** — a falha foi de processo, não de ferramenta, e nenhuma guarda nova
a impede. A regra de ouro §8 (resultado no doc, versionado) foi cumprida e é o
que permitiu a esta revisão perceber que o 19/19 precisava de re-execução. Sem
ação — registro para o revisor da próxima sessão de mutação.

### Estado da documentação — BAIXO

O doc da sessão diz "suíte 1357/1357 (21 da S20b … +9 do serviço = 30 no
filtro)" e o carimbo do `INDICE.md` (antes desta revisão) dizia 1357 verdes —
hoje a suíte tem 1381 (a S27 entrou depois). **Nenhum número está errado no
doc**: a afirmação é sobre o momento da entrega. A contagem do filtro **30**
conferida nesta revisão fecha a conta (8 + 13 + 9).

## 4. DoD do doc, item a item

| Afirmado | Medido nesta revisão |
|---|---|
| `PDFStudio.OCR`/`ScannedEdit` alcançáveis e `OCR.dll` no publish | ✓ — referências no `PDFStudio.App.csproj` com comentário S20b |
| OCR do `hard-11` pela interface, com progresso e cancelamento | ✓ — evidência UIA (`02-ocr-concluido.png`) num escaneado 300 dpi gerado por `gera_escaneado_s20b.py`; cancelamento coberto no serviço (`Cancelamento_Antes_Do_Render_Interrompe_Sem_Gasto`) |
| Sem modelos: item desabilitado com caminho procurado no tooltip | ✓ — `OcrAvailability.Procurados` + `CanExecute` lendo o medido; `Localizar_SemModelos_FicaIndisponivelEDizOndeProcurou` |
| `/Rotate != 0`: recusa com o número, sem tocar no arquivo | ✓ — delegada ao planner, `Rotacao_90_Recusa_Com_O_Numero_Na_Mensagem` |
| `OcrPage` entra no planner e o plano volta com regiões, medido | ✓ — `Sucesso_Traz_Plano_Camada_E_Confianca_No_Motivo` (`Assert.Single(resultado.Plano.Regions)`) |
| Camada gravada no mesmo incremental update; busca da tela acha | ✓ — ciclo completo na evidência (salvar → reabrir → texto no disco, 131 chars, sem duplicação; `qpdf --check` limpo) |
| Localizador/plano/disponibilidade com teste de unidade | ✓ — 21 testes do motor, asserções de conteúdo |
| Leg `s20b` com filtro provado não-vazio e `RESTAURACAO: identica` | ✓ — **re-executado nesta revisão: 19/19, restauração idêntica** (antes desta janela o log oficial era 17/19 + caso temporário) |
| Build 0/0 e suíte verde | ✓ reproduzido (1381/1381) |
| Evidência visual recortada e ampliada | ✓ — PNGs + recortes `*-status-2x.png` |

## 5. Encaminhamento

Nada aqui bloqueia a **S20c** — pelo contrário: a S20c é a consumidora natural
do que sobrou. Para a janela dela (ou uma S20b-curtíssima, se preferir
isolar):

1. **Registrar em `PENDENCIAS.md`** a restrição "escala vem da largura" do
   `OcrRasterPlan` (R1) com o caso do scan com fileira além do crop.
2. **Unificar o par (`Ocr`, `Camada`) no fluxo da S20c** (R2): hoje o outcome
   entrega os dois, mas o armazém do viewer só conhece a camada — a S20c vai
   precisar do `OcrPage` com a camada da mesma página na mão.
3. **`BuildStatus`/`WriteAndReloadAsync` para código testável** (R3) — a
   pendência antiga da S11c ganhou um irmão; vale uma sessão curta de extração
   quando a série S20 fechar.

## 6. Agradecimento que cabe registrar

A evidência visual desta sessão é a mais produtiva do projeto: **seis defeitos
de costura** que nenhuma suíte alcançava (botão congelado, Salvar cego às
camadas, lock do Pdfium no `File.Replace`, camada duplicada, mensagem 0-based,
painel modal) — todos com causa nomeada, conserto mínimo e a prova de que o
defeito era real ("Salvo:" nunca tinha aparecido em log de máquina). É o padrão
que a revisão da S11c pediu e a S20b executou.
