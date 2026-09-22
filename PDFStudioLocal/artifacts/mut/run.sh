#!/usr/bin/env bash
# Leg "quebrar": uma mutacao por decisao que sustenta a sessao.
#
# Uso:  artifacts/mut/run.sh [s14b|s11c]      (padrao: s14b)
#
# Para cada mutacao: guarda o arquivo, aplica a mudanca de comportamento,
# compila com -warnaserror, roda os testes que DEVEM pegar, e restaura.
# Mutacao que compila e NAO deixa nenhum teste vermelho esta SOBREVIVENDO — e o
# teste que devia pega-la nao esta medindo o que diz medir.
#
# ARMADILHA MEDIDA (S14b): restaurar com `mv` NAO basta. O `mv` preserva o mtime
# do backup, que e ANTERIOR a compilacao mutada — entao o MSBuild ve o fonte mais
# velho que a DLL, considera o projeto atualizado e NAO recompila. O binario
# mutado sobrevive a restauracao: o md5 do fonte volta a bater e a suite segue
# medindo a mutacao. Foi assim que o M14 (coalescing sem identidade) ficou vivo
# depois do run e derrubou um teste na regressao final, com o fonte correto no
# disco. Por isso: `touch` no arquivo restaurado E uma verificacao final com
# build --no-incremental + suite completa.
set -u
cd "$(dirname "$0")/../.." || exit 1
source tools/env-win.sh >/dev/null

PY="C:/Users/PC/.workbuddy-ai/binaries/python/versions/3.13.12/python.exe"
SESSION="${1:-s14b}"

# -------------------------------------------------- log automatico (S11ca) --
#
# ARMADILHA MEDIDA (S11ca, R1): o harness NAO gravava log nenhum. Os logs que
# existem na pasta vieram de redirecionamento MANUAL (`run.sh sXX > run-sXX.log`),
# e das 17 sessoes com caso aqui, **5 nao tinham log nenhum** (`s11c`, `s14b`,
# `s17`, `s18`, `s25`) — o commit da S11c afirmava "9/9 mutacoes pegas" e nao
# havia como conferir. O log agora e escrito pelo proprio script, com nome
# deterministico.
#
# REDE DE SEGURANCA: `artifacts/` e ignorado pelo git, entao nem o log e
# duravel. O RESULTADO (quantas ancoras, quantas mortas, md5 da restauracao)
# tem de estar escrito no DOCUMENTO DA SESSAO, que e versionado.
LOG="artifacts/mut/run-$SESSION.log"
if [ "${RUNSH_LOG:-0}" != "1" ]; then
  # Sem `pipefail` o status do pipeline e o do `tee` e um `exit 3` (arvore
  # suja) chegaria a quem chamou como sucesso.
  set -o pipefail
  RUNSH_LOG=1 bash "$0" "$@" 2>&1 | tee "$LOG"
  exit $?
fi

# ------------------------------------------------------- config por sessao --
#
# FILTER e a lista de testes que DEVEM pegar. Filtro largo demais esconde qual
# teste mede o que; estreito demais da "SOBREVIVEU" falso. Cada sessao declara a
# sua, junto com os ids que ela introduziu.
#
# CONVENCAO (S11ca, R4 — registrada tambem no `SESSOES/CONTRATO.md`, regra 7):
# o filtro e SEMPRE a lista de nomes de classe, nunca `~SXX`. Medido em
# 2026-09-18: `~S10` casa **0** testes e `~S11b` casa **2** — e nos dois casos o
# run sai verde. Casar zero e visivel; **casar poucos e passar e pior**, porque
# parece cobertura. Ao declarar um filtro novo, rode o `dotnetw test` com ele e
# escreva a CONTAGEM no comentario da sessao e no documento dela.

