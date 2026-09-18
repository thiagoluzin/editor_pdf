# Revisão S21 — Layout Engine e exportação DOCX

Data: **2026-09-18** · Janela: **revisão** (não é execução de sessão)
Commit revisado: `baa1c20` — *S21: Layout Engine e exportação DOCX* (45 arquivos,
+6898/−44) · HEAD: `da65174` · 80 commits

## Veredito: **APROVADO COM RESSALVAS**

É a sessão mais bem instrumentada do projeto até aqui, e a revisão não achou
**nenhum** defeito de código. O que ela entrega é grande (dois projetos novos, 19
classes, 95 testes) e o que a sustenta é forte: **0 erros de validador** nos 26
arquivos do corpus, **0 falhas em 27 DOCX abertos no Word de verdade** por COM, e
**19/19 mutantes mortos** — os quatro que não morreram na primeira passada foram
reescritos e remedidos, e a revisão **provou por md5 que o código não mudou entre
as duas execuções**.

As ressalvas não são sobre o que a sessão entregou: são sobre **o que ela não
consegue provar** com o corpus que existe (R1 — a multicoluna é fixture do autor
do detector), sobre o **caminho pelo qual dois mutantes foram mortos** (R2), e
sobre a **medição que só existe nesta máquina** (R3). Nenhuma delas é defeito
desta janela; as três são o que a próxima precisa saber.

---

## 0. O que esta revisão **reproduziu** por conta própria

Não aceitei número de relatório.

| Verificação | Resultado |
|---|---|
| `dotnetw build PDFStudioLocal.slnx -c Release -warnaserror` | **0 avisos, 0 erros** (29 s) — compila a solution inteira, inclusive `PDFStudio.App` |
| `dotnetw test` (suíte completa) | **1291 aprovados, 0 falhas, 0 ignorados** (1 m 44 s) |
| `dotnetw test --filter "FullyQualifiedName~S21"` | **95 aprovados, 0 falhas, 0 ignorados** (6 s) |
| `artifacts/mut/run-s21.log` | 19 mutantes: **15 PEGA**, `L03` SOBREVIVEU, `F05` SOBREVIVEU, `L09` e `F06` NAO-COMPILOU; `RESTAURACAO: identica (nenhum byte mudou)`; build final 0 erros; suíte **1096** verdes |
| `artifacts/mut/run-s21-fix.log` | os 4 remedidos: **`L03`, `F05`, `L09`, `F06` — todos PEGA**; `RESTAURACAO: identica`; suíte **1097** verdes |
| `git show --name-status baa1c20` | 45 arquivos: **36 A**, **9 M** |
| Asserção de teste enfraquecida? | **Não** — ver §1, item 3 |
| Evidência lida como arquivo, não como resumo | `artifacts/analysis/s21/export.txt`, `word-com.txt`, `paragrafos-*.txt`, os 3 goldens |

Os 19 mutantes **não** foram reexecutados por mim (o harness custa ~6 min por
sessão): o que fiz foi conferir que os logs são o último estado, que a restauração
ficou idêntica nos dois, e que a suíte final fecha. O harness **não está
versionado** (`git ls-files PDFStudioLocal/artifacts/` → vazio) — é a R3.

### 0.1 A prova de que a correção foi no **mutante**, não no código

`run-s21.log` terminou com 2 sobreviventes e 2 mutantes que não compilavam. Isso
tem duas explicações possíveis, e elas são muito diferentes: **consertar o código**
(que invalidaria a medição anterior) ou **reescrever o mutante** (que é o caminho
previsto no §6 do `CONTRATO`). Medi a diferença pelos md5 que os próprios logs
imprimem:

| Arquivo | `md5 depois` em `run-s21.log` | `md5 antes` em `run-s21-fix.log` |
|---|---|---|
| `src/PDFStudio.Office/WordExporter.cs` | `aca61d2921089751262b4eb32e0b95ea` | `aca61d2921089751262b4eb32e0b95ea` |
| `src/PDFStudio.LayoutEngine/LineBuilder.cs` | `d49b4cbe99a0b9b8652cad4ea35fb664` | `d49b4cbe99a0b9b8652cad4ea35fb664` |
| `src/PDFStudio.LayoutEngine/HeaderFooterDetector.cs` | `e6a9c40b978d4e6b6b346dba9adc37b2` | `e6a9c40b978d4e6b6b346dba9adc37b2` |

