> **Atualização 11/10/2026:** consulte a seção final do candidato 1.0.4 e [o relatório vigente](ENTREGA_CANDIDATO_1.0.4_2026-10-11.md). Os registros anteriores preservam o histórico.

# Pendências

Dívida técnica e itens adiados **registrados por sessões de execução**.
Revisor deve cobrar resolução antes do fim de cada fase.

Formato:

```
## SXX — item
O que: 
Por que foi adiado:
Risco se não resolver:
```

---

## S04 — PDFium não é thread-safe: gate global por processo

**O que:** todo acesso ao PDFium passa por `PdfiumLibrary.Gate`
(`SemaphoreSlim(1,1)` estático). Não existe pool de handles `FPDF_DOCUMENT`.

**Por que:** a ressalva R1 da revisão S01–S03 mandava decidir entre (a) pool de
handles com render paralelo e (b) fila serializada. A opção (a) **não existe**:
foi medida e derruba o processo.

- 4 documentos × 4 threads (200 renders cada): `0xC0000005` dentro de
  `FPDF_RenderPageBitmap`.
- 2 documentos × 2 threads (400 cada): idem.
- 1 documento × 4 threads (com lock por documento): OK.
- 1 documento × 1 thread: OK.

Ou seja: o lock por `FPDF_DOCUMENT` não protege — o estado compartilhado
(cache de fontes, módulos internos) é global ao processo.

**Decisão tomada:** opção (b). Um handle por documento + um gate por processo.
Custo medido: **200 páginas A4 em 294 ms (1,47 ms/página)**, 0,1 MB de delta de
memória. Cabe na rolagem fluida com pré-render de margem.
Guarda de regressão: `PageRenderTests.DoisDocumentosEmParalelo_NaoDevemDerrubarOProcesso`.

**Risco se não resolver:** qualquer sessão futura que abrir um segundo
`IPdfDocument` e renderizar em paralelo (S05 miniaturas, S16 merge, S19 OCR,
S24 compressão) derruba o aplicativo com falha de segmentação — sem stack
gerenciada, sem log, sem chance de diagnóstico. **Toda sessão que tocar em
PDFium precisa passar pelo gate.**

---

## S04/S05 — `PageBitmapCache` não era thread-safe (RESOLVIDA na S05a, 2026-09-18)

**Como apareceu:** não foi por leitura de código — foi lendo o **log do
aplicativo** (`%LOCALAPPDATA%\PDFStudioLocal\logs`) durante a verificação do
instalador da S26. O log tem **28 ocorrências em quatro dias**:

| log | ocorrências |
|---|---|
| `pdfstudio-20260914.log` | 14 |
| `pdfstudio-20260915.log` | 8 |
| `pdfstudio-20260916.log` | 5 |
| `pdfstudio-20260918.log` | 1 |

O frame é **sempre o mesmo** — e atravessou revisões do arquivo (linha 80 numa
versão anterior, linha 85 na atual):

```
System.InvalidOperationException: Operations that change non-concurrent
collections must have exclusive access. A concurrent update was performed on
this collection and corrupted its state.
   at System.Collections.Generic.Dictionary`2.set_Item(...)
   at PDFStudio.UI.Viewing.PageBitmapCache.Put(Int32, Double, BitmapSource)
        src/PDFStudio.UI/Viewing/PageBitmapCache.cs:line 85
   at PDFStudio.UI.Viewing.PdfViewerViewModel.RenderAsync(Int32)
        src/PDFStudio.UI/Viewing/PdfViewerViewModel.cs:line 3505
```

**Causa raiz (lida no código, não suposta):** `PageBitmapCache` não tem
sincronização **nenhuma** — `_index` (`Dictionary`), `_lru` (`LinkedList`) e
`_currentBytes` são mutados sem lock em `TryGet`/`Put`/`Clear`/`Trim`.

E a concorrência **não é acidental, é por projeto**:

```csharp
private const int MaxConcurrentRenders = 4;                 // linha 58

