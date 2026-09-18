# Revisão S20 — Edição de página escaneada (reconstrução de região)

**Veredito: `APROVADO COM RESSALVAS`** — a sessão entregou o que prometeu, com
prova medida, e **um buraco real de correção foi encontrado nesta revisão**
(página com `/Rotate`), com medição por pixel. Ver **R1** antes de fiar a
interface.

Revisão de **código e risco**, não de estilo. Commit revisado: `89c9090`
(26 arquivos, +4795/−33), árvore limpa, `HEAD = 51`.

---

## 0. O que esta revisão **reproduziu** por conta própria

Não aceitei número de relatório: rodei tudo de novo nesta janela.

| Verificação | Resultado |
|---|---|
| `dotnetw build PDFStudioLocal.slnx -c Release -warnaserror` | **0 avisos, 0 erros** |
| `dotnetw test` (suíte completa) | **994 aprovados, 0 falhas, 0 ignorados** (1 m 13 s) |
| `--filter "FullyQualifiedName~ScannedEdit"` | **36 aprovados** (15 região + 10 máscara + 10 gravação + 1 integração) — bate com a conta do `MAPA_ESTADO` §25 |
| `artifacts/mut/run-s20.log` | **21/21 PEGA**, `RESTAURACAO: identica (nenhum byte mudou)`, build final `--no-incremental` 0 erros, 994 verdes |
| Evidência visual lida como imagem | `nota-fiscal-400-antes-depois.png`: `VALOR TOTAL R$ 500,00` → `VALOR TOTAL R$ 750,00`, sem fantasma. `nota-fiscal-depois.png`: página inteira, sem remendo visível. `relatorio.md`: confiança 0,996 · 7.235 px de máscara · desvio 0 · sans-serif 37 px · escala 0,922 · inclinação 0,463° · nenhum aviso |
| Regra de ouro (medida) | `GravaImagemNova_PrefixoByteIdentico_EIgualForaDaRegiao`: prefixo byte-idêntico **e** 0 pixels diferentes fora da região |
| Harness versionado? | `git ls-files PDFStudioLocal/artifacts/` → **vazio** (confirmado) |

Os 21 mutantes foram reexecutados por mim? **Não** — o log é a evidência do run
da janela de execução. O que fiz foi conferir que o log é o último estado, que a
restauração ficou idêntica e que a suíte final fecha em 994. O harness **não está
versionado** (R6), então um clone limpo não reproduz o run.

---

## 1. Escopo

- [x] Fez **só** o que a sessão pedia. Os 26 arquivos do commit: 8 do projeto
      novo `PDFStudio.ScannedEdit`, 2 em `ImageEngine`, 3 em `Core/Editing`
      (1 novo + 2 alterados), 5 de teste novos, 1 csproj de teste, a solution,
      `DEPENDENCIAS.md`, `MAPA_ESTADO.md`, `INDICE.md`, `PENDENCIAS.md`. Nada
      fora disso.
- [x] **Não refatorou módulos de outras sessões.** As duas alterações em código
      alheio são aditivas e no caminho da sessão: `IncrementalPatchWriter`
      ganhou `ApplyScannedEdit` (método novo, nada existente mudou de
      comportamento) e `ImageStreamBuilder` ganhou `BuildFromRgb`/`BuildFromBytes`
      por extração — **exceto** uma regressão de mensagem, ver **R4**.
- [x] **Não alterou teste nem golden para passar.** Confirmado por
      `git show --name-status`: **nenhum** arquivo de teste preexistente aparece
      como `M`; os 5 arquivos de teste são `A` (novos) e o único `M` em `tests/`
      é o `.csproj` (referência ao projeto novo). O golden do S19 não foi tocado
      — e `SearchableTextLayerBuilder` passou a emitir o marcador
      `%PDFStudio-OCR-Layer` no stream, o que **muda a saída da S19**; nenhum
      teste da S19 asserta o stream byte a byte, então nada foi afrouxado para
      isso passar (verifiquei: `grep` por `BuildContentStream` não encontra
      teste).
- [x] Nenhuma "melhoria" não pedida. O refactor do `ImageStreamBuilder` é
      meio para o fim (reusar a montagem do dicionário), não enfeite.

## 2. Arquitetura

- [x] Divisão de responsabilidade respeitada: PDFium só renderiza (a sessão usa
      `IPdfDocument.RenderPage`), PdfPig só lê (o teste lê a imagem de volta com
      `TryGetPng`), qpdf não aparece.