case "$SESSION" in
  s10)
    # Journal, pilha e workspace da S10 (correcoes da revisao: S10a).
    #
    # O filtro e composto pelos nomes de classe que a revisao usou para
    # reproduzir os 39 testes, mais as duas classes novas da S10a
    # (EditSessionTests, S10aEvidenceTests). `~S10` devolve **ZERO** — os testes
    # sao nomeados por assunto (CommandStackTests, WorkspaceTests, ...), e um
    # run com filtro vazio e indistinguivel de um run perfeito. `~Editing`
    # tambem nao serve: alcanca S11b/S12/S13/S14 e dilui o veredito.
    #
    # A evidencia entra no filtro pelo mesmo motivo da S11c/S14c: se so ela
    # pegasse uma mutacao, o relatorio diria SOBREVIVEU e o defeito ficaria
    # invisivel.
    IDS="J01 J02 J03 J04 J05 J06 J07 J08 J09 J10"
    FILTER='FullyQualifiedName~CommandJournalTests|FullyQualifiedName~CommandStackTests|FullyQualifiedName~WorkspaceTests|FullyQualifiedName~EditingIntegrationTests|FullyQualifiedName~EditableDocumentTests|FullyQualifiedName~EditTextCommandTests|FullyQualifiedName~DeleteObjectCommandTests|FullyQualifiedName~MoveObjectCommandTests|FullyQualifiedName~EditSessionTests|FullyQualifiedName~S10aEvidenceTests'
    ;;
  s14b)
    IDS="M01 M02 M03 M04 M05 M06 M07 M08 M09 M10 M11 M12 M13 M14"
    FILTER='FullyQualifiedName~ReplaceImageCommandTests|FullyQualifiedName~ImageTransformCommandTests|FullyQualifiedName~ImageInsertionTests'
    ;;
  s11c)
    # A evidencia entra no filtro de proposito: se so ela pegasse uma mutacao, o
    # relatorio diria "SOBREVIVEU" e o defeito ficaria invisivel.
    #
    # Contagem medida (S11ca, R4): o filtro abaixo casa **24** testes.
    # `~S11c` casa **3** — so o `S11cEvidenceTests` — e sai verde.
    IDS="T01 T02 T03 T04 T05 T06 T07 T08 T09"
    FILTER='FullyQualifiedName~TextStylePlannerTests|FullyQualifiedName~S11cEvidenceTests'
    ;;
  s11ba)
    # Estilo e insercao de texto: o fechamento da revisao da S11b.
    #
    # ARMADILHA MEDIDA (S11ba): o filtro natural desta sessao seria `~S11b`, e
    # ele devolve **2** testes (so o `S11bEvidenceTests`) e sai verde. Um filtro
    # que roda 2 testes e passa e PIOR que um que roda zero: o zero e visivel,
    # o 2-verde parece cobertura. `~S11` tambem nao serve — pega a S11 junto.
    # O filtro e composto pelos 5 nomes de classe que a revisao usou para
    # reproduzir os 79 testes (82 depois dos 3 acrescentados aqui).
    #
    # A evidencia entra pelo mesmo motivo da S11c/S14c/S14d: se so ela pegasse
    # uma mutacao, o relatorio diria SOBREVIVEU e o defeito ficaria invisivel.
    IDS="E01 E02 E03 E04 E05 E06 E07"
    FILTER='FullyQualifiedName~TextStyleTests|FullyQualifiedName~TextInsertionTests|FullyQualifiedName~TextStylePixelTests|FullyQualifiedName~InsertionLayoutTests|FullyQualifiedName~S11bEvidenceTests'
    ;;
  s11d)
    # Insercao de texto novo (S11d) — fechamento da revisao (S11da).
    #
    # ARMADILHA MEDIDA (S11da, R1): o filtro natural `~S11d` casa **4** testes
    # (so o `S11dEvidenceTests`) e sai verde — pior que casar zero, porque
    # *parece* cobertura. O filtro e a lista explicita das duas classes que a
    # revisao usou para reproduzir os 41 testes (medido em 2026-09-18:
    # 41 testes, todos verdes no baseline).
    #
    # I05 (a referencia original no array de /Contents) e pega pela EVIDENCIA:
    # quem afirma a byte-identidade do stream 0 do hard-12 depois de gravar e
    # o `S11dEvidenceTests`, nao um teste de planejador.
    IDS="I01 I02 I03 I04 I05"
    FILTER='FullyQualifiedName~S11dEvidenceTests|FullyQualifiedName~TextInsertionPlannerTests'
    ;;
  s14c)
    # O filtro cobre as QUATRO classes que medem as decisoes desta sessao. A
    # evidencia de documento real entra de proposito, pelo mesmo motivo da S11c.
    #
    # C10 e declarada SOBREVIVENTE de proposito: `ObjectOverlay` mora em
    # `PDFStudio.UI`, que o projeto de teste de unidade NAO referencia (o alvo e
    # `net10.0`, e a UI e `net10.0-windows`). Nenhum teste pode ver a falta de
    # notificacao de um `PointCollection` — quem pega essa e a captura de tela.
    # O run imprime SOBREVIVEU e isso e o resultado esperado, nao um defeito do
    # filtro.
    IDS="C01 C02 C03 C04 C05 C06 C07 C08 C09 C10"
    FILTER='FullyQualifiedName~ImageObjectHitTesterTests|FullyQualifiedName~ImageDragPlannerTests|FullyQualifiedName~PageObjectHitTesterTests|FullyQualifiedName~S14cEvidenceTests'
    ;;
  s14d)
    # A evidencia de documento real entra de proposito, pelo mesmo motivo da
    # S11c e da S14c: D04 e a guarda de `IsDeleted` na coleta, e quem a mede na
    # TINTA do arquivo salvo e `S14dEvidenceTests`, nao um teste de modelo.
    #
    # Nenhuma mutacao da S14d e declarada SOBREVIVENTE: as decisoes desta sessao
    # ficaram todas em `Core`, `DocumentModel` e `Analysis`, que o projeto de
    # teste referencia. (O que ficou fora — o overlay desenhar os blocos novos —
    # nao tem decisao de negocio, so fiacao; quem cobre e a captura de tela.)
    IDS="D01 D02 D03 D04 D05 D06 D07 D08 D09 D10"
    FILTER='FullyQualifiedName~S14dInsertedBlockTests|FullyQualifiedName~S14dEvidenceTests|FullyQualifiedName~ImageExtractionTests'
    ;;
  s15)
    # Page Manager. O filtro cobre as tres classes que medem as decisoes: o
    # estado da sessao (PageSequence/comandos), o leitor+planejador+writer e a
    # evidencia em documento real do corpus.
    #
    # Nenhuma mutacao e declarada SOBREVIVENTE: tudo o que a S15 decidiu mora em
    # `PDFStudio.Core`, que o projeto de teste referencia. A UI de miniaturas
    # (drag-and-drop, selecao multipla) nao entrou nesta janela — ver
    # `SESSOES/PENDENCIAS.md`.
    IDS="P01 P02 P03 P04 P05 P06 P07 P08 P09 P10 P11"
    FILTER='FullyQualifiedName~S15PageManagerTests|FullyQualifiedName~S15EvidenceTests'
    ;;
  s16)
    # Merge multi-formato (qpdf + normalizacao Skia). O filtro cobre as DUAS
    # classes que medem as decisoes: as contas puras e a classificacao
    # (S16MergeTests) e a evidencia em documento real com qpdf de verdade
    # (S16EvidenceTests). Nenhuma mutacao e declarada SOBREVIVENTE: tudo mora
    # em `PDFStudio.Core`, que o projeto de teste referencia; a evidencia de
    # imagem/PDF real entra de proposito pelo mesmo motivo da S11c/S14c/S14d.
    IDS="X01 X02 X03 X04 X05 X06 X07 X08 X09 X10 X11 X12"
    FILTER='FullyQualifiedName~S16MergeTests|FullyQualifiedName~S16EvidenceTests'
    ;;
  s17)
    # Split + criar PDF. O filtro cobre as DUAS classes que medem as decisoes
    # puras do planner (S17PlannerTests) e do pipeline com qpdf falso
    # (S17PipelineTests). Sem SOBREVIVENTE: tudo mora em `PDFStudio.Core`.
    IDS="Z01 Z02 Z03 Z04 Z05"
    FILTER='FullyQualifiedName~S17PlannerTests|FullyQualifiedName~S17PipelineTests'
    ;;
  s18)
    # Pre-processamento de imagem. O filtro cobre as duas classes que medem as
    # decisoes: as etapas isoladas (S18StepTests) e o pipeline/perfis (S18PipelineTests).
    # Nenhuma mutacao e declarada SOBREVIVENTE: o motor mora em PDFStudio.ImageEngine,
    # referenciado pelo projeto de teste, e o OpenCV nativo roda de verdade.
    IDS="A01 A02 A03 A04 A05 A06 A07 B01 B02 B03"
    # O filtro TEM que incluir S18RobustnessTests: e ele que pega as mutacoes de
    # endurecimento (entrada vazia, cancelamento, posse do Mat).
    FILTER='FullyQualifiedName~S18StepTests|FullyQualifiedName~S18PipelineTests|FullyQualifiedName~S18RobustnessTests'
    ;;
  s19)
    # OCR local + camada pesquisavel + lote. O filtro cobre TODA a S19: as
    # decisoes se espalham por sete classes (decodificador, geometria, ponte
    # Skia, camada, lote, motor) e estreitar esconderia qual teste mede o que.
    #
    # Nenhuma mutacao e declarada SOBREVIVENTE: PDFStudio.OCR e referenciado
    # pelo projeto de teste e a camada mora em PDFStudio.Core. O que ficou fora
    # do alcance dos testes e a FIACAO de interface (painel de OCR, barra de
    # progresso na janela) — nao ha decisao de negocio ali, e quem cobre e a
    # captura de tela.
    IDS="O01 O02 O03 O04 O05 O06 O07 O08 O09 O10 O11 O12 O13 O14 O15 O16 O17 O18"
    FILTER='FullyQualifiedName~S19'
    ;;
  s20)
    # Edicao de pagina escaneada (reconstrucao de regiao). O filtro cobre as
    # QUATRO classes da sessao: os dois passos puros de imagem (S20MascaraTests),
    # os cinco casos do DoD (S20RegiaoTests), a gravacao incremental com a camada
    # (S20GravacaoTests) e a cadeia completa com OCR de verdade
    # (S20IntegracaoTests). Estreitar esconderia qual teste mede o que.
    #
    # Nenhuma mutacao e declarada SOBREVIVENTE: a mascara e a reconstrucao moram
    # em PDFStudio.ImageEngine, o planejador/desenho/gravador em
    # PDFStudio.ScannedEdit e a escrita incremental em PDFStudio.Core — todos
    # referenciados pelo projeto de teste. O que ficou fora do alcance e a FIACAO
    # de interface (barra de edicao da regiao, preview na tela) — nao ha decisao
    # de negocio ali, e quem cobre e a captura de tela.
    #
    # TRES ACHADOS DESTE RUN (todos fechados, nenhum "aceito como esta"):
    #
    #  (1) V04 (a ORDEM limpar-pauta x dilatar) sobrevivia porque a regiao dos
    #      testes de pauta era a PAGINA INTEIRA — `S20Support.Tinta` chama de
    #      tinta todo pixel que nao e branco, e a pauta e tinta, entao a caixa
    #      medida era a pagina. Nessa regiao o texto nunca chega a 2 px da regua
    #      e a ordem deixa de importar. Fechado com
    #      `S20MascaraTests.TextoEscritoSobreAPauta_MascaraPoupaARegua`: texto
    #      desenhado EM CIMA da linha (os descendentes cruzam a regua), com a
    #      faixa como regiao.
    #
    #  (2) V06 (preenchimento com BRANCO fixo) e V10 (tolerancia de resolucao de
    #      100 px) sobreviviam pelo mesmo motivo de fundo: a regiao degenerada
    #      diluia o defeito na contagem. Fechados com o fundo cinza medido na
    #      regiao justa (`S20Support.LetraNaFaixa`, que mede a tinta ESCURA, nao
    #      o "nao-branco") e com `Planejador_RecusaResolucaoDiferentePorPoucosPixels`
    #      (4 px de diferenca), que fixa o LIMITE em vez do caso grosseiro.
    #
    #  (3) MUTACAO EQUIVALENTE, medida e descartada: `corrigido.CopyTo(recorte)`
    #      no lugar de `CopyTo(recorte, recorteMask)` no fim do inpaint. O
    #      `Cv2.Inpaint` (Telea) ja devolve a entrada intacta fora da mascara,
    #      entao a segunda aplicacao da mascara e REDUNDANTE por semantica da
    #      biblioteca — nenhum teste pode distingui-la, e o
    #      `Reconstrucao_NaoEscreveForaDaMascara` provou isso na pratica
    #      (comparou TODOS os pixels fora da mascara e nao achou um so
    #      diferente). O `CopyTo` com mascara fica no codigo como garantia
    #      ESTRUTURAL (nao depende do comportamento do OpenCV), mas nao e uma
    #      decisao observavel: por isso o id V07 mede a outra decisao da mesma
    #      funcao — a MOLDURA de onde sai a cor do fundo.
    IDS="V01 V02 V03 V04 V05 V06 V07 V08 V09 V10 V11 V12 V13 V14 V15 V16 V17 V18 V19 V20 V21"
    FILTER='FullyQualifiedName~S20'
    ;;
  s20a)
    # Correcao da revisao S20: o portao da pagina com /Rotate (S20RotacaoTests).
    #
    # O filtro e o MESMO da S20 de proposito: `FullyQualifiedName~S20` ja alcanca
    # a classe nova, e R03 (o portao invertido) so e pego pelos testes que NAO
    # sao do achado. Filtrar so os testes novos faria "recusar sempre" sobreviver
    # ao run — que e exatamente o mutante equivalente que o harness existe para
    # nao deixar passar.
    IDS="Y01 Y02 Y03"
    FILTER='FullyQualifiedName~S20'
    ;;
  s20b)
    # O localizador de modelos (a S26 poe models\ ao lado do executavel), o
    # plano de raster do OCR (em que escala renderizar para cair na grade da
    # imagem) e o servico de OCR da pagina (recusas antes do gasto, um render
    # so, amarracao do pre-processamento e camada pesquisavel).
    #
    # O filtro cobre as TRES classes novas. N06 so e pego porque o teste de
    # pagina sem dimensao usa largura zero com altura VALIDA: com os dois eixos
    # zerados, `||` virado em `&&` continuaria recusando e o mutante passaria
    # por teste sem lacuna nenhuma.
    IDS="N01 N02 N03 N04 N05 N06 N07 N08 N09 N10 N11 H01 H02 H03 H04 H05 H06 H07 H08"
    FILTER='FullyQualifiedName~OcrModelLocatorTests|FullyQualifiedName~S20bRasterPlanTests|FullyQualifiedName~S20bPageOcrServiceTests'
    ;;
  s21)
    # Leitura de layout (PDFStudio.LayoutEngine) + escrita de DOCX
    # (PDFStudio.Office). O filtro cobre a S21 INTEIRA: as sete classes da
    # sessao mais a evidencia.
    #
    # F09 (o portao do modo Fidelidade para pagina digitalizada) e pego pela
    # S21FidelityTests, e nao pela S21ReadingTests: quem mede a lista de paginas
    # de baixa confianca e a classe de fidelidade. Filtrar so o motor deixaria
    # F09 sobrevivendo.
    IDS="L01 L02 L03 L04 L05 L06 L07 L08 L09 L10 F01 F02 F03 F04 F05 F06 F07 F08 F09"
    FILTER='FullyQualifiedName~S21'
    ;;
  s22)
    # Tabelas (PDFStudio.Tables) + escrita de XLSX (PDFStudio.Office).
    #
    # A entrada NAO existia: a S22 foi entregue sem leg de mutacao (achado R1 da
    # revisao da S22). Ela entra aqui junto com os testes que faltavam.
    #
    # Q01..Q04 medem o FORMATO numerico, que era o buraco: o exportador declara
    # quatro (164, 165, 10, 14) e nenhum teste afirmava qual celula recebia qual.
    # Q05..Q08 sao decisoes da escrita; Q09/Q10, a inferencia de tipo e a
    # deteccao de cabecalho da S22.
    #
    # O filtro cobre a S22 INTEIRA (`~S22`): as duas classes originais mais
    # `S22FormatoTests` e `S22EvidenciaTests`. Estreitar para so os testes novos
    # deixaria Q05..Q10 sobrevivendo — quem mede o negrito, a mesclagem, o portao
    # sem-tabela e a continuacao de pagina sao as classes da S22.
    IDS="Q01 Q02 Q03 Q04 Q05 Q06 Q07 Q08 Q09 Q10"
    FILTER='FullyQualifiedName~S22'
    ;;
  s23)
    # Escrita de PPTX (PDFStudio.Office/PowerPointExporter.cs).
    #
    # A entrada NAO existia: a S23 foi entregue sem leg de mutacao (achado R1 da
    # revisao da S23), junto com a S22. E o custo estava igualmente localizado:
    # os dois testes de proporcao afirmavam SO `Cx` (2 ocorrencias de `Cx`, ZERO
    # de `Cy` no arquivo inteiro), entao trocar os eixos ou fixar a proporcao
    # sobrevivia; o fundo de fidelidade era afirmado como EXISTENCIA de um
    # `<a:blip>` e nao como conteudo; e o negativo do "Nao fazer" (o modo
    # editavel NAO vira imagem) nao existia.
    #
    # R01..R03: a proporcao (os dois eixos e a deteccao deitado/em pe).
    # R04..R06: o fundo de fidelidade (o modo, a fonte e QUAL pagina).
    # R07..R11: o resto do slide (contagem, texto, tipo do GraphicData, colunas
    # da tabela e o portao de confianca).
    #
    # O filtro cobre a S23 INTEIRA (`~S23`): a classe original mais
    # `S23aCorpusTests` e `S23aEvidenciaTests`. Estreitar para so os testes novos
    # deixaria R08/R09 sobrevivendo — quem mede o texto e o `/table` e a classe
    # original.
    IDS="R01 R02 R03 R04 R05 R06 R07 R08 R09 R10 R11"
    FILTER='FullyQualifiedName~S23'
    ;;
  s24)
    # Compressao (PDFStudio.Compression). Cinco classes: decisao, leitura de
    # pixels, pipeline, gravacao+compactacao e deduplicacao.
    #
    # Nenhuma mutacao e declarada SOBREVIVENTE: tudo o que a S24 decidiu mora em
    # `PDFStudio.Compression`, referenciado pelo projeto de teste. O que ficou
    # fora do alcance e a FIACAO de interface (o dialogo de perfil e o preview),
    # que nao existe nesta janela — nao ha decisao de negocio ali ainda.
    #
    # K01 (a folga de 5%) PRECISOU de um teste novo: os casos anteriores eram
    # 288 dpi e 72 dpi, nenhum na fronteira. Ver o comentario no apply.py.
    #
    # SEGUNDO CORTE (o dialogo de perfil): K10..K19 medem o PREVIEW — a
    # formatacao dos tamanhos, o texto de cada perfil, a estimativa e o medidor
    # de streams. O arquivo novo (ImageStreamSizer.cs) entra no mapa ARQUIVO,
    # que e o que o run.sh consulta; `ALVO` esta morto desde a S26.
    #
    # TERCEIRO CORTE (o nome da saida e o relatorio medido): K20/K21 medem o
    # nome do arquivo comprimido — K20 e a que impede o nome sugerido de ser o
    # do proprio original — e K22..K26, o que a tela diz depois de gravar.
    IDS="K01 K02 K03 K04 K05 K06 K07 K08 K09 K10 K11 K12 K13 K14 K15 K16 K17 K18 K19 K20 K21 K22 K23 K24 K25 K26"
    FILTER='FullyQualifiedName~S24'
    ;;
  s26)
    # Lote (PDFStudio.Batch). Uma classe cobre planejamento e execucao:
    # `S26BatchTests`. Nenhuma mutacao e declarada SOBREVIVENTE.
    #
    # O filtro NAO inclui o teste dos 100 PDFs por tempo, mas ele e o DoD: roda
    # na suite completa. As mutacoes W04/W05/W06 sao pegas pelos casos de
    # execucao menores, que exercitam o mesmo caminho.
    #
    # SEGUNDO CORTE (a tela Lote): W08..W16 medem o catalogo de operacoes, a
    # validacao do pedido e a ponte de protecao; W17..W19 medem o arrasto de
    # pasta e o texto do relatorio final. Os arquivos novos (BatchCatalog,
    # BatchRequest, BatchOperations, BatchModel) entram no mapa ARQUIVO —
    # `ALVO` esta morto desde a S26 e nao e consultado pelo run.sh.
    #
    # SEM MUTACAO PARA O `Array.Sort` DA EXPANSAO: no NTFS o `GetFiles` ja
    # devolve em ordem alfabetica, entao desligar a ordenacao nao muda nada
    # observavel. Mutante equivalente e imortal (ver o comentario no apply.py).
    IDS="W01 W02 W03 W04 W05 W06 W07 W08 W09 W10 W11 W12 W13 W14 W15 W16 W17 W18 W19 W20 W21 W22"
    FILTER='FullyQualifiedName~S26'
    ;;
  s25)
    # Seguranca (PDFStudio.Security). Uma classe cobre redator, planejador,
    # protecao, remocao, inspecao, assinatura e log.
    #
    # Nenhuma mutacao e declarada SOBREVIVENTE. Duas observacoes de quem escreveu:
    #
    # G11 (leitura semantica do --json) so e pega porque o teste assere a ORIGEM
    # da resposta, nao o "esta assinado?" — a varredura de bytes encontra a
    # fixture e disfarcaria a mutacao.
    #
    # Uma mutacao foi DESCARTADA antes de entrar: trocar o Marcador "***" por ""
    # nao muda nada observavel (o valor da senha e consumido de qualquer forma),
    # entao apareceria como SOBREVIVEU fingindo ser lacuna de teste. E o mesmo
    # defeito do 914400.0/72.0 da S21: mutacao equivalente e imortal.
    IDS="G01 G02 G03 G04 G05 G06 G07 G08 G09 G10 G11 G12 G13 G14 G15 G16"
    FILTER='FullyQualifiedName~S25'
    ;;
  s27a)
    # Triagem de pagina + transporte real do slot Jev (PDFStudio.Analysis).
    # Uma classe cobre teoria, faixa, recusas, ambiente e transporte:
    # `S27TriagemTests`. Nenhuma mutacao e declarada SOBREVIVENTE.
    #
    # O leg da S27 NAO existia (R3 da revisao) — este caso e da S27a, que
    # entregou o transporte de subprocesso (stdin/stdout, exit != 0, kill de
    # arvore) e o teste que o exerce com PowerShell real.
    #
    # CONTAGEM DO FILTRO (regra 7, medida em 2026-09-19): 29 testes — os 24
    # da S27 + 5 de transporte real da S27a. Os [PowerShellRequiredFact]
    # pulam sem powershell.exe (preflight do atributo); com ele, U11/U12/U13
    # sao pegos pelos testes DE TRANSPORTE REAL — os demais, por lambda.
    #
    # DESCARTADAS com nota no apply.py: encoding UTF-8 (condicional a code
    # page do host), ThrowIf pos-WhenAll (corrida indistinguivel), WriteAsync
    # sem token (so distinguivel cancelando a escrita), Kill(false) (sem o
    # NETO do teste de teto, equivalente ao kill de arvore).
    IDS="U01 U02 U03 U04 U05 U06 U07 U08 U09 U10 U11 U12 U13"
    FILTER='FullyQualifiedName~S27TriagemTests'
    ;;
  s20c)
    # Edicao de regiao na UI: motor de sessao (ScannedEditSession), armazem
    # por pagina (ScannedEditStore) e o patch pelo tip do writer
    # (BuildPagePatchTip). O filtro cobre as TRES classes novas: sessao
    # (motor + oraculo de byte-identity), armazem (armadilhas 6/9, re-OCR,
    # acumulacao, undo, cristalizacao e save) e integracao com render real
    # (oraculo da S20 sobre Pdfium + prova de UM stream por pagina).
    #
    # CONTAGEM DO FILTRO (regra 7, medida em 2026-09-19): 21 testes — 11 da
    # sessao, 8 do armazem e 2 de integracao (estes usam OCR real e falham
    # com Assert.Fail honesto se os modelos nao estiverem presentes).
    IDS="C21 C22 C23 C24 C25 C26 C27 C28 C29 C30 C31 C32 C33"
    FILTER='FullyQualifiedName~S20cSessaoTests|FullyQualifiedName~S20cStoreTests|FullyQualifiedName~S20cIntegracaoTests'
    ;;
  s20d)
    # Ajustes manuais do painel (pendencia 1 da S20c): parser com cultura
    # invariante (armadilha 10) e o encaminhamento das opcoes ate o Edit.
    #
    # CONTAGEM DO FILTRO (regra 7, medida em 2026-09-20): 18 testes - 7 do
    # parser e 11 da sessao (a sessao entra porque o C36 mora nela; o teste
    # do offset, com a tinta comparada por metades, e o assassino dele).
    IDS="C34 C35 C36"
    FILTER='FullyQualifiedName~S20dParserTests|FullyQualifiedName~S20cSessaoTests'
    ;;
  s26b)
    # Copia editavel oferecida na abertura (SuporteDeGravacao +
    # EditableCopyPreparer + QpdfTool). O filtro cobre as duas classes novas e a
    # classe do writer: a delegacao (Q04) e a recusa por marcador so morrem na
    # teoria de recusas do IncrementalPatchWriterTests.
    #
    # CONTAGEM DO FILTRO (regra 7, medida em 2026-09-21): 33 testes - 22 das duas
    # classes novas + 11 do IncrementalPatchWriterTests.
    #
    # Nenhuma mutacao e declarada SOBREVIVENTE. O que NAO tem mutante (nota no
    # apply.py): a ordem entre marcadores (equivalente sem um arquivo com /Sig E
    # /ObjStm), o fallback para o temporario numa pasta sem permissao (exige
    # pasta somente-leitura) e a fiacao na tela (o projeto de teste nao referencia
    # PDFStudio.App) - este ultimo e provado pela evidencia de janela.
    IDS="S01 S02 S03 S04 S05 S06 S07 S08 S09 S10"
    FILTER='FullyQualifiedName~S26bSuporteDeGravacaoTests|FullyQualifiedName~S26bCopiaEditavelTests|FullyQualifiedName~IncrementalPatchWriterTests'
    ;;
  *)    echo "sessao desconhecida: $SESSION (use s14b, s11d, s11c, s14c, s14d, s15, s16, s17, s18, s19, s20, s21, s22, s23, s24, s25, s26, s27a, s20c ou s20d)"
    exit 2
    ;;
