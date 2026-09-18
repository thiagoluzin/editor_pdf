# Revisão S22 — Detecção de tabelas e exportação XLSX

Data: **2026-09-18** · Janela: **revisão** (não é execução de sessão)
Commit revisado: `ac64277` — *S22: tabelas (consome S21) e exportação XLSX*
(16 arquivos, +1271/−21) · HEAD: `cef8cdd` · 81 commits

## Veredito: **APROVADO COM RESSALVAS**

O **código está certo** e a **Definição de pronto está cumprida** — verifiquei os 7
itens um a um contra os testes, não contra o relatório. O que falta não é
implementação: é **verificação**. A S22 é a única sessão da Fase 6 que **não tem
leg de mutação** (a S21 tem 19 mutantes, a S24 tem 26) e a única que **não deixou
nenhuma evidência em disco** (`artifacts/analysis/s22/` não existe). E o relatório
da sessão **informa um número de testes errado** — 16, quando o arquivo tem 9 + 6
= **15** desde o próprio commit.

Nenhuma dessas três é violação do `CONTRATO.md` §8, que pede build, DoD executada
e commit — e as três estão atendidas. São buracos no **gauntlet que o projeto
passou a praticar** a partir da S14b, e a S22 caiu exatamente no meio.

---

## 0. O que esta revisão **reproduziu** por conta própria

| Verificação | Resultado |
|---|---|
| `dotnetw build PDFStudioLocal.slnx -c Release -warnaserror` | **0 avisos, 0 erros** (29 s) |
| `dotnetw test` (suíte completa) | **1291 aprovados, 0 falhas, 0 ignorados** |
| `dotnetw test --filter "FullyQualifiedName~S22"` | **15 aprovados, 0 falhas, 0 ignorados** (4 s) |
| `git show --name-status ac64277` | 16 arquivos: **9 A**, **7 M** — nenhum teste existente alterado |
| Log de mutação da S22 | **não existe** — ver §6 R1 |
| `artifacts/analysis/s22/` | **não existe** — ver §6 R2 |
| Asserção de teste enfraquecida? | **Não** — os dois arquivos de teste são `A` (novos) |

Os 7 itens do DoD foram conferidos **contra os testes**, e cada um tem um teste
nomeado que o prova (§7). Não aceitei a contagem "16 testes" do relatório: contei
`[Fact]` nos dois arquivos e comparei com o filtro.

---

## 1. Escopo

- [x] **Fez só o que a sessão pedia.** `PDFStudio.Tables` (6 arquivos, projeto novo),
      `ExcelExporter.cs` no `PDFStudio.Office` existente — que é o que o
      `DEPENDENCIAS.md` já previa como o dono da escrita —, dois arquivos de teste
      novos e os documentos. Nada de OCR, nada de re-detecção, nada de PPTX (S23).
- [x] **A decisão de escopo mais importante está correta e é a que o `INDICE.md`
      mandava.** A especificação original pedia um `TableEngine` com **duas
      estratégias** (traçados vetoriais e alinhamento de texto). A sessão **não**
      implementou isso: entregou um `TableConverter` que **consome** a `LayoutTable`
      da S21. O `INDICE.md` diz literalmente `| S22 | Tabelas (consome S21) + XLSX |`
      (linha 108) e "S21 (DOCX) + S22 (XLSX, **consome a tabela da S21**)" (linha
      248). A decisão é do plano, não do executor — e evita duas fontes de verdade
      para a mesma tabela. **Consequência que fica registrada:** as duas estratégias
      de detecção continuam sendo responsabilidade da S21, e a S22 herda o que ela
      entregou — inclusive os dois buracos já conhecidos (`hard-06` em `TJ` único e
      o cabeçalho do `real-01`).
- [x] **Não refatorou módulos de outras sessões.** Nenhum arquivo de
      `PDFStudio.LayoutEngine`, `PDFStudio.Office/WordExporter.cs` ou do motor da
      S21 aparece no `--name-status`.
- [x] **Não alterou teste existente.** Os dois arquivos de teste são `A`. O único
      arquivo de teste tocado é o `.csproj` (1 `ProjectReference` novo). **Nenhum
      golden foi tocado** — a S22 não usa goldens.
- [x] **Nenhuma "melhoria" não pedida.** O `ExcelExporter` entrou no projeto
      existente em vez de nascer um segundo projeto de escrita, como o
      `REVISAO_GERAL` §7 já recomendava.

## 2. Arquitetura