- [x] **Nenhuma reescrita do PDF.** `ApplyScannedEdit` monta a saída com
      `BuildOutput` (append + xref novo com `/Prev`) e grava em `.tmp` + `Replace`
      atômico. Prova direta no teste: prefixo byte-idêntico. Nada de
      `SaveAsCopy`.
- [x] **O projeto-folha é a decisão certa.** `PDFStudio.ScannedEdit` é
      referenciado **apenas** pelo projeto de teste e pela solution —
      `grep` em `*.csproj`/`*.slnx` confirma. `PDFStudio.Core` continua sem
      `OpenCvSharp4`; a fronteira é `ScannedEditPatch` (amostras RGB +
      `SearchableTextLine`). A alternativa (Core → ScannedEdit) arrastaria
      `opencv_world4.dll` para Analysis/Storage/UI. **Ressalva de precisão:** a
      afirmação "o Core continua sem referenciar OpenCV nem **Skia**" (commit,
      `DEPENDENCIAS.md` e `MAPA_ESTADO.md` §25) é **falsa ao pé da letra** — o
      `PDFStudio.Core.csproj` referencia `SkiaSharp` **desde a S11**, por decisão
      documentada no próprio csproj (medir largura de string no `TextEngine`).
      O que é verdade é mais estreito e continua valendo: *o código da S20 no
      Core não usa Skia*. **Corrigido nesta revisão** em `MAPA_ESTADO.md` §25 e
      em `DEPENDENCIAS.md`; a mensagem do commit fica como está (reescrever
      história por uma frase não se justifica). Não é defeito de código.
- [x] Nada de lógica de negócio em code-behind: a sessão não tocou WPF.
- [x] `async` + `CancellationToken`: os passos pesados de imagem
      (`TextMaskBuilder`, `BackgroundReconstructor`) checam o token e a API
      propaga `CancellationToken`; a API é **síncrona**, igual ao resto do
      `IncrementalPatchWriter` (`Apply`, `ApplySearchableLayer` também não têm
      token). **Ressalva:** `ScannedRegionEditor.Edit` faz fechamento
      morfológico 9×9 + `Inpaint` numa página de 2500×3300 **na thread que
      chamar** — quem fiar a UI tem de envolver em `Task.Run` e reportar
      progresso, ou a janela congela. Não está registrado em lugar nenhum;
      entra como **R7**.
- [x] Serviço novo atrás de interface: os três pontos de entrada
      (`ScannedEditPlanner`, `ScannedRegionEditor`, `ScannedEditWriter`) são
      **estáticos**. A S18/S19 usam o mesmo estilo para os passos puros, mas o
      motor de OCR da S19 tem interface própria. Não é violação do contrato
      (que exige interface para **serviço nativo** — e o nativo está isolado em
      `ImageEngine`/`ScannedEdit`), mas a fiação da UI vai querer um ponto de
      injeção. Fica como observação para a janela da interface.

## 3. PDF — sinais de cagada clássica

- [x] Preserva `SourceStreamId`/`ResourceName`/`OperatorRange`: o caminho de
      edição da S20 **não toca operador de texto nenhum** — redefine o XObject
      da imagem e reescreve a lista de `/Contents`. Os streams originais
      continuam na lista (só o **nosso** objeto de camada sai, identificado pelo
      marcador). Correto.
- [x] Trata encoding/`Identity-H`/CMap: não se aplica — não há operador de texto
      novo; a camada usa a fonte Helvetica que a S19 já usava.
- [x] Trata texto invisível (`Tr 3`): a camada nova abre com `q`/`Q` e `Tr 3`
      (herdado da S19, com regressão verde).
- [x] Não assume que 1 `Tj` = 1 palavra: não se aplica.
- [x] PDF com senha/PDF-A/assinado: `RejectUnsupportedFeatures` é chamado em
      `ApplyScannedEdit` — mesma guarda do caminho da S12.
- [ ] **`/Rotate` — NÃO TRATADO. É o achado desta revisão.** Ver **R1**.

## 4. Dependências e licença