esac

# Segundo argumento: re-medir so alguns ids. Depois de consertar uma mutacao
# sobrevivente, rodar a sessao inteira de novo gasta minutos para reconfirmar o
# que ja passou — e o re-run e justamente do id que falhou.
# Uso: artifacts/mut/run.sh s15 "P01 P04"
if [ -n "${2:-}" ]; then
  IDS="$2"
fi
# FILTER_OVERRIDE: fatiamento por classe-assassina (mesmo espírito do $2).
# SOBREVIVEU sob filtro estreito e suspeita real: re-rode o id com o filtro
# completo da sessao antes de declarar lacuna (assassino vizinho conta).
if [ -n "${FILTER_OVERRIDE:-}" ]; then
  FILTER="$FILTER_OVERRIDE"
fi

declare -A ALVO=(
  [M01]=ImageTransformCommandTests [M02]=ImageTransformCommandTests
  [M03]=ReplaceImageCommandTests   [M04]=ReplaceImageCommandTests
  [M05]=ReplaceImageCommandTests   [M06]=ReplaceImageCommandTests
  [M07]=ImageTransformCommandTests [M08]=ReplaceImageCommandTests
  [M09]=ReplaceImageCommandTests   [M10]=ImageTransformCommandTests
  [M11]=ImageTransformCommandTests [M12]=ImageTransformCommandTests
  [M13]=ImageTransformCommandTests [M14]=ImageTransformCommandTests
  [T01]=TextStylePlannerTests      [T02]=TextStylePlannerTests
  [T03]=TextStylePlannerTests      [T04]=TextStylePlannerTests
  [T05]=TextStylePlannerTests      [T06]=TextStylePlannerTests
  [T07]=TextStylePlannerTests      [T08]=TextStylePlannerTests
  [T09]=TextStylePlannerTests
  [I01]=TextInsertionPlannerTests [I02]=TextInsertionPlannerTests
  [I03]=TextInsertionPlannerTests [I04]=TextInsertionPlannerTests
  [I05]="S11dEvidenceTests (byte-identidade do stream 0)"
  [C01]=ImageObjectHitTesterTests  [C02]=ImageObjectHitTesterTests
  [C03]=ImageObjectHitTesterTests  [C04]=ImageObjectHitTesterTests
  [C05]=ImageDragPlannerTests      [C06]=ImageDragPlannerTests
  [C07]=ImageDragPlannerTests      [C08]=ImageDragPlannerTests
  [C09]=PageObjectHitTesterTests   [C10]="nenhum (UI fora do projeto de teste)"
  [D01]=S14dInsertedBlockTests     [D02]=S14dInsertedBlockTests
  [D03]=S14dInsertedBlockTests     [D04]="S14dInsertedBlockTests + S14dEvidenceTests (tinta)"
  [D05]=S14dInsertedBlockTests     [D06]=S14dInsertedBlockTests
  [D07]=S14dInsertedBlockTests     [D08]=S14dInsertedBlockTests
  [D09]=ImageExtractionTests       [D10]=S14dInsertedBlockTests
  [P01]=S15PageManagerTests        [P02]=S15PageManagerTests
  [P03]=S15PageManagerTests        [P04]=S15PageManagerTests
  [P05]=S15PageManagerTests        [P06]=S15PageManagerTests
  [P07]=S15PageManagerTests        [P08]="S15PageManagerTests + S15EvidenceTests (copy-on-write)"
  [P09]=S15PageManagerTests        [P10]=S15PageManagerTests
  [P11]=S15PageManagerTests
  [X01]=S16MergeTests [X02]=S16MergeTests [X03]=S16MergeTests
  [X04]=S16MergeTests [X05]=S16MergeTests [X06]=S16MergeTests
  [X07]=S16MergeTests [X08]=S16MergeTests
  [X09]="S16EvidenceTests (TIFF)" [X10]="S16EvidenceTests (EXIF 6)"
  [X11]="S16EvidenceTests (gravacao atomica)" [X12]=S16MergeTests
  [Z01]=S17PlannerTests              [Z02]=S17PlannerTests
  [Z03]=S17PipelineTests             [Z04]=S17PlannerTests
  [A01]=S18StepTests                 [A02]=S18StepTests
  [A03]=S18StepTests                 [A04]=S18StepTests
  [A05]=S18StepTests                 [A06]=S18StepTests
  [A07]="S18StepTests + S18PipelineTests (orientacao 10 amostras)"
  [B01]=S18RobustnessTests         [B02]=S18RobustnessTests
  [B03]=S18RobustnessTests
  [Z05]=S17PlannerTests
  [O01]=S19CtcDecoderTests [O02]=S19CtcDecoderTests
  [O03]=S19CtcDecoderTests [O04]=S19CtcDecoderTests
  [O05]=S19GeometriaTests [O06]=S19GeometriaTests
  [O07]=S19GeometriaTests [O08]=S19GeometriaTests
  [O11]=S19GeometriaTests
  [O09]=S19CamadaPesquisavelTests [O10]=S19CamadaPesquisavelTests
  [O12]=S19CamadaPesquisavelTests [O13]=S19CamadaPesquisavelTests
  [O14]=S19LoteTests [O15]=S19LoteTests [O16]=S19LoteTests
  [O17]=S19ReconhecimentoTests
  [O18]=S19SkiaInteropTests
  [V01]=S20MascaraTests [V02]="S20MascaraTests + S20RegiaoTests"
  [V03]="S20MascaraTests + S20RegiaoTests" [V04]=S20MascaraTests
  [V05]="S20MascaraTests + S20RegiaoTests" [V06]=S20RegiaoTests
  [V07]="S20MascaraTests + S20RegiaoTests" [V08]=S20MascaraTests
  [V09]=S20RegiaoTests [V10]=S20RegiaoTests
  [V11]=S20RegiaoTests [V12]=S20RegiaoTests
  [V13]=S20RegiaoTests [V14]=S20RegiaoTests
  [V15]="S20GravacaoTests (tinta colorida)" [V16]=S20GravacaoTests
  [V17]=S20GravacaoTests [V18]=S20GravacaoTests
  [V19]=S20GravacaoTests [V20]=S20GravacaoTests
  [V21]=S20GravacaoTests
  [R01]=S20RotacaoTests [R02]=S20RotacaoTests
  [R03]="S20RotacaoTests + S20RegiaoTests (o controle)"
  [L01]=S21LineTests [L02]=S21LineTests [L03]=S21LineTests
  [L04]=S21ReadingTests [L06]=S21ReadingTests [L07]=S21ReadingTests
  [L05]="S21WrappedLineTests + S21WordSampleTests (o paragrafo do Word)"
  [L08]="S21ReadingTests (cabecalho)" [L09]="S21ReadingTests (rodape numerado)"
  [L10]=S21TableAndImageTests
  [F01]="S21WordExporterTests + S21DocxGoldenTests (validador de schema)"
  [F02]=S21WordExporterTests [F03]=S21WordExporterTests
  [F04]="S21WordExporterTests (ordem do schema)"
  [F05]=S21WordExporterTests [F06]=S21WordExporterTests
  [F07]=S21WordExporterTests [F08]=S21WordExporterTests
  [F09]=S21FidelityTests
  [K01]="S24PipelineTests (folga de 5%)" [K02]=S24PipelineTests
  [K03]="S24PipelineTests + S24WriterTests (perfil sem perda)"
  [K04]="S24DeduplicationTests (o Do no content stream)"
  [K05]="S24WriterTests (modelo limpo)"
  [K06]="S24WriterTests (saida existe sem comprimir)"
  [K07]="S24DeduplicationTests (pixels diferentes nao sao duplicata)"
  [K08]="S24WriterTests (compactacao reportada)"
  [K09]=S24CompressionTests
  # S20b — raster e localizador (as entradas N faltavam no mapa).
  [N01]=S20bRasterPlanTests
  [N02]=S20bRasterPlanTests
  [N03]=S20bRasterPlanTests
  [N04]=S20bRasterPlanTests
  [N05]=S20bRasterPlanTests
  [N06]=S20bRasterPlanTests
  [N07]=S20bRasterPlanTests
  [N08]=S20bRasterPlanTests
  [N09]=OcrModelLocatorTests
  [N10]=OcrModelLocatorTests
  [N11]=OcrModelLocatorTests
  # S20b parte 2 — o servico de OCR da pagina (H01..H08).
  [H01]=S20bPageOcrServiceTests
  [H02]=S20bPageOcrServiceTests
  [H03]=S20bPageOcrServiceTests
  [H04]=S20bPageOcrServiceTests
  [H05]=S20bPageOcrServiceTests
  [H06]=S20bPageOcrServiceTests
  [H07]=S20bPageOcrServiceTests
  [H08]=S20bPageOcrServiceTests
  # S20c — motor de sessao (C21..C24), armazem (C25..C32) e tip do writer (C33).
  [C21]=S20cSessaoTests  [C22]=S20cSessaoTests  [C23]=S20cSessaoTests  [C24]=S20cSessaoTests
  [C25]=S20cStoreTests   [C26]=S20cStoreTests   [C27]=S20cStoreTests   [C28]=S20cStoreTests
  [C29]=S20cStoreTests   [C30]=S20cStoreTests   [C31]=S20cStoreTests   [C32]=S20cStoreTests
  [C33]="S20cSessaoTests + S20cIntegracaoTests (oraculo de byte-identity e busca)"
  [C34]="S20dParserTests + S20cSessaoTests (cultura dupla)"
  [C35]="S20dParserTests + S20cSessaoTests (erros por campo)"
  [C36]="S20cSessaoTests (offset por metades)"
)