- [x] **A divisão está respeitada e na direção certa:**
      `PDFStudio.Office` → `PDFStudio.Tables` → `PDFStudio.Layout`. O conversor de
      tipos mora em `PDFStudio.Tables` e **não** conhece Open XML; o escritor mora em
      `PDFStudio.Office` e **não** decide tipo. Nenhum ciclo.
- [x] **O `ExcelExporter` não reanalisa o PDF:** recebe `LayoutTable`. O teste
      `CorpusReal_ExcelPdf_TrezeLinhasQuatroColunas` usa o caminho de produção
      inteiro (`PdfAnalyzer` → `LayoutEngine` → `ExcelExporter`) sobre o
      `real-03-excel.pdf`, que é o certo.
- [x] **Nenhuma reescrita completa de PDF** — a S22 não grava PDF.
- [x] **Nada de lógica de negócio em code-behind:** não há UI nesta sessão.
- [x] **`PDFStudio.Tables` é projeto-folha**, com o porquê no `.csproj` — o
      namespace foi conferido antes de criar, como a armadilha exige.

## 3. A regra que mais importa nesta sessão — "soma funciona no Excel"

O item 2 do DoD diz "`20.000` é número (**soma funciona no Excel**), não texto".
O que os testes provam é a **causa**, não o efeito, e provam bem: eles **reabrem o
arquivo gravado** com o SDK (`SpreadsheetDocument.Open(path, false)`) e leem o
`DataType` da célula — `"n"` (`CellValues.Number`) contra `"inlineStr"`. É
exatamente o que faz o Excel somar. Não há teste que abra o arquivo no Excel e
some, e **não precisa haver**: o tipo é a condição suficiente, e o teste mede o
arquivo que ficou no disco, não a árvore em memória.

Mesma disciplina nos outros: `MesclagemVertical_VaiParaAPlanilha` lê
`MergeCells`/`MergeCell/@Reference` do arquivo gravado, e
`TabelaLongaComQuebraDePagina_ContinuacaoViraUmaFolha` conta as `<row>` do arquivo.
**Ler de volta o que foi gravado** é a disciplina que a S21 estabeleceu e a S22
manteve. Não é pouco.

## 4. Dependências e licença

- [x] Nenhum pacote novo: o `DocumentFormat.OpenXml` já estava no
      `PDFStudio.Office` desde a S21. Nenhum `PackageReference` novo no commit.
- [x] Nenhuma AGPL, nenhuma chamada de rede, nada de OCR.
- [x] `PDFStudio.Tables` não tem dependência nativa.

## 5. Build e testes

- [x] `dotnetw build -c Release -warnaserror` → **0 avisos, 0 erros**, reproduzido.
- [x] `dotnetw test` → **1291/1291**, reproduzido.
- [x] O filtro da sessão → **15/15**, reproduzido.
- [x] Critérios do DoD **executados**, não presumidos — §7.
- [x] `git status` limpo e commit com o padrão `S22: ...`.
- [ ] **O teste tem dente? Não medido.** Não há log de mutação — R1.

---

## 6. Ressalvas

### R1 — O leg de mutação **nunca foi executado** para a S22, e o custo é concreto — ALTO

`artifacts/mut/run.sh` tem entradas para `s14b, s11c, s14c, s14d, s15, s16, s17,
s18, s19, s20, s20a, s21, s24, s25, s26`. **Não tem `s22`.** Não existe
`run-s22.log` em lugar nenhum do repositório, e o arquivo da sessão não menciona
mutação em nenhum ponto — o relatório para em "Build `-warnaserror` 0/0; suíte
completa 1122 verde".

Ou seja: a S22 é a **única sessão da Fase 6 sem medição de mutação**, espremida
entre a S21 (19 mutantes) e a S24 (26). A S23 está no mesmo caso.

**E o custo não é abstrato — esta revisão mediu onde ele aparece.** O
`ExcelExporter` declara **quatro** formatos numéricos (linhas 306-323):

| `NumberFormatId` | `FormatCode` | `CellFormat` |
|---|---|---|
| 164 | `#,##0.00` | índice 2, `ApplyNumberFormat = true` |
| 165 | `"R$" #,##0.00` | índice 3, `ApplyNumberFormat = true` |
| 10 | (percentual embutido) | índice 4 |
| 14 | (data embutida) | índice 5 |

E nos 6 testes do exportador, **as únicas asserções de `StyleIndex` são
`Assert.Equal(1u, a1.Style)`** — o negrito do cabeçalho, duas vezes. **Nenhum teste
afirma qual formato uma célula de moeda, de percentual ou de data recebeu.**
`ValoresEmMoeda_ViramNumeroComFormato` — cujo nome promete o formato — afirma o
**tipo** (`Number`) e o **valor** (`4.5`), e para aí.