- [x] Registrado em `DEPENDENCIAS.md` (§ "S20 — nenhum pacote novo, um projeto
      novo"). Confere com o `csproj`: nenhum pacote novo; reusa
      `OpenCvSharp4`/`SkiaSharp` e acrescenta o projeto-folha.
- [x] Versões fixadas (`SkiaSharp 4.152.0` no projeto novo, herdando a versão da
      solution).
- [x] Nenhuma AGPL, nenhuma chamada de rede. OpenCV (Apache-2.0 no runtime) e
      Skia (MIT) já estavam aprovados nas S18/S11.
- **Ressalva menor:** `PDFStudio.ScannedEdit` usa tipos de `OpenCvSharp`
  (`Point`, `Rect`, `Cv2.BoundingRect`) **sem declarar** `PackageReference` de
  `OpenCvSharp4` — vem transitivo pelo `ImageEngine`. Compila e funciona, mas a
  dependência real não está escrita no lugar onde se lê o que o projeto usa.
  Uma linha no csproj resolveria.

## 5. Build e testes

- [x] `dotnet build` sem warnings novos: **0 avisos** com `-warnaserror`.
- [x] Critérios de "Definição de pronto" **executados**, não presumidos — os 6
      itens estão cobertos por teste e os marquei no arquivo da sessão.
- [x] Testes que deveriam existir existem: os 5 casos do DoD têm teste nomeado,
      o par de limites da tolerância tem os dois lados (604 px recusa / 601 px
      aceita), e cada ausência tem controle positivo.
- [x] `git status` limpo e commit com o padrão `S20: ...` — **e o assunto é o do
      arquivo da sessão**, verbo por verbo, com os acentos dobrados para ASCII
      (`S20: edicao de escaneado com reconstrucao de regiao`). A janela de
      execução tinha errado isso e corrigido com `--amend` antes de fechar; o
      resultado está certo.

---

## 6. Riscos a nomear em voz alta

### R1 — `/Rotate` na página: a imagem salva sai **girada** (medido, severo)

**O que a sessão assume:** "o bitmap renderizado na resolução da imagem **é** a
grade de amostras do XObject". O planejador verifica isso **por dimensão**
(`TolerancePx = 1`).

**O que falta:** a dimensão é condição **necessária e não suficiente** — ela não
diz nada sobre **orientação**. O contrato do próprio projeto já avisa:
`IPdfDocument.GetPageSize` devolve "o tamanho que aparece na tela e o tamanho do
bitmap renderizado" (rotação aplicada), e `PageGeometryTests` fixa que sob
`r = 180` o canto inferior-esquerdo do PDF cai no canto **superior-direito** do
bitmap. Ou seja: o bitmap é a **vista exibida**, e o XObject está no espaço do
**conteúdo**. Numa página com `/Rotate`, os dois espaços não são o mesmo.

**Medição (sonda descartável fora do repositório, `%TEMP%\s20rot`).** Método:
grava o **próprio bitmap renderizado** de volta como XObject, sem editar nada.
Se o resultado renderizado diferir do original, a diferença é **puramente de
orientação** — nenhuma outra causa está em jogo.

| Caso | Bitmap renderizado | Planejador | Resultado da gravação identidade |
|---|---|---|---|
| retangular, `/Rotate 0` | 600×800 | **aceita** | **100,00 % idêntico** → correto |
| retangular, `/Rotate 90` | 800×600 | **recusa** (800×600 ≠ 600×800) | não grava |
| retangular, `/Rotate 180` | 600×800 | **aceita** | **100,00 % igual ao giro de 180°** → foto de cabeça para baixo |
| quadrada, `/Rotate 0` | 600×600 | aceita | **100,00 % idêntico** → correto |
| quadrada, `/Rotate 90` | 600×600 | **aceita** | **100,00 % igual ao giro de 90°** → foto girada |

Nos cinco casos o prefixo do arquivo continua byte-idêntico: **o defeito não é
do gravador incremental**, é do espaço de coordenadas.

**Consequência para o usuário.** Numa página com `/Rotate 180` — o que um scanner
de ADF produz o tempo todo quando o papel entra virado — a edição de **uma
região**:
1. aplica a máscara na posição **espelhada** (o texto antigo fica, e um pedaço
   sem relação da foto é repintado com o texto novo);
2. e **gira a fotografia inteira 180°** ao salvar.

Numa página quadrada com `/Rotate 90/270` acontece o mesmo com 90°. O caso
`/Rotate 90/270` com imagem **não** quadrada é recusado — mas **por acidente**:
a mensagem fala em "o OCR rodou sobre um bitmap menor, renderize na resolução da
imagem", e o usuário que seguir o conselho não sai do lugar (a resolução já
estava certa; o que diverge é a rotação).