declare -A ARQUIVO=(
  [M01]=src/PDFStudio.Core/Editing/ImageEngine.cs
  [M02]=src/PDFStudio.Core/Editing/ImageEngine.cs
  [M03]=src/PDFStudio.Core/Editing/ImageEngine.cs
  [M04]=src/PDFStudio.Core/Editing/ImageEngine.cs
  [M05]=src/PDFStudio.Core/Editing/ImageEngine.cs
  [M06]=src/PDFStudio.Core/Editing/ImageEngine.cs
  [M07]=src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs
  [M08]=src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs
  [M09]=src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs
  [M10]=src/PDFStudio.Core/Editing/Commands/ImageBoundsCommand.cs
  [M11]=src/PDFStudio.Core/Editing/Commands/ImageBoundsCommand.cs
  [M12]=src/PDFStudio.Core/Editing/Commands/ImageBoundsCommand.cs
  [M13]=src/PDFStudio.Core/Editing/Commands/ImageBoundsCommand.cs
  [M14]=src/PDFStudio.Core/Editing/Commands/ImageBoundsCommand.cs
  [T01]=src/PDFStudio.Core/Editing/TextStylePlanner.cs
  [T02]=src/PDFStudio.Core/Editing/TextStylePlanner.cs
  [T03]=src/PDFStudio.Core/Editing/TextStylePlanner.cs
  [T04]=src/PDFStudio.Core/Editing/TextStylePlanner.cs
  [T05]=src/PDFStudio.Core/Editing/TextStylePlanner.cs
  [T06]=src/PDFStudio.Core/Editing/TextStylePlanner.cs
  [T07]=src/PDFStudio.Core/Editing/TextStylePlanner.cs
  [T08]=src/PDFStudio.Core/Editing/TextStylePlanner.cs
  [T09]=src/PDFStudio.Core/Editing/TextStylePlanner.cs
  [C01]=src/PDFStudio.Analysis/ImageObjectHitTester.cs
  [C02]=src/PDFStudio.Analysis/ImageObjectHitTester.cs
  [C03]=src/PDFStudio.Analysis/ImageObjectHitTester.cs
  [C04]=src/PDFStudio.Analysis/ImageObjectHitTester.cs
  [C05]=src/PDFStudio.Core/Editing/ImageDragPlanner.cs
  [C06]=src/PDFStudio.Core/Editing/ImageDragPlanner.cs
  [C07]=src/PDFStudio.Core/Editing/ImageDragPlanner.cs
  [C08]=src/PDFStudio.Core/Editing/ImageDragPlanner.cs
  [C09]=src/PDFStudio.Analysis/PageObjectHitTester.cs
  [C10]=src/PDFStudio.UI/Viewing/ObjectOverlay.cs
  [D01]=src/PDFStudio.Analysis/ImageObjectHitTester.cs
  [D02]=src/PDFStudio.Analysis/ImageObjectHitTester.cs
  [D03]=src/PDFStudio.Analysis/PageObjectHitTester.cs
  [D04]=src/PDFStudio.Core/Editing/EditPlanBuilder.cs
  [D05]=src/PDFStudio.Core/Editing/ImageEngine.cs
  [D06]=src/PDFStudio.Core/Editing/ImageEngine.cs
  [D07]=src/PDFStudio.DocumentModel/ImageObject.cs
  [D08]=src/PDFStudio.Core/Editing/ImageInsertionPlanner.cs
  [D09]=src/PDFStudio.Analysis/ImageExtractor.cs
  [D10]=src/PDFStudio.Core/Editing/ImageInsertionPlanner.cs
  [P01]=src/PDFStudio.Core/Editing/PageSequence.cs
  [P02]=src/PDFStudio.Core/Editing/PageTreePlanner.cs
  [P03]=src/PDFStudio.Core/Editing/PageTreePlanner.cs
  [P04]=src/PDFStudio.Core/Editing/PageTreePlanner.cs
  [P05]=src/PDFStudio.Core/Editing/PageTreePlanner.cs
  [P06]=src/PDFStudio.Core/Editing/PageTreePlanner.cs
  [P07]=src/PDFStudio.Core/Editing/PageTree.cs
  [P08]=src/PDFStudio.Core/Editing/PageTreePlanner.cs
  [P09]=src/PDFStudio.Core/Editing/QpdfTool.cs
  [P10]=src/PDFStudio.Core/Editing/PageSequence.cs
  [P11]=src/PDFStudio.Core/Editing/Commands/PageCommands.cs
  [X01]=src/PDFStudio.Core/Merge/ImagePageLayout.cs
  [X02]=src/PDFStudio.Core/Merge/ImagePageLayout.cs
  [X03]=src/PDFStudio.Core/Merge/ImagePageLayout.cs
  [X04]=src/PDFStudio.Core/Merge/PdfTrailerProbe.cs
  [X05]=src/PDFStudio.Core/Merge/PdfTrailerProbe.cs
  [X06]=src/PDFStudio.Core/Merge/PdfTrailerProbe.cs
  [X07]=src/PDFStudio.Core/Merge/TextToPdfNormalizer.cs
  [X08]=src/PDFStudio.Core/Merge/TextToPdfNormalizer.cs
  [X09]=src/PDFStudio.Core/Merge/ImageToPdfNormalizer.cs
  [X10]=src/PDFStudio.Core/Merge/ImageToPdfNormalizer.cs
  [X11]=src/PDFStudio.Core/Merge/MergePipeline.cs
  [X12]=src/PDFStudio.Core/Merge/MergeItem.cs
  [Z01]=src/PDFStudio.Core/Split/SplitPlanner.cs
  [Z02]=src/PDFStudio.Core/Split/SplitPlanner.cs
  [Z03]=src/PDFStudio.Core/Split/SplitPipeline.cs
  [Z04]=src/PDFStudio.Core/Split/SplitPlanner.cs
  [Z05]=src/PDFStudio.Core/Split/SplitPlanner.cs
  [A01]=src/PDFStudio.ImageEngine/GrayscaleStep.cs
  [A02]=src/PDFStudio.ImageEngine/SkewStep.cs
  [A03]=src/PDFStudio.ImageEngine/SkewStep.cs
  [A04]=src/PDFStudio.ImageEngine/DenoiseStep.cs
  [A05]=src/PDFStudio.ImageEngine/BinarizeStep.cs
  [A06]=src/PDFStudio.ImageEngine/ContrastStep.cs
  [A07]=src/PDFStudio.ImageEngine/OrientationStep.cs
  [B01]=src/PDFStudio.ImageEngine/SkewStep.cs
  [B02]=src/PDFStudio.ImageEngine/DenoiseStep.cs
  [B03]=src/PDFStudio.ImageEngine/ImagePreprocessor.cs
  [O01]=src/PDFStudio.OCR/CtcDecoder.cs    [O02]=src/PDFStudio.OCR/CtcDecoder.cs
  [O03]=src/PDFStudio.OCR/CtcDecoder.cs    [O04]=src/PDFStudio.OCR/CtcDecoder.cs
  [O05]=src/PDFStudio.OCR/OcrGeometry.cs   [O06]=src/PDFStudio.OCR/OcrGeometry.cs
  [O07]=src/PDFStudio.OCR/OcrGeometry.cs   [O08]=src/PDFStudio.OCR/OcrGeometry.cs
  [O09]=src/PDFStudio.Core/Editing/SearchableTextLayer.cs
  [O10]=src/PDFStudio.Core/Editing/SearchableTextLayer.cs
  [O11]=src/PDFStudio.Core/Editing/SearchableTextLayer.cs
  [O12]=src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs
  [O13]=src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs
  [O14]=src/PDFStudio.OCR/OcrBatch.cs      [O15]=src/PDFStudio.OCR/OcrBatch.cs
  [O16]=src/PDFStudio.OCR/OcrBatch.cs
  [O17]=src/PDFStudio.OCR/RapidOcrEngine.cs
  [O18]=src/PDFStudio.OCR/SkiaInterop.cs
  [V01]=src/PDFStudio.ImageEngine/TextMaskBuilder.cs
  [V02]=src/PDFStudio.ImageEngine/TextMaskBuilder.cs
  [V03]=src/PDFStudio.ImageEngine/TextMaskBuilder.cs
  [V04]=src/PDFStudio.ImageEngine/TextMaskBuilder.cs
  [V05]=src/PDFStudio.ImageEngine/BackgroundReconstructor.cs
  [V06]=src/PDFStudio.ImageEngine/BackgroundReconstructor.cs
  [V07]=src/PDFStudio.ImageEngine/BackgroundReconstructor.cs
  [V08]=src/PDFStudio.ImageEngine/BackgroundReconstructor.cs
  [V09]=src/PDFStudio.ScannedEdit/ScannedEditPlanner.cs
  [V10]=src/PDFStudio.ScannedEdit/ScannedEditPlanner.cs
  [V11]=src/PDFStudio.ScannedEdit/ScannedEditPlanner.cs
  [V12]=src/PDFStudio.ScannedEdit/ScannedEditPlanner.cs
  [V13]=src/PDFStudio.ScannedEdit/ScannedTextRenderer.cs
  [V14]=src/PDFStudio.ScannedEdit/ScannedTextRenderer.cs
  [V15]=src/PDFStudio.ScannedEdit/SkiaBitmapBridge.cs
  [V16]=src/PDFStudio.ScannedEdit/ScannedEditWriter.cs
  [V17]=src/PDFStudio.ScannedEdit/ScannedEditWriter.cs
  [V18]=src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs
  [V19]=src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs
  [V20]=src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs
  [V21]=src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs
  [R01]=src/PDFStudio.ScannedEdit/ScannedEditPlanner.cs
  [R02]=src/PDFStudio.ScannedEdit/ScannedEditPlanner.cs
  [R03]=src/PDFStudio.ScannedEdit/ScannedEditPlanner.cs
  [L01]=src/PDFStudio.LayoutEngine/LineBuilder.cs
  [L02]=src/PDFStudio.LayoutEngine/LineBuilder.cs
  [L03]=src/PDFStudio.LayoutEngine/LineBuilder.cs
  [L04]=src/PDFStudio.LayoutEngine/LayoutEngine.cs
  [L05]=src/PDFStudio.LayoutEngine/ParagraphBuilder.cs
  [L06]=src/PDFStudio.LayoutEngine/ParagraphBuilder.cs
  [L07]=src/PDFStudio.LayoutEngine/HeadingDetector.cs
  [L08]=src/PDFStudio.LayoutEngine/HeaderFooterDetector.cs
  [L09]=src/PDFStudio.LayoutEngine/HeaderFooterDetector.cs
  [L10]=src/PDFStudio.LayoutEngine/TableDetector.cs
  [F01]=src/PDFStudio.Office/WordExporter.cs
  [F02]=src/PDFStudio.Office/WordExporter.cs
  [F03]=src/PDFStudio.Office/WordExporter.cs
  [F04]=src/PDFStudio.Office/WordExporter.cs
  [F05]=src/PDFStudio.Office/WordExporter.cs
  [F06]=src/PDFStudio.Office/WordExporter.cs
  [F07]=src/PDFStudio.Office/WordExporter.cs
  [F08]=src/PDFStudio.Office/WordExporter.cs
  [F09]=src/PDFStudio.LayoutEngine/LayoutEngine.cs
  [K01]=src/PDFStudio.Compression/CompressionAnalyzer.cs
  [K02]=src/PDFStudio.Compression/CompressionAnalyzer.cs
  [K03]=src/PDFStudio.Compression/CompressionProfile.cs
  [K04]=src/PDFStudio.Compression/ImageDeduplicator.cs
  [K05]=src/PDFStudio.Compression/CompressionWriter.cs
  [K06]=src/PDFStudio.Compression/CompressionWriter.cs
  [K07]=src/PDFStudio.Compression/ImageDeduplicator.cs
  [K08]=src/PDFStudio.Compression/CompressionWriter.cs
  [K09]=src/PDFStudio.Compression/CompressionAnalyzer.cs
  [K10]=src/PDFStudio.Compression/CompressionPreview.cs
  [K11]=src/PDFStudio.Compression/CompressionPreview.cs
  [K12]=src/PDFStudio.Compression/CompressionPreview.cs
  [K13]=src/PDFStudio.Compression/CompressionPreview.cs
  [K14]=src/PDFStudio.Compression/CompressionPreview.cs
  [K15]=src/PDFStudio.Compression/CompressionPreview.cs
  [K16]=src/PDFStudio.Compression/CompressionPreview.cs
  [K17]=src/PDFStudio.Compression/CompressionPreview.cs
  [K18]=src/PDFStudio.Compression/CompressionPreview.cs
  [K19]=src/PDFStudio.Compression/ImageStreamSizer.cs
  [K20]=src/PDFStudio.Compression/CompressionOutput.cs
  [K21]=src/PDFStudio.Compression/CompressionOutput.cs
  [K22]=src/PDFStudio.Compression/CompressionReport.cs
  [K23]=src/PDFStudio.Compression/CompressionReport.cs
  [K24]=src/PDFStudio.Compression/CompressionReport.cs
  [K25]=src/PDFStudio.Compression/CompressionProfile.cs
  [K26]=src/PDFStudio.Compression/CompressionReport.cs
  [W01]=src/PDFStudio.Batch/BatchCatalog.cs
  [W02]=src/PDFStudio.Batch/BatchPlanner.cs
  [W03]=src/PDFStudio.Batch/BatchPlanner.cs
  [W04]=src/PDFStudio.Batch/BatchRunner.cs
  [W05]=src/PDFStudio.Batch/BatchRunner.cs
  [W06]=src/PDFStudio.Batch/BatchRunner.cs
  [W07]=src/PDFStudio.Batch/BatchRunner.cs
  [W08]=src/PDFStudio.Batch/BatchCatalog.cs
  [W09]=src/PDFStudio.Batch/BatchCatalog.cs
  [W10]=src/PDFStudio.Batch/BatchCatalog.cs
  [W11]=src/PDFStudio.Batch/BatchRequest.cs
  [W12]=src/PDFStudio.Batch/BatchRequest.cs
  [W13]=src/PDFStudio.Batch/BatchRequest.cs
  [W14]=src/PDFStudio.Batch/BatchOperations.cs
  [W15]=src/PDFStudio.Batch/BatchOperations.cs
  [W16]=src/PDFStudio.Batch/BatchOperations.cs
  [W17]=src/PDFStudio.Batch/BatchPlanner.cs
  [W18]=src/PDFStudio.Batch/BatchPlanner.cs
  [W19]=src/PDFStudio.Batch/BatchModel.cs
  [W20]=src/PDFStudio.Batch/BatchModel.cs
  [W21]=src/PDFStudio.Batch/BatchPauseGate.cs
  [W22]=src/PDFStudio.Batch/BatchPauseGate.cs
  [G01]=src/PDFStudio.Security/PdfPermissions.cs
  [G02]=src/PDFStudio.Security/PdfPermissions.cs
  [G03]=src/PDFStudio.Security/PdfPermissions.cs
  [G04]=src/PDFStudio.Security/PdfProtector.cs
  [G05]=src/PDFStudio.Security/PdfUnprotector.cs
  [G06]=src/PDFStudio.Security/PdfUnprotector.cs
  [G07]=src/PDFStudio.Security/PdfUnprotector.cs
  [G08]=src/PDFStudio.Security/ProtectionStatus.cs
  [G09]=src/PDFStudio.Security/SecretRedactor.cs
  [G10]=src/PDFStudio.Security/SignatureGate.cs
  [G11]=src/PDFStudio.Security/SignatureDetector.cs
  [G12]=src/PDFStudio.Security/PdfPermissions.cs
  [G13]=src/PDFStudio.Security/PdfPermissions.cs
  [G14]=src/PDFStudio.Security/PdfProtector.cs
  [G15]=src/PDFStudio.Security/PdfProtector.cs
  [G16]=src/PDFStudio.Security/ProtectionStatus.cs
  [Q01]=src/PDFStudio.Office/ExcelExporter.cs
  [Q02]=src/PDFStudio.Office/ExcelExporter.cs
  [Q03]=src/PDFStudio.Office/ExcelExporter.cs
  [Q04]=src/PDFStudio.Office/ExcelExporter.cs
  [Q05]=src/PDFStudio.Office/ExcelExporter.cs
  [Q06]=src/PDFStudio.Office/ExcelExporter.cs
  [Q07]=src/PDFStudio.Office/ExcelExporter.cs
  [Q08]=src/PDFStudio.Office/ExcelExporter.cs
  [Q09]=src/PDFStudio.Tables/TableConverter.cs
  [Q10]=src/PDFStudio.Tables/TableConverter.cs
  [R01]=src/PDFStudio.Office/PowerPointExporter.cs
  [R02]=src/PDFStudio.Office/PowerPointExporter.cs
  [R03]=src/PDFStudio.Office/PowerPointExporter.cs
  [R04]=src/PDFStudio.Office/PowerPointExporter.cs
  [R05]=src/PDFStudio.Office/PowerPointExporter.cs
  [R06]=src/PDFStudio.Office/PowerPointExporter.cs
  [R07]=src/PDFStudio.Office/PowerPointExporter.cs
  [R08]=src/PDFStudio.Office/PowerPointExporter.cs
  [R09]=src/PDFStudio.Office/PowerPointExporter.cs
  [R10]=src/PDFStudio.Office/PowerPointExporter.cs
  [R11]=src/PDFStudio.Office/PowerPointExporter.cs
  # S10a — journal, sessao de edicao, janela de coalescing e workspace.
  [J01]=src/PDFStudio.Core/Editing/CommandJournal.cs
  [J02]=src/PDFStudio.Core/Editing/CommandJournal.cs
  [J03]=src/PDFStudio.Core/Editing/CommandJournal.cs
  [J04]=src/PDFStudio.Core/Editing/EditSession.cs
  [J05]=src/PDFStudio.Core/Editing/Workspace.cs
  [J06]=src/PDFStudio.Core/Editing/Commands/EditTextCommand.cs
  [J07]=src/PDFStudio.Core/Editing/Commands/EditTextCommand.cs
  [J08]=src/PDFStudio.Core/Editing/Commands/EditTextCommand.cs
  [J09]=src/PDFStudio.Core/Editing/RecoveryPrompt.cs
  [J10]=src/PDFStudio.Core/Editing/Workspace.cs
  # S11ba — estilo e insercao de texto.
  #
  # Regra 4 do `apply.py`: o id tem de ser unico no dicionario INTEIRO, e o
  # `ARQUIVO` aqui e o outro lado do mesmo contrato — sem a linha, `run.sh`
  # morre em `ARQUIVO[$id]: unbound variable` antes de mutar qualquer coisa
  # (foi exatamente o que a S20a documentou).
  [E01]=src/PDFStudio.Core/Editing/TextEngine.cs
  [E02]=src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs
  [E03]=src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs
  [E04]=src/PDFStudio.Core/Editing/InsertionLayout.cs
  [E05]=src/PDFStudio.Core/Editing/InsertionLayout.cs
  [E06]=src/PDFStudio.Core/Editing/TextEngine.cs
  [E07]=src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs
  # S11da — o planejador de insercao (I01..I04) e o writer (I05).
  [I01]=src/PDFStudio.Core/Editing/TextInsertionPlanner.cs
  [I02]=src/PDFStudio.Core/Editing/TextInsertionPlanner.cs
  [I03]=src/PDFStudio.Core/Editing/TextInsertionPlanner.cs
  [I04]=src/PDFStudio.Core/Editing/TextInsertionPlanner.cs
  [I05]=src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs
  # S20a — o portao da rotacao. Ficaram SEM mapeamento quando a S23a reusou
  # as chaves R01..R03: o mapa so tinha o PowerPointExporter, e `run.sh s20a`
  # morria em `ARQUIVO[$id]: unbound variable` antes de mutar qualquer coisa.
  # Renomeadas para Y01..Y03 em 2026-09-18 (ver a regra 4 em apply.py).
  [Y01]=src/PDFStudio.ScannedEdit/ScannedEditPlanner.cs
  [Y02]=src/PDFStudio.ScannedEdit/ScannedEditPlanner.cs
  [Y03]=src/PDFStudio.ScannedEdit/ScannedEditPlanner.cs
  # S20b — plano de raster (N01..N08) e localizador de modelos (N09..N11).
  [N01]=src/PDFStudio.ScannedEdit/OcrRasterPlan.cs
  [N02]=src/PDFStudio.ScannedEdit/OcrRasterPlan.cs
  [N03]=src/PDFStudio.ScannedEdit/OcrRasterPlan.cs
  [N04]=src/PDFStudio.ScannedEdit/OcrRasterPlan.cs
  [N05]=src/PDFStudio.ScannedEdit/OcrRasterPlan.cs
  [N06]=src/PDFStudio.ScannedEdit/OcrRasterPlan.cs
  [N07]=src/PDFStudio.ScannedEdit/OcrRasterPlan.cs
  [N08]=src/PDFStudio.ScannedEdit/OcrRasterPlan.cs
  [N09]=src/PDFStudio.OCR/OcrModelLocator.cs
  [N10]=src/PDFStudio.OCR/OcrModelLocator.cs
  [N11]=src/PDFStudio.OCR/OcrModelLocator.cs
  # S20b parte 2 — o servico de OCR da pagina (H01..H08).
  [H01]=src/PDFStudio.ScannedEdit/PageOcrService.cs
  [H02]=src/PDFStudio.ScannedEdit/PageOcrService.cs
  [H03]=src/PDFStudio.ScannedEdit/PageOcrService.cs
  [H04]=src/PDFStudio.ScannedEdit/PageOcrService.cs
  [H05]=src/PDFStudio.ScannedEdit/PageOcrService.cs
  [H06]=src/PDFStudio.ScannedEdit/PageOcrService.cs
  [H07]=src/PDFStudio.ScannedEdit/PageOcrService.cs
  [H08]=src/PDFStudio.ScannedEdit/PageOcrService.cs
  # S27a — o servico de triagem e o transporte real (U01..U13).
  [U01]=src/PDFStudio.Analysis/PageTriageService.cs
  [U02]=src/PDFStudio.Analysis/PageTriageService.cs
  [U03]=src/PDFStudio.Analysis/PageTriageService.cs
  [U04]=src/PDFStudio.Analysis/PageTriageService.cs
  [U05]=src/PDFStudio.Analysis/PageTriageService.cs
  [U06]=src/PDFStudio.Analysis/PageTriageService.cs
  [U07]=src/PDFStudio.Analysis/PageTriageService.cs
  [U08]=src/PDFStudio.Analysis/PageTriageService.cs
  [U09]=src/PDFStudio.Analysis/PageTriageService.cs
  [U10]=src/PDFStudio.Analysis/PageTriageService.cs
  [U11]=src/PDFStudio.Analysis/PageTriageService.cs
  [U12]=src/PDFStudio.Analysis/PageTriageService.cs
  [U13]=src/PDFStudio.Analysis/PageTriageService.cs
  # S20c — sessao (C21..C24), store (C25..C32), writer (C33).
  [C21]=src/PDFStudio.ScannedEdit/ScannedEditSession.cs
  [C22]=src/PDFStudio.ScannedEdit/ScannedEditSession.cs
  [C23]=src/PDFStudio.ScannedEdit/ScannedEditSession.cs
  [C24]=src/PDFStudio.ScannedEdit/ScannedEditSession.cs
  [C25]=src/PDFStudio.ScannedEdit/ScannedEditStore.cs
  [C26]=src/PDFStudio.ScannedEdit/ScannedEditStore.cs
  [C27]=src/PDFStudio.ScannedEdit/ScannedEditStore.cs
  [C28]=src/PDFStudio.ScannedEdit/ScannedEditStore.cs
  [C29]=src/PDFStudio.ScannedEdit/ScannedEditStore.cs
  [C30]=src/PDFStudio.ScannedEdit/ScannedEditStore.cs
  [C31]=src/PDFStudio.ScannedEdit/ScannedEditStore.cs
  [C32]=src/PDFStudio.ScannedEdit/ScannedEditStore.cs
  [C33]=src/PDFStudio.ScannedEdit/ScannedEditWriter.cs
  # S20d - parser (C34/C35) e a fronteira das opcoes na sessao (C36).
  [C34]=src/PDFStudio.ScannedEdit/ScannedEditOptionsParser.cs
  [C35]=src/PDFStudio.ScannedEdit/ScannedEditOptionsParser.cs
  [C36]=src/PDFStudio.ScannedEdit/ScannedEditSession.cs
  # S26b - copia editavel oferecida na abertura (SuporteDeGravacao,
  # EditableCopyPreparer, QpdfTool e a delegacao no IncrementalPatchWriter).
  [S01]=src/PDFStudio.Core/Editing/SuporteDeGravacao.cs
  [S02]=src/PDFStudio.Core/Editing/SuporteDeGravacao.cs
  [S03]=src/PDFStudio.Core/Editing/SuporteDeGravacao.cs
  [S04]=src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs
  [S05]=src/PDFStudio.Core/Editing/EditableCopyPreparer.cs
  [S06]=src/PDFStudio.Core/Editing/EditableCopyPreparer.cs
  [S07]=src/PDFStudio.Core/Editing/EditableCopyPreparer.cs
  [S08]=src/PDFStudio.Core/Editing/EditableCopyPreparer.cs
  [S09]=src/PDFStudio.Core/Editing/EditableCopyPreparer.cs
  [S10]=src/PDFStudio.Core/Editing/QpdfTool.cs
)

