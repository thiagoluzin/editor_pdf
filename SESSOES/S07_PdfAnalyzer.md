# S07 — PdfAnalyzer: extração de objetos

**Fase 2 · Tamanho: M · Depende de: S03 · Risco: médio**

## Objetivo

Transformar cada página em objetos internos do Document Model. **Base para tudo que vem
depois — esta é a sessão que mais vale revisar.**

## Tarefas

1. `PDFStudio.DocumentModel`: classes puras (sem dependência externa):
   `PdfDocumentModel`, `PageModel`, `TextObject`, `ImageObject`, `VectorPath`,
   `FontInfo`, `PageResources`.
2. `TextObject` **deve** conter (ver PLANO §5.1):
   `Id`, `PageIndex`, `BoundingBox` (pontos PDF), `TransformMatrix`, `OriginalText`,
   `CurrentText`, `Font`, `FontSize`, `FontWeight`, `FontStyle`, `FillColor`,
   `StrokeColor`, `LetterSpacing`, `WordSpacing`, `LineSpacing`, `TextAlignment`,
   `SourceStreamId`, `OperatorRange`, `ResourceName`, `Encoding`, `TextRenderMode`,
   `HorizScale`, `Rise`, `WritingMode`, `Confidence`.
3. `PDFStudio.Analysis`: `IPdfAnalyzer.Analyze(path)` → `PdfDocumentModel`, usando PdfPig:
   - varrer content streams, agrupar operadores de texto em blocos;
   - resolver fonte de cada bloco (`/F1` → `FontInfo`: nome, subset?, embutida?, encoding,
     flags bold/italic, tipo);
   - detectar imagens (`XObject` `/Image`) com caixa e filtro;
   - registrar paths vetoriais relevantes.
4. Tratar explicitamente: `Tj`, `TJ`, `'`, `"`, `Td/TD/Tm/TL/Tc/Tw/Tz/Ts/Tr`,
   `cm` (transformação), `BT/ET`, `gs`, **`Do`** (XObject), `BI/ID/EI` (imagem inline).
5. Nunca lançar exceção por causa de um objeto estranho: isolar, logar, marcar
   `Confidence = 0` e continuar.

## Armadilhas que derrubam analyzers ingênuos

A especificação original da S07 não listava estas — e elas são a diferença entre
"funciona nos meus 4 PDFs de teste" e "funciona em PDF de verdade":

1. **`Do` (Form XObject) — a mais importante.** Boa parte dos PDFs de Word, Excel e
   ERP desenha o conteúdo **dentro de Form XObjects**, e a página só faz `Do`.
   Quem não recursar neles não acha **nenhum** texto nesses arquivos.
   É preciso: entrar no stream do XObject, aplicar a CTM corrente concatenada com a
   matriz do `Do`, e resolver os recursos do próprio XObject (`/Resources` dele,
   não os da página).
2. **Múltiplos content streams.** `/Contents` pode ser um array. Concatenar na ordem.
3. **Fontes Type3** (glifos desenhados por procedimentos): não dá para extrair texto
   por CMap. Marcar como `VECTOR`/`Confidence = 0` e não quebrar.
4. **Standard-14 não embutidas** (Helvetica, Times): sem fonte no arquivo. Resolver
   pelo nome; `/Encoding` pode vir de `/Encoding` ou de `/ToUnicode` ausente.
5. **CID / `Identity-H` com CMap custom**: sem `/ToUnicode` o texto sai como lixo.
   Detectar e marcar confiança baixa em vez de devolver bytes crus como se fossem texto.
6. **Text render mode 3 (invisível) e 7 (clipping)**: é texto real (muito usado em
   OCR layer e em texto "fantasma"). Não descartar, nem tratar como visível na UI.
7. **Recursos herdados**: `/Resources` pode estar no dicionário da página **ou** ser
   herdado de `/Pages`. Resolver a cadeia antes de decidir que a fonte não existe.

## Definição de pronto — complemento (além dos itens abaixo)

- [ ] **PDF com Form XObject**: o texto dentro do XObject é encontrado e posicionado
      corretamente (não basta não quebrar)
- [ ] PDF com `/Contents` em array: todos os streams são lidos
- [ ] Fonte Type3: não derruba; objeto marcado com confiança 0 e motivo
- [ ] `Identity-H` sem `/ToUnicode`: marcado como baixa confiança, sem devolver lixo
- [ ] Texto com `Tr 3` (invisível) é detectado e sinalizado

> Sem corpus real estes itens não podem ser verificados de verdade.
> Se o `tests/corpus/pdf/` ainda tiver só os 4 PDFs sintéticos quando a S07 abrir,
> **pare e me chame** — a sessão não tem como provar o que promete.

## Definição de pronto

- [ ] Para cada PDF do corpus, os `TextObject` extraídos têm texto e bounding box corretos
      (conferência visual: exportar JSON + sobreposição nos PNGs de `artifacts/`)