Uma mutação que trocasse `164` por `165` (moeda vira número puro), ou que tirasse
`ApplyNumberFormat`, ou que apontasse a data para o formato 164, **sobreviveria
hoje** — e o item 3 do DoD ("datas em pt-BR viram **data**") só está provado até o
`CellKind.Date` do conversor, não até o arquivo.

**O que fazer:** é exatamente o caso do padrão S03a/S19a/S20a — sessão curta
própria. Criada nesta janela: **`SESSOES/S22a_Mutacao_Evidencia.md`**. Revisão não
escreve mutante nem corre código.

### R2 — Nenhuma evidência em disco: `artifacts/analysis/s22/` não existe — MÉDIO

O gauntlet tem um leg de **evidência**: a S21 deixou `export.txt`, `word-com.txt`,
`paragrafos-*.txt` e 26 DOCX em `artifacts/analysis/s21/`; a S24 deixou os PNGs do
diálogo e o PDF grande comprimido. A S22 **não deixou nada** — não há
`artifacts/analysis/s22/` e não há um único `.xlsx` em `artifacts/` (medido por
`find`).

Não é que a S22 não tenha exercitado documento real: o
`CorpusReal_ExcelPdf_TrezeLinhasQuatroColunas` roda o `real-03-excel.pdf` pelo
caminho de produção e afirma 13 linhas, `A1` = "Item" em negrito e `C2` numérico.
**O que falta é o arquivo ficar para inspeção** — e a lição do projeto é que o
número que não sai da execução vira número presumido (é a R5 da revisão da S20a,
literalmente). Os `.xlsx` vão para `%TEMP%` e são esquecidos.

**O que fazer:** entra na S22a junto com a R1 — o mesmo teste que gera o XLSX
grava a evidência em `artifacts/analysis/s22/`.

### R3 — O relatório da sessão **informa um número de testes errado** — MÉDIO

O arquivo da sessão diz: *"`S22TableConverterTests.cs` (10) e
`S22ExcelExporterTests.cs` (6) — **16 no total**"*. Medido:

| | Relatório | Real |
|---|---|---|
| `S22TableConverterTests.cs` | 10 | **9** |
| `S22ExcelExporterTests.cs` | 6 | 6 |
| Total | 16 | **15** |
| `dotnetw test --filter "FullyQualifiedName~S22"` | — | **15 aprovados** |

Não é um teste que sumiu depois: `git log` mostra que os dois arquivos foram
tocados **só** por `ac64277`, e `git show ac64277:.../S22TableConverterTests.cs`
já tinha **9** métodos `public void`. O "10" **nunca foi verdade**.

É pequeno, mas é a categoria de defeito que o projeto trata como grave: número
presumido em relatório de sessão. `PENDENCIAS.md` já registra que "o projeto já
pagou caro por número presumido".

**Correção:** uma linha no `S22_Tabelas_XLSX.md` — feita nesta janela (§8).

### R4 — A tarefa 5 do spec ficou **pela metade**: o aviso não oferece o DOCX — BAIXO

A tarefa 5 pedia: *"se nenhuma tabela for detectada, **oferecer o DOCX (S21)** e
avisar"*. O que existe é o aviso — `"Nenhuma tabela foi detectada no PDF; nenhum
arquivo XLSX foi gerado."` — e **nenhuma menção ao DOCX**. O DoD, que é a
autoridade, pede só "aviso claro, sem gerar arquivo enganoso", e isso está
cumprido.

Além disso, "aviso **claro**" está provado só como `Assert.NotNull(result.Warning)`
— nenhum teste afirma que a mensagem diz o que aconteceu. É defensável (assertar
texto de mensagem engessa), mas é o limite do que se provou.

**Por que não é defeito desta janela:** "oferecer o DOCX" é decisão de **interface**
(um botão, um diálogo) e a S22 é motor puro. Cai na mesma família da fiação de UI
que a Fase 7 resolveu para a compressão. Fica registrado para quem fiar a UI de
exportação.

### R5 — `MAPA_ESTADO.md` aponta a S22 para um §29 que **não existe** — BAIXO

A linha 159 do `MAPA_ESTADO.md` diz: `S21 ✓ (§26) · S22 ✓ (XLSX, §29) · S23 ✓
(PPTX)`. O arquivo tem **28 seções** e a última é `## 28. S19a` — **não existe §29
e não existe seção alguma para S22, S23, S24, S25 ou S26**. A S21 tem a §26.

É um mapa que mente, exatamente o que a `REVISAO_GERAL` §3 chama de pior que a
narrativa de uma sessão fechada. A S22 **atualizou** o `MAPA_ESTADO.md` no commit
(é um dos 7 `M`), mas o que ela acrescentou aponta para uma seção que ninguém
escreveu.