TMP="/tmp/$SESSION"
echo "== sessao $SESSION · ids: $IDS =="

# ------------------------------------------- build escopado (contrato 6b) --
#
# O build por mutante era a SOLUTION inteira (PDFStudioLocal.slnx), que inclui
# UI e App — net10.0-windows com XAML — que NENHUM teste de unidade carrega.
# O build escopado compila o CSProj DE TESTE: o MSBuild constroi a closure
# completa dos ProjectReference (o grafo inteiro que o teste pode carregar) e
# REFRESH as DLLs copiadas para o bin do teste.
#
# ARMADILHA EVITADA: escopar MENOS que isso (so o csproj do arquivo mutado)
# parece mais rapido e e ERRADO — `dotnet test --no-build` roda das COPIAS no
# bin do projeto de teste; DLL referenciada velha significa que o mutante
# nunca chega ao teste e TODOS os mutantes "sobrevivem" com o fonte mutado no
# disco (a mesma familia da armadilha do mtime da S14b, agora via copia).
#
# Fora do grafo (hoje: PDFStudio.UI e PDFStudio.App, o caso C10 da S10): nao
# sao compilados nem checados neste modo. Mutante la sempre SOBREVIVE — o
# MESMO resultado do build completo (nenhum teste o carrega); o que se perde
# e so a checagem de compilacao, que nenhuma sessao usa para mutante de UI.
#
# MUT_BUILD_COMPLETO=1 devolve o build da solution inteira (comparacao A/B).
if [ "${MUT_BUILD_COMPLETO:-0}" = "1" ]; then
  ALVO_BUILD="PDFStudioLocal.slnx"