Os três arquivos tocados pelos quatro mutantes remedidos têm **md5 idêntico** nas
duas execuções, e `git log` mostra **um único** commit de S21. Ou seja: **o código
não mudou** entre as passadas; o que mudou foi a definição do mutante. Correção
legítima. O efeito colateral está na **R2**.

---

## 1. Escopo

- [x] **Fez só o que a sessão pedia.** Dois projetos novos
      (`PDFStudio.LayoutEngine`, `PDFStudio.Office` — este último já estava previsto
      no `DEPENDENCIAS.md` como o dono da escrita, e a S22/S23 entram nele), as
      tarefas 1 a 4 cobertas, e nada fora disso. Não há exportação XLSX nem PPTX no
      commit, como o "Não fazer" exigia.
- [x] **Não refatorou módulos de outras sessões.** Nenhum arquivo de
      `PDFStudio.Core`, `PDFStudio.Analysis`, `PDFStudio.Rendering` ou
      `PDFStudio.OCR` aparece no `--name-status`. O `PdfAnalyzer` (S07) e o
      `IncrementalPatchWriter` (S12) não foram tocados.
- [x] **Não alterou asserção de teste para passar — este era o risco real, e ele
      passa.** Dos 9 arquivos `M`, **um só** é código de teste existente:
      `Support/SyntheticPdf.cs`. Li o diff inteiro (+31/−4):
  - a classe vira `partial` e o escritor de texto vai para `SyntheticPdf.Text.cs` —
    **mesmo arquivo lógico, de propósito**, e o comentário diz por quê ("para não
    nascer um segundo `Write`");
  - `BuildWithImageAndText` é **novo**;
  - o `Assemble` privado ganha `(int Num, byte[] Body)? extra = null` —
    **parâmetro opcional omitido quando é o padrão**, exatamente o padrão que a
    revisão da S20a exigiu. Com `null`, o corpo do método é o de antes
    (`if (extra is not null) bodies.Add(extra.Value);`).
  - **Nenhum `Assert` foi tocado, removido ou afrouxado.** As 3 asserções
    restantes do arquivo estão idênticas.
  - Os outros 8 `M` são: 3 documentos de sessão, `DEPENDENCIAS.md`,
    `MAPA_ESTADO.md`, o `.slnx`, o `.csproj` de teste (2 `ProjectReference` novos) e
    o `README.md` do corpus.
- [x] **Nenhum golden alterado.** Os 3 goldens aparecem como **A** (novos), não `M`.
      Um golden editado seria o sinal clássico de "ajustei a expectativa".
- [x] **Nenhuma "melhoria" não pedida.** O `partial` do `SyntheticPdf` e o
      `extra` opcional são o que a tarefa 1 (imagem + legenda) exige.

## 2. Arquitetura

- [x] **A divisão está respeitada.** Leitura em `PDFStudio.LayoutEngine`
      (`PDFStudio.Layout`, o namespace deslocado que o `.slnx` documenta), escrita
      em `PDFStudio.Office`. O `WordExporter` **não** reanalisa o PDF: consome o
      `LayoutDocument`. A imagem da página no modo Fidelidade entra por
      `IPageImageSource` (`PdfiumPageImageSource`), que é a interface que impede o
      PDFium de vazar para dentro do escritor.
- [x] **Nenhuma reescrita completa de PDF.** A S21 não grava PDF — o caminho de
      gravação nem é tocado.
- [x] **Serviço atrás de interface:** `IPageImageSource` sim; o resto é classe pura
      com construtor sem argumentos, que é o que os testes instanciam direto.
- [x] **Nada de lógica de negócio em code-behind:** não há UI nesta sessão (a S21 é
      motor puro — é o que permite 95 testes, ao contrário das sessões de tela).
- [x] **Sem dependência nativa nova.** O `DocumentFormat.OpenXml` já estava no
      `DEPENDENCIAS.md` para a Fase 6. `DEPENDENCIAS.md` foi atualizado no commit.

## 3. PDF — sinais de cagada clássica

- [x] **`Identity-H` / CMap / WinAnsi:** há teste para o CID sem `/ToUnicode`
      (`hard-04`) e o resultado é honesto — `blocos de baixa confianca: 0` com
      `paragrafos=1`, e `hard-03` (Type3) **entra** na lista de fidelidade
      (`Corpus_Digitalizacao_EntraNaListaDeFidelidade`), com o **controle negativo**
      `Corpus_TextoNormal_NaoEntraNaListaDeFidelidade`. Positivo e negativo no mesmo
      ponto — é a disciplina certa.
- [x] **Rotação de página:** `sample-03-rotacionado-90` e `hard-10-rotacionado-misto`
      exportam sem erro de validador (`0 erro(s)` nos dois). O que a S21 **não** faz
      é *corrigir* a geometria sob `/Rotate` — e isso não é escopo dela: a S20a é
      quem trata recusa de rotação, e ela já registrou a dívida do caminho do OCR.
- [x] **`Tr 3` / `Tr 7`:** `hard-05-tr3-tr7` exporta com `paragrafos=2` e 0 erros.
- [x] **PDF com senha:** `sample-04-protegido` → `Paginas: 0`, `paragrafos=0`, 0
      erros de validador. **Não quebra** — degrada para um DOCX vazio, o que é o
      comportamento defensável.
- [x] **Não assume 1 `Tj` = 1 palavra:** há o par
      `UmTjPorGlifo_ReconstroiOMesmoTextoQueUmTjPorLinha` /
      `UmTjPorGlifo_NaoInsereEspacoDentroDaPalavra` — os dois lados da regra.
- [x] **A caixa do PDF é tinta, não avanço** — medido, com o número no
      `PENDENCIAS.md`, e o caso que isso morde foi **isolado**: o teste
      `Chromium_LinhaComDoisPontos_NaoGanhaEspacoAntes` prova que o corpus não sofre.

## 4. Dependências e licença

- [x] `DocumentFormat.OpenXml` registrado em `DEPENDENCIAS.md` e **fixado**.
- [x] Nenhuma AGPL no núcleo. Nenhuma chamada de rede — o DoD de "offline" do
      projeto não é afetado por esta sessão.
- [x] `PDFStudio.Office` referencia `PDFStudio.LayoutEngine` (e não o contrário):
      a direção da dependência é leitura → escrita, sem ciclo.

## 5. Build e testes

- [x] `dotnetw build -c Release -warnaserror` → **0 avisos, 0 erros**, reproduzido.
- [x] `dotnetw test` → **1291/1291**, reproduzido.
- [x] O filtro da sessão → **95/95**, reproduzido.
- [x] Critérios de "Definição de pronto" **executados**, não presumidos — os 6 itens
      estão cobertos e marcados em §7.
- [x] **O teste tem dente:** 19 mutantes, 19 mortos — ver §0.1 para o caminho dos
      quatro remedidos.
- [x] `git status` limpo e commit com o padrão `S21: ...`. A árvore tinha arquivos
      alheios (`nettest.txt`) que **não** foram capturados pelo commit.

---

## 6. Ressalvas

### R1 — A multicoluna é provada com fixture **escrita pelo autor do detector** — ALTO

O item 2 do DoD ("PDF multicoluna vira seções/colunas, não texto embolado") está
provado por fixture sintética (`S21.TwoColumns`,
`DuasColunas_LeAEsquerdaInteiraAntesDaDireita`, `DuasColunas_AsColunasNaoSeSobrepoem`,
`UmaColuna_NaoInventaColuna`) e a fixture é **honesta** — corredor de coluna real,
e o caso negativo está lá. O que não fecha é o **corpus**: medido na revisão geral
de 2026-09-17, os 4 `real-*` são de uma coluna. É a mesma classe de lacuna que a
`REVISAO_GERAL` §5.1 registrou e que a revisão da S20a chamou de "a fixture foi
escrita por quem escreveu a detecção".

**Consequência:** quem reescrever o `ColumnDetector` daqui a três sessões não tem
**contra o que** testar fora dos testes da própria S21 — e o detector é a peça mais
subjetiva do projeto (a própria sessão declara "Risco: ALTO (o mais subjetivo)").

**Destino:** já em `PENDENCIAS.md` (linha 2139), destino **S22** — preparar o corpus
antes dela é a Etapa 3 do plano de continuação. **Não corrigir nesta janela**; a
revisão não escreve fixture.

### R2 — Dois mutantes foram **reescritos** para morrer; a primeira medição deles não provou nada — MÉDIO

`L03` (estilo dominante por número de caracteres) **SOBREVIVEU** na primeira
passada, e `F05` (o fator EMU da imagem) também. Nas versões reescritas, `L03` cai
por 1 teste e `F05` por 2. Está tudo certo pelo §6 do contrato — mutante equivalente
é imortal e tem de ser reescrito —, mas o **resultado líquido** é que os testes
existentes **não pegaram** as duas versões originais. Isso não é o mesmo que "os
testes pegam o comportamento": é "os testes pegam *uma* forma de quebrar o
comportamento".

O caso do `F05` é o mais instrutivo: a versão original desligava o fator EMU e a
imagem saía com **1/72** do tamanho; a reescrita troca EMU por twip e a imagem sai
com **1/20**. Quem morre é a segunda. Um escritor que errasse o fator por um fator
de 72 — plausível, é o erro de unidade mais clássico de OOXML — **não** derruba
nada hoje.

**O que fazer:** nada nesta janela. Registrado aqui para que a próxima sessão que
tocar `WordExporter` saiba que o teste de tamanho de imagem cobre **uma** unidade
errada, não a classe "unidade errada".

### R3 — O harness de mutação (19 âncoras) continua **fora do git** — MÉDIO

Já registrado em `PENDENCIAS.md` (linha 2239) para S20/S20a/S21. `artifacts/` é
ignorado, então `run-s21.log` e as 19 âncoras do `apply.py` só existem nesta
máquina: um `git clean -xdf` apaga a medição, e a próxima janela não consegue
reproduzi-la sem reescrever as 19 âncoras.

**Agrava-se nesta sessão** porque a S21 é justamente a que **precisou** remedir
quatro âncoras — ou seja, o custo de reescrever não é hipotético.

**Destino:** decisão do usuário (a `REVISAO_GERAL` §5.1 já a classifica assim).

### R4 — Dois reconhecimentos que a S21 **não** faz, e o destino é a S22 — MÉDIO

Medido nas pendências da sessão, não por mim:

- **Tabela em um `TJ` único com kerning** (`hard-06`): a detecção corta célula por
  lacuna **entre objetos**, e um `TJ` com kerning não tem objeto entre as células →
  `hard-06` sai com `tabelas=0` e **6 parágrafos** (confirmado em `export.txt`).
- **O cabeçalho da tabela do `real-01` não é reconhecido** → o `w:tblHeader` não tem
  como ser emitido, e sem amostra que atravesse página ele seria chute.

Os dois estão em `PENDENCIAS.md` com destino **S22**. Não são regressão — são
limite conhecido, e a sessão foi honesta em medir em vez de esconder.

### R5 — O `S21Office.Exportar` deixa o arquivo temporário no disco — BAIXO

`S21Office.Exportar` escreve em `Path.GetTempPath()` e abre o pacote com `using`,
o que fecha o **handle** mas não apaga o **arquivo**. `Golden_Xml_E_Deterministico`
exporta duas vezes por amostra, então cada execução da suíte deixa alguns DOCX
órfãos no `%TEMP%`. Não afeta nenhuma asserção e não é desta janela — mas é o tipo
de vazamento que só incomoda depois de mil execuções.

### R6 — A fronteira de parágrafo **invisível** é ausência de informação, não limiar — registrado para não ser "consertado"

`PENDENCIAS.md` (linha 2217) já diz: quando o parágrafo seguinte começa com a
mesma lacuna vertical, o PDF **não contém** a informação. A revisão repete isso
aqui porque a tentação natural da próxima janela é **afrouxar** o
`WrappedLineFillRatio` para "resolver" — e o defeito que a S21 corrigiu era
exatamente o inverso (parágrafo **partido** em dois, 3 de 16 num Word real).
`OLimiar_E85PorCentoDaMedida` e `LinhaComFolgaDeUmaPalavra_FoiQuebrada` travam os
dois lados. **Não afrouxar.**

---

## 7. Definição de pronto — conferida e **marcada**

| Item do DoD | Situação |
|---|---|
| PDF de 2 páginas do Word → DOCX com parágrafos e negrito preservados | **cumprido** — `real-04-word-2paginas.pdf` (gerado pelo Word 16.0 por COM e **versionado**), 2 páginas, 15 parágrafos + 1 título, 1 quebra, **337 palavras** iguais às do PDF (`word-com.txt`); `WordDeDuasPaginas_PreservaOTituloEOsNegritos` |
| PDF multicoluna vira seções/colunas, não texto embolado | **cumprido com a ressalva R1** — fixture sintética + caso negativo; **não há amostra real no corpus** |
| Imagens aparecem no DOCX na posição aproximada | **cumprido** — `Imagem_ViraDrawingComParteDeImagem`, `Imagem_RespeitaOTamanhoEmEMU` (100 pt → 1 270 000 EMU), `ImagemDaPagina_FicaNoTamanhoQueOArquivoDisse`; `hard-08` sai com `desenhos=2 partesImagem=2` e `hard-15` com `figuras=1` |
| Tabela simples vira tabela do Word (não imagem) | **cumprido** — `Tabela_ViraTblComTrETc`, `Tabela_TemGradeDeclarada`, `Corpus_Hard14_ViraTabela`; `hard-14` → `tabelas=1 linhasTabela=3` no XML **e** no Word |
| Abrir o DOCX no Word/LibreOffice sem erro de reparo | **cumprido** — `word-com.txt`: **FALHAS: 0 de 27**, e o "OK" vem acompanhado das **contagens de conteúdo** (páginas/palavras/parágrafos/tabelas/figuras), que é o controle que impede um auto-reparo silencioso de passar por abertura limpa; `OpenXmlValidator` → **TOTAL DE ERROS DO VALIDADOR: 0** |
| Golden test: DOCX de referência com estrutura verificada por XML | **cumprido** — 3 goldens (`hard-08`, `hard-14`, `real-04`) + `Golden_Xml_BateComOArquivoVersionado`, `Golden_Xml_SemCaminhoAbsoluto`, `Golden_SemArquivoOrfao`, `Golden_Xml_E_Deterministico` e a guarda contra mascaramento `Golden_ContemAsMarcasEstruturais` (que exige `<w:drawing>`, `<w:tbl>`, `<w:br w:type="page"`, `<w:b />` **no arquivo versionado**, já que a comparação normaliza o `r:embed` aleatório do SDK) |

---

## 8. O que esta janela mudou nos documentos

| Arquivo | Mudança |
|---|---|
| `SESSOES/REVISAO_S21.md` | este documento |
| `SESSOES/S21_Export_DOCX.md` | os 6 itens do DoD **marcados** + nota apontando para esta revisão e nomeando a ressalva R1 |
| `SESSOES/INDICE.md` | a S21 sai da dívida de revisão; o parágrafo `Próxima:` passa a apontar a revisão da **S22** |

Nenhum arquivo de código foi tocado. Nenhum teste ou golden foi alterado.

---

## 9. Riscos para quem abrir a próxima janela

1. **A S22 herda dois buracos de corpus, não de código** (R1 e R4). Preparar o
   corpus **antes** da S22 é barato e é o que dá dente a ela: falta **1 PDF
   multicoluna real** e **1 tabela que atravesse duas páginas** (o `w:tblHeader`
   depende disso).
2. **Não afrouxar o `WrappedLineFillRatio`** (R6). O defeito que a S21 corrigiu era
   o inverso. Os dois testes que travam os dois lados são
   `OLimiar_E85PorCentoDaMedida` e `LinhaComFolgaDeUmaPalavra_FoiQuebrada`.
3. **Não "consertar" `Golden_Xml_E_Deterministico`.** Ele parece tautológico
   (`Assert.Equal(Normalize(X), Normalize(X))`) e **não é**: `S21Office.DocumentXml`
   roda o pipeline inteiro de novo a cada chamada, então são duas exportações
   independentes. Conferi o `S21Office.cs` para não errar isso.
4. **O harness de mutação desta sessão não é reproduzível** (R3). Se a próxima
   janela precisar remedir, conte com reescrever 19 âncoras.
5. **`PDFStudio.Office` é o projeto que a S22 e a S23 compartilham.** A S21 deixou
   `TableDetector` como `internal` em `PDFStudio.Layout`; a S22 **consome**, não
   reanalisa — e criar um segundo projeto de escrita repetiria a dependência.