**Correção:** entra na S22a (uma seção §29 real, ou a remoção da referência).

### R6 — O `TableConverter` decide tipo **por coluna**, e isso está dito — sem ressalva

Registro aqui **para não virar ressalva**: a inferência é por coluna (moeda →
percentual → data → número → texto), não por célula, e o arquivo da sessão diz isso
explicitamente. Uma coluna com um valor de texto entre números vira coluna de
texto. É uma escolha consciente e documentada, não um defeito — mas quem for mexer
precisa saber que a granularidade é a coluna.

---

## 7. Definição de pronto — conferida e **marcada**

Os 7 itens já estavam `[x]`; conferi cada um contra um teste nomeado.

| Item do DoD | Situação |
|---|---|
| Tabela de 3 colunas do PDF vira XLSX com A/B/C corretos | **cumprido** — `TabelaTresColunas_CelulasCorretasENumericas` (A1 = "Item", B2 = 120, C2 = 0.45) e `CorpusReal_ExcelPdf_TrezeLinhasQuatroColunas` |
| `20.000` é número (soma funciona no Excel), não texto | **cumprido** — `SeparadorDeMilhar_QuatrocentosMil_ViraNumero` + `CellValues.Number` lido **do arquivo gravado** (é a condição suficiente para somar; nenhum teste soma de fato — §3) |
| Datas em pt-BR viram data, não texto | **cumprido com a ressalva R4** — `DataPtBr_ViraDate` prova `CellKind.Date` e o valor `2026-03-15`; o **formato** de data no arquivo (id 14) não é afirmado por nenhum teste |
| Células mescladas preservadas | **cumprido** — `MesclagemVertical_CelulasVaziasSobPreenchida_SaoCobertas` (conversor) + `MesclagemVertical_VaiParaAPlanilha` (`MergeCell A2:A4` lido do arquivo) |
| Cabeçalho em negrito | **cumprido** — `CabecalhoEmNegrito_EReconhecido` + `Assert.Equal(1u, a1.Style)` nos dois testes que leem o arquivo |
| PDF sem tabela: aviso claro, sem gerar arquivo enganoso | **cumprido** — `PDFSemTabela_EmiteAvisoESemArquivo`: `Success == false`, `Warning != null` e `File.Exists == false` |
| 5+ casos de teste (bordas, sem bordas, mesclada, moeda, tabela longa com quebra) + corpus real `real-03-excel.pdf` (13×4) | **cumprido** — **15** testes (não 16, ver R3): três colunas, moeda, percentual, data, cabeçalho, mesclagem, 40 linhas, quebra de página e o corpus real. "Bordas × sem bordas" é a **detecção**, que é da S21 e a S22 consome (§1) |

---

## 8. O que esta janela mudou nos documentos

| Arquivo | Mudança |
|---|---|
| `SESSOES/REVISAO_S22.md` | este documento |
| `SESSOES/S22_Tabelas_XLSX.md` | a contagem **16 → 15** corrigida (R3) + nota apontando para esta revisão e para a S22a |
| `SESSOES/S22a_Mutacao_Evidencia.md` | **novo** — a sessão curta que fecha R1, R2 e R5 |
| `SESSOES/INDICE.md` | a S22 sai da dívida de revisão; a S22a entra na tabela; o `Próxima:` passa a apontar a revisão da **S23** |

Nenhum arquivo de código foi tocado. Nenhum teste ou golden foi alterado.

---

## 9. Riscos para quem abrir a próxima janela

1. **A S22a é curta e barata, e fecha o buraco maior.** Ela precisa de: entrada
   `s22` no `run.sh`, âncoras no `apply.py` (os candidatos óbvios estão na R1 — os
   `NumberFormatId` 164/165/10/14 e o `ApplyNumberFormat`), gravação de evidência em
   `artifacts/analysis/s22/`, e o §29 do `MAPA_ESTADO.md`.
2. **Não "consertar" o `TableConverter` para inferir por célula.** A decisão é por
   coluna, está documentada e é a que faz uma planilha coerente (R6).
3. **A S23 está no mesmo caso da S22** — sem mutação e sem evidência. A revisão da
   S23 é o próximo passo declarado, e o achado provavelmente se repete.
4. **O `MAPA_ESTADO.md` está com 28 seções e 5 sessões sem seção própria** (S22,
   S23, S24, S25, S26). A referência `§29` é o sintoma; o problema é o arquivo ter
   parado de crescer enquanto as sessões continuaram.