else
  ALVO_BUILD="tests/unit/PDFStudio.Tests.Unit/PDFStudio.Tests.Unit.csproj"
fi

echo "== build escopado: $ALVO_BUILD (MUT_BUILD_COMPLETO=${MUT_BUILD_COMPLETO:-0}) =="

# ---------------------------------------------------- preflight da arvore --
#
# ARMADILHA MEDIDA (S14d): um run ANTERIOR morto no meio deixa a arvore mutada.
# Este script nao conferia isso, e o estrago passou por dois canais silenciosos:
#   (1) o `md5 antes` era tirado de uma arvore JA SUJA, entao o `md5 depois`
#       batia e o run imprimia "RESTAURACAO: identica" — sobre uma arvore mutada;
#   (2) o `apply.py` do id seguinte nao achava a ancora (a mutacao anterior tinha
#       mexido no MESMO trecho) e o id saia como ANCORA-INVALIDA, culpando a
#       ancora por um estrago que era de outro run.
# `state.py` fecha os dois: nenhum id comeca se o sitio dele nao estiver ORIGINAL.
if ! "$PY" artifacts/mut/state.py $IDS > "$TMP-preflight.txt" 2>&1; then
  echo "ARVORE SUJA — o run nao comeca (sitio que nao esta ORIGINAL):"
  grep -v ": ORIGINAL" "$TMP-preflight.txt" | sed 's/^/    /'
  echo "    restaure o arquivo listado antes de medir."
  exit 3