**Por que nenhum teste pegou:** o corpus não tem **nenhum** arquivo com imagem
**e** `/Rotate` — gap já registrado pela S14c ("Nenhum arquivo tem imagem *e*
rotação de página") e que a S20 herdou sem perceber. As cinco páginas sintéticas
da S20 têm `/Rotate 0` (o fixture escreve `q 300 0 0 400 0 0 cm /Im1 Do Q` sem
rotação). E o mutante V09/V10 medem *se* o portão recusa por tamanho, não se o
que ele aceita é o espaço certo.

**Correção recomendada (não implementada nesta janela — escopo de revisão).**
O caminho barato e seguro é **recusar** quando `PageModel.Rotation != 0`, com o
motivo na mão, no mesmo estilo do resto do planejador; o caminho completo é
levar a região/máscara do espaço exibido para o espaço do XObject (inverso da
rotação) e devolver a imagem na grade de amostras. O planejador **não recebe**
a rotação hoje (`PageClassification` não tem o campo) — é preciso passar
`PageModel.Rotation` (ou o `ImageObject.Ctm`, que já carrega o `/Rotate`) para
dentro do `Plan`. Registrado em `PENDENCIAS.md`; **sugiro uma sessão curta
(S20a) antes de fiar a interface**, com um caso de teste por rotação — o
veredito abaixo depende disso.

**Mesma causa raiz na camada pesquisável (herdado da S19).**
`SearchableTextLayerBuilder.FromOcr` converte bitmap→pontos com **inversão de Y
e nada mais**; o texto invisível é desenhado no espaço de **conteúdo**. Numa
página rotacionada, a camada cai no lugar errado — a busca "acha" e destaca em
outro ponto. A S20 grava a camada por esse mesmo caminho, então **herda** o
problema (não o introduz). Não estava registrado em lugar nenhum até agora.

### R2 — `ScannedEditOptions.FontFamily` é ignorado (a opção não faz o que diz)

`ScannedTextStyle.With` copia `options.FontFamily` para `Family`, mas
`ScannedTextRenderer.ResolveTypeface` decide por **grupo**:
`"serif"` / `"monospace"` / default. Quem passar `FontFamily = "Arial"` (o nome
de uma fonte, que é o que o nome do campo promete) cai no default e recebe
**Segoe UI** — silenciosamente, sem aviso. O DoD da S20 fala em "permitir ajuste
manual de tamanho/fonte/posição", então isso é funcionalidade **anunciada e não
entregue**. Latente hoje (nenhuma UI chama), real no dia em que o painel existir.
Correção: ou `ResolveTypeface` tenta o nome literal antes do grupo, ou o campo
passa a se chamar/documentar `FontGroup`. Registrado.

### R3 — `TextMaskBuilder` aceita N regiões, mas a limpeza da pauta apaga a **linha inteira**

`ClearRuleRows` faz `mask.Row(linha).SetTo(Scalar.All(0))` — a linha **toda** da
máscara, não a faixa `[rect.Left, rect.Right)`. Com **uma** região (o único
caminho usado hoje: `ScannedRegionEditor` passa `[region.Polygon]`) é inofensivo,
porque todos os pixels da máscara já estão dentro do retângulo. Com **duas
regiões** cujas linhas coincidam (duas colunas na mesma altura, ou dois objetos
de OCR na mesma linha), a limpeza da pauta de uma apaga a máscara da outra
naquela linha → o texto antigo da segunda sobrevive = fantasma.

A API é pública e aceita `IReadOnlyList<Point[]>`, o relatório reporta
`Regions`, e **nenhum teste passa mais de uma região** — o caminho
multi-região está sem cobertura desde o nascimento. Ou o `SetTo` vira um recorte
por `rect`, ou a assinatura passa a ser uma região por chamada. Registrado.

### R4 — Mensagem de recusa do `ImageStreamBuilder` perdeu o nome do arquivo

Antes: `"'{fileName}' nao pode ser comprimido."`. Depois da extração para
`FromRgb`: `"A imagem nao pode ser comprimida."`. Nenhum teste asserta a
mensagem, então passou. É regressão de **diagnóstico** num caminho da S14b
(importar imagem), não de comportamento — mas o contrato pede para registrar
problema encontrado em código de outra sessão. Registrado.

### R5 — Riscos já declarados pela execução (revisão confirma, não reabre)

1. **A edição não está na interface.** Nada em WPF chama `ScannedRegionEditor`.
   Confirmado por grep: `ScannedEdit` é referenciado só pelo teste e pela
   solution. É o mesmo padrão de dívida da Fase 3 → 3b.
2. **O arquivo cresce** (imagem nova em `/FlateDecode` cru). É o preço de
   "resto intacto por igualdade exata"; a decisão é consciente e está no §25.
3. **Texto sublinhado tratado como pauta** — declarado no código e no mapa.
4. **Ponte Skia↔OpenCV duplicada** com a da S19 — dívida registrada.
5. **Mutante equivalente (V07)** — a segunda aplicação da máscara no `Inpaint`
   não é observável. Concordo com a análise: `Cv2.Inpaint` Telea devolve a
   entrada intacta fora da máscara, e o teste que compara **todos** os pixels
   fora da máscara é a prova. Manter o `CopyTo` com máscara como garantia
   estrutural e medir outra decisão da mesma função foi a decisão certa.
6. **Fixture degenerado nos testes de sombra.** `S20Support.Tinta` chama de
   tinta todo pixel não-branco, então num fundo em gradiente a região sai
   enorme. Os dois testes afetados **ainda medem a decisão certa** (a moldura
   inclui as faixas de cima/baixo, que atravessam o gradiente — foi o que fiz
   conferir; o desvio passa de 6 e o `Inpaint` é escolhido por medida, não por
   sorte), mas a região não é a que o nome do teste sugere. Ficou registrado; a
   correção é trocar `Tinta` por `LetraNaFaixa` nos dois, como já foi feito no
   caso do fundo cinza.

### R6 — O harness de mutação continua fora do git (risco de projeto, não da S20)

`git ls-files PDFStudioLocal/artifacts/` → vazio. O `apply.py` com as âncoras de
**todas** as sessões, o `run.sh`, o `state.py` e os logs vivem só no disco desta
máquina. O DoD de toda sessão exige o passo de mutação, e a ferramenta que o
executa não existe em commit nenhum. Não é da S20 — é de todas — mas **piora a
cada sessão** e é barato resolver (mover para `tools/mut/` ou abrir a exceção
`!artifacts/mut/` no `.gitignore`). Continua sendo decisão do dono do projeto
(política de `artifacts/`), e por isso não mexi.

### R7 — `ScannedRegionEditor.Edit` é síncrono e não reporta progresso

Ver §2. Não bloqueia a entrega (não há UI), mas é o item que vai morder na
primeira janela que ligar o botão.

### R8 — Documentação: duas imprecisões (**corrigidas nesta revisão**)

1. **Tabela de armadilhas do §25 atribuía o mutante V04 ao teste errado.** A
   linha "A ordem limpar-pauta × dilatar" apontava `PapelPautado_MascaraPoupaAPauta`;
   o `run-s20.log` mostra `V04: PEGA por 1 teste -> TextoEscritoSobreAPauta_MascaraPoupaARegua`,
   e o próprio §25 diz o certo três parágrafos abaixo. Numa tabela que existe
   para dizer *qual teste segura cada armadilha*, isso é o dado mais importante
   trocado. **Corrigido** no §25, com a citação do log.
2. **"O Core continua sem referenciar OpenCV nem Skia"** — falso ao pé da letra:
   o `PDFStudio.Core.csproj` referencia `SkiaSharp` **desde a S11**, por decisão
   documentada no próprio csproj. **Corrigido** em `MAPA_ESTADO.md` §25 e em
   `DEPENDENCIAS.md`: o que vale é *o código da S20 no Core não usa Skia*.

As duas eram correção de uma linha e deixavam o mapa mentindo para a próxima
janela; corrigi em vez de registrar como dívida.

---

## 7. O que esta revisão **não** conseguiu verificar

- **A ausência de fantasma em documento real.** O caso da S20 é uma página
  **sintética** de nota fiscal com OCR de verdade; não há no corpus um **scan
  real** (foto de celular, sombra, papel amassado, JPEG do scanner). O `README`
  do corpus já registra a falta. A prova de "visualmente plausível" vale para o
  sintético.
- **Página rotacionada com imagem** — não existe no corpus; foi o que me obrigou
  a medir com sonda descartável em vez de teste. **A sonda não está versionada**
  (vive em `%TEMP%\s20rot`), então o achado **R1** precisa virar teste na
  correção.
- **A interação com a UI**, que não existe.
- **O run de mutação**, que eu não reexecutei (ver §0) — verifiquei o log, a
  restauração e a suíte final.

---

## 8. Veredito

**`APROVADO COM RESSALVAS`.**

A S20 é uma sessão de qualidade acima da média: as decisões estão justificadas
por medição, o DoD tem prova por pixel, o harness achou quatro coisas e as
quatro foram fechadas ou declaradas com honestidade, e o commit não tocou teste
de ninguém. O que ela **não** fez foi perceber que "mesma dimensão" não é "mesma
orientação" — e isso, numa página rotacionada, estraga a foto em vez de editá-la.

Ressalvas, em ordem de urgência:

1. **R1 — `/Rotate` (severa, medida).** Fechar antes de fiar a interface, com
   teste por rotação. Recomendo **S20a**.
2. **R2 — `FontFamily` ignorado** (funcionalidade anunciada e não entregue).
3. **R3 — multi-região sem cobertura + limpeza de linha inteira** (API pública).
4. **R4 — mensagem de recusa** (diagnóstico).
5. **R6/R7 — harness fora do git e `Edit` síncrono** (projeto).
6. **R8 — duas imprecisões de documentação** — **corrigidas nesta revisão** (§25,
   `DEPENDENCIAS.md`).

Nada aqui impede a **S21** de começar: a S21 (Layout Engine + DOCX) depende da
S09, não da S20, e não compartilha código. A ressalva 1 impede que a **edição de
escaneado chegue à interface** antes de ser corrigida.

---

## §9 — itens exigidos pelo contrato (perspectiva do revisor)

1. **O que foi feito:** revisão de código e risco da S20 sobre `89c9090`, com
   reprodução independente do build (0/0) e da suíte (994 verdes, 36 da S20),
   leitura da evidência visual, conferência do log de mutação (21/21 PEGA,
   restauração idêntica) e **medição nova por sonda descartável** de um buraco
   não coberto: página com `/Rotate`. Os 6 itens do DoD foram marcados no
   arquivo da sessão.
2. **Arquivos:** `SESSOES/REVISAO_S20.md` (novo), `SESSOES/S20_Edicao_Escaneado.md`
   (DoD marcado + nota da revisão), `SESSOES/PENDENCIAS.md` (R1–R4 e R6/R7),
   `SESSOES/INDICE.md` (S20 revisada; parágrafo `Próxima` estava parado na S16),
   `MAPA_ESTADO.md` (§25 recebe a nota da revisão). Sonda descartável **fora** do
   repositório: `%TEMP%\s20rot\` (`gerar2.py`, `Sonda.csproj`, `Program.cs`) —
   não versionada de propósito.
3. **Decisões técnicas (do revisor):** medir em vez de argumentar — o achado R1
   só existe porque montei uma sonda que grava o bitmap renderizado de volta
   como XObject e compara as quatro orientações; usar `/Rotate 0` como
   **controle** no mesmo binário (100,00 % idêntico) para separar "defeito de
   orientação" de "defeito do gravador"; recusar a tentação de corrigir o
   defeito dentro da janela de revisão (o contrato manda parar e registrar, e o
   padrão da casa é a correção virar sessão própria, como a S03a); manter o
   veredito em `APROVADO COM RESSALVAS` em vez de `REFAZER` porque o DoD
   entregue está correto no caso que a sessão escolheu cobrir, e o que falta é
   uma **recusa**.
4. **Riscos para o próximo revisor:** R1 é o único que corrompe arquivo do
   usuário — confira o teste novo por rotação e o controle de `/Rotate 0`; o
   caminho `/Rotate 90` com imagem não quadrada é recusado **por acidente** de
   dimensão, então um teste que só cubra esse caso passa com o defeito vivo;
   R3 depende de um caminho multi-região que ninguém exercita (um teste com
   duas regiões na mesma linha é o que prova a correção); o harness não está
   versionado, então não presuma que existe num clone.
5. **Pendências:** `PENDENCIAS.md` — `/Rotate` (imagem **e** camada pesquisável,
   com a tabela de medição), `FontFamily` ignorado, multi-região/limpeza de
   linha inteira, mensagem de recusa do `ImageStreamBuilder`, `Edit` síncrono
   sem progresso, harness fora do git, `MAPA_ESTADO` §25–§27 ausentes e a sonda
   da revisão não versionada. **Corrigidas nesta revisão** (não viraram dívida):
   as duas imprecisões de documentação do **R8**. Seguem abertas as pendências
   da execução (interface, crescimento do arquivo, sublinhado, ponte duplicada,
   fixture degenerado, mutante equivalente).
