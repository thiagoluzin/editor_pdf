# S22 — Detecção de tabelas e exportação XLSX

**Fase 6 · Tamanho: G · Depende de: S21 · Risco: ALTO**

## Objetivo

Detectar tabela real no PDF e exportar para Excel com colunas, tipos e formatação
corretos — não uma imagem colada.

## Tarefas

1. `TableEngine` (`PDFStudio.Tables`):
   - detectar linhas/colunas/ células/ células mescladas/ cabeçalho;
   - duas estratégias: (a) traçados vetoriais do PDF (ruling lines) quando existirem;
     (b) alinhamento de texto quando não houver bordas;
   - `TableObject → Row → Cell` com texto, alinhamento, bordas e span.
2. Inferência de tipo por célula: `currency`, `percentage`, `date`, `number`, `text`
   (respeitando pt-BR: `1.250,00` = 1250.00).
3. `ExcelExporter` (Open XML): valores tipados (não string), formato numérico,
   negrito no cabeçalho, mesclagens, alinhamento, bordas, largura de coluna.
4. Quando o PDF tiver mais de uma tabela: uma planilha por tabela, ou uma com todas
   (opção do usuário).
5. Fallback: se nenhuma tabela for detectada, oferecer o DOCX (S21) e avisar
   em vez de gerar Excel errado.

## Definição de pronto

- [x] Tabela de 3 colunas do PDF vira XLSX com A/B/C corretos
- [x] `20.000` é número (soma funciona no Excel), não texto
- [x] Datas em pt-BR viram data, não texto
- [x] Células mescladas preservadas
- [x] Cabeçalho em negrito
- [x] PDF sem tabela: aviso claro, sem gerar arquivo enganoso
- [x] 5+ casos de teste (bordas, sem bordas, mesclada, valores em moeda, tabela longa
      com quebra de página); corpus real `real-03-excel.pdf` (13×4) também coberto

> **Revisada em 2026-09-18** — ver `SESSOES/REVISAO_S22.md`, **APROVADO COM
> RESSALVAS**. Os 7 itens acima foram conferidos **contra os testes** e se
> sustentam. O que a revisão acrescenta não é defeito de código: a S22 é a única
> sessão da Fase 6 **sem leg de mutação** e **sem evidência em disco**, e o
> relatório informava 16 testes onde há 15 (R3, corrigido acima). As ressalvas
> viraram a sessão curta **`SESSOES/S22a_Mutacao_Evidencia.md`**.

## Resultado (2026-09-17)

**Decisão de escopo:** o `INDICE.md` (pós-S21) estabelece que a S22 **consome** a
`LayoutTable` já detectada pela S21 (`TableDetector`) em vez de reanalisar o PDF.
Logo o `PDFStudio.Tables` entregue aqui é um **`TableConverter`**, não um
redetector: ele decide o *tipo* de cada célula, o cabeçalho e as mesclagens a
partir do modelo que a S21 produziu. Isso evita duplicar o trabalho da S21 e
mantém a regra "uma tabela, uma fonte de verdade".

**Entregas:**
- `src/PDFStudio.Tables/` (namespace `PDFStudio.Tables`): `CellKind`,
  `SpreadsheetCell`, `SpreadsheetTable`, `TableConvertOptions`, `TableConverter`.
  Inferência de tipo **por coluna** (moeda → percentual → data → número → texto,
  pt-BR de verdade: `1.250,00` = 1250,00), detecção de cabeçalho (linha toda em
  negrito, ou texto-seguido-de-numérico) e mesclagens verticais.
- `src/PDFStudio.Office/ExcelExporter.cs`: grava XLSX de verdade (Open XML). Valor
  **tipado** (`CellValues.Number` com `double`), formatos nativos R$/%/data,
  negrito no cabeçalho (estilo 1), mesclagens, largura de coluna. **Sem tabela →
  aviso e nenhum arquivo** (não gera XLSX vazio/enganoso). Opção
  `OneSheetPerTable=false` + `MergeContinuations` reúne continuações de mesma
  largura (quebra de página) numa só folha, ignorando o cabeçalho repetido.
- Testes: `tests/.../Tables/S22TableConverterTests.cs` (9) e
  `tests/.../Office/S22ExcelExporterTests.cs` (6) — **15 no total**, mais o corpus
  real. Build `-warnaserror` 0/0; suíte completa 1122 verde.

> **Correção da revisão (2026-09-18):** este parágrafo dizia "**(10)** … 16 no
> total". Medido: `S22TableConverterTests.cs` tem **9** métodos `[Fact]`, e o
> filtro `FullyQualifiedName~S22` devolve **15**. O arquivo foi tocado **só** por
> `ac64277` e já tinha 9 no próprio commit — o "10" nunca foi verdade. Ver
> `SESSOES/REVISAO_S22.md` (R3).

**Fechamento (2026-09-18) — `SESSOES/S22a_Mutacao_Evidencia.md`.** As duas
lacunas que a revisão mediu foram fechadas **sem tocar em código de produção**:

- **Mutação: 10 âncoras, 10 mortas** (`artifacts/mut/run-s22.log`; antes não
  existia entrada `s22` no harness). As quatro do formato morrem pelos testes
  **novos** — que era exatamente o buraco: o `ExcelExporter` declara
  `NumberFormatId` 164/165/10/14 com `ApplyNumberFormat`, e as únicas asserções
  de `StyleIndex` eram o negrito do cabeçalho, duas vezes.
- **Evidência:** `artifacts/analysis/s22/` com o `real-03-excel.xlsx` (pelo
  caminho de produção inteiro), o `tabela-40-linhas.xlsx` e um `export.txt`.
- Testes: **+6** (5 de formato + 1 de evidência) → o filtro `~S22` foi de 15
  para **21** e a suíte de 1291 para **1297**.

---

**Pendências que ficam (já em `PENDENCIAS.md`):** tabela desenhada num único `TJ`
com kerning (`hard-06`) e cabeçalho de tabela não marcado (`real-01`) continuam do
lado da detecção (S21); a S22 apenas os herda. Corpus sem amostra multicoluna
também não foi criado nesta sessão.

## Não fazer

- Não "chutar" tabela onde não existe.
- Sem OCR aqui (tabela em escaneado depende de S19 + S20).
- Não re-detectar tabela: isso é da S21.

## Commit

`git commit -m "S22: tabelas (consome S21) e exportação XLSX"`