fi
echo "preflight: os $(echo $IDS | wc -w) sitio(s) estao ORIGINAL"

echo "== md5 antes =="
md5sum $(for id in $IDS; do echo "${ARQUIVO[$id]}"; done | sort -u) | sort -u > "$TMP-md5-antes.txt"
cat "$TMP-md5-antes.txt"

# Timing da rodada (ideia da re-medida do leg s26, 2026-09-19): toda rodada
# nasce com o custo medido - por id (build + teste + restauracao) e total -
# porque "22/22 sem tempo" impediu medir a economia do build escopado contra
# o baseline real (a rodada original do s26 nao registrou duracao).
T_INICIO=$(date +%s)
for id in $IDS; do
  f="${ARQUIVO[$id]}"
  cp "$f" "$f.mutbak"
  T_ID=$(date +%s)

  if ! "$PY" artifacts/mut/apply.py "$id"; then
    # `apply.py` distingue ANCORA-NAO-ENCONTRADA de ANCORA-AMBIGUA, e a linha
    # dele fica impressa acima. O rotulo aqui e generico de proposito: o que
    # importa e que o id nao foi medido.
    echo "RESULTADO $id: ANCORA-INVALIDA (motivo na linha acima)"
    mv "$f.mutbak" "$f"
    touch "$f"
    continue
  fi

  if ! dotnetw build "$ALVO_BUILD" -c Release -warnaserror > "$TMP-build.txt" 2>&1; then
    echo "RESULTADO $id: NAO-COMPILOU (mutacao invalida, nao serve)"
    grep -m2 "error" "$TMP-build.txt" | sed 's/^/    /'
    mv "$f.mutbak" "$f"
    touch "$f"
    continue
  fi

  dotnetw test -c Release --no-build --filter "$FILTER" > "$TMP-test.txt" 2>&1
  testexit=$?
  falhas=$(grep -oE "Com falha: +[0-9]+" "$TMP-test.txt" | tail -1 | grep -oE "[0-9]+")
  # ARMADILHA MEDIDA (S14d): a classe `[A-Za-z]*Tests` NAO casa
  # `S14dInsertedBlockTests` — o `14` e digito. Com ela, `nomes` saia vazio em
  # TODO resultado e o relatorio imprimia "PEGA por 5 teste(s) -> " sem dizer
  # QUAIS. Um nome vazio nao e cosmetico: e o que permite conferir se quem pegou
  # a mutacao foi o teste que a sessao diz que mede, ou um vizinho por acidente.
  nomes=$(grep -oE "PDFStudio\.Tests\.Unit\.[A-Za-z0-9_.]*Tests\.[A-Za-z0-9_]+" "$TMP-test.txt" | sort -u | sed 's/^.*\.//' | tr '\n' ' ')

  # ARMADILHA MEDIDA (S18, mutacao B03): quando o mutante derruba o host de
  # teste (ex.: access violation por usar um Mat ja disposto), a execucao e
  # ANULADA e NAO existe linha "Com falha:" na saida. Parseando apenas isso, o
  # relatorio dizia SOBREVIVEU exatamente para o bug mais grave — um falso
  # negativo pior que nao ter mutacao. Host caido e mutacao letal.
  abortado=$(grep -cE "Execução de Teste Anulada|Execu..o de Teste Anulada|Test Run Aborted|The active test run was aborted" "$TMP-test.txt")

  if [ "${falhas:-0}" != "0" ]; then
    echo "RESULTADO $id: PEGA por $falhas teste(s) -> $nomes"
  elif [ "${abortado:-0}" != "0" ] || [ "$testexit" != "0" ]; then
    echo "RESULTADO $id: PEGA (host de teste derrubado — mutacao letal, NAO e sobrevivente)"
  else
    echo "RESULTADO $id: SOBREVIVEU (nenhum teste ficou vermelho!)"
  fi

  echo "TEMPO $id: $(( $(date +%s) - T_ID ))s (mutacao + build + teste + restauracao)"

  mv "$f.mutbak" "$f"
  touch "$f"