while (_activeRenders < MaxConcurrentRenders && TryDequeueWanted(out var page))
{
    _activeRenders++;
    _ = RenderAsync(page);        // linha 3462 — fire-and-forget
}
```

Até **quatro** `RenderAsync` em voo ao mesmo tempo. E `RenderAsync` **não está
no thread de UI** quando escreve: `await _renderService.RenderAsync(...)
.ConfigureAwait(false)` devolve a continuação para uma thread do pool, e
`_cache.Put(...)` (linha 3505) acontece **antes** do `_dispatcher.InvokeAsync` —
só a atualização de tela é marshalada; o acesso ao cache ficou de fora. Somando
o `_cache.Clear()` do fechamento do documento correndo com um render em voo,
temos mutação concorrente do mesmo `Dictionary` por vários caminhos.

**Por que passou despercebido:** a exceção é **engolida e logada**; o efeito
visível é só uma página que não aparece, que se atribui a lentidão. A corrupção
de estado interno do `Dictionary` também é um modo de falha conhecido por
**laço infinito**, não só por exceção — ou seja, o pior caso não é o que está no
log.

**Resolvido na S05a** (`SESSOES/S05a_Cache_Thread_Safe.md`): um `lock` privado
(`_sync`) envolvendo `TryGet`, `Put`, `Clear` e as leituras de `Count`/
`CurrentBytes`; `Trim` continua privado e roda com o lock tomado (documentado no
próprio método, para quem ler não supor o contrário). Nada mais mudou — mesma
política de LRU, mesmo orçamento.

**Prova: harness de corrida, antes × depois** (`artifacts/cache-race/`, não
versionado — 4 threads martelando a classe **real**, como fazem os
`MaxConcurrentRenders = 4` do visualizador):

| | antes do lock | depois do lock |
|---|---|---|
| operações que completaram em 6 s | **89** | **6 024 796** |
| exceções | **1002** (teto da coleta) | **0** |
| modos de falha | **4** | 0 |
| `Count` no fim (teto: 64) | **3787** | dentro do teto |
| corrupção persiste após parar? | **sim** | não |
| exit code | 1 | 0 |

Os quatro modos de falha medidos antes: `IndexOutOfRangeException`,
`NullReferenceException`, a `InvalidOperationException` de coleção concorrente, e
**`InvalidOperationException: The LinkedList node does not belong to current
LinkedList`** — ou seja, o `_lru` corrompia junto com o `_index`.

**O achado que o log escondia:** com o `Count` em **3787** contra um teto de 64, a
expulsão LRU **parava de funcionar**. Como a razão de existir da classe é o teto
de memória ("40 páginas a 200% são ~560 MB"), o efeito real não era "uma página
que não aparece": era **crescimento de memória sem limite**. E a corrupção
**sobrevivia** à concorrência — o cache ficava envenenado pelo resto da sessão,
ao ponto de um `Put` single-thread derrubar depois.

**Correção de rota honesta:** a primeira versão desta nota sugeria "um teste com
dois threads, a classe é pura". **Estava errada** — `PageBitmapCache` depende de
`BitmapSource` e mora em `PDFStudio.UI` (`net10.0-windows`), que a suíte
(`net10.0`) **não referencia**. Logo não havia onde um teste ou mutante morar; a
prova teve de ser um harness de corrida em `artifacts/`, e é por isso que a S05a
não tem mutação. Fica registrado para não parecer esquecimento.

---

## S04 — `FPDF_DestroyLibrary` nunca é chamado

Registrado na revisão S01–S03 como R6. A biblioteca vive pelo processo.
Aceitável em app desktop; registrar aqui para não esquecer se um dia houver
hosting em teste de longa duração.

---

## S06 — Corpus versionado ainda pequeno

**O que:** `tests/corpus/pdf/` tem só 4 PDFs pequenos (texto, 3 páginas,
rotacionado, protegido por senha). O briefing da revisão S01–S03 pediu para
o corpus ganhar representações reais antes da S07: Word, Excel, Chrome,
ERP, scan, foto, tabela, font subset, assinado, PDF/A.

**Por que foi adiado:** não é escopo de nenhuma das três sessões
executadas (S04–S06). Gerar/recolher PDFs reais exige decisão do usuário
sobre quais amostras representam o uso real do editor.

**Atualização 2026-09-14 (Parte 3):** adicionadas 10 amostras sintéticas
difíceis em `tests/corpus/pdf/hard-*.pdf` via `tools/make-hard-samples.ps1`,
cobrindo as armadilhas estruturais listadas em `S07_PdfAnalyzer.md`
(Form XObject, /Contents array, Type3, Identity-H, Tr 3/7, tabela com
TJ/Tz/Ts, recursos herdados, imagem inline + XObject, Standard-14 + subset,
rotação + Tm). Cada uma validada com `qpdf --check` (0 warnings), PDFium
(abrir + renderizar) e PdfPig 0.1.16 (extrair palavras).

**Achados de medição** (registrados no README do corpus e na S07):
- `hard-04`: PdfPig devolve `"\x01\x02\x03\x04"` como se fosse texto quando
  o CID é Identity-H sem /ToUnicode. A S07 não pode confiar no extrator
  existente.
- `hard-10`: `Tm` rotacionado faz o PdfPig devolver letras em ordem
  inversa. Decisão de design para a S07.

**Correção de 2026-09-14 (revisão, antes da S07 abrir):** o gerador escrevia
um retângulo de fundo com `rg` e não voltava o preenchimento para preto antes
do `BT`. Em modo de render 0 o `rg` também é a cor do texto, então quatro
amostras (`hard-01`, `hard-02`, `hard-06`, `hard-10`) tinham texto invisível
— inclusive **as 5 linhas da tabela do `hard-06`**. O texto estava no arquivo
e o PdfPig o encontrava; só não aparecia no render.

Isso gerou um **achado falso** que chegou a ser registrado aqui e na S07
("PDFium não renderiza texto de Form XObject"). É falso: com a cor corrigida,
o PDFium renderiza o texto do XObject normalmente (1,96% de pixels escuros
dentro do retângulo do XObject, medido por `Hard01_TextoDentroDoFormXObjectEstaVisivel`).
A afirmação foi removida da S07 e do README do corpus.

Lição aplicada: o teste `HardCorpusSamplesTests` agora mede **tinta escura**
(`DarkRatio`) e falha com página em branco — antes só verificava "abre sem
crash" e passava com tudo invisível.

**Risco se não resolver:** a S07 (anotações/seleção nativa) e a S11
(edição de texto) vão ser medidas apenas com PDFs sintéticos do
`LargePdfFactory`, e podem aparecer regressões tardias quando o corpus
real chegar. Medir mais cedo é mais barato.

---

## S07 — Corpos para OpenCvSharp e ONNX Runtime (S11, S19)

Mesma situação do item anterior, mas para os modelos e imagens que S11/S19
vão precisar. Quando alguém abrir essas sessões, resolver junto.

---

## S06 — PdfPig `Letter.BoundingBox` impreciso em páginas rotacionadas

**O que:** o PdfPig devolve `Letter.StartBaseLine` exato (rotacionado) mas
`Letter.BoundingBox` ancorado de forma estranha em páginas com `/Rotate`:
a largura/altura fica como se não houvesse rotação. Resultado:
`page.GetWords()` agrupa cada letra como palavra separada (de 18 → 127
palavras em uma A4 rotacionada 90°).

**Solução atual (S06):** o `PdfPigTextExtractor` desfaz a rotação nos
pontos exatos da baseline usando `PageGeometry.ToPoints`, agrupa palavras
no espaço sem rotação e devolve caixas no MediaBox com
`PageWidthPt`/`PageHeightPt`/`Rotation`. Resultado: 18 palavras nas quatro
rotações, 12/12 caixas sobre tinta renderizada
(`HighlightAlignmentTests`).

**Risco se não resolver:** se o PdfPig um dia corrigir a inconsistência
do bounding box (já existe issue aberta upstream), o caminho atual
continua funcionando porque se baseia em pontos exatos. Mas é uma
dependência não-óbvia que vale registrar.

---

## S07 — `ModelBounds` duplica `Core.Pdf.PdfRect` (unificar em S08/S09)

**O que:** existem duas estruturas de retângulo no projeto:
`PDFStudio.Core.Pdf.PdfRect` (usada pelo viewer desde a S03) e
`PDFStudio.DocumentModel.ModelBounds` (criada na S07). Não há conversão entre
elas — quem precisa das duas converte à mão.

**Por que foi adiado:** `PDFStudio.Core` referencia `PDFStudio.DocumentModel`,
logo `DocumentModel` **não pode** referenciar `Core`; usar `PdfRect` no modelo
criaria um ciclo de projetos. Unificar exige decidir qual das duas é a canônica
e mover a escolhida para baixo na hierarquia — decisão de arquitetura, não de
sessão.

**Atenção — as duas não são iguais.** Têm a mesma forma (`Left`, `Bottom`,
`Width`, `Height`), mas convenções de Y diferentes. Confundir as duas produz
caixa espelhada verticalmente, que é exatamente o tipo de bug que só aparece no
overlay. `ModelBounds` documenta a diferença no próprio arquivo (remarks) e usa
`ToString` em cultura invariante para o golden não quebrar.

**Risco se não resolver:** cada sessão nova (S09 overlay, S13 pixel diff, S21
layout) escolhe uma das duas por conta própria e a conversão vira ponto de bug
recorrente. A S09 é a primeira que encosta nas duas ao mesmo tempo.

---

## S07 — Corpus não exercita fonte embutida (`/FontFile`)

**O que:** `FontInfo.IsEmbedded` e `FontInfo.EmbeddedFileKey` estão
implementados (`FindEmbeddedFileKey` procura `FontFile` / `FontFile2` /
`FontFile3`, inclusive via `/DescendantFonts`), mas **nenhum PDF do corpus tem
fonte embutida**: o gerador de `hard-09` cria as fontes de propósito sem
`/FontFile` ("o ponto aqui e exercitar resolucao de fonte, nao parsing de
FontFile"). Na medição, `ABCDEE+ArialMT` sai com `subset = true` e
`embedded = false` — que é a **leitura correta** do dicionário (tem prefixo de
subset, não tem descritor com arquivo), mas não prova o caminho positivo.

**Por que foi adiado:** exige PDF real com fonte embutida (Word/Chrome). Por
decisão do usuário, o corpus real não entrou nesta sessão — a S07 foi liberada
para rodar com o corpus sintético `hard-01..10`.

**Risco se não resolver:** a S12 (patch writer) e a S14 (reconstrução de fonte)
decidem se podem reescrever texto com a mesma fonte exatamente por `IsEmbedded`.
Um erro aqui só aparece com arquivo real — e já na fase de edição, que é a mais
cara. Este item está coberto pelo pré-requisito "corpus real antes da S12".

---

## S07 — Imagem: nome do recurso correlacionado por ordem

**O que:** o PdfPig entrega caixa, dimensões e filtro das imagens mas **não** o
nome do recurso. O `PdfAnalyzer` correlaciona `page.GetImages()` com os
operadores `Do`/`BI` encontrados na varredura **por ordem**, e só quando as duas
listas têm o mesmo tamanho; se divergirem, a imagem fica com
`ResourceName = null`.

**Por que foi aceito assim:** apontar o nome **errado** é pior que não apontar
nenhum — a S14b substituiria a imagem errada. Sem nome, a S14b casa por
geometria, que é o fallback seguro.

**Risco se não resolver:** em PDF com muitas imagens repetidas, ou com imagem
dentro de Form XObject que não foi percorrido, a correlação por ordem pode
falhar e a S14b perde o atalho do nome. Medido no `hard-08`: 2 imagens e 2
operadores, correlação OK (`p0/i0` → `Im1`, `p0/i1` → inline).

---

## S07 — Abrir PDF criptografado com senha não está implementado (escopo da S25)

**O que:** `sample-04-protegido.pdf` é detectado e devolvido como
`IsEncrypted = true`, com modelo vazio e diagnóstico `documento-criptografado`.
Não há caminho para abrir com senha.

**Por que foi adiado:** abrir com senha é escopo explícito da S25 (segurança).

**Risco se não resolver:** nenhum para S08/S09 — o analyzer se declara
criptografado em vez de devolver modelo vazio silenciosamente. Vira limitação
real só quando a S25 chegar.

---

## S08 — Corpus real continua com 0 arquivos (bloqueia a S12)

**O que:** o corpus ganhou as 5 amostras que faltavam para a classificação ter um
caso por classe (`hard-11..15`, uma para SCANNED/VECTOR/FORM/TABLE_HEAVY/MIXED),
mas continua **sem nenhum PDF real** — nem Word, nem Excel, nem Chrome, nem
scan de scanner de mesa.

**Por que foi adiado:** a S08 foi liberada com corpus sintético. O corpus real é
pré-requisito declarado da **S12** (patch writer), não da S08.

**Risco se não resolver:** os limiares da classificação (cobertura 0,80 para
SCANNED, 0,20 para "imagem grande", 0,02 para "texto suficiente") foram
calibrados contra imagens que **eu mesmo gerei** com `cm` limpo, sem sombra, sem
borda preta e sem rotação. Um scan real — foto de celular, scanner com sombra na
borda, digitalização torta — pode cair fora dos limiares e a S19 sugere OCR para
uma página que não precisa (ou pior, o inverso). Ver o item seguinte.

---

## S08 — Cobertura de imagem não desconta `/Clip` nem `re W n`

**O que:** o `ImageCoverageRatio` compõe a CTM (via as caixas do PdfPig, que já
vêm com a matriz aplicada, inclusive imagem dentro de Form XObject), recorta no
retângulo da página e **une** as áreas em vez de somar. Mas **não** subtrai a área
recortada por `/Clip` no dicionário da imagem nem por `re W n` no content stream
— as duas formas de a armadilha nº 2 recortar o desenho.

**Por que foi adiado:** o `ImageObject` do modelo (S07) não carrega informação de
clipping, e o `ContentStreamWalker` não rastreia a pilha de clip. Acrescentar isso
é mudança no modelo da S07, não extensão da S08 — e nenhuma amostra do corpus
exercita o caso.

**Risco se não resolver:** uma imagem grande desenhada com clip pequeno (técnica
comum para "recortar" uma foto sem gerar nova imagem) entra na conta pelo tamanho
**cheio** e a página vira SCANNED com cobertura inflada. O erro é para cima, que é
o lado perigoso: sugere OCR indevidamente. Fechar junto com o corpus real.

---

## S08 — Anotações: só a contagem de widgets é extraída

**O que:** o `PageModel` carrega `FormWidgetCount` (anotações `/Widget`) e
`HasAcroForm`. Nada mais: link, texto flutuante, destaque, carimbo e comentário
**não** são extraídos.

**Por que foi adiado:** a S08 só precisa responder "a página é um formulário?", e
a resposta é "tem pelo menos um widget". A extração completa de anotações é
trabalho da S09 (overlay/inspetor).

**Risco se não resolver:** a S09 vai precisar das anotações com geometria e
conteúdo para desenhar o overlay e permitir editar um campo. Se a S09 presumir que
o modelo já as tem, vai descobrir o contrário no meio da sessão. Registrar para
que a S09 as inclua no próprio escopo.

---

## S08 — `HasAcroForm` é informativo, não decide a classe

**O que:** `PageModel.HasAcroForm` diz se o Catalog declara `/AcroForm`, mas o
`PageClassifier` **não** o consulta — quem decide `FORM` é `FormWidgetCount > 0`.

**Por que foi aceito assim:** é exatamente a armadilha nº 5 da S08: várias
bibliotecas deixam `/AcroForm` no Catalog com `/Fields` vazio, e classificar por
presença do dicionário marcaria como formulário um documento que não tem campo
nenhum. `HasAcroForm` existe para diagnóstico e para o inspetor, não para a
decisão.

**Risco se não resolver:** nenhum funcional. O risco é de **revisão**: alguém
depois olhar o campo, supor que ele decide algo e "consertar" a classificação para
usá-lo — reintroduzindo a armadilha nº 5. Documentado aqui e no próprio
`PageModel` para não virar achado.

---

## S08 — R1a (gate global do PDFium) continua sem medição

**O que:** a revisão da S07 pediu que a S08 medisse o gate global do PDFium
(`PdfiumLibrary.Gate`) se a classificação precisasse de render num documento
grande.

**Por que ficou de fora:** **a classificação não usa o PDFium.** Ela trabalha
inteiramente sobre o modelo do PdfPig, que não tem gate. O teste de 500 páginas
mede só a classificação (dezenas de ms), não o render.

**Risco se não resolver:** R1a continua aberto e sem número — o custo de abrir 500
páginas com miniaturas (estimado em ~180 ms antes da rolagem fluir) nunca foi
medido com arquivo grande de verdade. Não é regressão desta sessão, mas o item
segue na lista de riscos do `MAPA_ESTADO.md` sem resposta.

---

## S09 — Anotações continuam sem extração (a revisão da S08 esperava que a S09 as fizesse)

**O que:** o `PageModel` carrega `FormWidgetCount` e `HasAcroForm` — e nada mais.
Link, destaque, carimbo, comentário e texto flutuante **não** são extraídos, não
aparecem no overlay e não aparecem no inspetor. A única menção a anotações no
código é a contagem de `/Widget`:

```
src/PDFStudio.Analysis/PdfAnalyzer.cs:263  foreach (var annotation in page.GetAnnotations())
src/PDFStudio.Analysis/PdfAnalyzer.cs:265      if (annotation.Type == ...Widget)
```

**Por que não foi feito:** o item anterior (registrado pela S08) dizia que "a
extração completa de anotações é trabalho da S09 (overlay/inspetor)". Isso é
verdade, mas a S09 **não** o tinha na própria lista de tarefas — as 5 tarefas e
as 13 armadilhas do arquivo da sessão são sobre overlay de **objetos de conteúdo**
(texto, com quadrilátero, capacidade de edição). Ou seja: foi um erro de
**planejamento entre sessões**, não uma tarefa executada pela metade. Fica
registrado em vez de silenciado.

**Risco se não resolver:** a S14b (editor de imagens) e a S25 (segurança/assinatura)
precisam das anotações para não **destruir** o que não enxergam. Como a escrita é
incremental e preserva o que não foi tocado, o arquivo até sai correto — o
problema é de **percepção e de escopo**: o inspetor não mostra o que existe, e o
usuário conclui que o editor apagou o comentário dele.

**Encaminhamento sugerido:** uma sessão curta própria (extração de anotações com
geometria + tipo + conteúdo, mais o overlay correspondente) antes da S14b. Não
cabe "de carona" na S10, que é command stack.

---

## S09 — Medir alinhamento de caixa em texto **rotacionado** por AABB dá achado falso

**O que:** a primeira versão da medição do DoD "caixas alinhadas com o texto
(erro < 2 px)" comparava a borda do **AABB** com a caixa da tinta no lado maior.
Isso só é válido quando o texto corre paralelo a um eixo da tela.

Em `hard-16 p0/t1` — texto a **30°**, medido pela direção `P0→P1` do próprio
quadrilátero — a medida acusou **3,38 px** de folga, acima do limite de 2 px,
sugerindo um defeito. **Não era defeito.** A borda do AABB mistura as duas
direções: a extensão do texto dentro do AABB é `182,2 × cos 30 = 157,8 px`
**mais** `24,4 × sen 30 = 12,2 px` da altura da caixa. O que a medida chamava de
"folga" era a **altura da caixa entrando pela lateral**.

**Medida correta:** projetar tinta e caixa no **eixo do próprio texto** (e no
perpendicular). Com isso o mesmo objeto dá:

| Objeto | Folga no eixo do texto | Folga perpendicular |
|---|---|---|
| `hard-16 p0/t1` (30°) | **0,15 px** | 5,19 px |
| pior do corpus (`hard-06 p0/t6`) | 0,60 px | 3,5 px |

A folga perpendicular de 3 a 5 px é legítima — é o ascendente/descendente da
caixa. Reprovar por ela seria o segundo achado falso da mesma família.

**Risco se não resolver:** quem medir alinhamento de overlay em texto rotacionado
"no olho" ou por AABB vai encontrar esse mesmo 3,38 px e "consertar" a geometria
que está certa — exatamente o tipo de retrabalho que este projeto já pagou uma
vez (o achado falso do Form XObject, §3.1 do `MAPA_ESTADO.md`).

**Onde está documentado:** no próprio teste,
`ObjectOverlayTests.ErroDeAlinhamento_EmPixelsDeDispositivo_A100PorCento`, com o
raciocínio completo nos `<remarks>`.

---

## S09 — Corpus continua sem fonte embutida (`/FontFile`): reconfirmado

Reconfirmado nesta sessão, agora com uma consequência nova. A pendência é a mesma
de S07 ("Corpus não exercita fonte embutida"), mas a S09 acrescentou um caminho de
código que **decide** com essa informação: `FontEmbeddingState` alimenta o selo
"não editável" do inspetor. Nos 20 PDFs do corpus, **nenhum** tem `/FontFile` —
então o estado "fonte embutida e utilizável" nunca foi medido num caso positivo,
só o negativo. Mesma conclusão de antes: fecha com o corpus real, pré-requisito da
**S12**.


---

## S14 — Embutir a fonte inteira custa o tamanho da fonte (570 KB medidos)

**O que:** a política de subset da S14 é **fonte inteira** (ver
`SimpleFontEmbedder.Policy`): o `/FontFile2` recebe o TTF completo, sem subset.
Medido em `hard-09` com a Arial do host: **1.233 bytes → 571.681 bytes**,
acréscimo de **570.448 bytes** para corrigir **um caractere**.

**Por que foi decidido assim:** não existe "acrescentar um glifo" a um subset
embutido — o subset tem `CIDToGIDMap`, array `W` e CMap próprios, e a saída
correta é sempre uma fonte **nova**. Gerar subset em runtime está proibido pela
especificação da sessão (`fontTools` é ferramenta de dev), e escrever um
subsetter TrueType correto (`glyf`/`loca`/`cmap`/`hmtx` + `head`) é uma sessão
própria, com risco de produzir fonte inválida em silêncio. Além disso o bit 8 do
`fsType` (`0x0100`) declara que a licença **proíbe** subsetting: nesses casos a
fonte inteira é a única opção legal.

**Risco se não resolver:** um documento com muitas substituições de fonte pode
crescer vários MB sem o usuário entender por quê. Mitigação já implementada: o
`Warning` do plano diz o custo em KB, e o writer **agrupa por (dono, arquivo)** —
duas edições na mesma página com a mesma fonte criam **um** conjunto de objetos,
não dois. Fechar exige um subsetter ou um extrator de glifos.

---

## S14 — Glifo ausente só é detectado em subset com faixa declarada

**O que:** `FontInfo.IsGlyphAbsentFor(code)` responde "o código não tem glifo"
quando a fonte **é subset** e o código está **fora da faixa** `[FirstChar,
LastChar]`. Um subset que declare uma faixa larga (0–255) e mesmo assim não
tenha o glifo passa pela detecção, e a edição é aceita como texto comum.

**Por que foi aceito assim:** a informação que resolveria isso é o **`cmap` do
programa da fonte**, e o `FontInfo` não carrega o `/FontFile2`. Ler o `cmap` do
programa embutido responde a pergunta com exatidão — inclusive para subset de
faixa larga — mas é caminho novo (parse de `cmap` format 4/12 já existe em
`TrueTypeFontProgram`, o que falta é trazer os bytes do programa para o modelo).

**Risco se não resolver:** num arquivo assim o usuário digita, o plano é aceito,
e o caractere sai como `.notdef` (o quadrado vazio) — descoberto só depois de
salvar. É exatamente o defeito que a S14 existe para evitar, sobrevivendo pela
porta lateral. Note que o `hard-09` do corpus **não** é esse caso (a faixa dele é
32–126, estreita), então a suíte não o exercita.

---

## S14 — A caixa do modelo não é a tinta renderizada quando falta `/Widths`

**O que:** medido em `hard-09 p0/t2`: o retângulo do modelo da linha termina em
**407,86 pt** e a tinta renderizada vai até **428 pt** — **20 pt** de diferença,
com a fonte declarada sem `/Widths`.

**Por que acontece:** a fonte `/ABCDEE+ArialMT` não está embutida e não declara
`/Widths`. O analyzer estima a largura de cada glifo pelo que o dicionário
oferece; o PDFium, ao renderizar, usa as métricas da fonte que **substituiu**.
Cada lado mede com uma fonte diferente, e os dois números não têm por que
coincidir.

**Risco se não resolver:** qualquer código que use a caixa do modelo como
recorte de região de pixel — prova de tinta em teste, "recortar o texto para
exportar imagem", realce de busca — **erra o alvo** por 20 pt (≈ 2 caracteres a
20 pt) nesses arquivos. A prova de tinta da S14 tropeçou nisso: o controle
("a região está vazia antes da edição") reprovou com 3,3% de tinta, porque a
sonda caía dentro da própria linha. A correção no teste foi **ancorar na tinta
renderizada** (`RightmostInk`), não no modelo.

**Encaminhamento:** o caminho correto é o analyzer estimar a largura pela mesma
fonte que o renderizador usaria, ou marcar `TextObject` com
"largura não confiável" quando a fonte não tem `/Widths` nem arquivo. Não é
regressão desta sessão — o valor medido é novo.

---

## S14 — A fonte nova é WinAnsi e cobre 32..255

**O que:** a fonte embutida é um `/Font` simples com `/Encoding
/WinAnsiEncoding` e `/Widths` de **224 posições** (códigos 32..255). Todo texto
que precise de um caractere **fora do WinAnsi** é recusado com motivo legível —
não é gravado meio texto.

**Por que foi aceito assim:** o caminho de gravação do nível 3 é para PDF de
texto latino com fonte simples, que é onde o caso "subset sem ç" aparece. Fonte
CID (`Identity-H`) com `/ToUnicode` tem o próprio caminho e a própria
complexidade (`CIDToGIDMap`, array `W`, CMap), e misturar os dois no mesmo
patch é o tipo de coisa que corrompe em silêncio.

**Risco se não resolver:** texto em cirílico, grego, hebraico, árabe ou CJK não
tem por onde ser reconstruído por este caminho. É limitação **declarada**, com
recusa explícita — não defeito silencioso. Fechar exige embutir uma fonte
CID com CMap próprio.

---

## S14 — Uma fonte já embutida no PDF não é reaproveitada

**O que:** se o próprio PDF já traz embutida uma fonte que **cobre** o caractere
pedido, a S14 não a usa. Ela escolhe uma fonte **do host** (por métrica medida),
embute os bytes dela e aponta o recurso novo para essa cópia — mesmo que o
arquivo já contivesse um programa que serviria.

**Por que foi aceito assim:** ler o programa de fonte embutido (`/FontFile2`,
`/FontFile3`, `/FontFile`), revalidar a licença dele e — no caso de subset —
decidir se o glifo está lá dentro é trabalho do item "`cmap` do programa
embutido" acima. Sem ele, reusar seria chute.

**Risco se não resolver:** PDF que já tem a fonte embutida ganha uma **segunda**
cópia dela (centenas de KB) para desenhar um caractere. Um documento editado
várias vezes pode acumular cópias. Fechar junto com o item do `cmap`.


---

## S11b — A interface ainda não chama os comandos de estilo e de inserção

**O que:** a camada de Core está completa e verificada — `ChangeTextStyleCommand`,
`InsertTextCommand`, `TextEngine.EditWithStyle`, `TextEngine.PlanInsertion`,
`InsertionLayout`, `FontCatalog` e a gravação pelo `IncrementalPatchWriter` —,
mas o painel de propriedades (S09) ainda **exibe** em vez de **editar**, e não
existe o modo "arrastar uma caixa e digitar" no visualizador.

**Por que foi adiado:** a S11b é uma sessão de Core/gravação; a fiação de UI
tem contrato próprio (edição no painel, prévia antes de confirmar, seleção do
bloco novo) e misturar as duas coisas numa sessão só deixaria metade de cada
uma sem verificação. Tudo o que a UI precisa já existe e está testado: o
catálogo de fontes devolve as opções, o comando recusa no construtor com motivo
legível, e o `Plan` expõe o aviso (fonte embutida, reflow, justificação que
recuou).

**Risco se não resolver:** o usuário não consegue mudar a cor de um texto nem
inserir texto novo pela aplicação — só pelo Core. A promessa da S11b está
provada em teste e em documento real, mas não está **acessível**.

**Estado em 2026-09-15 (S11c):** a metade do **estilo** fechou — o painel
`Estilo do bloco` edita família, corpo e cor, com prévia, aviso, recusa legível
e undo. Continua aberta a metade da **inserção de texto**, que é a S11d.

---

## S11b — Bloco novo só é gravado com fonte do host que vire `/FontFile2`

**O que:** o texto inserido é sempre desenhado com uma fonte **do host**,
embutida inteira como `/FontFile2` com `/WinAnsiEncoding`. `.ttc` (coleção) e
`.otf` com contornos CFF não são aceitos, e o `WindowsFontCatalog` só varre
`.ttf`.

**Por que foi aceito assim:** é a mesma política da S14 (`SimpleFontEmbedder`),
e o motivo é o mesmo: CFF vai em `/FontFile3` com `/Subtype /Type1C` e uma
coleção precisa de índice de face — nenhum dos dois é `/FontFile2`. Em vez de
gravar um dicionário que o leitor pode recusar, o catálogo não oferece a opção.

**Risco se não resolver:** famílias populares que só existem em `.ttc`/`.otf`
neste host não aparecem na lista de fontes para o bloco novo. É limitação
**declarada** (a família não é oferecida), não defeito silencioso.

---

## S11b — Troca de estilo recusa quando a única solução é reduzir a fonte

**O que:** quando o texto não cabe com o corpo pedido e o reflow da S13 só
conseguiria fazer caber reduzindo a fonte, o plano **recusa** e diz qual corpo
cabería — em vez de aplicar a redução automática.

**Por que foi aceito assim:** numa troca de estilo **explícita**, reduzir
sozinho contradiz o pedido: o usuário escreveu 18 pt e receberia 14 pt sem
avisar. A S13 pode reduzir porque lá o gatilho é "o texto novo não cabe", não
"o usuário pediu outro corpo".

**Risco se não resolver:** um caso legítimo — "quero 18 pt e aceito que ele
quebre" — fica sem saída quando o texto tem uma palavra maior que a caixa. A
saída existe e é manual (reduzir o corpo ou aumentar a caixa), e a mensagem diz
isso. Fechar exige uma opção explícita de "pode reduzir" na interface.

---

## Corpus — `hard-12` (e as demais amostras `hard-*`) não mostram as cores que o gerador declara

**O que:** `tools/make-hard-samples.ps1` formata os operandos de `rg` com a
cultura da máquina (`-f "{0:0.00} ..."`). Num Windows pt-BR o separador decimal
é **vírgula**, e o que sai no arquivo é:

```
0,37 0,61 0,23 rg 96 60 56 120 re f
```

`0,37` não é um número em PDF: o `,` não é delimitador, então o leitor vê
`0` seguido de um token inválido. O PDFium ignora o `rg` malformado e os 40
retângulos de `hard-12` saem **pretos**, não nas cores que o script calcula.
Medido na evidência da S11b: os retângulos renderizam todos iguais.

**Por que não foi corrigido aqui:** corrigir o script e **regerar** o corpus
muda bytes de arquivos versionados e invalida os goldens de análise
(`tests/golden/analysis/`) de sessões já fechadas. Não é escopo da S11b, e
mexer nisso no meio da sessão contaminaria a evidência dela.

**Risco se não resolver:** nenhuma sessão mediu cor por esses retângulos até
agora — a S08 mede cobertura de imagem e de vetor, a S09 mede hit-test e a S11b
mede tinta. Mas um teste futuro de "cor do vetor" mediria preto e concluiria
errado. A correção é de uma linha: `InvariantCulture` no `-f`, como
`make-sample-pdfs.ps1` já faz e documenta. Regerar exige revisar os goldens.

---

## S11b — O catálogo varre as fontes a cada processo, não a cada chamada

**O que:** `WindowsFontCatalog` monta a lista numa `Lazy` estática, lendo
`%WINDIR%\Fonts` e `%LOCALAPPDATA%\Microsoft\Windows\Fonts` uma vez por
processo. Uma fonte instalada com a aplicação aberta não aparece até reabrir.

**Por que foi aceito assim:** ler ~130 arquivos `.ttf` e abrir cada um para
descobrir a família real custa dezenas de milissegundos; fazer isso a cada
abertura do seletor de fontes travaria a interface. O caso "instalei uma fonte
agora" é raro e tem saída conhecida (reabrir).

**Risco se não resolver:** o usuário instala uma fonte e não a encontra na
lista, sem entender por quê. Fechar exige um botão "recarregar fontes" ou
observar o diretório com `FileSystemWatcher`.

---

## S14b — **Nenhum PDF real do corpus tem imagem**: os caminhos de imagem só foram medidos contra bytes que eu mesmo gerei

**O que:** o editor de imagens da S14b tem quatro caminhos de leitura de bytes —
`/DCTDecode` cru (JPEG), `FlateDecode` de raster reamostrado, `/SMask`, e
`ICCBased`/CMYK — e **nenhum deles tem amostra versionada**. Medido: os 3 PDFs
reais do corpus (`real-01-chromium`, `real-02-word`, `real-03-excel`) têm
**zero** imagens; as imagens do corpus existem só nas amostras sintéticas
(`hard-08` inline + XObject, `hard-11` scan, `hard-15` misto) e todas usam
**bytes crus RGB sem filtro**, gerados por `tools/make-hard-samples.ps1`.

Ou seja: o `JpegHeader` (contagem de componentes pelo marcador SOF, detecção de
APP14 "Adobe", leitura de EXIF Orientation, precisão de 8 bits) foi exercitado
apenas por **arquivos JPEG que o próprio teste sintetiza**. Um JPEG de câmera —
progressivo, com EXIF, com perfil ICC, ou salvo pelo Photoshop com APP14 —
nunca passou por ele.

**Por que ficou assim:** a S14b foi liberada com o corpus existente, e nenhuma
sessão anterior precisou de imagem real. Acrescentar PDF com foto de verdade
exige uma amostra que ninguém forneceu ainda.

**Risco se não resolver:** o caminho `/DCTDecode` é o único **sem perda** e o
que o usuário vai usar de fato ("troquei a foto do relatório"). Se um JPEG real
tiver um marcador que o parser não prevê, o resultado é uma imagem **ilegível ou
torta no PDF salvo** — descoberto depois de salvar, que é o pior momento. A
recusa por EXIF orientado já existe e é honesta, mas nunca foi vista disparar
num arquivo real.

**Encaminhamento:** uma amostra real com foto (câmera de celular, com EXIF) e um
JPEG CMYK de gráfica entram no corpus antes da S24 (compressão), que vai
reprocessar imagem de qualquer jeito.

---

## S14b — Extração recusa JPEG 2000 (`/JPXDecode`) e imagem inline

**O que:** `ImageExtractor.Plan` recusa `/JPXDecode` com motivo legível ("JPEG
2000 não é extraído nesta versão") e a imagem **inline** (`BI/ID/EI`) não tem
caminho de extração — não há objeto indireto nem `/Filter` declarado em
dicionário para ler.

**Por que foi aceito assim:** JPX exige um decodificador (o SkiaSharp não abre
JP2 de PDF) e inline não tem stream nomeado. Nas duas, extrair "quase" o arquivo
produziria um arquivo que abre e está errado — o pior desfecho. A recusa é
declarada e nomeia o motivo.

**Risco se não resolver:** PDF de scanner de alta qualidade e PDF/A com JPX não
permitem "extrair a imagem" — o usuário vê o botão recusar. É limitação
**declarada**, não defeito silencioso. Fechar exige um decoder JP2.

---

## S14b — A troca de imagem é **global** quando o XObject é compartilhado

**O que:** redefinir o XObject preserva posição e tamanho de graça, mas atinge
**todas** as páginas que desenham aquele objeto. `PlanReplacement` recebe
`sharedReferenceCount` e **recusa** por padrão (`AllowShared = false`) quando o
mesmo XObject aparece mais de uma vez no documento, com a mensagem "trocar aqui
troca em todas. Confirme para prosseguir."

**Por que foi aceito assim:** é a semântica real do formato — não existe
"trocar a imagem desta página" quando as duas páginas apontam para o mesmo
objeto, sem duplicar o objeto (o que é operação de outra natureza, com
copy-on-write do stream e do `/Resources`, como a página duplicada da S15).
Recusar e deixar o usuário confirmar é honesto; trocar em silêncio não é.

**Risco se não resolver:** o caso "quero trocar o logo **nesta** página" não tem
saída pelo caminho atual — só trocando em todas. Fechar exige clonar o XObject
por página (copy-on-write), o mesmo trabalho que a S15 vai fazer para a página
duplicada.

---

## S14b — Mover/redimensionar não reamostra: só avisa quando o dpi cai

**O que:** `MoveImageCommand`/`ResizeImageCommand` reescrevem os seis operandos
do `cm` e **nada mais**. Esticar a caixa de uma imagem 100×100 para 400×400 não
cria pixels novos: o dpi efetivo cai de 72 para 18 e a imagem sai borrada. O
motor emite aviso (`MinRecommendedDpi = 150`) mas **não recusa** e **não
reamostra**.

**Por que foi aceito assim:** é o comportamento de todo editor de PDF — arrastar
a alca não reamostra. Reamostrar exigiria decodificar, filtrar e recomprimir, o
que muda os pixels que o usuário não pediu para mudar. O aviso resolve o caso
"ficou borrada e não sei por quê".

**Risco se não resolver:** um documento com imagem ampliada 4× fica com arquivo
pequeno e impressão ruim, e o aviso é o único sinal. Fechar exige um
"reamostrar para o novo tamanho" explícito.

---

## S14b — A interface ainda não chama os comandos de imagem

**O que:** a camada de Core está completa e verificada —
`ImageEngine` (4 planos), `DeleteImageCommand`, `ReplaceImageCommand`,
`InsertImageCommand`, `MoveImageCommand`, `ResizeImageCommand` e
`ImageExtractor` —, mas não existe na aplicação o arrasto de alça sobre a
imagem, o diálogo "inserir imagem", o "extrair imagem como…" nem o aviso de
dpi baixo. É a **mesma lacuna** que a S11b registrou para texto.

**Por que foi adiado:** a S14b é sessão de Core e gravação; a fiação de UI tem
contrato próprio (seleção, prévia, confirmação de operação global) e misturar as
duas deixaria metade de cada uma sem verificação. Tudo o que a UI precisa já
existe e está testado: o comando recusa no construtor com motivo legível, o
`Plan` expõe a matriz a gravar e o aviso.

**Risco se não resolver:** o usuário não consegue trocar uma imagem pela
aplicação — só pelo Core. A promessa da S14b está provada em teste e em
documento real, mas não está **acessível**.

---

## Ferramenta de mutação — restaurar com `mv` não restaura o **binário**

**O que:** o `artifacts/mut/run.sh` guardava o arquivo com `cp`, aplicava a
mutação, compilava, testava e restaurava com `mv "$f.mutbak" "$f"`. O `mv`
**preserva o mtime do backup**, que é anterior à compilação mutada. O MSBuild vê
o fonte mais velho que a DLL, considera o projeto atualizado e **não
recompila** — o binário mutado sobrevive à restauração. O `md5sum` do fonte
volta a bater e o relatório diz "restauração idêntica", mas a suíte segue
medindo a mutação.

**Como apareceu:** na regressão final da S14b, **um** teste ficou vermelho
(`Coalescing_nao_junta_imagens_diferentes`) com o fonte **correto** no disco. A
sonda mostrou `b.TryCoalesce(a) = True` — impossível com o `ReferenceEquals` que
estava no arquivo. O único mutante vivo era o **M14**, que é o último da lista:
o defeito atingia só a última restauração, e por isso passou por 572 testes
verdes.

**Correção aplicada:** `touch "$f"` depois de cada restauração, **e** uma
verificação final no próprio `run.sh`: `build --no-incremental` + **suíte
completa**. O md5 prova o fonte; só a reconstrução do zero prova o binário.

**REINCIDIU na S11d, em ferramenta nova.** Os mutadores desta sessão são
Python (`artifacts/mutate_s11d_planner.py`, `artifacts/mutate_s11d_novo.py`) e
foram escritos do zero: cada um restaurava a fonte, chamava `os.utime`, conferia
o `md5` e **terminava ali** — sem recompilar. O `md5` bateu, o relatório disse
"restauração idêntica", e o **binário em disco continuou sendo o da última
mutação**. Custo medido: uma rodada visual inteira (seis capturas, incluindo a
leg de recusa) mediu a mutação **N08**, que é justamente a que remove a
checagem da caixa de `Preview` — a captura de recusa saiu sem a recusa, e por um
momento eu li isso como defeito do meu código. A lição **estava escrita aqui** e
não foi carregada para a ferramenta nova; foi a terceira vez que a sessão pagou
por confiar em fonte restaurada como prova de binário restaurado.

**Correção aplicada nos dois mutadores:** depois de restaurar, **recompilar e
rodar a suíte**, e **abortar com a mensagem "nao use estas capturas"** se o
último ciclo não ficar verde. A rodada visual só foi refeita depois de uma
reconstrução `--no-incremental` e suíte completa (637 aprovados), e antes de
refazê-la foi conferido que **nenhum `.cs` era mais novo que a DLL** e que o
`md5` da fonte batia com o registrado.

**Regra para qualquer harness novo:** a restauração termina com **build + suíte
verdes**, e a prova de que o binário é o bom é a **ausência de fonte mais novo
que a DLL**, não o `md5` do fonte.

**Risco se não resolver:** qualquer sessão futura que rode mutações e confie no
md5 conclui "tudo restaurado" com um binário mutado em produção — e a regressão
que aparecer depois é atribuída ao código novo. Vale para qualquer harness que
restaure arquivo em vez de usar controle de versão.

---

## S11c — **O reflow empilha as linhas** (defeito do writer, achado pela S11c)

**O que:** trocar o corpo de um bloco por um maior faz o motor reflowar e o
aviso aparecer — o plano está certo (5 linhas, `FontScale` 1,0) e o arquivo
salvo passa em `qpdf --check` e no `check-pdf-invariants.py`. Mas as linhas são
gravadas com `0 -1.2 Td` e o `Td` trabalha em unidades de texto **não
escaladas**: onde a escala vem do `Tf` (sem `cm`, que é o PDF comum) as linhas
descem 1,2 pt em vez de 24 pt e ficam **uma em cima da outra**. Medido:
caixa da diferença com **20,5 pt** de altura para **5 linhas de 20 pt**.

**Registro completo:** `BLOQUEIOS.md`, com o trecho gravado, a causa e as três
saídas possíveis.

**Por que a S13 não pegou:** `ReflowPixelDiffTests` assere "o resto da página
mudou pouco" e "a região do bloco mudou **algo**". A região é generosa de
propósito e engole as linhas empilhadas. **"Algo mudou na região" não é
asserção de layout** — falta cobrar a separação.

**Risco se não resolver:** o recurso de aumentar o corpo, quando o texto não
cabe, produz um borrão. O aviso diz "reflow em 5 linhas" e o usuário vê uma
linha suja: a interface promete o que a gravação não entrega.

---

## S11c — `EffectiveFamily` deixava o `+` do subset colado no nome

**O que:** `FontInfo.SubsetPrefix` guarda o prefixo **sem** o `+` (`ABCDEE`,
contrato conferido em arquivo real por `FontEmbeddingStateTests` e
`PdfAnalyzerTrapTests`), e o nome no PDF é `ABCDEE+ArialMT`. A primeira versão
de `TextStylePlanner.EffectiveFamily` cortava só o prefixo e devolvia
`+ArialMT`. Consequência: o painel enchia o campo com `+ArialMT`, comparava com
o `ArialMT` da lista, concluía "mudou a fonte", o pedido saía com família e
**sem arquivo** — e o motor recusava. Ou seja: **não dava para trocar a cor de
nenhum texto com fonte de subset**, que é a maioria dos PDFs.

**Como apareceu:** a perna "documento real" da S11c, com asserção sobre o valor
efetivo. Nenhum teste de unidade pegou.

**Por que os testes de unidade não pegaram — e a lição que fica:** o apoio
`MakeObject` montava `BaseFont = subsetPrefix + family` e o teste passava
`subsetPrefix: "ABCDEE+"`. O objeto saía com o nome certo **por acidente**, e
nenhum PDF real produz um `/BaseFont` sem o `+`. **O teste media um objeto que
não existe.** O apoio passou a montar como o analyzer monta
(`subsetPrefix + "+" + family`, com o prefixo sem o `+`) e as duas asserções
sobre o `/BaseFont` ficaram explícitas.

**Risco se não resolver (regressão):** o apoio sintético volta a divergir do
analyzer e o defeito volta sem teste. Quem mexer em `EffectiveFamily` deve
conferir contra o `hard-09`, não só contra o sintético.

---

## S11c — O painel oferece família que o motor vai recusar

**O que:** a lista de fontes mistura as famílias do documento com as instaladas
no host. Uma família que veio do **próprio documento** (ou que está instalada
mas cujo arquivo não serve para `/FontFile2`) aparece na lista, e o
`TextStylePanelViewModel.FamilyFilePath()` devolve `null` — então o pedido sai
com família e sem arquivo, e o motor recusa com motivo legível ("nao tem
arquivo localizado: sem o arquivo nao ha o que gravar como /FontFile2").

**Por que foi aceito assim:** é a armadilha nº 7 da sessão, tratada de
propósito. Quem decide o que é aplicável é o **motor**; a UI só mostra. Marcar
a opção como indisponível na lista exigiria uma segunda regra de editabilidade
na interface — exatamente o que a armadilha nº 8 da S09 fechou.

**Risco se não resolver:** o usuário escolhe uma fonte da lista e leva uma
recusa. A recusa é legível e não suja o modelo, mas a lista sugere que a opção
existe. Melhoraria com uma marca de "não embutível" ao lado do nome —
`FontChoice.CanEmbed` já carrega essa informação e a UI ainda não a usa.

---

## S11c — O que a S11c não fez

- **Não fiou a inserção de texto** (modo "arrastar a caixa e digitar") — é a
  S11d. `InsertTextCommand` e `InsertionLayout` continuam sem chamador na UI.
- **Não fiou nada de imagem** — S14c/S14d. Continua com **zero** referências a
  `ImageObject` na UI.
- **Não tem paleta de cores**, só os três campos RGB e a amostra. O DoD pedia
  "paleta de cores + campo RGB"; o campo RGB e o hexadecimal estão lá e são os
  que a evidência consegue ler por pixel. Paleta é cosmética e ficou para a
  S11d ou para a sessão de acabamento.
- **Não há prévia do reflow desenhada na página.** O painel diz "reflow em 5
  linhas" em texto; não desenha as cinco linhas sobre o documento. Com o
  defeito de reflow aberto (`BLOQUEIOS.md`), desenhar a prévia mostraria o
  borrão.
- **Não mexeu no undo/redo, no writer, no `EditPlanBuilder` nem no modelo**,
  como o escopo manda. A troca de estilo entra na pilha e `Ctrl+Z` desfaz.

---

## S11c — A mensagem de edição **nunca** aparecia na barra de status (corrigido)

**Gravidade: ALTA** — o usuário aplica uma cor e não vê nada acontecer.

`MainViewModel` tratava a mudança de `EditMessage` assim:

```csharp
if (e.PropertyName is nameof(PdfViewerViewModel.EditMessage) ...)
{
    OnPropertyChanged(nameof(StatusText));   // <- reexibe o valor ANTIGO
```

`StatusText` é **campo com setter**, não propriedade calculada. Quem compõe a
mensagem é `BuildStatus()`, e até a S11c ela só era chamada na **abertura**, na
**busca** e no **zoom** — nunca depois de uma edição. Avisar que a propriedade
mudou só faz o binding reler o mesmo texto velho.

**Medido na evidência visual:** depois de "Aplicar estilo" com `#FF0000`, a
barra continuava mostrando `Página 1/1 · 127% · OCR: não necessário ·
hard-09-fontes-std14-subset.pdf` — sem mensagem nenhuma. E como **a página
também não muda** (a edição vive no journal; o bitmap vem do arquivo, a gravação
é a S12), o clique em Aplicar não produzia **nenhum** sinal visível.

**Corrigido:** o handler agora recalcula (`StatusText = BuildStatus();`), em
bloco separado do que só notifica undo/redo. Comprovado por captura antes/depois:
a barra passou a mostrar `… subset.pdf · Estilo: cor #FF0000 — cor de
preenchimento trocada para #FF0000 (use Salvar para gravar no arquivo)`.

**O que continua aberto:** **não há teste** para essa composição. `MainViewModel`
mora em `PDFStudio.App`, que o projeto de teste de unidade não referencia — a
mesma armadilha nº 8 da S09, agora do lado do shell em vez do painel. Enquanto
isso a garantia é a captura, que é evidência, não regressão. Levar a composição
de `BuildStatus` para algo testável (Core ou um projeto de teste de shell) é
trabalho em aberto.

**Risco se não resolver:** a barra de status é hoje o **único** lugar onde o
produto diz "isto ainda não está no arquivo". Se ela voltar a ficar muda, o
usuário conclui que o editor não fez nada.

---

## S11c — A página não se redesenha depois de aplicar um estilo

**Gravidade: MÉDIA** — não é defeito novo, mas é a primeira vez que fica visível.

Aplicar `#FF0000` num bloco muda o **modelo** e a barra de status, e **não muda
o pixel da página**: o bitmap é renderizado do arquivo pelo PDFium e a edição
ainda está no journal. Confirmado por medição, não por leitura de código:
`diff_png` entre a captura com o objeto selecionado (preto) e a captura depois
de aplicar (vermelho) dá **1460 pixels** de diferença, **todos na coluna do
painel** (x 1400–1507); a faixa do texto (x 340–1080, y 265–320) sai
**byte-idêntica**. Ou seja: o recorte da linha antes e depois de aplicar é o
mesmo arquivo.

**Por que foi aceito assim:** é o desenho da S12b — "salvar cristaliza as
edições", e `WriteAndReloadAsync` **reabre** o arquivo depois de gravar, o que
faz o bitmap mostrar o texto editado. Sem isso, cada edição exigiria um render
novo do PDFium sobre um arquivo que não mudou.

**Risco se não resolver:** o usuário pode achar que a edição não pegou. A
mensagem na barra de status ("use Salvar para gravar no arquivo") é o que evita
isso — e é exatamente o caminho que estava quebrado até esta sessão (entrada
anterior). Enquanto o defeito de reflow (`BLOQUEIOS.md`) estiver aberto, desenhar
uma prévia na página mostraria o borrão, então prévia desenhada fica para depois
de corrigir o reflow.

---

## Aparato de captura — entrada global vazou para a janela do usuário (corrigido)

**Gravidade: ALTA** — não estraga o produto, estraga a máquina de quem trabalha.

O driver de UI usado desde a S06 (`drive_s11.py`) injeta entrada pelo
`SendInput`, que é **global**: vai para a janela em primeiro plano, seja ela
qual for. Nesta sessão o `SetForegroundWindow` foi **recusado** (o navegador
segurava o primeiro plano) e nada verificava isso antes de enviar — medido: um
clique no lugar do toggle caiu na **barra de endereços do navegador** e as
teclas entraram no **compositor de texto** de uma página aberta.

**Corrigido em `artifacts/drive_s11c_safe.py`**, com três mudanças que são a
lição:

1. **A guarda de primeiro plano vem antes de mandar entrada, não antes de
   capturar.** Sem primeiro plano, não se envia nada. Ela tenta **recuperar** o
   primeiro plano (juntando a fila de entrada do nosso thread à do thread que
   está na frente com `AttachThreadInput`, trocando e desfazendo) e, se não
   conseguir, **aborta** — foi assim que uma execução parou no meio com a
   mensagem `ABORTADO antes de mandar entrada: o primeiro plano é 'WorkBuddy
   AI'` e **nada** foi enviado.
2. **Os botões vão por `PostMessage` para o HWND do app**, não pelo `SendInput`.
   Nenhum clique pode cair em outra janela.
3. **O ponteiro é movido de verdade** (`SetCursorPos`, que não clica) porque o
   *hit test* do WPF **não usa o `lParam`**: `MouseEventArgs.GetPosition` desce
   até `HwndMouseInputProvider.GetPosition`, que chama `GetCursorPos`. Medido: o
   `PostMessage(WM_LBUTTONDOWN)` no toggle não fazia nada (o ponteiro estava
   noutro lugar) enquanto o `PostMessage(WM_KEYDOWN)` de `Tab` chegava.

**Duas armadilhas de leitura que custaram tempo nesta sessão:**

- **O `ToggleButton` do WPF pinta o mesmo azul claro no estado *hot* e no
  *checked*.** Uma captura mostrou o retângulo azul e eu li "ligou" — era o
  cursor parado em cima. Passou a existir o passo `h:X,Y` (move o ponteiro sem
  clicar) para poder distinguir, e a conclusão só vale com o ponteiro fora.
- **`PostMessage` de clique não completa o ciclo do `ButtonBase`.** O clique
  chega (medido: clique no bitmap seleciona texto), mas o `ButtonBase` captura o
  mouse no `ButtonDown` e só dispara o `Click` no `ButtonUp` entregue ao elemento
  capturado — e essa captura não se completa com mensagem postada. Para botão,
  o driver usa o clique real (`SendInput`), **depois** da guarda.

**Ferramenta nova:** `artifacts/diff_png.py` — conta os pixels diferentes entre
duas capturas e imprime a caixa. Foi o que provou que a linha não mudou de cor na
tela (a leitura da imagem reduzida dizia o contrário).

**Risco se não resolver:** o `drive_s11.py` continua no repositório e continua
injetando entrada global sem guarda. A S11d/S14c/S14d devem usar o driver novo.

---

## S11d — O bloco novo **não fica selecionado** depois de aplicar

**Gravidade: MÉDIA** — metade de uma tarefa da sessão, com motivo medido.

A tarefa 6 da S11d pede que o bloco novo fique **selecionado** depois de
inserir ("o `InsertTextCommand.Block` existe exatamente para isso"). A outra
metade da tarefa — empilhar o `InsertTextCommand` e o undo funcionar — está
feita e provada por teste (`Duas_Insersoes_ProduzemDoisIds_E_UndoDesfazSoAUltima`).
A seleção **não** foi feita, e não por falta de tempo: medindo antes de decidir,
o caminho não existe.

**O que foi medido:**

1. **Nenhum arquivo de `PDFStudio.UI` lê `InsertedTextObjects`.** `grep` em
   `src/PDFStudio.UI` e `src/PDFStudio.App` encontra só DLLs compiladas e um
   comentário de documentação — nenhum código. O overlay, o inspetor e a
   seleção vivem sobre `page.TextObjects`.
2. **`TextObjectHitTester.HitTest` varre só `page.TextObjects`** (`for (var i =
   page.TextObjects.Count - 1; i >= 0; i--)`, `Analysis/TextObjectHitTester.cs`).
   Logo o bloco novo **não é encontrável por clique**, e `SetSelectedObject` não
   o acharia de volta.
3. **Selecionar exigiria ensinar o overlay e o hit-test sobre blocos novos** —
   desenhar a moldura de seleção de um objeto que não está na lista que o
   overlay varre. É o mesmo trabalho de "mover/redimensionar o bloco novo", e é
   outra sessão.

**Achado adicional, medido com sonda em `TextEngine` (não é bloqueio, é
registro):** o painel de estilo da S11c, se recebesse um bloco novo, mostraria
um **aviso errado**. `TextStylePlanner.Preview` de um bloco novo com troca de
corpo responde `CanApply=True, Level=Native` com o aviso
`"corpo de 1 pt para 1,67 pt (Tf cru 0 -> 0)"` — o bloco tem **12 pt**
(`EffectiveFontSize` devolve 12 corretamente). A causa é que `EditWithStyle`
mede o corpo efetivo pelos operadores de origem, e um bloco novo **não tem
operador de origem**. O caminho de texto puro é pior na leitura:
`EditWithStyle(bloco, "Outro texto", null, …)` responde `CanApply=True` com
`"fonte '' nao instalada; medida aproximada"`.

**Por que isso não corrompe o arquivo (medido, não suposto):**
`ChangeTextStyleCommand.Execute` escreve o estilo **no modelo**
(`CurrentFontSize`/`CurrentFillColor`/`CurrentFontFamily`), e o Salvar grava
bloco novo por `EditPlanBuilder.InsertionRequestOf`, que lê exatamente esses
campos — ou seja, o resultado gravado sai **certo**; o que sai errado é o
**aviso** mostrado antes de aplicar. `CollectDirtyPlans` nunca passa bloco novo
por `EditWithStyle` (ele varre `page.TextObjects` para estilo e
`page.InsertedTextObjects` para inserção, em listas separadas).

**Risco se não resolver:** quem for ligar a seleção (a próxima sessão que mexer
no overlay de texto) abre dois caminhos que **parecem** funcionar e mostram
mensagem errada: o painel de estilo e o duplo clique de edição inline. O
conserto certo é uma decisão só, no Core — ou `EditWithStyle` recusa bloco novo
com motivo legível ("o estilo de um bloco novo se escolhe no painel de
inserção"), ou ele **delega** para `PlanInsertion` com o estilo aplicado. A
segunda é a resposta funcionalmente certa e é a recomendação.

---

## S11d — O editor no lugar do bloco novo é sempre Regular

**Gravidade: BAIXA** — limitação declarada, não defeito.

`InlineTextEdit` marca `IsBold` e `IsItalic` como `required` (`CS9035`), e o
painel da S11d **não** oferece negrito nem itálico — o bloco novo nasce sempre
Regular, e o `BeginInsertText` do viewer preenche os dois campos com `false`.
O `TextInsertionRequest` também não tem campo de variante: a decisão de oferecer
variantes é da camada que escolhe a fonte, não desta.

**Risco se não resolver:** o usuário que quer um título em negrito não tem como
pedir. A saída é o painel de inserção oferecer a variante e o Core escolher o
arquivo correspondente (`Arial Bold`) — mesmo caminho do `fsType` já existente.

---

## S11d — A caixa do arrasto fica desenhada, mas vazia, até o Salvar

**Gravidade: BAIXA** — consequência declarada do desenho (mesma da S11c).

Depois de "Aplicar bloco" a caixa continua desenhada na página e o texto **não**
aparece: o bitmap vem do arquivo e a edição vive no journal. Medido por
contagem de tinta dentro da caixa: **285 px** escuros durante a digitação
(`S11d-digitando.png`), **0 px** depois de aplicar (`S11d-aplicado.png`).

**Por que foi aceito assim:** é o desenho da S12b — salvar cristaliza as
edições, e `WriteAndReloadAsync` reabre o arquivo. É também o motivo de o aviso
do painel ser **obrigatório** ("O desenho da pagina so muda depois de Salvar.")
e da confirmação dizer "Use Salvar (Ctrl+S) para gravar no arquivo".

**Risco se não resolver:** o usuário digita, aplica e vê a caixa vazia — pode
concluir que não funcionou. A confirmação no painel e a mensagem na barra de
status são o que evita isso. Desenhar o texto na página seria a solução de
verdade, e depende do defeito de reflow (`BLOQUEIOS.md`) estar fechado.

---

## S14c — A imagem arrastada mostra a moldura na posição nova e a **tinta na antiga**

**Gravidade: BAIXA** — consequência declarada do desenho (mesma família da S11c
e da S11d, mas mais visível: aqui o objeto *já existia* na página).

Depois de arrastar, a moldura e as alças vão para a caixa nova e a **imagem
continua desenhada onde estava** — o bitmap da página é a renderização do
arquivo, e a edição vive no journal até o Salvar. Medido na janela real
(`hard-15`, arrasto de 200 px = 105 pt): a moldura saiu de `x[285,1047]` para
`x[485,1247]` (as duas bordas, **+200 px exatos**) e a tinta não se moveu; o
`diff` das duas capturas dá **367.877 px**, todos de moldura e de painel.

**Por que foi aceito assim:** é o mesmo desenho da S12b/S11c/S11d — salvar
cristaliza, e `WriteAndReloadAsync` reabre o arquivo. O que sustenta é a
mensagem do inspetor, que já existe e nomeia a saída: *"p0/i0: 400 x 760 pt em
(125.2, 40). Use Salvar para gravar no arquivo."*

**Risco se não resolver:** o usuário arrasta, salva, e a imagem aparece no lugar
novo — o resultado final está certo. O que pode confundir é a janela
intermediária. A solução de verdade seria redesenhar a página a cada
`MouseMove`, o que custa uma renderização do PDFium por movimento; não foi
medido nesta sessão.

---

## S14c — `PDFStudio.UI` está fora do projeto de teste: a classe inteira de defeito de WPF é invisível à suíte

**Gravidade: MÉDIA** — o defeito *desta* sessão foi corrigido; a lacuna de
verificação **continua aberta**.

`ObjectOverlay.Points` era uma `PointCollection` *get-only* mutada com
`Clear`/`Add`. O valor da dependência `Polygon.Points` era sempre a **mesma
instância**, então o `Polygon` de um overlay **reaproveitado** nunca voltava a
medir nem a desenhar — a moldura ficava na posição antiga. Medido: mutação
**C10** (voltar a mutar no lugar) **sobrevive à suíte inteira**, porque o
projeto de teste de unidade tem alvo `net10.0` e a UI é `net10.0-windows`: não
há como referenciá-la.

**Por que importa mais que o defeito em si:** o mutador **C10 SOBREVIVEU** é o
resultado esperado, não um defeito do filtro. Significa que toda uma família de
defeitos — notificação de binding, geometria desenhada, posicionamento em
`Canvas`, ordem de painel — **não tem rede de segurança nenhuma** além da
captura de tela. Esta sessão achou **quatro** defeitos dessa família em uma
única passada visual (alças empilhadas na origem, moldura parada, moldura
desatualizada, mensagem que escondia a si mesma), e **nenhum** deles deixou a
suíte vermelha.

**Risco se não resolver:** uma regressão de WPF só aparece se alguém capturar a
tela de novo. Caminhos possíveis (nenhum medido): um segundo projeto de teste
com alvo `net10.0-windows` só para `PDFStudio.UI`, ou testes de *pixel* do
`ObjectOverlay` renderizado fora de tela (`RenderTargetBitmap`).

---

## S14c — O corpus não consegue medir três coisas do gesto de imagem

**Gravidade: BAIXA** — lacuna de corpus, já declarada no plano da sessão e
**reconfirmada** ao executar.

1. **Nenhum arquivo tem imagem *e* rotação de página.** Os três arquivos com
   imagem (`hard-08`, `hard-11`, `hard-15`) têm `/Rotate 0`; os dois rotacionados
   (`sample-03`, `hard-10`) têm **zero** imagens. A interação rotação × caixa de
   imagem não tem caso real.
2. **Toda imagem do corpus é alinhada aos eixos** — o quadrilátero pela CTM
   coincide com a `BoundingBox` dentro de 0,5 pt nos quatro casos. O corpus
   **não distingue** hit-test por polígono de hit-test por caixa alinhada, que é
   a armadilha nº 1 da sessão. Foi preciso construir um `cm` girado 45° dentro do
   teste (`Diamante()`), e a asserção que discrimina é
   `Ponto_DentroDoAABB_ForaDoParalelogramo_NaoSeleciona`.
3. **Toda imagem do corpus tem dpi baixíssimo (0,4 a 0,7)** — o aviso de
   resolução **sempre** dispara. O caso "sem aviso" (dpi ≥ 150) não tem arquivo.

Também **não há duas imagens sobrepostas** em nenhum arquivo, então "escolher a
de cima" entre duas imagens é fixture construída.

**Risco se não resolver:** o caminho de página rotacionada com imagem chega ao
usuário sem nunca ter sido medido contra um arquivo real. É o mesmo buraco que a
S09 registrou para texto em página rotacionada.

---

## S14c — `InsertedImageObjects` não entra no picker (a imagem inserida não é selecionável)

**Gravidade: BAIXA** — mesma lacuna que a S11d registrou para o texto novo, e
pela mesma razão.

`ImageObjectHitTester.HitTest` varre **só** `page.ImageObjects`, e
`page.InsertedImageObjects` é a lista separada das imagens que o usuário
inseriu. Consequência: uma imagem inserida por "Inserir imagem" é desenhada no
overlay mas **não responde ao clique** — não dá para selecioná-la para mover,
redimensionar, trocar ou apagar antes de salvar.

**Por que ficou de fora:** a S14c é a sessão do gesto sobre imagem **do
arquivo**; ensinar o picker e o overlay sobre imagem inserida é trabalho da
S14d, que é justamente a sessão dos diálogos de arquivo (inserir, trocar,
extrair). Registrado para a S14d carregar isto explicitamente.

---

## S14c — Imagem selecionada e **não editável** fica com a mesma moldura da editável

**Gravidade: BAIXA** — decisão de precedência herdada da S09, não um defeito.

Em `ObjectOverlay`, `IsSelected` vence `IsNonEditable` tanto em `Stroke` quanto
em `Fill`. Então a imagem inline (`hard-08 p0/i1`), quando **selecionada**,
aparece com a moldura laranja igual à de uma imagem que aceita gesto — o que a
distingue é **não ter alças** e o selo *"NÃO ACEITA MOVER NEM REDIMENSIONAR"* no
inspetor. Sem seleção, ela aparece com a hachura cinza de "não editável"
(medido em `S14c-inline-hachurada.png`: a imagem XObject acima selecionada com
alças, a inline abaixo hachurada e sem alças).

**Por que não foi mudado:** inverter a precedência mudaria também o overlay de
**texto** da S09 (bloco não editável selecionado passaria a mostrar hachura), e
a armadilha nº 10 da S14c proíbe mexer no que existe. O selo no inspetor cobre a
informação.

**Risco se não resolver:** o usuário seleciona a imagem inline, vê a moldura
laranja, tenta arrastar e recebe a recusa. A mensagem do motor explica — mas a
moldura não avisou antes.

---

## S14c — O overlay de imagem é reconstruído a cada `MouseMove` do arrasto

**Gravidade: BAIXA** — custo não medido, só observado no código.

`UpdateImageDrag` chama `MarkVisiblePagesDirty()` + `RefreshOverlays()` a cada
movimento. O `EnsureImageCapacity` reaproveita os objetos de propósito (para não
reconstruir os polígonos), mas o `RefreshObjectOverlays` que roda junto
**repassa `SetPoints` em todos os objetos de texto da página visível** a cada
movimento — numa página de 200 objetos isso são 200 atribuições de geometria por
`MouseMove`. O custo não foi medido nesta sessão (o `hard-15` tem 5 textos).

**Risco se não resolver:** arrasto pesado em página densa. Medir antes de
otimizar; a saída provável é marcar só a página da imagem e não a faixa visível.

---

## S14c — `InsertedImageObjects` não entra no picker (a imagem inserida não é selecionável): **RESOLVIDA na S14d**

A S14c registrou esta lacuna ("para a S14d carregar isto explicitamente"). A
S14d fechou-a fazendo o bloco novo entrar no picker (`ImageObjectHitTester.HitTest`
varre `page.InsertedImageObjects`), no quadrilátero (`DisplayQuad` lê
`CurrentBounds` quando `IsInserted`), e no overlay (`RefreshImageOverlays`
desenha os blocos não-deletados junto com as imagens do arquivo). O picker
entre texto e bloco novo também ficou explícito (`PageObjectHitTester.Pick`):
o bloco novo ganha, porque é anexado ao `/Contents` no Save e pintado por
último. Medido na suíte (`Pick_Bloco_Novo_Ganha_Do_Texto_Na_Mesma_Caixa`,
`HitTest_Acha_O_Bloco_Novo`, `HitTest_Bloco_Novo_Apagado_Nao_Seleciona`) e na
captura `S14d-painel-arquivo.png` (a moldura e o inspetor aparecem ao
clicar no bloco).

---

## S14d — `OpenFileDialog` do Windows não é dirigível por teclado sintético (limitação declarada)

**Gravidade: MÉDIA** — limita a perna visual; o ciclo de inserção está provado
por teste headless com tinta.

A armadilha 14 do plano da S14d ("O diálogo modal não é dirigível por teclado
sintético com confiança") se confirmou nesta sessão. O que o driver fez:

- `_send_unicode` envia cada caractere por `SendInput(KEYEVENTF_UNICODE)` —
  o caractere chega ao campo `Nome`, **mas a OpenFileDialog re-escreve o
  campo** depois de cada caractere via auto-complete: foi assim que
  `"D:/editor_pdf/"` (13 caracteres) foi cortado do caminho e o campo passou
  a mostrar só `"/PDFStudioLocal/artifacts/s14d-verde.png"`.
- A solução testada em seguida foi colar pela clipboard (`Y:`) e disparar
  Ctrl+V (`V:`) — a OpenFileDialog **também** re-escreve o campo depois do
  paste, e a captura mostrou `cD:` no campo (3 caracteres colados antes do
  replace).
- Clicar em `Abrir` (`Z:671,725`) fecha o diálogo, mas não produz o bloco
  desenhado: ou o arquivo não foi reconhecido, ou o comando foi recusado sem
  mensagem visível.

Resultado: as quatro capturas que **não** dependem de fechar o diálogo com um
caminho válido estão em `docs/evidencias/` — `S14d-modo-armado.png`
(exclusividade), `S14d-borracha.png` (arrasto no meio), `S14d-painel-arquivo.png`
(inspetor com os dois botões e checkboxes), `S14d-dialogo.png` (a `OpenFileDialog`
abrindo). O **ciclo completo** (Enter com caminho → bloco no arquivo salvo)
está provado pelo `S14dEvidenceTests.Gerar_Evidencia_Inserir_Mover_E_Apagar_Bloco_Novo`,
que mede a tinta do arquivo salvo depois do `WriteAndReloadAsync`.

**Por que ficou como está:** o caminho confiável em Windows para por um
caminho longo na OpenFileDialog sem um humano é a digitação, e a OpenFileDialog
não aceita digitação sintética sem re-escrever o campo. As alternativas
(`UIAutomation`, `IDropTarget` por COM, hooking do `IFileDialog`) exigem
infraestrutura fora do que o `drive_s11c_safe.py` traz e estão fora do escopo.

**Risco se não resolver:** a evidência visual de "o bloco aparece na tela
antes do Salvar" fica pela metade (a borracha aparece; o bloco depois de
escolher o arquivo, não). O usuário humano não é afetado — o teclado real
digita caractere a caractere com o delay humano que a OpenFileDialog
respeita, e o caminho é aceito.

---

## S14d — A imagem inserida fica com a moldura parada até o Salvar (a tinta só anda depois)

**Gravidade: BAIXA** — mesma lacuna que a S14c registrou para mover/redimensionar.

A imagem inserida via "Inserir imagem" tem a moldura e a zona de pega
imediatamente após o arrasto (o bloco entra no `InsertedImageObjects` e o
overlay o desenha), **mas os pixels em si só aparecem quando o `Contents`
do PDF é regerado no Salvar**. É a mesma regra do mover/redimensionar da
S14c: o `CurrentBounds` acerta o overlay, mas o conteúdo desenhado continua
sendo o do arquivo.

**Por que ficou como está:** o `IncrementalPatchWriter` só reescreve o
`Contents` no Save. Antes do Save o overlay mostra a posição da
intenção; depois do Save mostra a posição da tinta. É a mesma separação
de "modelo vs arquivo" que o `InsertedImageObjects` implementa — agora ela
é visível para a imagem também.

**Risco se não resolver:** o usuário insere, vê a moldura aparecer, salva,
e a imagem surge na posição esperada. Não há surpresa funcional, só um
intervalo curto entre "moldura desenhada" e "tinta desenhada".

---

## Ferramenta de mutação — preflight da árvore suja (mutação anterior morta no meio)

**Gravidade: MÉDIA** — fechada por `state.py`, registrada para a próxima
sessão que mexer no harness.

A armadilha documentada no harness ("restaurar com `mv` não restaura o
**binário**") era sobre o MSBuild não recompilar por causa do mtime. A
S14d descobriu uma segunda armadilha da mesma família, mas no lado da
**árvore**: um run anterior morto no meio deixa o sítio mutado e o run
seguinte tirava o `md5 antes` de uma árvore **já suja**. Resultado: o
`md5 antes` e o `md5 depois` batiam e o run imprimia
`RESTAURACAO: identica` — sobre uma árvore que tinha a mutação anterior
ainda aplicada. Pior: o `apply.py` do id seguinte não achava a âncora (a
mutação anterior tinha mexido no mesmo trecho), o id saía como
`ANCORA-INVALIDA`, e o relatório culpava a âncora por um estrago que era
de outro run.

`artifacts/mut/state.py` (novo, desta sessão) fecha os dois canais:
classifica cada sítio como `ORIGINAL`, `MUTADO` ou `INDETERMINADO`, e o
`run.sh` se recusa a começar (`exit 3`) se algum dos sítios do `$IDS` não
estiver `ORIGINAL`. Rodar `state.py` direto também é útil para a próxima
janela confirmar que a árvore está limpa antes de planejar.

---

## Ferramenta de mutação — `run.sh` extraía nomes de testes vazios (regex sem dígitos)

**Gravidade: BAIXA** — o relatório saía com `PEGA por 5 teste(s) -> ` sem
dizer QUAIS, e o defeito no harness passava despercebido.

A regex antiga `PDFStudio\.Tests\.Unit\.(Editing|Analysis)\.[A-Za-z]*Tests`
não casa `S14dInsertedBlockTests` — o `14` é dígito. Com ela, todo
resultado saía sem o identificador do teste que pegou a mutação, e o run
imprimia linhas vazias depois do `->`. O nome vazio não era cosmético: era
o que permitia conferir se quem pegou foi o teste que a sessão diz que
mede ou um vizinho por acidente.

Corrigido: `PDFStudio\.Tests\.Unit\.[A-Za-z0-9_.]*Tests\.[A-Za-z0-9_]+` — a
classe aceita dígitos. Agora os nomes saem (medido: `RESULTADO D01: PEGA
por 5 teste(s) -> HitTest_Acha_O_Bloco_Novo ...`).

---

## S15 — Destino de bookmark órfão quando a página destino é excluída

**Gravidade: MÉDIO** — o Acrobat abre com `[悬]` no painel lateral e um
aviso, mas o resto do documento continua navegável. É poluição, não
corrupção; mesmo assim, o DoD da S15 pediu para limpar ou reapontar.

A S15 implementou `ApplyDelete` + planner para excluir página, e refaz
`/Kids` e `/Count` corretamente. Mas o `/Outlines` raiz do catálogo é um
dicionário independente da árvore de páginas: o `/A /D` (destino de cada
ação de bookmark) aponta para um page object por id, e o planner não
percorre `/Outlines` para limpar destinos que viraram órfãos.

**Por que não foi corrigido nesta sessão.** Nenhum PDF do corpus tem
`/Outlines`: `grep -l '/Outlines' tests/corpus/pdf/*.pdf` retorna vazio.
Sem arquivo real para testar contra, "limpar destino" corre o risco de
ser a heurística errada (limpar `/A` inteiro? manter e marcar como
destino inválido? remover o item do outline?). Recolher quando entrar
um PDF com bookmarks — provavelmente S19 (mais corpus real) ou S16
(merge), que vão puxar PDFs com navegação.

---

## S15 — Corpus multipágina continua pequeno (3 páginas)

**Gravidade: BAIXA** — não bloqueia a sessão, mas a evidência S15
(medir reordenação, rotação, exclusão na tinta) cai toda no
`sample-02-texto-3paginas.pdf`. O teste de performance (500 páginas) usa
`LargePdfFactory` (PDF sintético), não arquivo real.

`grep -l '/Count [4-9]' tests/corpus/pdf/*.pdf` retorna só
`sample-02`. Para a Fase 4 toda — e especialmente S16 (merge, que junta
N documentos) — vale a pena ter pelo menos um PDF real de 10+ páginas
para a evidência de "reordenar preserva /Annots de cada página" rodar
em arquivo com anotações reais.

---

## S15 — A função de alocação do alvo do drop foi parar em `PageDropTarget` (Core), não no view-model

**Gravidade: BAIXA** — decisão de design, não defeito.

A conta que decide onde o item arrastado cai (`PageDropTarget.Compute`)
morava no code-behind do `ThumbnailsPanel`. Tirei de lá e pus no Core
porque é pura — recebe `bool`s por item, devolve `int?` — e o test
project não referencia o assembly WPF. O preço é que o Core passa a
conhecer uma decisão de UI (metade de cima vs. de baixo); o benefício é
que a armadilha 11 (mover conjunto preserva ordem relativa) é segurada
por `[Theory]` table-driven em vez de por screenshot.

Se a Fase 4 ganhar uma variante "linha em vez de lista" do painel
(miniaturas em grade, por exemplo), a função já está onde pode ser
reaproveitada.

---

## S16 — TIFF não é decodificado pelo SkiaSharp desta versão

**O que:** o `ImageToPdfNormalizer` chama `SKCodec.Create(stream)` e, nesta
versão do SkiaSharp, um TIFF (inclusive multipágina) devolve `null`. O item
então falha com o motivo legível "TIFF não é suportado pelo decodificador
desta versão" — e não como "arquivo corrompido".

**Por que foi aceito assim:** não há decoder TIFF no SkiaSharp 4.x do
repositório, e embutir um (LibTiff ou similar) é trabalho de outra sessão.
O `ImagePageLayout` já previa N páginas para TIFF multipágina (armadilha 13),
mas como o codec nem abre o arquivo a página vira falha com motivo — que é o
desfecho honesto.

**Risco se não resolver:** um usuário com scan em TIFF vê o item no relatório
de falhas com a causa nomeada; o lote segue. Não corrompe o PDF final. Fechar
exige um decoder TIFF ou usar o qpdf para converter TIFF→PDF (operação de
produtor, fora do normalizador Skia).

---

## S16 — `/AcroForm` e `/Outlines` não são mesclados nem reapontados (só avisados)

**O que:** o `MergePipeline` detecta `/AcroForm` e `/Outlines` nas entradas
(`PdfTrailerProbe`) e **avisa no relatório** que formulários não foram
mesclados e que destinos de bookmark podem apontar para a página errada. Ele
não funde os campos nem reescreve `/Dests` — ambos exigiriam renomear campos
ou recompor o dicionário de destinos, o que um subprocesso (qpdf) não faz por
dentro.

**Por que foi aceito assim:** são as armadilhas 2 e 3 do spec. A alternativa
silenciosa (jogar os formulários/destinos fora) é pior; avisar é o meio
honesto disponível no escopo do merge.

**Risco se não resolver:** um PDF de formulário mergeado tem campos de mesmo
nome colidindo (o valor de um sobrescreve o outro), e bookmarks apontam para a
página do documento original. O usuário é avisado no relatório, mas o arquivo
final carrega os destinos errados. Reapontar é trabalho da S25 (segurança) ou
de um merge mais esperto.

---

## S16 — Imagem é recomprimida pelo Skia (perda) em vez de XObject sem perda

**O que:** a normalização de imagem sai por `SKDocument.CreatePdf` (Skia),
que **recomprime** o raster em vez de inseri-lo como XObject `/DCTDecode` sem
perda. Medido: um PNG de 400×400 entra como JPEG interior do Skia no PDF
intermediário.

**Por que foi aceito assim:** é a decisão D12 do spec — gerar o PDF
intermediário por biblioteca testada (`SKDocument.CreatePdf` é legível pelo
PdfPig) em vez de escrever um writer novo, porque "PDF inválido" é o pior
desfecho da sessão. O caminho de trocar só o normalizador de imagem por
`ImageStreamBuilder` + writer mínimo já está mapeado no spec.

**Risco se não resolver:** perda de qualidade em imagem que já era JPEG, e
aumento de tamanho (o SKDocument não faz downscale agressivo de JPEG). A
armadilha 15 (downscale de imagem gigante) ainda é aplicada antes, então o
pixel count é o necessário para o DPI alvo.

---

## S16 — Fonte do TXT é embutida inteira (~284 KB/face)

**O que:** o `TextToPdfNormalizer` usa fonte base-14 `/Courier` com
`/WinAnsiEncoding`, mas o Skia **embute o TTF completo** como `/FontFile2`.
Medido: PDF de 2 páginas com duas linhas de texto ficou com 568 KB (a fonte é
a maior parte).

**Por que foi aceito assim:** segue a política da S14 (fonte inteira, não
subset) para não introduzir um subsetter em runtime. Para TXT de notas é
aceitável; para TXT longo o custo cresce.

**Risco se não resolver:** um "CRIAR PDF" de vários .txt grandes produz um
PDF pesado só de fonte. Mitigação já no spec: fonte base-14, sem subset. Fechar
exige embutir só o glifo usado ou usar fonte já do sistema sem embutir.

---

## S16 — Verificação de espaço em disco não implementada (armadilha 17)

**O que:** o spec lista "verificar espaço em disco antes de começar (50
arquivos geram temporários grandes)". O `MergePipeline` **não** confere
`DriveInfo.AvailableFreeSpace` antes de criar o diretório de temporários.

**Por que foi deixado de fora:** a gravação é em `.tmp` ao lado do destino e o
`finally` limpa tudo; se o disco lotar no meio, o qpdf falha e o item entra no
relatório com o motivo da exceção (I/O). Não é silencioso.

**Risco se não resolver:** em disco quase cheio, o usuário descobre a falta de
espaço pelo erro do qpdf no último item em vez de um aviso antes de começar.
Baixa gravidade; registrar para a S24 (compressão) olhar junto.

---

## S16 — A tela `CRIAR PDF` está fora do projeto de teste (igual à S14c)

**O que:** `CreatePdfPanel`/`CreatePdfViewModel` moram em `PDFStudio.UI`
(`net10.0-windows`), que o projeto de teste de unidade (`net10.0`) não
referencia. A lógica (adicionar/ordenar/remover/criar) está coberta por testes
do view-model; o XAML e o drag-and-drop só têm a captura de tela como rede.

**Por que foi aceito assim:** é a mesma limitação da S14c — WPF fora do alvo
de teste. O `CreatePdfViewModel` foi desenhado para ser unit-testável
(`IMergePipeline`/`IMergeFileDialog` injetáveis), e os 11 testes de evidência
S16 medem o pipeline de ponta a ponta em documento real.

**Risco se não resolver:** uma regressão de WPF na tela só aparece se alguém
capturar a tela de novo. O drag-and-drop sintético é instável no Windows
(OpenFileDialog reescreve o campo), então a S16 não tem captura visual do
ciclo completo — a evidência do pipeline é headless com tinta.


---

## Ambiente — `DoD_1000Comandos_SemDegradacao` falha às vezes com `UnauthorizedAccessException`

**O que:** durante as rodadas do harness de mutação da S18 (2026-09-16), o teste
`PDFStudio.Tests.Unit.Editing.EditingIntegrationTests.DoD_1000Comandos_SemDegradacao`
falhou uma vez com `System.UnauthorizedAccessException : Access to the path is
denied.` dentro de `Workspace.Create` → `FileSystem.MoveFile`
(`src/PDFStudio.Core/Editing/Workspace.cs:79`). Rodado isolado, passa; a suíte
completa voltou a passar (923 verdes) na execução seguinte.

**Por que foi aceito assim:** é falha de **ambiente/ordem de execução**, não de
lógica — o teste move arquivos de workspace e pegou um caminho travado deixado
por uma execução anterior (o harness roda a suíte muitas vezes em sequência).
Não há relação com a S18: nenhum código de imagem toca o workspace de edição.

**Risco se não resolver:** a suíte pode ficar "vermelha por acidente" e alguém
atribuir a falha à sessão errada — exatamente o que quase aconteceu aqui. Se
reaparecer, investigar se `Workspace.Create` deveria tratar destino existente
(com retry ou limpeza do diretório residual) em vez de deixar o `File.Move`
estourar.

**Como reproduzir:** `dotnetw test -c Release --no-build` repetidas vezes em
sequência; a falha é intermitente (1 ocorrência em ~12 execuções completas).


---

## S19 — Dicionário do reconhecedor não tem o `Ã` maiúsculo

**O que:** `models/ocr/latin_dict.txt` (185 linhas, PP-OCRv3 latin) cobre as
minúsculas acentuadas do português e as maiúsculas `Á É Í Ó Ú Â Ê Ô`, mas **não
contém o `Ã` maiúsculo** (tem o `ã` minúsculo e o `Õ` maiúsculo). Um texto em
"CONSULTORIA ÃO" sai com o caractere mais próximo.

**Por que foi aceito assim:** é lacuna do **modelo**, não do código. Corrigir
exigiria trocar de dicionário (e portanto de modelo) ou retreinar — fora do
escopo da S19 e do princípio "não inventar dado de teste". O que a sessão fez
foi **documentar e travar**: `S19CtcDecoderTests.Dicionario_CobreMaiusculasDoPortuguesMenosOTil`
falha de propósito se um modelo futuro incluir o caractere, obrigando a rever
esta nota. Registrado também em `DEPENDENCIAS.md`.

**Risco se não resolver:** textos com `Ã` maiúsculo saem errados — e como a
camada é invisível, o defeito só aparece na busca. Avaliar um modelo
`latin_PP-OCRv4`/`eslavo` ou um dicionário estendido numa sessão futura.

---

## S19 — `BuscaEmPdfGrande_DeveCompletarRapido` (S06) tem folga de ~20% em suíte

**O que:** o teste de orçamento da S06 (300 mil termos, `indexTime < 30_000` ms)
faz **9 s isolado** e **~25 s dentro da suíte completa** (medido antes da S19
existir: 923 testes, `FullyQualifiedName!~S19`). Ou seja, a folga real do
orçamento é de ~20%, não de 3x.

**Por que foi aceito assim:** o orçamento é de parede (wall clock) dentro de um
processo de teste que roda tudo em paralelo; ele mede a máquina tanto quanto o
código. A S19 **não piorou** esse número — pelo contrário: com o motor
compartilhado e os testes de OCR serializados, a medição na suíte completa ficou
em **23 s** (melhor que o baseline sem S19). Nenhuma asserção foi afrouxada.

**Risco se não resolver:** qualquer sessão que acrescente trabalho de CPU à
suíte pode estourar os 30 s de novo. Se isso acontecer, a saída honesta é medir
o índice **fora** da janela de saturação (ex.: coleção não paralela para a classe
de performance), e **não** aumentar o orçamento.

---

## S19 — OCR ainda não tem painel na interface

**O que:** a S19 entregou motor, camada pesquisável e lote como **biblioteca**
(`PDFStudio.OCR`, `SearchableTextLayerBuilder`, `IncrementalPatchWriter.ApplySearchableLayer`,
`OcrBatch.Run`). Não há view model, diálogo nem barra de progresso em
`PDFStudio.UI` — o lote é exercitado por teste, não pela janela.

**Por que foi aceito assim:** o spec da S19 é motor + camada + lote; a fiação de
UI é o mesmo padrão das S16/S17 (que também ficaram para as sessões de UI, e por
isso o `MAPA_ESTADO.md` já registra "as duas últimas sessões não ligaram os
comandos à interface"). A S20 (edição de escaneado) é o lugar natural de
consumir isso.

**Risco se não resolver:** nenhum usuário consegue rodar o OCR pela interface
ainda; o recurso existe e não está alcançável.

**Medido em 2026-09-18 — é mais forte do que "falta o painel":** não existe
**nenhum consumidor** do projeto no código que vai para o usuário.

```
$ grep -rin "PDFStudio\.OCR" --include=*.csproj src/ tests/
src/PDFStudio.Batch/PDFStudio.Batch.csproj:22   (um COMENTARIO, não referência)
src/PDFStudio.OCR/PDFStudio.OCR.csproj:4,16     (o próprio projeto)
tests/unit/PDFStudio.Tests.Unit/...csproj:27    (o projeto de teste)
```

Só o **projeto de teste** referencia `PDFStudio.OCR`; nenhum projeto de `src/`.
O `dotnet publish` do App confirma pela outra ponta: `PDFStudio.OCR.dll` **não
aparece** na lista de saída. Consequências em cadeia, todas medidas:

- `RapidOcrEngine` **nunca é instanciado** no aplicativo (os únicos usos de
  `OcrModelSet.FromDirectory` estão em `tests/`).
- O lote **declara** `BatchOperation.Ocr` como indisponível, com motivo honesto
  (`BatchCatalog.SemMotorDeOcr`) — o projeto sabe que não há motor ligado.
- `AppPaths.ModelsDirectory` é **código morto**: só é definido e criado em
  `EnsureCreated()`, **nunca lido**.
- O instalador da S26 embarca **14 MB de `models/`** (`publish.ps1` copia "para o
  app funcionar SEM INTERNET") que **nada no aplicativo carrega**.

Corolário para a S26: o pacote carrega 14 MB de modelos sem consumidor. Ou o
consumo entra junto (a fiação de UI do OCR), ou os modelos saem do pacote até
existir quem os leia.

**Cuidado com o método de busca:** um `grep "Ocr"` **case-sensitive** não acha
`PDFStudio.OCR` — foi assim que a primeira leitura desta janela concluiu, errado,
que "ninguém referencia". Toda afirmação de ausência aqui precisou de controle
positivo no mesmo ponto (`grep -i` achando a referência do teste).

**Destino (2026-09-18): sessão `S20b`** — `SESSOES/S20b_UI_OCR_Escaneado.md`,
linha `[ ]` na Fase 5 do `INDICE.md`. O levantamento do terreno feito para
escrevê-la acrescentou dois fatos que mudam o tamanho do serviço: (a) os modelos
que o instalador embarca ficam em `<appdir>\models\ocr` e o único caminho que o
código conhece (`AppPaths.ModelsDirectory`) aponta para
`%LOCALAPPDATA%\PDFStudioLocal\models`, que **está vazio numa máquina limpa**;
(b) **não existe** caminho de produção que renderize a página na resolução da
imagem — os testes da S20 desenham o scan à mão (`S20Support.Desenhar`) e nunca
renderizam.

**RESOLVIDA (2026-09-18, S20b):** o OCR da página está na interface — item de
menu "Documento → Reconhecer texto da página" com disponibilidade medida na
abertura (item desabilitado com o caminho procurado no tooltip), motor `Lazy`
único criado fora da thread de UI, progresso por fases **sincrono** (o padrão
`Progress<T>` fora de ordem da S19 não entrou), cancelamento, recusas com o
motivo na barra de status e a camada pesquisável gravada no salvamento
(`ApplyScannedEdit` com patch só-de-camada, que **substitui** a camada OCR velha
pela marca `LayerMarker` — rodar o OCR duas vezes não duplica texto). O painel
da S18 ganhou dono (janela modal "Documento → Pré-processamento da página") e o
perfil escolhido é amarrado ao `Recognize` — com o aviso de que deskew/
perspectiva podem custar a recusa de grade. `PDFStudio.OCR.dll` e
`PDFStudio.ScannedEdit.dll` saem no publish. **Fechada na evidência visual
(2026-09-19):** ciclo completo provado no publish self-contained (abrir →
classificar → OCR → salvar → reaberto → texto pesquisável no disco, `qpdf
--check` limpo) — e a evidência pegou seis defeitos de costura que a suíte não
alcancava (botão congelado, Salvar cego às camadas, lock do Pdfium no
`File.Replace` — "Salvo:" nunca tinha aparecido em log de máquina —, camada
duplicada pelo caminho anexo da S19, mensagem 0-based, painel modal no meio do
OCR); ver §"Verificação final" do doc da S20b. **Sobrou (destino S20c):** o OCR
de página inteira não habilita edição de região — o `OcrPage` produzido é
guardado, mas a S20c é quem o consome no painel de regiões.

---

## S20 — A edição de região não está na interface

**O que:** a S20 entregou a cadeia inteira como **biblioteca**: `TextMaskBuilder`
e `BackgroundReconstructor` (`PDFStudio.ImageEngine`), `ScannedEditPlanner`,
`ScannedRegionEditor`, `ScannedTextRenderer` e `ScannedEditWriter`
(`PDFStudio.ScannedEdit`) e `IncrementalPatchWriter.ApplyScannedEdit` (Core).
Não há view model, modo de edição, preview na tela nem painel de fonte/cor/corpo
em `PDFStudio.UI` — a edição é exercitada por teste, não pela janela.

**Por que foi aceito assim:** o spec da S20 é a reconstrução de região; a fiação
de UI é o mesmo padrão da S16/S17/S19 (que também ficaram para as sessões de UI).
A S20 é o **consumidor** do OCR da S19: com a biblioteca pronta, a janela passa a
ter o que mostrar.

**Risco se não resolver:** nenhum usuário consegue trocar um valor dentro de um
scan pela interface ainda — que é a funcionalidade mais visível da Fase 5.

**Destino (2026-09-18): sessão `S20c`**, que vem **depois** da `S20b` (a fiação
do OCR). A ordem não é preferência: sem um `OcrPage` produzido pela interface o
`ScannedEditPlanner` não tem o que planejar, então fiar a região primeiro
obrigaria a UI a inventar uma fonte de `OcrPage`. O terreno medido para a S20b
mostrou uma coisa que a S20c herda: **o preview a 400% que o DoD da S20 pede já
está pronto e ninguém chama** — `ScannedTextRenderer.PreviewZoom = 4.0` com
`CropZoom`/`CompareZoom`, e o resultado de `ScannedRegionEditor.Edit` sai
**dono de 4 bitmaps** (~33 MB cada num scan 2500×3300) e é `IDisposable`.

---

## S20 — O arquivo cresce ao salvar um scan (imagem nova em `/FlateDecode` cru)

**O que:** a imagem editada entra no arquivo como **amostras RGB cruas** em
`/FlateDecode` (`ImageStreamBuilder.BuildFromRgb`), não como JPEG. Num scan de
2500×3300 isso são ~24 MB de amostras por edição; uma página com 5 regiões
editadas grava 5 versões inteiras da imagem.

**Por que foi aceito assim:** é o preço de "resto da imagem intacto" **por
igualdade exata** — o contrato proíbe reescrever o PDF e a prova do DoD é
comparação byte a byte fora da região. Passar por JPEG recomprimiria a página
inteira e a prova viraria tolerância; passar por PNG seria uma volta completa de
codificação sem perda para chegar aos mesmos bytes. Gravar **uma** imagem nova
por página (em vez de uma por região) é a otimização óbvia e não foi feita.

**Risco se não resolver:** o arquivo cresce dezenas de MB por edição num scan
grande. É trabalho da **S24 (compressão)** — e a S24 precisa saber que a decisão
de "sem perda" aqui é deliberada, não descuido.

---

## S20 — Texto sublinhado é tratado como pauta (limitação declarada)

**O que:** a pauta é reconhecida por geometria — o maior traço **contínuo** da
linha cobrindo ≥ 80% da largura da região. Um texto **sublinhado** tem
exatamente essa geometria, então o sublinhado é poupado e **sobrevive** à
edição: trocar a palavra deixa o risco antigo embaixo do texto novo.

**Por que foi aceito assim:** o critério oposto (tratar todo traço longo como
tinta) abriria um **buraco na pauta** do papel pautado — um defeito mais comum e
mais visível. A limitação está escrita no código
(`TextMaskBuilder`, seção "Limitação conhecida") e no `MAPA_ESTADO.md` §25.

**Risco se não resolver:** quem editar um campo sublinhado de formulário vai ver
o sublinhado antigo. A saída correta é distinguir pauta de sublinhado por
**posição relativa à linha de base** (a pauta fica abaixo dos descendentes; o
sublinhado fica colado na linha de base), o que precisa de um caso de teste com
formulário sublinhado — não existe no corpus.

---

## S20 — A ponte Skia ↔ OpenCV está duplicada com a S19

**O que:** `PDFStudio.ScannedEdit.SkiaBitmapBridge` e
`PDFStudio.OCR.SkiaInterop` fazem a **mesma** conversão (bitmap Skia ↔ `Mat`
OpenCV, com a mesma armadilha de ordem `B,G,R,A` e a mesma cópia linha a linha
por causa do `RowBytes`). São duas implementações da mesma verdade.

**Por que foi aceito assim:** a da S19 é `internal` àquele projeto, e o OCR não
pode ser referenciado daqui sem inverter a dependência (o OCR não sabe o que é
editar PDF). Unificar exige um projeto comum de interop — decisão de
arquitetura, não de sessão.

**Risco se não resolver:** uma correção na ordem de canais aplicada só num dos
lados deixa o outro errado, e o sintoma (cor trocada) aparece longe da causa.
Ver `DEPENDENCIAS.md`.

---

## Ferramenta de mutação — fixture em tons de cinza esconde a troca de canais

**O que:** a mutação `V15` da S20 troca a ordem RGB→BGR na extração de amostras
(`SkiaBitmapBridge.ToRgb`) e **sobrevivia**: o scan sintético da S20 é preto
sobre branco, e com `R = G = B` trocar R por B **não muda um pixel**. Todos os
testes de gravação comparavam pixels de uma imagem acinzentada e passavam com a
cor invertida.

**Por que foi aceito assim:** não foi aceito — o furo foi **fechado** com o teste
`S20GravacaoTests.TintaColorida_SaiNaCorCertaNoArquivo`, que desenha a linha em
vermelho (`SKColor(200, 30, 40)`) e exige, no arquivo salvo, pixels com
`R > 150 && B < 100` e **zero** pixels com a relação inversa. Com o teste no
lugar, a mutação passa a ser pega.

**Lição para as próximas sessões:** uma comparação por pixel só prova a ordem
dos canais se **algum** pixel do fixture tiver canais diferentes entre si. Vale
auditar os outros fixtures do projeto que afirmam comparar cor.

---

## S20 — `S20Support.Tinta` chama de tinta o papel que não é branco (região degenerada)

**O que:** `S20Support.Tinta` e `TintaNaFaixa` medem a caixa dos pixels que **não
são brancos** (`> 235` nos três canais). Num papel branco isso é a letra; num
papel **cinza** (198) ou numa foto com **sombra**, o papel inteiro é não-branco e
a caixa medida passa a ser a faixa (ou a página). A região editada sai do tamanho
da faixa, o texto novo é esticado para preenchê-la e o teste deixa de medir o que
diz medir. Foi assim que **duas mutações sobreviveram** ao harness da S20 (a
ordem limpar-pauta × dilatar e o preenchimento com branco fixo).

**Por que foi aceito assim:** não foi aceito — os dois casos foram fechados
(`S20Support.LetraNaFaixa`, que mede a tinta **escura**, e a região justa no teste
de fundo cinza). **O que ficou pendente:** os testes de **sombra**
(`FotoComSombra_*`, `Reconstrucao_NaoEscreveForaDaMascara`) continuam medindo a
região degenerada. Eles ainda pegam as mutações que lhes cabem (V05, medido),
porque a máscara e o retângulo da reconstrução saem de `Cv2.BoundingRect(mask)` —
do **mapa de tinta**, não do polígono —, e o mapa de tinta num gradiente suave
marca só a letra. Ou seja: as asserções sobre o **bitmap** estão certas por
construção, mas qualquer asserção nova sobre `Area(regiao)` num teste de sombra
vai medir a caixa errada.

**Risco se não resolver:** a próxima sessão (ou a revisão) que escrever um teste
de sombra com `Area(regiao)` vai medir a página inteira achando que mede a linha
— e vai passar.

---

## S20 — a segunda aplicação da máscara no inpaint é redundante (mutação equivalente)

**O que:** `BackgroundReconstructor.ReconstruirComInpaint` termina com
`corrigido.CopyTo(recorte, recorteMask)`. Trocando por `CopyTo(recorte)` — sem
máscara — **nenhum pixel muda**: o `Cv2.Inpaint` (Telea) já devolve a entrada
intacta fora da máscara. Medido: o teste `Reconstrucao_NaoEscreveForaDaMascara`
compara **todos** os pixels fora da máscara e não achou um só diferente com a
mutação aplicada.

**Por que foi aceito assim:** o `CopyTo` com máscara **fica** no código, como
garantia **estrutural** — ele não depende de o OpenCV continuar se comportando
assim, e é o que torna "a reconstrução só escreve na região" uma propriedade do
nosso código, não uma promessa de biblioteca. O que não existe é uma decisão
*observável* ali: por isso o harness não tem (e não pode ter) um id que a meça, e
o id `V07` mede a outra decisão da mesma função — a **moldura** de onde sai a cor
do fundo. Está escrito no comentário do caso `s20` em `artifacts/mut/run.sh`.

**Risco se não resolver:** nenhum funcional. O risco é de leitura: quem vir o
`CopyTo(recorte, recorteMask)` pode achar que ele é o que impede o vazamento do
inpaint e "otimizar" removendo o recorte — o que não muda o resultado, mas
também não é o que segura a garantia.

---

## Ferramenta de mutação — o harness **não está versionado** (`artifacts/` é ignorado)

**O que:** o harness de mutação inteiro — `artifacts/mut/apply.py` (as 100+
mutações com âncora), `run.sh` (as sessões, os filtros, os alvos), `state.py`
(o preflight da árvore suja) e todos os `run-*.log` — vive em
`PDFStudioLocal/artifacts/mut/`, e o `.gitignore` do projeto ignora
`artifacts/`. `git ls-files PDFStudioLocal/artifacts/mut` devolve **vazio**: o
harness que o DoD de toda sessão exige **não existe em nenhum commit**.

**Por que foi aceito assim:** a regra do projeto é "`artifacts/` ignorado" (é a
pasta de saída de análise e evidência, dezenas de MB de PNG/PDF que não devem
entrar no repositório). O harness caiu dentro dela por estar no mesmo lugar, e
como o diretório **persiste no disco** entre janelas, as sessões S14b a S20 o
reusaram sem perceber o problema.

**Risco se não resolver:** um clone limpo (ou qualquer `git clean -xdf`) apaga o
harness inteiro — as âncoras de todas as sessões, os filtros, os logs. E é o
artefato que prova a parte mais forte do DoD. A correção é barata e não muda a
política de artefatos: mover o harness para `tools/mut/` (versionado) ou
acrescentar a exceção `!artifacts/mut/` ao `.gitignore`. **Não foi feito nesta
janela** porque mexer no `.gitignore` muda a política de artefatos do projeto —
é decisão do usuário, não escopo da S20.

---

## Documentação — `MAPA_ESTADO.md` sem as seções §25–§27 (S17, S18, S19)

**O que:** a S17, a S18 e a S19 foram executadas e commitadas, mas o
`MAPA_ESTADO.md` só recebeu a atualização do **cabeçalho** e da **tabela de
números**: as seções de corpo (§25, §26, §27) nunca foram escritas. A S20 levou o
número **§25** (o seguinte ao §24, da S16) e a lacuna está registrada numa nota
de numeração dentro do mapa.

**Por que foi aceito assim:** os relatórios de entrega daquelas três sessões
foram entregues em conversa e **não** ficaram em arquivo — os arquivos
`SESSOES/S17_*.md`, `S18_*.md` e `S19_*.md` são as **especificações**, não os
relatórios. Reconstruir as seções a partir delas seria inventar conteúdo, o que
o contrato proíbe. Registrado como dívida em vez de preenchido com suposição.

**Risco se não resolver:** o mapa é a fonte que a revisão usa para conferir o que
foi entregue; sem as três seções, o que a S17/S18/S19 entregaram (e o que **não**
entregaram) só existe no histórico do git. Se as janelas dessas sessões ainda
estiverem acessíveis, o barato é colher os relatórios de lá e escrever as três
seções — sem reabrir o escopo delas.


---

## S20a — Página com `/Rotate`: a imagem salva sai **girada** (achado da revisão S20, medido) — **FECHADA em 2026-09-17 pela S20a**

> **Estado:** fechada. O portão existe (`ScannedEditPlanner.Plan` recebe
> `pageRotation` e recusa qualquer valor diferente de zero, antes do casamento de
> imagem), com teste por rotação (`S20RotacaoTests`) e evidência em arquivo real
> com `/Rotate 180`. O **tratamento completo** — aceitar a página girada — ficou de
> fora de propósito e virou a entrada seguinte. O texto abaixo é o registro do
> achado, preservado como foi escrito pela revisão.
>
> **Lacuna de evidência fechada no turno noturno de 2026-09-20** (commit
> `3c1002b`): o `Medicao_NaPaginaComRotate180_AGradeExibidaVoltaGirada` agora
> imprime as porcentagens medidas (igual ao giro / igual ao original) via
> `ITestOutputHelper` — o número "65 %" saiu do comentário e sai da execução.
> As asserções não mudaram.

**O que:** a S20 assume que "o bitmap renderizado na resolução da imagem **é** a
grade de amostras do XObject" e verifica isso **por dimensão**
(`ScannedEditPlanner.TolerancePx = 1`). Dimensão é condição necessária e **não**
suficiente: não diz nada sobre **orientação**. O bitmap do PDFium é a **vista
exibida** (rotação aplicada — é o que `IPdfDocument.GetPageSize` e
`PageGeometryTests` documentam), e o XObject está no espaço do **conteúdo**.
Numa página com `/Rotate` os dois espaços não são o mesmo.

Medido com sonda descartável (`%TEMP%\s20rot`, fora do repositório), gravando o
**próprio bitmap renderizado** de volta como XObject, sem editar nada — assim a
diferença só pode ser de orientação:

| Caso | Bitmap renderizado | Planejador | Resultado da gravação identidade |
|---|---|---|---|
| retangular, `/Rotate 0` | 600×800 | aceita | **100,00 % idêntico** (controle) |
| retangular, `/Rotate 90` | 800×600 | **recusa** (dimensão trocada) | não grava |
| retangular, `/Rotate 180` | 600×800 | **aceita** | **100,00 % igual ao giro de 180°** |
| quadrada, `/Rotate 0` | 600×600 | aceita | **100,00 % idêntico** (controle) |
| quadrada, `/Rotate 90` | 600×600 | **aceita** | **100,00 % igual ao giro de 90°** |

Nos cinco casos o prefixo do arquivo continua byte-idêntico: **não é defeito do
gravador incremental**, é do espaço de coordenadas.

Consequência: numa página com `/Rotate 180` (o que um scanner de ADF produz
quando o papel entra virado) a edição de uma região aplica a máscara na posição
**espelhada** e **gira a fotografia inteira 180°** ao salvar. O caso
`/Rotate 90/270` com imagem **não** quadrada é recusado **por acidente** de
dimensão, com mensagem que manda renderizar na resolução da imagem — conselho
que não resolve, porque a resolução já estava certa.

**Mesma causa raiz, herdada da S19:** `SearchableTextLayerBuilder.FromOcr`
converte bitmap→pontos com **inversão de Y e nada mais**, e o texto invisível é
desenhado no espaço de **conteúdo**. Numa página rotacionada a camada pesquisável
cai no lugar errado (a busca "acha" e destaca em outro ponto). A S20 grava a
camada por esse mesmo caminho.

**Como foi fechada (S20a):** portão no planejador (`pageRotation != 0` → recusa,
com o número na mensagem), **antes** do casamento de imagem, para que o motivo
fale de rotação e não de resolução. `int pageRotation` é parâmetro
**obrigatório**, não opcional: um padrão `0` é um portão que o próximo chamador
esquece em silêncio. Medição que sustentou o desenho (sonda `%TEMP%\s20rot\ctm`):
`ImageObject.Ctm` **não** carrega o `/Rotate` (é `[300 0 0 400 0 0]` nos cinco
casos) e `BoundingBox` dá a **mesma caixa** com `/Rotate 0` e `/Rotate 180` — ou
seja, **nenhum** par de caixas do `ImageObject` distingue 180 de 0, que é
exatamente por que o portão por dimensão deixava o caso mais grave passar. A
rotação tem de vir de `PageModel.Rotation`.

**Risco se não resolver:** era o único defeito desta fase que **corrompia arquivo
do usuário** — e em silêncio, porque o PDF abre e a imagem "existe". Resolvido
pela recusa.

---

## S20a — Página com `/Rotate`: edição por região fica **recusada** (tratamento completo não implementado)

**O que:** a S20a fecha o buraco pelo caminho barato e seguro — recusar. Numa
página com `/Rotate` diferente de zero o usuário **não consegue** editar texto
dentro da imagem: o planejador devolve `SupportsRegionEditing = false` com o
motivo na mão. É estritamente melhor que antes (antes: aceitava e corrompia), mas
é uma classe de documento que o produto não atende — e `/Rotate 180` é o que sai
de um scanner de ADF com o papel virado.

**O que falta para aceitar:** três coisas, nesta ordem de custo.

1. **Grade de amostras.** O caminho inteiro (máscara, reconstrução do fundo,
   desenho do texto) roda no espaço **exibido**, e a gravação precisa das amostras
   no espaço do **conteúdo**. Como o `/Rotate` é múltiplo de 90°, a conversão é
   uma **rotação da grade por pixel** (sem reamostragem): basta girar o bitmap
   editado por `-rotation` (sentido horário) antes de virar XObject. O portão de
   dimensão passa a comparar `(W,H)` com `(W,H)` para `0`/`180` e com `(H,W)` para
   `90`/`270`.
2. **Camada pesquisável.** `SearchableTextLine` só sabe representar texto
   **horizontal** e `BuildContentStream` emite `Td` — numa página girada o texto
   invisível precisa de `Tm` (numa página com `/Rotate 180` o texto da camada é
   desenhado de cabeça para baixo no espaço do conteúdo, que é o normal). Isso
   mexe em API pública da **S19**, e é a razão principal de o tratamento não caber
   numa sessão P de correção.
3. **Teste por rotação** com o bitmap renderizado voltando como XObject: a
   identidade tem de dar **100,00 % idêntico** em `0`, `90`, `180` e `270` (com o
   `0` de controle no mesmo binário). É a medição que a revisão da S20 já fez do
   outro lado — do lado do defeito.

**Por que foi adiado:** é **feature**, não correção: passa a aceitar uma classe de
documento que hoje é recusada, e a S20a foi aberta como correção de revisão (o
padrão da casa, como a S03a: "nada de feature nova, só endurecer o que já
existe").

**Risco se não resolver:** o produto recusa uma fatia real dos scans. Não há
risco de corrupção — a recusa é explícita e testada.

---

## S14b — O comentário do `ImageObject.Ctm` diz que a matriz carrega o `/Rotate`, e ela **não** carrega

**O que:** `ImageObject.Ctm` está documentado como "CTM em vigor no momento do
desenho — já com o `cm` desta imagem concatenado, e com todo `cm` externo e
`/Rotate`". Medido na S20a com sonda descartável, em cinco arquivos
(`/Rotate 0/90/180`, imagem retangular e quadrada): o `Ctm` é `[300 0 0 400 0 0]`
**nos cinco**, ou seja, é a matriz do **conteúdo** e não tem `/Rotate` nenhum.
Quem carrega a rotação é `BoundingBox` (passa de `300×400` para `400×300` com
`/Rotate 90`).

**Por que foi adiado:** é comentário errado em código da S14b, e o contrato manda
registrar em vez de corrigir por conta própria numa janela que não é dela. A
medição está aqui e o valor correto é este.

**Risco se não resolver:** quem acreditar no comentário vai usar o `Ctm` como se
ele estivesse no espaço exibido e errar a conta em toda página girada — foi
exatamente o que a revisão da S20 quase fez ao recomendar "passar o
`ImageObject.Ctm` para dentro do `Plan`". O valor certo tem de vir de
`PageModel.Rotation`.

---

## S20 — `ScannedEditOptions.FontFamily` é ignorado (opção anunciada e não entregue)

**O que:** `ScannedTextStyle.With` copia `options.FontFamily` para `Family`, mas
`ScannedTextRenderer.ResolveTypeface` decide por **grupo** (`"serif"` /
`"monospace"` / default). Quem passar o **nome** de uma fonte — que é o que o
nome do campo promete, e o que o DoD chama de "ajuste manual de fonte" — cai no
default e recebe **Segoe UI**, sem aviso nenhum.

**Por que foi adiado:** não há UI chamando a opção; o caminho está latente.
Corrigir é escolher entre tentar o nome literal antes do grupo ou renomear o
campo para `FontGroup` e documentar — decisão de produto, não de revisão.

**Risco se não resolver:** no dia em que o painel de edição existir, o usuário
escolhe "Arial" e o texto sai em outra fonte, sem nenhuma mensagem. É
funcionalidade anunciada que não funciona.

---

## S20 — Máscara com N regiões: caminho sem cobertura e limpeza da pauta apaga a **linha inteira**

**O que:** `TextMaskBuilder.Build`/`BuildWithReport` aceitam
`IReadOnlyList<Point[]>` e o relatório reporta `Regions`, mas **todo** chamador
(`ScannedRegionEditor` e os 10 testes) passa **uma** região. E
`ClearRuleRows` faz `mask.Row(linha).SetTo(Scalar.All(0))` — a linha **toda** da
máscara, não a faixa `[rect.Left, rect.Right)`.

Com uma região é inofensivo (todos os pixels da máscara já estão dentro do
retângulo). Com duas regiões cujas linhas coincidam — duas colunas na mesma
altura, ou dois objetos de OCR na mesma linha — a limpeza da pauta de uma apaga a
máscara da outra naquela linha, e o texto antigo da segunda **sobrevive**
(fantasma, o defeito que a sessão existe para evitar).

**Por que foi adiado:** a API multi-região não é usada por ninguém hoje; a
correção mexe numa assinatura pública de um projeto já comitado.

**Risco se não resolver:** o caminho multi-região é uma armadilha armada para a
próxima sessão que quiser "aproveitar" a API para editar várias regiões de uma
vez. Ou o `SetTo` vira recorte por `rect`, ou a assinatura passa a ser uma região
por chamada — e um teste com duas regiões na mesma linha é o que prova a
correção.

---

## S20 — ~~A mensagem de recusa do `ImageStreamBuilder` perdeu o nome do arquivo~~ **RESOLVIDA (2026-09-20, turno noturno)**

**O que era:** antes da extração para `FromRgb`, a recusa era
`"'{fileName}' nao pode ser comprimido."`; depois da extração passou a ser
`"A imagem nao pode ser comprimida."` — o `fileName` chegava em
`BuildFromBytes` e deixou de ser usado nesse ramo.

**Como foi resolvida:** `FromRgb` recebe o nome de novo (`dd7128e`) —
`BuildFromBytes` propaga o do arquivo importado e `BuildFromRgb` (caminho da
região da S20c) passa `"regiao da pagina"`. Filtro `S20*` 110/110.

---

## S20 — ~~`ScannedRegionEditor.Edit` é síncrono e não reporta progresso~~ **RESOLVIDA na S20e (2026-09-20, turno noturno)**

**O que era:** a API propaga `CancellationToken` e os passos pesados o checam, mas
`Edit` é síncrono: fechamento morfológico 9×9 + `Inpaint` + `ToRgb` de uma página
de 2500×3300 rodavam **na thread que chamar** — e a S20c chamava na thread da UI.

**Como foi resolvida:** `ScannedEditSession.PreverAsync` (commit `a33da8d`) — o
worker roda o Edit sobre uma **cópia** do bitmap corrente (nunca toca no estado
da sessão); a adoção volta na thread chamadora e recusa se o estado andou no
meio (corrida provada determinística). A VM usa `AsyncRelayCommand` com
cancelamento e adoção exclusiva da última previsão. Relatório de progresso
tipo `IProgress` ficou de fora: o cancelamento cobre o caso real (usuário
desiste/fecha), e uma barra de progresso num Edit de ~1–3 s seria ornamento.
Suíte **1422/1422**, App 0/0.

**Contexto original:**

**Por que foi adiado:** sem UI, não há thread de interface para travar. O
consumidor é quem decide o `Task.Run`.

**Risco se não resolver:** a primeira janela que ligar o botão "editar texto da
imagem" congela a interface por segundos, sem barra de progresso nem
cancelamento — o contrato (§4) proíbe travar a UI.

---

## Ferramenta — a sonda da revisão S20 **não está versionada** — **resolvida em parte pela S20a**

> **Estado (2026-09-17):** o **achado** deixou de ser sonda: virou
> `S20RotacaoTests.Medicao_NaPaginaComRotate180_AGradeExibidaVoltaGirada`, que
> refaz a medição na suíte (100,0000 % igual ao giro de 180°, 65,0000 % igual ao
> original, prefixo byte-idêntico). O **harness de mutação continua fora do git**
> (`artifacts/` é ignorado pelo `.gitignore`), e é essa a dívida que sobra — o
> caso `s20a` que esta sessão acrescentou só existe nesta máquina.

**O que:** a medição do achado `/Rotate` foi feita com uma sonda descartável em
`%TEMP%\s20rot\` (um gerador Python de PDFs com `/Rotate 0/90/180`, incluindo o
caso de imagem quadrada, e um projeto `net10.0` que referencia os projetos do
repositório). Ela **não** foi para o repositório, de propósito: o achado tem de
virar **teste** na correção (S20a), não uma sonda paralela.

**Por que foi aceito assim:** sonda descartável é a receita da casa para medir
comportamento de biblioteca antes de escrever código (o projeto já pagou por
adivinhar). Versioná-la criaria um segundo caminho de verificação que ninguém
mantém.

**Risco se não resolver:** a evidência do achado R1 existe só como número neste
relatório e no `REVISAO_S20.md`. Quem quiser reproduzir precisa refazer a sonda —
ou, melhor, escrever o teste que a S20a deve ter. O `PDFSTUDIO_PDFIUM_PATH` foi
necessário para rodar a sonda fora da árvore (`native/` não é copiado para a
saída de um projeto de fora).

---

## S21 — o corpus não tem nenhuma amostra multicoluna

**O que:** o item do DoD "PDF multicoluna vira seções/colunas, não texto
embolado" não tem PDF de verdade para medir. A detecção foi provada com fixture
sintética (`S21.TwoColumns`, `S21ColumnTests`) e a fixture é honesta (corredor de
130 pt, 7 palavras por linha), mas ela **foi escrita por quem escreveu a
detecção**: um corredor que o autor não imaginou continua sem cobertura.

**Por que foi adiado:** o corpus real tem Word (1 e 2 páginas), Excel e Chromium
— todos de uma coluna. O `README.md` do corpus já lista "PDF multicoluna" como
item em aberto da lista `PREENCHER`.

**Risco se não resolver:** um artigo de duas colunas (o caso mais comum de PDF
que alguém quer reusar) pode sair intercalado, e a suíte fica verde.

---

## S21 — tabela em um único `TJ` não é reconhecida (`hard-06`)

**O que:** `hard-06-tabela-tj-kerning.pdf` desenha as cinco linhas da tabela com
**um objeto de texto por linha**, separando as células por kerning dentro do
`TJ`. A detecção de tabela da S21 corta célula por **lacuna entre objetos**
(`CellGapFactor`), e sem objetos separados não há lacuna a medir: o arquivo sai
com 6 parágrafos e **nenhuma** tabela (evidência: `artifacts/analysis/s21/export.txt`).

**Por que foi adiado:** cortar célula dentro de um `TJ` exige medir a largura de
cada trecho de kerning — o modelo da S07 guarda o texto do operador, não os
deslocamentos internos. É trabalho de análise (S07), não de layout.

**Risco se não resolver:** um PDF gerado por ferramenta que use `TJ` com kerning
para alinhar colunas (é o formato que o próprio corpus chama de "tabela") exporta
como texto corrido. A S22 (XLSX) é quem mais sente.

---

## S21 — o cabeçalho da tabela do `real-01` não é reconhecido

**O que:** em `real-01-chromium.pdf` a tabela sai com 3 linhas e as 3 colunas
certas, mas a **linha de cabeçalho** ("Item / Qtd / Preço") não é marcada como
tal — o DOCX não repete o cabeçalho entre páginas. Medido no relatório do probe:
`Tabelas: 1 (3 linha(s))`, sem distinção de cabeçalho.

**Por que foi adiado:** `w:tblHeader` exige uma decisão sobre *qual* linha é
cabeçalho (negrito? primeira? repetida na página seguinte?), e nenhuma das três
regras se sustenta sozinha no corpus. Sem uma amostra de tabela que atravesse
duas páginas, a decisão seria um chute.

**Risco se não resolver:** uma tabela longa exportada para o Word perde o
cabeçalho a partir da segunda página — o usuário reaplica à mão.

---

## S21 — o limite medido: caixa do PDF é TINTA, não largura de avanço

**O que:** a inserção de espaço entre dois objetos da mesma linha usa a lacuna
entre as caixas (`SpaceGapFactor`). A caixa que o `PdfPig`/analyzer devolve é a
**tinta** do texto, e não a largura de avanço: medido no corpus, `:` e `.` medem
**1,56 pt** de caixa para um avanço de **6,6 pt** (corpo 11), e um espaço mede
6,6 pt de avanço mas **0 pt** de tinta. Declarar `/Widths` no PDF sintético **não**
mudou a medição — a caixa continua sendo a da tinta.

**Consequência:** dois objetos isolados de pontuação podem ganhar um espaço que
não existe (`"aco : i ."`). Varredura do corpus inteiro
(`S21CorpusTextTests`): **zero** ocorrências em 109 linhas — o Chromium não isola
a pontuação (a linha sai como 3 objetos, um deles com 56 caracteres) e o Word
também não. O caso foi criado pela fixture (`UmTjPorGlifo`), não pelo corpus.

**Por que foi adiado:** corrigir exige medir a largura de avanço (fonte + `/Widths`
+ kerning) em vez da caixa de tinta — é uma capacidade do `TextEngine`, não do
layout, e a S21 não tem consumidor real sofrendo disso.

**Risco se não resolver:** um PDF que emita **um objeto por glifo** (Chromium faz
isso) **com** pontuação isolada por objeto ganha espaços espúrios. É texto
editável com defeito visível, e a varredura de corpus não pega porque nenhuma
amostra tem o caso.

---

## S21 — a fronteira de parágrafo pode ser **invisível** no PDF

**O que:** medido em `real-04-word-2paginas.pdf`: o Word quebrou a linha de forma
que o "O" inicial do parágrafo seguinte ficou **no fim da linha anterior**
(`...nao da para editar. O` / `paragrafo precisa chegar...`), e a lacuna vertical
entre os dois parágrafos ficou em **16,9 pt** — *igual* à lacuna dentro de um
parágrafo (17,0 pt). Não há sinal nenhum no arquivo: o PDF não tem marca de
parágrafo, a linha termina cheia, a próxima começa na margem e a lacuna é a
mesma. O motor une os dois parágrafos (15 blocos para 16 parágrafos do Word).

**Por que foi aceito:** não é limiar mal ajustado — é ausência de informação. Um
limiar que separasse este caso separaria também linhas do mesmo parágrafo em
qualquer documento de entrelinha uniforme (é o que `S21ReadingTests.LinhasQuebradas_ViramUmParagrafo`
pina).

**Risco se não resolver:** dois parágrafos do Word viram um no DOCX, em
documentos cujo espaçamento "depois do parágrafo" seja pequeno. O usuário
recupera apertando Enter; o inverso (parágrafo partido) era o defeito que a S21
corrigiu.

---

## S21 — ~~o harness de mutação continua fora do git~~ **RESOLVIDA (2026-09-20, verificação do turno noturno)**

Mesma dívida já registrada para a S20/S20a: `artifacts/` é ignorado pelo
`.gitignore`, então a sessão `s21` do `artifacts/mut/run.sh` (19 mutações: `L01`–`L10`
na leitura de layout, `F01`–`F09` na escrita do DOCX) só existe nesta máquina. O
que fica versionado é o resultado (`artifacts/mut/run-s21.log` também não — só o
número no relatório da sessão).

**Resolvida de fato:** `apply.py`, `run.sh` e `state.py` estão trackeados
(verificado com `git ls-files | grep artifacts/mut`) — as sessões vêm sendo
commitadas com `-f` a cada marco desde a S20c, e o harness ganhou cronometragem
nativa (`b9758b2`). Os logs de rodada seguem fora do git (gitignore), com os
números registrados nos docs versionados.

**Risco se não resolver:** a próxima janela não consegue reproduzir a medição de
mutação sem reescrever as 19 âncoras.

---

## S19 — **a sessão nunca rodou em documento real nem gerou evidência visual** (achado da revisão S19)

**O que:** a S19 mediu tudo contra páginas que ela **mesma desenhou**
(`TestPageFactory`, `SyntheticPdf`). `grep -rn "corpus\|hard-11"` em
`tests/unit/…/OCR/` devolve **zero** ocorrências — o único uso de `RepoRoot` é
para achar `models/ocr/`. O diretório `artifacts/analysis/s19/` **não existe** e
nenhum teste de `OCR/` escreve PNG (não há `PDFSTUDIO_EVIDENCE` em nenhum
arquivo). Duas pernas do gauntlet — **documento real** e **visual** — não foram
executadas.

**Consequência medida:** os números do DoD (confiança **0,993**, erro de caixa)
vêm de páginas limpas, sintéticas, em escala 2–3×, com texto preto sobre branco
puro. Ruído de scanner, skew, artefato de JPEG, sombra e papel amarelado
**nunca entraram no pipeline**. O corpus tem a amostra feita exatamente para esta
fase — `hard-11-scan-com-camada-ocr.pdf`, cobertura de imagem **91,6%** — e ela
não foi usada.

**Por que foi adiado:** não foi adiado; não foi percebido. A revisão da S21 só
nomeou essa classe de lacuna (*"a fixture foi escrita por quem escreveu a
detecção"*) um dia depois. Aqui ela é mais frágil: não é só o detector que é do
autor — o papel, a tinta e o ruído também são.

**Risco se não resolver:** um OCR que devolve 0,993 em página sintética pode
devolver 0,7 numa foto de celular, e a suíte fica verde nos dois casos. A S20
(edição de região) **consome** a caixa do OCR para recortar a região a editar —
a imprecisão se propaga para a edição.

**Onde resolver:** **bloqueada — depende do usuário.** A proposta original
("rodar o `hard-11` ponta a ponta") foi verificada e **está errada**: o `hard-11`
não tem texto na imagem — o gerador cria um XObject de **8×8 px** (`0xE0 +
(($i * 7) % 0x20)`, um xadrez cinza) e o único texto visível é um rodapé de
**8 pt**. Levantados os 25 arquivos do corpus: **nenhum** serve de entrada (os 4
`real-*` são digitais, com zero imagens; os `hard-*` são sintéticos). É preciso
que o usuário coloque em `tests/corpus/pdf/` um **scan real** e/ou uma **foto de
documento**. Ver `SESSOES/BLOQUEIOS.md` (S19a). Gerar mais uma amostra sintética
**agravaria** a lacuna: o defeito é justamente que a fixture é escrita por quem
escreveu o detector.

---

## S19 — a linha do DoD "funciona offline" ~~não foi executada nem registrada~~ **RESOLVIDA NA S19a (2026-09-17)** (achado da revisão S19)

**O que era:** `offline` aparecia **uma única vez** em todo o repositório — na
própria caixa do DoD em `S19_RapidOCR.md:34`. Zero ocorrências nos testes e zero
itens aqui. O contrato §8 exige critério **executado**, não presumido.

**O que existe hoje:** a revisão provou a afirmação **estruturalmente** —
`grep -rn "HttpClient\|System.Net\|Socket\|WebRequest\|Dns\.\|Uri(" src/` não
devolve **nenhuma** ocorrência em nenhum projeto. A afirmação é verdadeira; a
prova é da revisão, não da sessão.

**Por que foi adiado:** "desligar a rede" não é operação de teste unitário, e a
sessão tratou a linha como não verificável em vez de verificá-la por estrutura.

**Risco se não resolver:** uma dependência futura que traga rede para dentro do
`PDFStudio.OCR` (um pacote com telemetria, um `HttpClient` num helper copiado)
viola o contrato §5 **sem que nada acuse** — o contrato proíbe chamada de rede no
núcleo, e hoje não há teste que verifique isso.

**Onde resolver:** ~~transformar a varredura em **teste**~~ — **RESOLVIDA na S19a**
(2026-09-17): `tests/unit/PDFStudio.Tests.Unit/Contract/ContractSemRedeTests.cs`
varre `src/**/*.cs` recusando `HttpClient`, `System.Net`, `WebRequest`,
`WebClient`, `TcpClient`, `UdpClient`, `SmtpClient` e `Dns.GetHost`. Tem dente
medido: injetar `using System.Net.Http;` num arquivo de `src/` deixa o teste
vermelho com arquivo e linha (`SearchableTextLayer.cs:2 [System.Net]`). Tem
controle do **mecanismo** (entrada sintética conhecida) e guarda de vacuidade
(≥ 150 arquivos, ≥ 10 projetos varridos). **Limite declarado:** é varredura de
tokens no fonte — chamada montada por reflexão ou escondida numa dependência
NuGet passa por ela.

---

## Documentação — o `MAPA_ESTADO.md` trocou LF por CRLF no commit da S19

**O que:** o commit `036cd79` registra **2115 linhas apagadas** no
`MAPA_ESTADO.md`. Conferido por `od`: antes é LF puro, depois tem CR. Não é
conteúdo — é fim de linha. O diff de 4230 linhas fica **irrevisável**.

**Por que foi adiado:** ninguém olhou o diff do arquivo de documentação.

**Risco se não resolver:** toda revisão futura que abrir o diff do mapa perde
tempo, e o arquivo que é o retrato do projeto fica o único impossível de revisar
por `git diff`. Um `.gitattributes` com `* text=auto` fecha a recaída.

---

## S19 — contagem de testes divergente entre o relatório e o log (achado da revisão S19) — **RECONTADA (2026-09-20, turno noturno)**

**O que era:** o commit diz "suíte **958** aprovados, 0 falhas"; o `run-s19.log`
termina a regressão final em **957**. Um dos dois estava errado por um.

**Reconto (turno noturno):** o `run-s19.log` registra **957** nas três rodadas
finais (`Aprovado: 955/957/957`) — nenhuma rodada no log chegou a 958. O correto
é **957**; o 958 do relatório da sessão era o número errado. Registrado aqui
para o histórico: quem ler o relatório da S19 deve descontar um. (A suíte de
hoje está em 1419; a diferença não é recuperável no commit antigo.)

---

### Layout não expõe hiperlinks (S21→S23)

**O que é:** o `LayoutDocument`/`LayoutBlock` da S21 não carrega âncoras de link
(`href`/`uri`). Consequência: a exportação DOCX (S21) e PPTX (S23) não preservam
hiperlinks do PDF — o texto vem, o link não.

**Impacto:** baixo (a maioria dos PDFs de escritório tem pouco ou nenhum link
clicável), mas é uma lacuna do DoD da S23 ("preservar hiperlinks quando houver").

**Decisão:** ficou fora do escopo das sessões Fase 6; registrado aqui para uma
S27+ ou ampliação do `LayoutEngine` (extrair `Link`/`URI` do `PdfAnalyzer`).

---

## S24 — fiação de UI da compressão (RESOLVIDA em 2026-09-18)

Mantida aqui pelo registro. O que era pendente: escolher o perfil e ver a
estimativa antes de confirmar — a engrenagem existia e era invisível.

**O que ficou:** `CompressionPreview` (estimativa por perfil, com a ressalva de
que o número é **teto**), `CompressionOutput.SugerirCaminho` (sufixo
`-comprimido`; nome sugerido igual ao do original transformaria "Salvar como"
numa **sobrescrita silenciosa** do documento do usuário) e
`CompressionReport.ToDisplayText` (o medido **depois** de gravar, inclusive
quando o arquivo **cresce**). Na tela: `PDFStudio.UI/Compression/CompressionPanel`
+ `CompressionViewModel`, hospedados por `PDFStudio.App/CompressionWindow` e
abertos por *Arquivo → Comprimir...*.

**Buraco de projeto que a fiação revelou:** o analisador é **puro** (trabalha
sobre o modelo) e por isso nunca preenche `StreamBytes` — o preview cairia
**sempre** no ramo "não foi possível estimar", uma função que existe e nunca
funciona, sem erro que a denuncie. Fechado com `IImageStreamSizer`/
`PdfImageStreamSizer` e com `ImageStreamBytes` extraído, para que o preview e o
`CompressionPipeline` **meçam do mesmo jeito**.

**Achado que só a captura de tela daria:** o aviso dizia "O perfil **Extreme**
reduz a qualidade…" — o nome do enum em inglês dentro de uma frase em português,
ao lado de um combo que mostra "Extremo", fazendo o usuário procurar um terceiro
perfil que não existe. O motor passou a descrever o **efeito**.

**Mutação:** K10–K26 (17 ids novos) **todos mortos**; **26/26** na sessão.

---

## S24 — validar num PDF grande real (RESOLVIDA em 2026-09-18)

Mantida aqui pelo registro. O DoD citava "PDF de 45 MB com fotos → 6,2 MB", e o
corpus não tinha amostra.

**O que foi medido:** nenhum PDF do corpus tem imagem XObject — conferido com
qpdf, **zero** em todos os candidatos (o `hard-08-imagens-inline-xobject.pdf`
tem imagens *inline*, dentro do content stream, que nenhuma reescrita de objeto
alcança). O fixture foi então **construído**: ruído RGB 4000×4000 embutido por
`FlateDecode` numa página 612×792 pt (~470 dpi efetivos).

| | |
|---|---|
| original | 48 015 296 B (45,8 MB) |
| preview | `45,8 MB → 13,9 MB (−70 %)` |
| **medido** | **`45,8 MB → 2,8 MB (−94 %)`** |
| saída | `qpdf --check` limpo, 1 página |

O preview prometeu −70 % e entregou −94 %: **a estimativa é teto na prática**,
não só na intenção (ela não modela o codec — no ramo do teto usa bytes crus do
alvo, daí a folga). A receita do fixture e o driver da tela vivem em
`artifacts/make_image_pdf.py` e `artifacts/drive_compression.py` (não
versionados, como o harness de mutação).

---

## S26 — tela Lote (RESOLVIDA em 2026-09-17)

Mantida aqui pelo registro. O que era pendente: escolher operação, arrastar
arquivos/pasta, fila, progresso global, pausar/cancelar e o relatório final.

**O que ficou:** `PDFStudio.UI/Batch/BatchViewModel.cs` + `BatchPanel.xaml`,
hospedados por `PDFStudio.App/BatchWindow.xaml` e abertos pelo menu
*Documento → Processar em lote...*. A tela é **fina de propósito**: quem decide
o que entra no lote, para onde vai a saída, se o pedido pode começar e o que o
relatório diz é o motor (`BatchPlanner`, `BatchValidator`,
`BatchReport.ToDisplayText`), coberto pela suíte. A razão é medida, não estética:
`PDFStudio.UI` é `net10.0-windows` e a suíte é `net10.0`, então **nada que
ficasse na tela teria teste**.

O que a tela acrescentou ao motor, tudo testado e mutado:

- `BatchCatalog` — as operações oferecidas, com **disponibilidade e motivo**.
  Passou a ser o dono do sufixo da saída (antes um dicionário privado do
  `BatchPlanner`): a tela mostra o sufixo e o disco recebe o nome, e duas listas
  separadas podiam discordar sem nada acusar.
- `BatchRequest`/`BatchValidator` — recusar **antes** de começar. Uma senha
  esquecida não gera um erro, gera cem; e o relatório final, que existe para
  dizer o que houve com cada PDF, viraria cem linhas sobre a configuração.
- `BatchOperations.Proteger` — a ponte para a S25, por delegado (o
  `PDFStudio.Batch` continua sem referência ao `PDFStudio.Security`). A recusa
  vira **falha com o motivo real**; engoli-la daria "100 de 100 concluídos" com
  zero arquivos protegidos.
- `BatchPauseGate` — pausa **entre** arquivos (o arquivo em curso termina),
  retomável, e cancelar funciona pausado.
- `BatchPlanner.Expandir` — pasta arrastada vira os PDFs de dentro dela, um
  nível só; pasta ilegível ou sem PDF entra como recusa com motivo, em vez de
  derrubar o arrasto.
- `BatchReport.ToDisplayText` / `BatchPlan.ToDisplayText` — o relatório nomeia
  cada falha e cada recusa. É o único produto do lote que sobrevive ao
  fechamento da janela: é o texto que o usuário copia.

**O que NÃO entrou, e por quê** (as três operações aparecem no seletor,
apagadas, com o motivo no tooltip):

- **OCR:** o lote não escolhe motor nem conjunto de modelos.
- **Converter para Office:** o lote não tem onde guardar o formato de destino
  (docx/xlsx/pptx) — `BatchItem` é "um arquivo entra, um arquivo sai".
- **Mesclar: não é operação de lote, por forma.** Mesclar junta muitos arquivos
  em um só; o lote trata um por vez. Encaixá-lo exigiria mudar o modelo de item,
  e o lugar dele é a tela Criar PDF.

**Ainda só por API depois desta janela:** proteger exige senha (feito), mas as
**quatro permissões** seguem sem interface — o lote aplica
`PdfPermissions.SomenteLeitura` e **diz isso na descrição da operação**, em vez
de deixar tudo liberado em silêncio. Fechar isso é a lacuna que sobra da S25.

**Risco remanescente:** a tela não foi exercitada por um humano. O motor por
trás dela tem 37 testes e 22 mutantes mortos, mas o layout e o arrasto são
código sem cobertura — é o mesmo estado da fiação da S25.

---

## S26 — verificação em máquina limpa (instalador)

**Progresso de 2026-09-20 (compilado, instalado e aberto NESTA máquina):** o
elo do ISCC caiu — Inno Setup 6.7.3 instalado por winget (hash verificado) e
o `setup.iss` **compilou sem warnings** (uma diretiva obsoleta removida:
`WizardResizable` virou padrão do 6.3+). O publish fechou com 499 arquivos e
layout correto. O **instalador gerado (115 MB) instalou e o app abriu**:
exe + `native/{pdfium,qpdf}` + `models/{ocr,layout,tables}` no lugar que os
resolvedores procuram, e `PDFStudio.App.exe` instalado subiu (WPF carregado).
Modernização: ícone próprio multi-resolução (`tools/make-icon.py` →
`appicon.ico`), embutido no exe (`ApplicationIcon`), na janela (`Icon` do XAML)
e no wizard/ARP (`SetupIconFile`), com metadados (`AppCopyright`,
`AppComments`) — sem uma URL nova no `.iss`.

**Defeito do ícone, pego em teste real (screenshot do usuário) e corrigido:**
a primeira instalação explodiu no load da janela
(`Baml2006.TypeConverterMarkupExtension`): o `Icon="/appicon.ico"` resolve
contra **recurso WPF**, mas o `.ico` só existia como ícone Win32
(`ApplicationIcon`) — que NÃO o publica como recurso. Correção: `<Resource
Include="appicon.ico" />` no csproj (as DUAS formas: Win32 para explorador/
taskbar, recurso WPF para a janela). Lição de validação: "processo vivo" não
prova janela — o diálogo de erro mantém o processo vivo; o critério certo é o
**título da janela** (`MainWindowTitle`) — critério depois **descartado**, porque
o próprio diálogo de erro tem o mesmo título; o que não se deixa enganar é a
**classe** do HWND (`Window` real vs `#32770` de diálogo de erro).

> **Correção de 2026-09-21:** o parágrafo acima dizia que o `/VERYSILENT`
> "demora minutos e não devolve controle ao shell". Estava errado: ele **não
> instalava nada** — o setup parava no diálogo de escolha de modo e reiniciava
> elevado. Com a diretiva removida, o modo silencioso roda em **~20 s**, com
> **exit code 0** e log escrito. Ver a entrada "S26 — o instalador NAO instala em
> modo silencioso", agora **RESOLVIDA**. **Falta para o DoD:** a MESMA sequência numa máquina sem
SDK/Inno, com a medida de rede e o teste de desinstalação — o checklist está
em `SESSOES/CHECKLIST_MAQUINA_LIMPA.md`.

**O que era (antes de 2026-09-20):** o script Inno Setup estava escrito, mas
**nunca foi compilado nem executado** — não havia Inno Setup neste ambiente e
não há máquina limpa disponível.

**Por que foi adiado:** exige executar, não escrever.

**Risco se não resolver:** o instalador é o artefato menos verificado da sessão.
A afirmação de privacidade está **medida no código** (`grep` por cliente HTTP em
`src/` não retorna nada), mas o comportamento do `setup.iss` segue não provado.

### O bloqueio é um elo ANTES do Inno Setup (medido em 2026-09-18)

Verificação **estática** feita nesta janela. O que se sustenta e o que trava:

**Sustenta-se (conferido, não presumido):**
- O `PublishDir` do `setup.iss` (`..\artifacts\publish`, relativo a `installer/`)
  e o `$Out` do `publish.ps1` apontam para o **mesmo** diretório.
- A afirmação "não há uma única URL neste arquivo" **se sustenta**: as duas
  ocorrências de "download" no `setup.iss` estão em **comentários**.
- A seção `[Registry]` está **vazia** (só comentários) — nenhuma chave de `Run`.
- `native/` (16 MB) e `models/` (14 MB) existem: as precondições do `publish.ps1`
  estão satisfeitas.
- O `publish.ps1` **falha alto** quando `native/`/`models/` faltam, em vez de
  gerar em silêncio um instalador vazio.

**Trava — e é um elo ANTES do `ISCC`:**

| medido | valor |
|---|---|
| PowerShell disponível | **5.1** (26100.9444) |
| `pwsh` (PowerShell 7) | **ausente** |
| `publish.ps1` | **sem BOM, 14 bytes não-ASCII** |

O cabeçalho do script diz `Uso: pwsh tools/publish.ps1` — e **não há `pwsh`**. O
caminho alternativo morre no **parser**, antes de executar uma linha:

```
throw "esperado '$from' ? rode tools/fetch-native.ps1 antes de publicar."
Token 'rode' inesperado na expressão ou instrução.
```

O travessão `—` vira mojibake e **quebra o terminador da string**: o Windows
PowerShell 5.1 lê arquivo UTF-8 **sem BOM** como ANSI. Os outros scripts do
`tools/` mostram que a compatibilidade com 5.1 é preocupação deliberada —
`build.ps1` e `fetch-native.ps1` têm **0** bytes > 127 —, mas `publish.ps1` (14) e
`make-hard-samples.ps1` (97) quebraram a convenção.

**Correção sugerida (NÃO aplicada — é código da S26, não desta janela; §6.2 do
contrato manda anotar, não refatorar):** trocar os travessões por `-` ASCII,
alinhando com `build.ps1`; alternativa é gravar com BOM UTF-8.

**Consequência:** o DoD do instalador está bloqueado em **três** elos, não um —
sem `pwsh`, sem Inno Setup e sem máquina limpa. Enquanto o primeiro não cair, nem
a entrada do `ISCC` (`artifacts/publish`) pode ser produzida.

### O que foi provado apesar disso (2026-09-18)

O `pwsh` bloqueia o **script**, não o `dotnet`. Rodando o publish à mão
(`dotnet publish src/PDFStudio.App/PDFStudio.App.csproj -c Release -r win-x64
--self-contained true -p:PublishSingleFile=false -o artifacts/publish`) e depois
replicando a metade do script que copia os nativos:

| passo | resultado |
|---|---|
| `dotnet publish` sozinho | **470 arquivos, 344 MB** — e **sem** `native/` nem `models/` |
| + `cp -r native models` (o que o script faria) | **489 arquivos, 374 MB** |
| layout vs. resolvedores | `native/pdfium/pdfium.dll` **OK** · `native/qpdf/qpdf.exe` **OK** · `models/{ocr,layout,tables}` **OK** |
| **o app publicado abre?** | **SIM** — abriu o PDF, renderizou a amostra (pdfium), comprimiu e gravou (qpdf) |

O `dotnet publish` sozinho **não** produz um pacote utilizável: falta tudo o que
o `publish.ps1` acrescenta. E o executável publicado **funciona fora do `bin/`**,
com os nativos ao lado — os dois resolvedores (`PdfiumLibrary` por caminho
relativo, `QpdfTool` subindo diretórios) acham o que procuram no layout publicado.

**O que sobra não provado no DoD do instalador:** a compilação pelo `ISCC` e a
instalação numa máquina limpa. Nada mais.

### S26a — `publish.ps1`: parser e idempotência corrigidos (2026-09-18)

**Dois defeitos, os dois medidos:**

1. **Parser.** O cabeçalho dizia `Uso: pwsh tools/publish.ps1` e **não há `pwsh`**.
   O caminho alternativo morria no parser por causa de um travessão em UTF-8 sem
   BOM dentro de uma **string**. **Corrigido:** o arquivo agora tem **0 bytes >
   127** (igual a `build.ps1` e `fetch-native.ps1`), e o parser do 5.1 reporta
   **0 erros** (antes: 2).
2. **Idempotência.** `Copy-Item <dir> -Destination <destino que já existe>
   -Recurse` copia o diretório **para dentro** do destino. Medido com o destino
   já existente, como o `dotnet publish` o deixa: **2 arquivos na 1ª cópia, 4 na
   2ª** (`native/native`). Cada publicação subsequente engordava o pacote em
   ~30 MB, **em silêncio** — o resolvedor continuava achando `native/qpdf`, então
   nada quebrava: só crescia, e o `setup.iss` embarca tudo (`recursesubdirs`).
   **Corrigido:** apaga o destino antes de copiar (o mesmo idioma que o script já
   usava para `logs`/`workspace`/`cache`).

**O que NÃO pôde ser executado nesta sandbox** (registrado para o número não
parecer maior do que é):

- `dotnet` **não resolve** no shell do agente (o PATH começa com um filtro do
  host), então o `publish.ps1` inteiro não roda aqui. A metade do
  `dotnet publish` foi provada por fora: 470 arquivos / 344 MB, e o app publicado
  **abre** (ver acima).
- O `Remove-Item -Recurse` é **bloqueado pela sandbox**
  (`[safe-delete][SAFE_DELETE_BULK_GUARD_ERROR] bulk delete guard blocked
  deletion`), então a 2ª execução do script não pôde ser observada. A
  idempotência fica **deduzida de dois fatos medidos**, não observada: copiar
  para destino **inexistente** dá o layout certo (2 arquivos, estrutura
  preservada) e copiar para destino **existente** aninha; a correção garante que
  o destino nunca exista na hora de copiar.
- Tentada e **descartada** uma alternativa sem `Remove-Item` (copiar
  `$from\*`): mediu-se que ela **achata** a estrutura já na primeira cópia
  (`\native\pdfium.dll` em vez de `\native\pdfium\pdfium.dll`).


---

## S25 — fiação de UI da segurança (RESOLVIDA em 2026-09-17)

Mantida aqui pelo registro. O que era pendente: pedir a senha ao abrir PDF
protegido, a faixa "DOCUMENTO ASSINADO DIGITALMENTE" e o aviso antes de salvar.

**O que ficou:** `IPasswordPrompt` + `PasswordPromptService` + `PasswordWindow`
(usa `PasswordBox`; a senha é lida uma vez no clique e **não** é guardada em
campo nem propriedade). O `catch (PdfPasswordException)` do `MainViewModel`
deixou de ser o aviso "será implementada na S25" e passou a pedir a senha (3
tentativas, com o motivo da recusa de volta no diálogo) e a abrir uma **cópia**
descriptografada num temporário — o original nunca é tocado. A faixa vem de
`SignatureInfo.Faixa`, e o Save consulta o `SignatureGate` do motor antes de
gravar.

**Não confundir com o diálogo de "proteger com senha":** proteger, remover senha
e escolher as quatro permissões continuam **só por API** — a tela não tem menu
para isso. É a lacuna que sobra da S25.

## Fase 7 — o que ainda falta em `PDFStudio.App`/`PDFStudio.UI`

**Nenhuma tela.** As três que faltavam saíram: a Lote (S26) e a da S25 (senha e
assinatura) na janela anterior, e a da **S24** (diálogo de perfil de compressão
com o preview "45,8 MB → 2,8 MB") nesta. As três usam o mesmo molde, e ele está
descrito no lugar: `IPasswordPrompt`/`PasswordPromptService` mostram como um
diálogo do App se liga a um motor de outra sessão sem que o ViewModel conheça a
implementação; a tela Lote acrescenta o outro lado — `IBatchOperationFactory`,
para o ViewModel não conhecer o motor de proteção **nem por tipo**; a de
compressão repete o par com `ICompressionService`/`ICompressionTargetPicker`.

O que resta da Fase 7 **não é tela**: as quatro permissões de proteção da S25
seguem **só por API** (a tela não tem menu para elas), e o instalador da S26
nunca foi executado numa máquina limpa.

---

## S26 — `Paralelismo_respeita_o_limite` é temporalmente frágil (RESOLVIDA em 2026-09-17)

**O que:** `S26BatchTests.Paralelismo_respeita_o_limite` afirma `pico >= 2` com 12
itens e `Parallelism: 2`, mas o delegado é **síncrono**
(`File.WriteAllText(temporario, "ok")` + `return Task.CompletedTask`). A janela
entre `Interlocked.Increment` e `Interlocked.Decrement` dura microssegundos, então
o pico observado é uma afirmação sobre o **escalonador**, não sobre o contrato do
`BatchRunner`.

**Medido (2026-09-17, janela de revisão da S20a):** a suíte completa **falhou uma
vez** — `"com 12 itens e paralelismo 2, nunca houve 2 em voo"` — com a máquina
carregada (outro agente rodando a suíte ao mesmo tempo; 14 processos `dotnet`
vivos). Em seguida: **5 execuções isoladas do teste passaram todas** e a suíte
completa fechou **1206/1206**. Ou seja, não é regressão: é fragilidade de timing.

**Por que foi adiado:** é código da S26 e revisão **não corrige** código (padrão da
casa: a correção de um achado de revisão vira sessão própria, como a S03a e a
S20a). O teste é **legítimo e necessário** — é o **único** que pega o mutante W07
("desliga o paralelismo configurável", ver `artifacts/mut/run-s26.log`), então não
pode ser simplesmente removido.

**O que falta:** o delegado **forçar** a sobreposição em vez de esperar que o
escalonador a produza — uma barreira (ex.: `TaskCompletionSource` liberado quando
`emVoo == 2`, ou `SemaphoreSlim` de 2 com espera explícita) torna a asserção uma
medida do limite e não da carga da máquina.

**O que foi feito:** o portão (`TaskCompletionSource` liberado ao chegar em
`limite`) foi implementado — e a **primeira versão fez o mutante W07 SOBREVIVER**.
O diagnóstico (`Assert.Fail` temporário mostrando `pico=2, emVoo=1` com
`MaxDegreeOfParallelism = 1`) revelou um **defeito no próprio teste**: o item que
estourava o tempo limite saía sem decrementar o contador, o vazamento o deixava
preso em 1 e **todo item seguinte via 2 em voo** — o teste passava medindo o
próprio vazamento. Com o `try/finally`, W07 volta a morrer. O mesmo padrão foi
aplicado em `SearchIndexTests.BuscaEmPdfGrande_DeveCompletarRapido`, que media um
teto absoluto de tempo (35,5 s sob carga contra ~25 s folgado): passou a comparar
o **crescimento** contra uma referência medida na mesma execução.

**Risco remanescente:** nenhum conhecido. Nenhum dos dois testes depende mais da
carga da máquina para passar **ou** para falhar.

---

## S20a — o número que sustenta o portão não sai da execução do teste

**O que:** `Medicao_NaPaginaComRotate180_AGradeExibidaVoltaGirada` (o teste que
**versiona** o achado da revisão da S20) afirma a igualdade com o giro de 180° de
forma **exata** (`Assert.Equal(total, igualAoGiro)` — 480 000 pixels, forte), mas o
segundo número, **"65,0000 % igual ao original"**, existe **só no comentário do
código**. A asserção correspondente é a folga `total - igualAoOriginal >= total / 4`
(≥ 25 %), e a classe não tem `ITestOutputHelper` — o valor medido **não é impresso**
em lugar nenhum.

**Por que foi adiado:** não é defeito de correção; a asserção exata é a que importa
e a folga cumpre o papel dela (provar que a página gravada **não** é a original).
A lacuna é de **evidência**, não de comportamento.

**Risco se não resolver:** quem quiser reconferir os 65 % tem de instrumentar o
teste à mão. É a diferença entre "medido" e "afirmado num comentário" — e este
projeto já pagou caro por número presumido (a linha do DoD da S21 que só existia
como presunção até a amostra do Word ser gerada por COM e versionada).

---

## S16a — fiação de UI do aviso de instalação do LibreOffice

**O que:** a **tarefa 2** da especificação pedia, além da degradação honesta,
"oferecer link/lembrete de instalação na UI". O que foi entregue é o **motor**:
o `MergePipeline` marca o item Office como não convertido, com motivo legível que
cita `docs/INSTALACAO.md`, e o relatório (`MergeReport.ToDisplayText`) lista cada
arquivo que ficou de fora. O que **não** foi feito é o gesto de interface: um
aviso na tela `CRIAR PDF` quando o LibreOffice não está instalado, com o link
para o passo a passo.

**Por que foi adiado:** a fiação de UI mora em `PDFStudio.App`/`PDFStudio.UI`,
que era o território de outro agente trabalhando na mesma árvore nesta janela. A
regra da casa é uma sessão por janela com escopo fechado; misturar as duas coisas
no mesmo commit é o que produz o `git add -A` que leva arquivo alheio.

**Risco se não resolver:** o comportamento correto existe mas é invisível: o
usuário vê o item fora do merge sem saber que existe uma instalação de um passo
que resolveria.

---

## S16a — DOC/XLS/PPT, ODT e RTF seguem sem cobertura (decisão, não lacuna)

**O que:** `LibreOfficeConverter.SupportedExtensions` é exatamente
`{".docx", ".xlsx", ".pptx"}`. Os formatos antigos e o ODT são recusados com
motivo em vez de convertidos.

**Por que foi adiado:** foi uma decisão da própria especificação ("Não tentar
converter DOC/XLS/RTF/ODT aqui"). A mesma infraestrutura os cobre — a recusa está
numa linha — mas "o LibreOffice provavelmente abre" não é medição, e não havia
amostra versionada de nenhum deles.

**Risco se não resolver:** nenhum de correção. O risco é de expectativa: o
usuário com um `.doc` de 2003 vê "não convertido" e pode achar que é defeito.
A mensagem diz que o formato "não foi validado nesta versão" — o que é verdade,
e é diferente de "não é suportado".

---

## S16a — sem LibreOffice, os testes de integração são IGNORADOS, não vermelhos

**O que:** os testes que fecham a primeira linha do DoD (DOCX/XLSX/PPTX
convertem) usam `[LibreOfficeFact]`, que marca `Skip` quando o `soffice.exe` não
existe. Numa máquina sem LibreOffice, a suíte fica **verde** com 5 testes
ignorados e a linha "com LibreOffice instalado: convertem e entram no merge" fica
**sem prova** naquela máquina.

**Por que foi adiado:** não há alternativa honesta. Falhar vermelho tornaria a
suíte inútil em qualquer máquina sem o programa — que é a situação **padrão** de
quem clona o repositório. A degradação (linha 2 do DoD) continua coberta
**sempre**, porque os testes dela usam conversores falsos, não o LibreOffice.

**Risco se não resolver:** um ambiente de CI sem LibreOffice reportaria sucesso
tendo medido a metade fácil. Quem for montar esse ambiente precisa instalar o
LibreOffice e conferir que os 5 testes rodam (o relatório mostra
`Ignorado: 0`).

---

## S16a — o corpus Office tem uma amostra por filtro, todas de 1 página

**O que:** `tests/corpus/office/` tem `nota.docx`, `tabela.xlsx` e `slide.pptx`,
um para cada filtro (`writer`/`calc`/`impress_pdf_Export`), todos com 1 página e
5–8 KB. Não há amostra de várias páginas, nem com imagem, nem com tabela
mesclada.

**Por que foi adiado:** o que a S16a testa é a **invocação** (localizar o
`soffice.exe`, perfil privado, timeout, matar o processo), e o filtro é escolhido
pelo LibreOffice pelo tipo do documento. Uma amostra por filtro cobre os três
caminhos. Documento grande acrescentaria tempo de suíte (~7 s por conversão) sem
mudar o que se mede.

**Risco se não resolver:** uma regressão que só aparecesse em documento de muitas
páginas (paginação, orientação mista) não seria pega. Se um dia o merge de Office
passar a ser usado de verdade, acrescentar uma amostra de 10 páginas.

---

## S16a — o teste de timeout depende de uma janela de tempo

**O que:** `Timeout_mata_o_processo_e_nao_deixa_soffice_pendurado` aborta a
conversão em 2 s e exige que a contagem de `soffice` volte ao basal em **3 s**.
Sem o kill, o processo abandonado terminaria a conversão sozinho em 6–11 s
(medido) e só então sairia — é essa diferença que o orçamento de 3 s explora.

**Por que foi adiado:** não há como provar "o processo morreu" sem um limite de
tempo; a alternativa (esperar 20 s) deixava o mutante `KillQuietly` removido
passar por vacuidade — medido, foi o único mutante sobrevivente da primeira
rodada.

**Risco se não resolver:** sob carga extrema o kill pode levar mais de 3 s e o
teste falhar sem defeito. O valor medido é impresso no `ITestOutputHelper`
(`soffice depois=N (basal=M) em X ms`), então a distinção entre "lento" e
"pendurado" é legível no relatório da falha.

---

## S17 — ~~`Split_de_500_paginas` ainda afirma um teto absoluto de tempo~~ **RESOLVIDA (2026-09-20, turno noturno)**

**O que era:** `S17EvidenceTests.Split_de_500_paginas_em_um_arquivo_por_pagina`
encerrava com `Assert.True(watch.Elapsed.TotalSeconds < 30, ...)` — 500 PDFs
escritos em menos de 30 s, medidos contra o relógio da máquina.

**Como foi resolvida:** a técnica receitada abaixo foi aplicada — referência de
50 páginas (mesmo `LargePdfFactory`, mesmo pipeline) medida **antes** na mesma
execução, e a asserção passou a ser sobre a **razão** 500/50 ≤ 30× (invariante
de escala; pega regressão quadrática ~100×, absorve ruído de máquina ocupada).
Uma armadilha no caminho, anotada para a casa: a primeira versão passou o
**documento de 500 páginas** para a rodada de referência com um plano de 50 —
qpdf produz 500 `splitpart-*`, o contador não bate com `plan.PartCount` e todas
as partes abortam ("não produziu esta parte"). A referência precisa do próprio
documento de 50 páginas. Filtro Split: **83/83** (2 s, máquina livre); razão
medida impressa no teste via `ITestOutputHelper`. Commit `d754ab3`.

**Contexto original** (por que foi adiado): visto falhar na verificação final do harness da **S11ba**
(2026-09-18): **36,0 s** logo depois de 8 builds seguidos. O teste passou **5/5**
isolado e a suíte completa fechou **1345/1345** em repouso — ou seja, o número
media a carga da máquina, não o código. Não foi corrigido ali porque é
território da S17, não da S11ba.

**É a terceira vez que essa armadilha aparece no projeto.** As duas anteriores
já foram corrigidas com a mesma técnica — medir uma referência pequena **na
mesma execução** e comparar a razão, em vez de comparar com um número fixo:
`DoD_1000Comandos` (S10a) e
`SearchIndexTests.BuscaEmPdfGrande_DeveCompletarRapido` (35,5 s sob carga contra
~25 s folgado). O mesmo remédio serve aqui: um split de 50 páginas como
referência na mesma execução, e a asserção sobre a razão.

**Risco se não resolver:** toda verificação final de harness (que roda a suíte
inteira depois de N builds) pode acusar uma falha que não é defeito, e a sessão
que estiver sendo fechada naquele momento leva a culpa.

## S27 — extensões naturais do slot Jev (decisionado, não urgente)

A S27 entregou o slot (`PageTriageService` + adaptador `tools/jev-triage.ps1`)
para a recomendação de OCR da página corrente. Três encaixes ficaram de fora
por escopo, todos já apontados na análise do `herdr-jev`:

1. **Lote (S17):** roteamento por arquivo — quais estágios rodar em cada
   documento da fila. É triagem pura, o caso de uso central do padrão; o
   serviço já devolve decisão tipada, falta o chamador no `BatchViewModel`.
2. **Sugestão de perfil na S18:** default sugerido com probabilidade
   ("Perfil sugerido: Scanner · 92%"), usuário confirma. O payload precisa
   das features de imagem que a S18 já mede.
3. **Teste de mão com a API real:** o adaptador está pronto, mas a consulta
   a `https://api.typesafe.ai/v1/systemone` nunca foi executada (precisa de
   `TYPESAFE_API_KEY`). Formato do envelope copiado do cliente TypeScript do
   herdr-jev (`src/triage/client.ts`) — risco baixo, mas é contrato assumido
   de terceiro, não afirmado por teste.

**Postura:** sem `PDFSTUDIO_JEV_TOOL` nenhuma dessas peças é exigida — o app
funciona idêntico a hoje. Qualquer uma das três é sessão curta.

**Atualização da S27a (2026-09-19):** o transporte de produção agora é código
testado (stdin/stdout, exit ≠ 0, kill de árvore — leg `s27a` **13/13 PEGA**) e
o contrato no doc da S27 foi reconciliado com a API entregue
(`DecidirAsync`/`PageTriageDecision`). O item 3 segue em pé: a API real nunca
foi consultada e a latência do Jev segue não medida (R5) — depende de
`TYPESAFE_API_KEY`.

## S20b (R1 da revisão) — a escala do raster OCR vem da LARGURA

`OcrRasterPlan.EscalaPara(amostras, larguraPt)` deriva a escala do render de OCR
pela **largura** da página. Para uma grade proporcional isso é correto; o caso
não coberto é o **scan cuja imagem é mais larga que a página** (fileira preta
capturada além do crop): o render na escala da largura fica mais **alto** que a
grade da imagem e o plano recusa por estouro de altura — quando a escala que
casa a **altura** produziria uma imagem mais estreita que a grade (que também
recusa, mas por outro motivo). Para grades não proporcionais a recusa é correta
e barata. **Consequência para a S20c:** páginas com scan de fileira além do crop
não chegam ao painel de regiões — o OCR recusa antes, com motivo. Se a S20c
quiser aceitar esses casos, é o `OcrRasterPlan` que muda (casar altura), não o
painel.

**Registrada em 2026-09-19 a pedido da `REVISAO_S20b.md` (R1); nada a fazer na
S20c a menos que o painel precise aceitar esses scans.**

**S20c deixa duas pendências próprias (2026-09-19):**

1. **RESOLVIDA pela S20d (2026-09-20, modo rápido §6b):**
   `ScannedEditOptionsParser` no motor — tamanho/cor/offsets no painel, com
   parse de cultura invariante (armadilha 10: a vírgula pt-BR é recusada com
   erro legível, nunca reinterpretada como milhar; teste força pt-BR e
   en-US). O Aplicar promove as opções **previstas** (nunca re-parseia — o
   que o usuário viu a 400% é o que entra na decisão). A mesma nota da
   revisão caiu junto: o painel agora **recusa edição identidade na porta**
   (`NovoTexto == CurrentText` sem ajuste manual). Leg `s20d` **3/3 PEGA**
   (C34 cultura, C35 gate — hex de 6 dígitos inválido lançava fora do
   contrato "parse nunca lanca", morto por teste novo —, C36 offset por
   metades); build 0/0, suíte **1417/1417**.
2. **RESOLVIDA (2026-09-20, `dd7642d`):** o save pergunta antes de fechar o
   viewer quando alguma região editada cai num XObject desenhado mais de uma
   vez — a contagem é medida no registro (`EditPlanBuilder.SharedReferenceCount`)
   e propagada no patch (`AllowShared` falso por padrão). Cancela com status
   ou remonta os patches com `allowShared: true` e aplica em todas as páginas
   que desenham a mesma imagem (molde S14b). Teste no store prova a contagem
   no patch e a propagação da confirmação.

## S19/S24 — o teste de tempo do OCR estoura o teto sob host saturado (2026-09-20)

`PaginaPortugues_RegistraTempoPorPagina` já falhou duas vezes por saturação,
não por regressão: na REVISAO_S27a (padrão da partida do PowerShell sob
carga) e na verificação final do leg K (34,7 s contra o teto de 30 s; sozinho
na máquina livre passa em ~4,7 s). O teto é guarda contra regressão de ordem
de grandeza, não orçamento (comentário do teste) — afrouxá-lo destruiria a
guarda. Candidato a janela futura, decidindo medindo: uma segunda tentativa
quando o teto estourar (o custo é re-roda o OCR de ~5 s) ou mover o teste de
timing para collection exclusiva que a verificação final do harness exercite
à parte. Enquanto isso, o padrão operacional vale: gate vermelho no teste de
tempo do OCR sob ciclo longo de build+teste = re-executar sozinho antes de
culpar o código.


---

## Fase 6 — a exportacao Office nao tinha JANELA (RESOLVIDA em 2026-09-21)

**O achado, e veio do uso.** O usuario abriu o programa, procurou exportar o PDF
para Word e **nao encontrou a opcao** — nao porque ela estivesse escondida, mas
porque **nao existia**: o `PDFStudio.App` nunca referenciou o `PDFStudio.Office`.
Medido: `grep -rn "Exportar\|Export" src/PDFStudio.App` devolvia **0** linhas, e
`src/PDFStudio.App/*.cs` nao mencionava `Office` nem `LayoutEngine`. As tres
sessoes da Fase 6 (S21, S22, S23 + as correcoes S22a/S23a) entregaram **motor**:
`WordExporter`, `ExcelExporter`, `PowerPointExporter`, todos com teste. Nenhuma
tinha porta de entrada.

**Por que as revisoes nao pegaram.** Cada sessao foi revisada contra o proprio
DoD, e o DoD da Fase 6 fala de formato e conteudo ("extrato bancario em PDF vira
XLSX com colunas corretas"), nao de janela. As sessoes da Fase 5 diziam "pela
janela" explicitamente; as da Fase 6, nao. Uma funcionalidade que existe e nao e
alcancavel passou por cinco revisoes porque ninguem perguntou "onde o usuario
clica?".

**O que ficou (2026-09-21).** `OfficeExportPipeline` (em `PDFStudio.Office`)
compõe analisar -> layout -> gravar, com `OfficeExportFormat` e
`OfficeExportResult` (recusa explicita, avisos, paginas em fidelidade); o modo
padrao e `ExportMode.Fidelity`, que **so** manda para imagem as paginas que o
motor marcou como arriscadas — num PDF digital a lista e vazia e o resultado e
identico ao Editavel. No App: `IFileDialogService.SaveOfficeAs` (filtro e
extensao saem do formato pedido), os tres comandos na `MainViewModel` e o
submenu **Arquivo > Exportar para** (Word/Excel/PowerPoint). O Excel recusa sem
tabela **dizendo o motivo**, e a pergunta "ha edicoes nao salvas" vem antes do
dialogo de destino — a exportacao le o arquivo em disco, e o usuario precisa
saber disso antes de perder trabalho.

**Cobertura nova:** 7 testes (`OfficeExportPipelineTests`) sobre o corpus real
(DOCX com texto de verdade, relatorio ao lado, modo Editavel sem fidelidade,
XLSX com tabela, XLSX recusando sem tabela e sem gravar, PPTX com um slide por
pagina, caminho vazio recusado). Fiacao da janela exercitada por
`artifacts/uia_evidencia_fase6.ps1`: abre o app, navega o menu, preenche o
"Salvar como", confirma e confere o **arquivo gravado** (DOCX: 2734 bytes com
`word/document.xml` e o texto do PDF; PPTX: 2 slides) e a barra de status
("Exportado para Word: ...").

**Nota de armadilha (medida, para nao repetir).** O "Salvar como" nativo do
Windows 11 **nao** oferece `ValuePattern` no campo de nome nem `InvokePattern` no
botao ("Padrao sem-suporte") — a conducao por UIA tem que ser por teclado. E o
dialogo **nao** aparece entre os filhos da raiz UIA filtrados por `ProcessId`:
ele e encontrado pela API nativa (`#32770`) e o elemento vem de
`AutomationElement.FromHandle`.

## Fase 6 — "Converter para Office" no LOTE continua sem lugar para o destino

**Nao e regressao da fiacao acima.** O `MergePipeline` converte Office -> PDF
(entrada), e o lote nao tem onde guardar o **formato de destino** (saida
Office). Registrado desde antes; continua aberto e fora do escopo da fiacao.

## Editar "campo" de formulario (AcroForm) — **nao existe**, e o app nao diz isso

**O segundo e o terceiro relato do mesmo uso**, e a leitura do codigo separa dois
casos que o usuario viveu como um so:

- **Se "campo" era campo de formulario** (AcroForm): o `PdfAnalyzer` **detecta** a
  presenca de `/AcroForm` (a classificacao e o diagnostico usam isso), mas **nao
  existe** caminho de preenchimento: nenhuma leitura de `/Fields`, nenhum `/V`,
  nenhum `NeedAppearances`, nenhuma UI. O `hard-13-formulario-widgets.pdf` esta no
  corpus exatamente para isso e nao ha teste de escrita sobre ele. **E o item S28
  do roadmap pos-plano** (preencher formulario), ainda nao especificado.
- **Se "campo" era uma area em branco da folha**: existe caminho, e ele e um
  **arrasto** — ligar "Inserir texto" na barra e arrastar uma caixa sobre a
  pagina (um clique sem arrasto e recusado de proposito, com motivo no painel).

**O que mudou agora (2026-09-21), nos dois casos.** O silencio. Antes, com
"Editar PDF" ligado num PDF escaneado, o clique nao fazia nada e **nada na tela
explicava por que**; se a analise ainda nao tivesse chegado, o arrasto tambem nao
fazia nada, em silencio. Agora a barra de status diz o motivo e o caminho:
"Esta pagina nao tem texto vetorial para editar (pagina escaneada). Rode o OCR
(Documento > Reconhecer texto da pagina) ou use Regioes da pagina escaneada
(F9)", a variante para quem ja rodou o OCR ("o texto que o OCR gravou e invisivel
e nao se edita no lugar. Use Regioes da pagina escaneada (F9)") e "A analise
desta pagina ainda nao chegou — aguarde um instante". A decisao usa
`VisibleTextCount` (nao `HasText`): uma pagina escaneada depois do OCR tem a
camada invisivel (`Tr 3`) e `HasText` seria verdadeiro.

**Fica aberto:** preencher formulario (S28) e — enquanto ele nao existir —
**dizer na tela que o formulario foi detectado e nao e preenchivel**, em vez de
aceitar o clique em silencio. A segunda parte e barata e independe da S28.

---

## Edicao de texto: o gesto existia e nao estava escrito em lugar nenhum (RESOLVIDA em 2026-09-21)

**Achado com o arquivo real do usuario** (`MODELO_Laudo_Caracterizador.pdf`,
452 KB, trazido por ele). Medido com o analisador de producao, nao com hipotese:

- **1 pagina, 345 blocos de texto, 1 imagem (JPEG 103x39 pt, fora do texto),
  490 paths.** `HasAcroForm = false` e `FormWidgetCount = 0`: **nao ha formulario
  nenhum** — a hipotese de AcroForm estava descartada antes de virar trabalho.
- **Os 345 objetos sao `EditCapability.Native`** ("Texto decodificado, fonte
  resolvida: edicao nativa"). As fontes sao `ABCDEE+Calibri` e
  `ABCDEE+Calibri-Bold`, TrueType embutidas, `ToUnicode = false` — e isso **nao**
  bloqueia: a regra do `NativeEditCapabilityEvaluator` so recusa CID sem
  `/ToUnicode`, e estes nao sao CID. Ou seja: **o arquivo era editavel.**

**Entao o que falhou foi o gesto.** Com o modo "Editar PDF" ligado e o arquivo na
tela, um **clique simples apenas seleciona** o objeto (o inspetor abre, com os
campos de estilo) e **so o duplo clique abre a caixa de edicao** — e nada na
interface dizia isso: o tooltip do botao falava do inspetor de propriedades e
mais nada, e o painel nao tinha botao de editar. Quem clica num "campo", ve o
contorno e tenta digitar (ou quem nem chega a clicar duas vezes) conclui, com
razao, que o programa nao edita. Medido na interface com sonda de UIA: clique
simples em 8 pontos -> inspetor em 3 deles, **zero** caixas de edicao; duplo
clique -> **caixa de edicao abre**.

**O que ficou (2026-09-21).** O duplo clique continua valendo (nao se muda um
gesto que funciona), mas deixou de ser o unico caminho:

- botao **"Editar texto"** no inspetor de propriedades, com a nota "Duplo clique
  no objeto tambem abre a edicao. O texto digitado so vai para o arquivo no Salvar
  (Ctrl+S)". Ele **nao** e um segundo caminho de edicao: chama o mesmo
  `BeginInlineEdit` do duplo clique, pelo centro do quadrilatero do objeto
  selecionado, e a habilitacao e o `CanExecute` do comando, que consulta o motor;
- **a barra de status ensina o gesto ao selecionar**: "Texto selecionado - duplo
  clique nele (ou o botao \"Editar texto\" no painel) para editar";
- o **tooltip do "Editar PDF"** passou a dizer "clique seleciona, DUPLO CLIQUE
  edita".

Evidencia em `artifacts/uia_evidencia_editar_texto.ps1`, rodada contra o laudo
real: um clique seleciona (e a barra ensina), o botao abre o editor (contagem de
controles de edicao 6 -> 7) e o texto digitado e aceito ("Texto editado: \"...\"
- use Salvar (Ctrl+S) para gravar no arquivo"). Suite **1430/1430**, build 0/0.

**Licao registrada (e a mesma familia do buraco da Fase 6):** as duas falhas
desta rodada foram de *alcance*, nao de motor — uma funcionalidade construida,
testada e **inalcancavel**. O teste de unidade nunca vai pegar isso; o que pega e
abrir o arquivo do usuario e tentar fazer o que ele tentou fazer.

---

## S26 — o instalador NAO instala em modo silencioso (e eleva sem precisar) — RESOLVIDA (2026-09-21)

**Causa raiz (medida, e era exatamente a suspeita registrada):**
`PrivilegesRequiredOverridesAllowed=dialog` no `[Setup]`. A doc do Inno
([Setup]: PrivilegesRequiredOverridesAllowed) diz que o dialogo de escolha de
modo e *suppressible* — e "suppressible" **nao** quer dizer pulado em modo
silencioso: o setup para no dialogo, reinicia elevado para o oferecer e **nunca
chega a copiar um unico arquivo**. Nao era lentidao; era nao-instalacao.

**Correcao:** a diretiva foi **removida** (`installer/setup.iss`). Com
`PrivilegesRequired=lowest` e sem overrides, o setup **nunca eleva** e nao ha
dialogo de modo. O comentario no arquivo registra a licao e diz que, se algum dia
fizer falta instalar para todos os usuarios, volta **somente** `commandline`
(aceita `/ALLUSERS` e `/CURRENTUSER` sem abrir dialogo) — **nunca** `dialog`.

**Medicao final** (instalador recompilado no ISCC; maquina sem assistente
pendurado; shell do agente **nao** elevada, `IsInRole(Administrator)=False`):

- **Sentinela plantado antes**: os arquivos que so existem no build novo
  (`PDFStudio.App.dll`, `PDFStudio.Office.dll`, `DocumentFormat.OpenXml.dll`)
  foram **apagados** da pasta instalada.
- `PDFStudioLocal-Setup.exe /VERYSILENT /NORESTART /LOG=...` rodou destacado sem
  `RunAs`: **exit code 0** em ~20 s e **zero** processos pendurados no fim.
- **O log do proprio setup** (que antes nao existia, apesar do `/LOG=`) confirma
  o requisito: `User privileges: None`, `Administrative install mode: No`,
  `Install mode root key: HKEY_CURRENT_USER`,
  `Installation process succeeded.`
- **O diretorio recebeu os arquivos novos**: os sentinelas voltaram e a varredura
  completa deu **507/507 identicos ao publish, 0 faltando, 0 diferentes**.
  Repetido uma segunda vez, plantando os sentinelas de novo: mesmo resultado.
- **So escreve no perfil do usuario**: a entrada de desinstalacao ficou em
  `HKCU\...\Uninstall\{B4F2A1C8-...}_is1` (escrita as 16:50:33 — a minha
  instalacao silenciosa).
- **O app que o setup instalou abre e funciona**:
  `artifacts/uia_validar_instalado.ps1` no exe instalado — janela WPF de verdade
  (classe `Window`, nao `#32770`), menu **Arquivo > Exportar para** presente com o
  item Word habilitado, botao **"Editar texto"** habilitado abrindo o editor
  (controles de edicao 6 -> 7), **zero Fatal** no log antes e depois.

**Residuo NESTA maquina (nao afeta maquina limpa):** existe uma entrada de
desinstalacao em `HKLM\SOFTWARE\WOW6432Node\...\Uninstall\{B4F2A1C8-...}_is1`,
**residuo da tentativa elevada de antes da correcao** — datada por P/Invoke
(`RegQueryInfoKey`) em **14:32:28**, anterior a todos os lancamentos silenciosos
corrigidos (16:49/16:50). Efeito visivel: o Windows mostra **dois**
"PDFStudioLocal" em Aplicativos instalados, e o desinstalador dela pede admin.
Remover exige uma operacao elevada; o instalador corrigido **nao a recria**, e
numa maquina limpa ela nao existe (o setup escreve so `HKCU`).

**Licao:** diretiva de instalador e contrato, e "suppressible" nao significa
"pulado em silencio". Modo silencioso nao se valida por sensacao: o que decide e
`exit code` **+** linha do log **do proprio setup** **+** hash dos arquivos no
destino.

---

**Historico — o que foi medido em 2026-09-21 ANTES da correcao**, na tentativa
de reinstalar pela linha de comando:

- `PDFStudioLocal-Setup.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=...`
  **abre o assistente de qualquer jeito** (janela `TWizardForm`, "PDFStudioLocal
  versao 1.0.0 - Instalador"), em um **processo filho `PDFStudioLocal-Setup.tmp`
  elevado** (o `PDFStudioLocal-Setup.exe` que se lanca e so o carregador, que
  extrai e relanca). Rodou por mais de 7 minutos sem instalar nada.
- **O resultado e medido no diretorio**: `PDFStudio.App.dll` continuou com o hash
  do build anterior e o `PDFStudio.Office.dll` (novo) nunca apareceu. **Nenhum
  log foi escrito**, apesar do `/LOG=`.
- **Tres lancamentos silenciosos, tres vezes o mesmo**: o primeiro ficou vivo
  130 s e nao instalou; os seguintes sairam na hora com **codigo 2** (abortado
  antes de comecar) porque o assistente anterior continuava vivo — o setup tem
  exclusao mutua.
- **Os processos do assistente nao podem ser encerrados sem admin**: `taskkill
  /F` responde "Acesso negado" para eles, e o UIA de um processo sem elevacao so
  enxerga a janela de topo (0 botoes, 0 textos — UIPI). Ou seja: um assistente
  esquecido aberto **trava as tentativas seguintes e nao ha como fecha-lo por
  script**.
- **Contradiz a promessa declarada no proprio `setup.iss`** ("instala em
  %LOCALAPPDATA%\Programs, SEM privilegio de administrador;
  `PrivilegesRequired=lowest`"). O setup termina elevado. O suspeito direto e
  `PrivilegesRequiredOverridesAllowed=dialog`: e a diretiva que faz o Inno querer
  escolher o modo de instalacao (e reiniciar elevado para o oferecer).

**Contorno usado na hora (historico, antes da correcao):** a reinstalacao pela
linha de comando e a verificacao silenciosa do checklist ainda nao funcionavam. Para desbloquear a maquina do usuario, a
versao nova foi **copiada sobre a pasta instalada exatamente como a secao
`[Files]` do setup faz** (`Source: {#PublishDir}\*; DestDir: {app}; Flags:
ignoreversion recursesubdirs`), e o resultado foi conferido por hash:
`PDFStudio.App.dll` instalado **identico** ao publicado (507 arquivos copiados,
`PDFStudio.Office.dll`, `PDFStudio.LayoutEngine.dll` e
`DocumentFormat.OpenXml.dll` presentes).

**Fechado em 2026-09-21:** a diretiva foi tirada, o instalador recompilado e o
silencioso medido numa maquina sem assistente pendurado — e a diretiva **era** a
causa (bloco "RESOLVIDA" no topo desta entrada). O texto acima fica como o
registro honesto de como o defeito foi encontrado.

**O que esta provado no app INSTALADO** (mesmo sem o setup ter rodado):
`artifacts/uia_validar_instalado.ps1` abre o exe instalado com o laudo real e
mede: janela WPF de verdade (classe `Window`, nao `#32770` de dialogo de erro),
**zero Fatal** no log, o menu **Arquivo > Exportar para** presente com o item Word
habilitado, e — com `Tab` selecionando um objeto — o botao **"Editar texto"**
presente e habilitado, que abre o editor (controles de edicao 6 -> 7).

---

## S26 (achado no laudo do usuario, 2026-09-21) — ~~PDF com /ObjStm nao salva, e a mensagem mandava rodar uma flag que nao existe~~ **RESOLVIDA na S26b (2026-09-21, turno noturno)**

**O que:** o laudo real do usuario (`MODELO_Laudo_Caracterizador.pdf`) tem objetos
comprimidos (`/Type/ObjStm`). O `IncrementalPatchWriter` recusa gravar esses
arquivos (guard correto do S12: ele nao reescreve dentro de object streams). O
efeito **medido** no app instalado, com o fluxo completo:

- a edicao funciona normalmente e a barra diz "Texto editado: ... use Salvar
  (Ctrl+S) para gravar no arquivo";
- o `Ctrl+S` **nao grava nada**: abre um **dialogo modal** de recusa — ou seja, a
  recusa aparece so no fim do caminho, depois de o usuario ter feito o trabalho —
  e a barra fica em "Salvando..." enquanto o dialogo espera o OK;
- o log registra `[WRN] PDF fora do MVP de gravacao: ... NotSupportedException:
  PDF com /ObjStm (objetos comprimidos)`.

**A mensagem estava errada.** Ela mandava "Reabra com `qpdf --decode=ObjStm`
(S16)", e essa flag **nao existe**: medido no qpdf 12.4.1 que o aplicativo
embarca (`qpdf --decode=ObjStm` -> `qpdf: unrecognized argument --decode=ObjStm`).
O comando certo foi medido: **`qpdf --object-streams=disable entrada.pdf
saida.pdf`** — assim o arquivo decodificado salva normalmente (474 456 ->
574 089 bytes com a edicao e o bloco novo). Corrigido em
`IncrementalPatchWriter.RejectUnsupportedFeatures`.

**O que faltava (proximo passo natural):** o aplicativo ja embarca o qpdf e ja tem
`QpdfTool` — a decodificacao podia ser oferecida pela janela (um "preparar para
editar" no dialogo de recusa, ou uma opcao no Abrir), em vez de depender de linha
de comando. Enquanto isso, a recusa acontece no Save; seria melhor no Abrir.

**RESOLVIDO na S26b (2026-09-21):** a abertura mede o arquivo e oferece preparar a
copia editavel com o qpdf embarcado; ver a secao da S26b no fim deste arquivo.

**Licao:** um guard honesto no motor vira armadilha quando a janela so o mostra no
fim do caminho e com uma instrucao que nao funciona. O teste que pega isso nao e
de unidade: e abrir o arquivo do usuario e tentar fazer o que ele tentou.

## Fluxo completo no app INSTALADO (editar + inserir + salvar) — medido com o PDFium, 2026-09-21

**O que ficou provado**, contra o laudo real (decodificado com
`--object-streams=disable`, porque o original nao salva — entrada acima):

1. **Editar um campo:** o clique seleciona `p0/t1` (conferido pelo id no inspetor
   E pelo texto no painel), o botao "Editar texto" abre o editor, digitar + Enter
   substitui o texto — a barra confirma "Texto editado: ...".
2. **Inserir texto novo numa area em branco:** arrasto de **222,2 x 30,6 pt** (a
   propria barra informa a caixa), digitar + Enter, "Aplicar bloco" ->
   "Inserido p0/new1 - bloco novo em 1 linha(s) ... (use Salvar para gravar)".
3. **Salvar:** `Ctrl+S` -> o arquivo muda em disco.
4. **Conferencia com o proprio PDFium** (ferramenta nova, `tools/pdfium-probe.py`):
   - `laudo revisado 2026` = 1 e `bloco novo 456` = 1 no arquivo gravado;
   - `LAUDO CARACTERIZADOR DE DEFICIENCIA` = **0** (o texto original sumiu);
   - na zona em branco planejada (22,580 210x30 pt): tinta **0 px antes -> 1124
     px depois**;
   - **1625 pixels diferentes, TODOS dentro das duas regioes editadas — 0 fora**;
   - zona de controle de 200x100 pt: **11233 px de tinta identicos** nos dois;
   - **zero Fatal** no log do app.

**Ferramenta nova (versionada):** `tools/pdfium-probe.py` — texto, tinta por zona
e diferenca entre dois PDFs, usando o **mesmo `pdfium.dll` que o aplicativo
embarca** (a API de texto nao esta nas ligacoes do projeto; aqui ela e chamada por
`ctypes`). Tres armadilhas ja pagas e escritas no arquivo: o `FPDF_InitLibrary`
legado **nao inicializa** neste binario (usar `FPDF_InitLibraryWithConfig`),
`FPDF_GetPageWidthF` devolve **float** (ler como double da zero, e o bitmap nasce
com tamanho zero) e o bitmap nasce **preto opaco** (o conteudo da pagina nao pinta
fundo: pintar branco antes de renderizar).

**O harness da janela** (`artifacts/uia_evidencia_fluxo_laudo.ps1`, nao versionado
como o resto de `artifacts/`) leva no corpo do arquivo as armadilhas medidas:
primeiro plano e foco (clique de mouse e tecla so chegam na janela da frente; os
`InvokePattern` da UIA chegam sempre, e isso engana e faz parecer que o app
"ignorou" o gesto), `Write-Output` dentro de funcao contamina o valor de retorno,
`[string]$Param` cria **restricao de tipo na variavel** (e `$p` e `$P` sao a
mesma — o objeto JSON era convertido em string na atribuicao), a caixa do item da
pagina tem ~13 px de moldura (usar crua erra o mapa ponto->pixel em ~6%) e o zoom
de ajuste **redesenha** a pagina quando um modo e armado (medir imediatamente
antes do gesto). O texto digitado pelo harness chega em **minusculas**
(`SendKeys` perde o Shift neste caminho) — registrado para nao confundir quem ler
a evidencia depois.

---

## S26b (2026-09-21, turno noturno) — a copia editavel e oferecida na ABERTURA (resolve o S26)

**O que:** a abertura agora MEDE o arquivo antes de abrir (`SuporteDeGravacao`, a
mesma medida que o gravador incremental usa — ele passou a delegar a ela) e, quando
ha o que preparar (`/ObjStm`, xref stream ou `/Linearized`), oferece uma copia
editavel feita com o qpdf embarcado (`EditableCopyPreparer`,
`qpdf --object-streams=disable`). A copia e um arquivo NOVO ao lado do original
(nunca sobrescreve; temporario da sessao se a pasta nao aceitar escrita) e o
resultado e reconferido com a mesma medida antes de ser entregue. "Sim" abre a
copia; "Nao" abre o original com a barra avisando que o Salvar vai recusar.
Criptografado (fluxo de senha da S25) e assinado (decisao do usuario) continuam
fora da oferta, de proposito.

**Pendencia que fica:** quem responde "Nao" e volta a editar **na mesma sessao** so
descobre a recusa no Save (a oferta nao e refeita). Abrir de novo oferece. A
fiacao na tela (`MainViewModel`) nao tem teste unitario — o projeto de teste nao
referencia `PDFStudio.App` (mesmo recorte da S20b): quem prova e a evidencia de
janela. O ramo "pasta sem permissao de escrita" so e exercitado pelo codigo (o
teste de unidade nao monta pasta somente-leitura; nota no `apply.py`).

**Licao:** a UIA **nao ve** o dialogo modal deste app —
`AutomationElement.RootElement.FindAll(Children, pid)` devolveu **zero** `#32770`
enquanto o `EnumWindows` passivo mostrava o dialogo visivel com a janela principal
desabilitada atras dele. Deteccao e clique passaram a ser de Win32
(`EnumWindows`/`EnumChildWindows` + `BM_CLICK`). E o rotulo tem acento (`&Nao`):
comparar com `"Nao"` custou uma rodada.

**Verificacao completa:** `SESSOES/S26b_Copia_Editavel.md` (suite 1452/1452, leg
`s26b` 10/10 mortas, evidencia de janela no app instalado nas duas respostas e o
fluxo completo na copia preparada pelo proprio app).

## Candidato 1.0.4 — atualização de 11/10/2026

Referência vigente: [relatório de entrega](ENTREGA_CANDIDATO_1.0.4_2026-10-11.md). Os registros anteriores são históricos e não reabrem R01–R06, S30 ou identidade de caminhos já corrigidos.

Resolvidos nesta revisão: descarte SQLite durante inserção; continuação da compressão depois do fechamento; recuperação de publicação interrompida; rotação de página recém-criada; custo quadrático de exclusão por página no índice. A exportação PPTX foi conferida em consumidor real e sua estrutura revisada.

Condições restantes para liberar: gerar e ensaiar instalador em VM/ambiente descartável sem SDK, testar offline com rede desligada, atalhos/desinstalação/preservação de documentos/retorno à versão anterior; concluir as linhas ainda parciais do roteiro visual detalhado no relatório. Inno Setup, LibreOffice e VM compatível não estavam disponíveis; seis testes de LibreOffice permanecem ignorados.

Fora do escopo, ainda pendentes: continuidade de Undo após salvar; integração do histórico OCR com Undo global; recuperação de todas as edições em memória; formulários completos; assinatura/validação criptográfica; OCR/Office no lote; novas anotações, tarja permanente, CLI/MCP, grafo COS completo e reescrita do motor.

O candidato local, os logs completos incluindo falhas e o inventário de fontes estão em `artifacts/candidato-estavel-20261011/`. Não confundir pacote produzido com instalação validada.