- [ ] Fontes identificadoas corretamente, incluindo subset (`ABCDEE+ArialMT`)
- [ ] `Identity-H` e WinAnsi aparecem corretamente em `Encoding`
- [ ] Nenhum PDF do corpus derruba o analyzer
- [ ] Teste: contagem de blocos e texto de um PDF conhecido (golden JSON)

## Pré-requisito da S07

O ideal (bloqueante na primeira redação) era ter em `tests/corpus/pdf/`:
1 PDF do Word, 1 do Excel, 1 impresso pelo Chrome, 1 boleto/relatório de ERP,
1 scan, 1 foto de celular, 1 com tabela, 1 com subset de fonte, 1 assinado, 1 PDF/A.

**Decisão da revisão (2026-09-14): a S07 está liberada para rodar.** O corpus
sintético `hard-01..10` cobre, com medição e valores esperados, todas as
armadilhas estruturais que o analyzer tem que tratar — que era a razão real do
bloqueio. O corpus real continua **obrigatório antes da S12** (patch writer),
onde as idiossincrasias de produtor é que quebram.

### Estado atual do corpus (2026-09-14)

`tests/corpus/pdf/` tem 14 PDFs:

- `sample-01..04` (basico, gerados por `tools/make-sample-pdfs.ps1`)
- `hard-01..10` (sinteticos, gerados por `tools/make-hard-samples.ps1`) —
  cobrem os itens do "Definição de pronto — complemento" acima (Form XObject,
  /Contents em array, Type3, Identity-H sem /ToUnicode, Tr 3/7, TJ+kerning+Tz,
  recursos herdados, imagem inline + XObject, Standard-14 + subset, rotação + Tm).
  - Valores esperados medidos (tinta, pixels escuros, contagem de palavras):
    ver `tests/corpus/pdf/README.md`, tabela "Medição atual".
  - **Pegadinha medida em `hard-04`**: PdfPig devolve os bytes crus
    (`"\x01\x02\x03\x04"`) como se fossem texto — o proprio extrator nao
    detecta Identity-H. A S07 precisa marcar `Confidence = 0` e nao devolver
    esses bytes.
  - **Correcao de 2026-09-14 (durante a execucao) — a pegadinha do `hard-10`
    nao existe.** Uma versao anterior deste arquivo dizia que o `Tm` rotacionado
    faz o PdfPig devolver as letras em ordem inversa ("m T r o p o d a...").
    Medido com o probe: `page.Letters` agrupadas por `TextSequence` vem **na
    ordem correta**, e a `x` da baseline cresce monotonicamente
    (`400 411 421 430 435 445 450 460 ... 547,1`). O que degrada em pagina
    rotacionada e `page.GetWords()`, que devolve uma palavra por letra — defeito
    ja registrado em `PENDENCIAS.md` desde a S06. **Decisao tomada: respeitar a
    transformacao, sem normalizar.** O analyzer agrupa letras por operador
    (`Letter.TextSequence`), nao por `GetWords()`, entao o texto ja sai correto;
    normalizar seria inventar um problema. Guarda de regressao:
    `PdfAnalyzerTrapTests.Hard10_RotacaoComXObject` (exige a string exata e
    `TransformMatrix.B != 0`).
  - **Pegadinha medida em `hard-03`**: `AB` sai pelo **nome de glifo** (AGL),
    nao por `/ToUnicode`. Mesma decisao do `hard-04`: nao confiar no extrator.
  - **Pegadinha medida em `hard-05`**: PdfPig extrai tambem o texto com `Tr 3`
    (invisivel). A S07 tem que marcar `Tr 3` e `Tr 7` explicitamente — nao
    tratar como texto normal.

**Correcao de 2026-09-14 — achado falso removido.** Uma versão anterior deste
arquivo dizia que "o PDFium desenha o Form XObject mas não renderiza o texto
dentro dele". **É falso.** O gerador não voltava o preenchimento para preto
depois do retângulo de fundo, e em modo de render 0 o `rg` também é a cor do
texto — o texto estava invisível (mesma cor do fundo), não ausente. Corrigido
em `make-hard-samples.ps1`; o PDFium renderiza o texto do XObject normalmente.
Nenhuma decisão de arquitetura deve ser tomada a partir daquela afirmação.

O corpus real continua **necessário** (não bloqueia S07, bloqueia S12):
Word/Excel/Chrome produzem Form XObjects com combinacoes de recursos que nenhum
sintetico replica fielmente (fontes embutidas, aninhamento de XObjects, imagens
mascaradas).

## Não fazer

- Nenhuma UI.
- Nenhuma edição.
- Não classificar página ainda (S08).

## Commit

`git commit -m "S07: PdfAnalyzer — modelo de objetos e extração"`