done

T_FIM=$(date +%s)
N_IDS=$(echo $IDS | wc -w)
echo "== tempo =="
echo "TEMPO total: $((T_FIM - T_INICIO))s para $N_IDS mutante(s) (media $(( (T_FIM - T_INICIO) / N_IDS ))s/mutante)"

echo "== md5 depois =="
md5sum $(for id in $IDS; do echo "${ARQUIVO[$id]}"; done | sort -u) | sort -u > "$TMP-md5-depois.txt"
cat "$TMP-md5-depois.txt"

if diff -q "$TMP-md5-antes.txt" "$TMP-md5-depois.txt" >/dev/null; then
  echo "RESTAURACAO: identica (nenhum byte mudou)"
else
  echo "RESTAURACAO: DIVERGENTE — conferir!"
fi

# md5 igual prova o FONTE. Nao prova o BINARIO: se o mtime voltar para tras, o
# MSBuild nao recompila e a suite segue rodando a mutacao. A unica prova de que a
# restauracao vale e reconstruir do zero e rodar a suite inteira.
# SKIP_FINAL=1: fatiamento da rodada (ambiente sem processo de fundo).
# A fatia ULTIMA roda sem o flag e prova a arvore restaurada do zero.
if [ "${SKIP_FINAL:-0}" != "1" ]; then
echo "== verificacao final: build --no-incremental + suite completa =="
if dotnetw build PDFStudioLocal.slnx -c Release -warnaserror --no-incremental > "$TMP-build-final.txt" 2>&1; then
  echo "build final: 0 erro(s)"
else
  echo "build final: FALHOU"
  grep -m3 "error" "$TMP-build-final.txt" | sed 's/^/    /'
fi

dotnetw test -c Release --no-build > "$TMP-test-final.txt" 2>&1
grep -E "Com falha!|Aprovado:" "$TMP-test-final.txt" | tail -1
fi
