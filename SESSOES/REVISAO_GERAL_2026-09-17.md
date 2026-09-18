# Revisão geral — estado, dívida e continuação

Data: **2026-09-17** · Janela: revisão (não é execução de sessão)
Escopo: 30 sessões entregues, 6 pendentes, `PENDENCIAS.md` (90 itens) e o plano.

## Veredito

**`APROVADO COM RESSALVAS`** — para o **código** entregue. Build e suíte foram
reproduzidos nesta janela (0/0 e 1097/1097), e o HEAD é o commit da S21 com a
árvore limpa.

A ressalva **não** é sobre o que foi construído. É sobre o **processo**: **14 das
30 sessões entregues nunca passaram por revisão**, e o único lugar onde a revisão
foi fundo o bastante (S20) encontrou um defeito que **corrompia o arquivo do
usuário em silêncio** (`/Rotate`), invisível a 994 testes verdes. Isso não é um
argumento teórico sobre processo — é a medição de que a suíte, sozinha, não
encontra essa classe de defeito.

---

## 1. Estado medido (reproduzido, não copiado)

| Métrica | Valor | Como foi obtido |
|---|---|---|
| Build `-c Release -warnaserror` | **0 avisos, 0 erros** | `dotnetw build` nesta janela |
| Suíte completa | **1097 aprovados, 0 falhas, 0 ignorados** | `dotnetw test` nesta janela (DLL Debug, conforme a convenção) |
| HEAD | `baa1c20` — *S21: Layout Engine e exportação DOCX* | `git log` |
| `git status` | **limpo** | `git status --short` vazio |
| Commits | 53 | `git rev-list --count HEAD` |
| Projetos em `src/` | **12** | `ls src/` |
| Sessões concluídas | **30 de 35** (29 linhas `[x]` + S20a sem linha — ver §3.1) | `INDICE.md` |
| Corpus | **25 PDFs** (4 `sample` + 17 `hard` + 4 `real`) | `tests/corpus/pdf/` |

Projetos: `DocumentModel`, `Core`, `Rendering`, `Analysis`, `Storage`, `UI`,
`App`, `ImageEngine` (ns `PDFStudio.Imaging`), `OCR`, `ScannedEdit`,
`LayoutEngine` (ns `PDFStudio.Layout`), `Office`.

---

## 2. O que foi feito — leitura dos 53 commits

| Fase | Sessões | O que ficou provado | Dívida herdada |
|---|---|---|---|
| **0** Fundação | S01–S03a | PDFium por P/Invoke, render medido, correções da 1ª revisão | gate global do PDFium (invariante, não dívida) |
| **1** Viewer | S04–S06 | miniaturas, seleção, busca FTS5 (inclusive rotacionada), PDF com senha | corpus pequeno; `ThumbnailDiskCache` sem teto |
| **2** Modelo | S07–S09 | modelo de objetos por página, 7 classes de página, overlay + inspetor | **anotações sem extração**; `ModelBounds` × `Core.Pdf.PdfRect` duplicados |
| **3** Edição | S10–S14b | texto, estilo, inserção, imagem; **incremental update** com prefixo byte-idêntico | fonte inteira custa 570 KB; redução de fonte recusada |
| **3b** Fiação de UI | S11c–S14d | painel de estilo, arrastar-e-digitar, imagem no overlay e nos diálogos | `PDFStudio.UI` fora do projeto de teste (WPF invisível à suíte) |
| **4** Páginas | S15–S17 | Page Manager (in-place × produtor), merge, split | **S16a (Office→PDF) travada** — falta LibreOffice |
| **5** OCR | S18–S20a | pré-processamento, RapidOCR local, camada pesquisável, edição de escaneado | **edição de escaneado sem UI**; página `/Rotate` recusada (não tratada) |
| **6** Office | S21 | PDF → DOCX editável; leitura (`PDFStudio.Layout`) × escrita (`PDFStudio.Office`) | tabela em `TJ` único, cabeçalho não marcado, corpus sem multicoluna |

As decisões estruturais que sustentam tudo e não devem ser reabertas:
**incremental update** (nunca reescrever), **in-place × produtor** (S15),
**projeto-folha para dependência nativa** (S18/S19/S20/S21) e o
**namespace deslocado quando o nome simples já existe** (S18, S21).

---

## 3. Divergências entre os documentos — o que esta revisão pega

Os arquivos-âncora se contradizem. Nenhum destes itens quebra código; todos
enganam quem abrir a próxima janela.

| # | Onde | O que diz | O que é medido |
|---|---|---|---|
| 3.1 | `INDICE.md` tabela da Fase 5 | vai de `S20` direto para `S21` | **a S20a não tem linha**. Ela existe, foi entregue e commitada (`1b61ecd`) — só aparece em prosa |
| 3.2 | `INDICE.md` §"Estado real" | "Fases 0, 1, 2, 3 e 3b fechadas e **revisadas**" | **falso**: S10, S11b, S11c, S11d, S14b, S14c e S14d não têm revisão |
| 3.3 | `MAPA_ESTADO.md` §4.1 | "Sessões pendentes (**17 de 35**)", com S14d "em execução" e Fases 4/5 sem marcação | **30 de 35**; S15–S21 entregues. Contradiz o §1 do próprio arquivo |
| 3.4 | `MAPA_ESTADO.md` §4.2.1 | corpus real tem "**3 arquivos**" | **4** — `real-04-word-2paginas.pdf` entrou na S21 |
| 3.5 | `MAPA_ESTADO.md` §4.2.4 | "ligar a edição à interface **antes da Fase 4**" como decisão em aberto | **decidido e executado** (Fase 3b concluída). A dívida real é outra: a **edição de escaneado** não tem UI |
| 3.6 | `MAPA_ESTADO.md` §1 | esforço "~13,5 de ~26 SP (**≈52 %**)" | o próprio §4 admite que não é recalculado desde a Fase 3. Com Fases 0–5 fechadas, 52 % é enganoso |
| 3.7 | `MAPA_ESTADO.md` §4.3 R1a | "resolver em **S05a ou início da S07**" | destino **vencido** — S07 foi entregue há 3 dias; a medição continua pendente |

**Corrigidos nesta janela:** 3.1, 3.2, 3.3, 3.4 e 3.5 (ver §8).

---

## 4. Dívida de revisão — o achado principal

Revisões existentes: S01–S03, S04–S06, S07, S08, S09, S11, S12, S12b, S13, S14,
S20. **Todas com veredito `APROVADO COM RESSALVAS`.**

**Entregues e nunca revisadas — 14:**

| Sessão | Por que importa |
|---|---|
| **S19** OCR | **a mais crítica**: é a base da S20 (que já provou ter defeito) e o `INDICE` já a declara como devida. Nunca foi olhada |
| S10 | command stack / journal — base do undo de tudo que veio depois |
| S11b | estilo e inserção de texto |
| S11c · S11d · S14c · S14d | a Fase 3b **inteira** |
| S14b | editor de imagens |
| S15 · S16 · S17 | a Fase 4 **inteira** |
| S18 | pré-processamento (OpenCV) |
| S20a | a correção do achado `/Rotate` — **a correção mais crítica do projeto nunca foi revisada** |
| S21 | a entrega mais recente |

**Precedente medido:** a revisão da S20 encontrou, com a suíte toda verde, um
defeito que gravava a fotografia inteira girada em páginas com `/Rotate` —
corrupção silenciosa de arquivo do usuário. Foi a **revisão**, não o teste, que
achou. Enquanto S19 e S20a não forem revisadas, não há razão para supor que a
mesma classe de defeito não esteja lá.

---

## 5. Pendências — 90 seções, 85 abertas

| Origem | Abertas | Origem | Abertas |
|---|---:|---|---:|
| S20 | 10 | S11b | 4 |
| S14b · S14c · S16 · S21 | 6 cada | S09 · S11d · S15 · S19 | 3 cada |
| S07 · S08 · S14 · S11c · Ferramenta | 5 cada | S04 · S06 · S14d | 2 cada |
| | | Corpus · Ambiente · Documentação · S20a | 1 cada |

**5 fechadas** (registradas como histórico): barra de status da S11c, entrada
global do aparato de captura, `InsertedImageObjects` no picker (S14d), `/Rotate`
(S20a) e a sonda da S20 (parcialmente pela S20a).

### 5.1 As 6 pendências que a S21 deixa — e o destino de cada uma

| Item | Cai em | Observação |
|---|---|---|
| Corpus sem amostra multicoluna | **S22** | a detecção foi provada com fixture **escrita por quem escreveu o detector** |
| Tabela em `TJ` único com kerning (`hard-06`) | **S22** | exige medir largura de trecho de kerning — é do analyzer, não do layout |
| Cabeçalho de tabela não marcado (`real-01`) | **S22** | sem amostra que atravesse página, `w:tblHeader` seria chute |
| Caixa do PDF é **tinta**, não avanço | TextEngine | só morde quem emite um objeto por glifo com pontuação isolada |
| Fronteira de parágrafo **invisível** no PDF | aceito | ausência de informação, não limiar — **não afrouxar** |
| Harness de mutação fora do git | **decisão do usuário** | `artifacts/` é ignorado: um `git clean -xdf` apaga 19+ âncoras |

### 5.2 O que **não** é pendência (invariante — não "resolver")

- **PDFium não é thread-safe**: todo acesso passa por `PdfiumLibrary.Gate`.
  Qualquer sessão nova que renderize em paralelo derruba o processo com
  `0xC0000005`, sem stack gerenciada. **Toda sessão que tocar PDFium passa pelo gate.**
- **Nunca reescrever o PDF**: prefixo byte-idêntico é asserção de teste.
- **`SKColorType.Bgra8888` é B,G,R,A** — já custou três sessões (S11b, S19, S20).

---

## 6. Bloqueios e decisões que só o usuário toma

1. **LibreOffice** — **confirmado não instalado hoje** (`/c/Program Files/LibreOffice/program/soffice.exe` não existe). Word 16.0 **está** instalado. É o **único** item que trava a Fase 4: sem ele a S16a fica marcada como "não convertido". (~500 MB, MPL-2.0, roda fora do processo.)
2. **Idioma da UI** — pt-BR exclusivo ou bilíngue? Nunca decidido.
3. **Corpus real** — 4 arquivos. Faltam os dois que mais importam agora: **PDF multicoluna** e **scan real** (página de imagem com camada OCR). A S14b já mediu que os 4 reais têm **zero** imagens.
4. **Harness de mutação** — `artifacts/` é gitignored. Manter assim (perde-se num clone) ou versionar `artifacts/mut/`?
5. **Fiação de UI da edição de escaneado** — a S20/S20a entregaram o Core e **nenhuma** linha de interface. Mesmo buraco que a Fase 3b existiu para fechar no texto e na imagem.

---

## 7. Plano de continuação

Ordem por **dependência** e por **risco** — não por número de sessão.

### Etapa 0 — higiene dos documentos *(esta janela, feita)*
Corrigir §3.1–3.5. Regra do projeto: um mapa que mente é pior que a narrativa de
uma sessão fechada.

### Etapa 1 — revisar a **S19** *(próxima janela, sem decisão pendente)*
É a dívida de revisão mais antiga de uma fase fechada, e é a base da S20 — que já
provou ter defeito. Reproduzir build + suíte, auditar escopo com
`git show --name-status 036cd79`, ler a evidência como imagem, conferir o log de
mutação, escrever `REVISAO_S19.md`. **Não corrigir código** — achado vira sessão
curta própria (padrão S03a / S20a).

### Etapa 2 — decisão do usuário: **LibreOffice** *(destrava S16a)*
Sem isso a Fase 4 fica com uma sessão pendente para sempre.

### Etapa 3 — **preparar o corpus antes da S22** *(barato, e é o que dá dente à S22)*
A lição da S21 está escrita em `PENDENCIAS.md`: a detecção de multicoluna foi
provada com fixture **escrita pelo autor do detector**. A S22 vai medir tabela.
Então, antes dela: **1 PDF multicoluna real** e **1 tabela que atravesse duas
páginas** (o `w:tblHeader` do §5.1 depende disso). São os dois buracos que a S22
não consegue fechar sozinha.

### Etapa 4 — **S22 — Detecção de tabelas + exportação XLSX**
`Fase 6 · G · depende de S21 (entregue)`.

Três armadilhas já mapeadas para quem abrir a janela:

- **Namespace:** o spec pede `TableEngine` em `PDFStudio.Tables`. Verificado hoje:
  **não existe** classe `Tables` nem `TableEngine` sob `PDFStudio.*`, então
  `PDFStudio.Tables` é seguro — mas **conferir de novo antes de criar o projeto**
  (a armadilha custou o build em S18 e em S21).
- **Não duplicar o leitor:** a S21 já entregou `TableDetector` (`internal`, em
  `PDFStudio.Layout`) e o `PDFStudio.Office` já existe com o `DocumentFormat.OpenXml`.
  O `ExcelExporter` **entra no projeto existente** — o `DEPENDENCIAS.md` já diz que
  é ali que S22 e S23 entram. Criar um segundo projeto de escrita repetiria a
  dependência.
- **Consumir, não reanalisar:** a S22 deve partir do modelo de leitura da S21.

### Etapa 5 — **S23 — Export PPTX** *(M, depende de S21)*
Mesma forma: leitura pronta, escrita no `PDFStudio.Office`.

### Etapa 6 — **fiação de UI da edição de escaneado** *(sem sessão própria ainda)*
Escrever `S27` (ou `S20b`): painel de OCR + edição por região na interface.
Depende de resolver a **recusa** por `/Rotate` (hoje o planejador recusa; aceitar
é feature registrada em `PENDENCIAS.md`).

### Etapa 7 — **S24 · S25 · S26** *(Finalização)*
Compressão, segurança (é a S25 que resolve PDF com senha — R5), lote + instalador.

### Paralelo, sem bloquear nada
Revisões de S10, S11b, S11c, S11d, S14b, S14c, S14d, S15, S16, S17, S18, S20a e
S21 — uma por janela, quando houver folga. **S20a e S21 primeiro**: são as mais
recentes e as de maior consequência.

---

## 8. O que esta janela mudou nos documentos

| Arquivo | Mudança |
|---|---|
| `SESSOES/INDICE.md` | linha da **S20a** acrescentada à tabela da Fase 5; a afirmação "Fases … revisadas" corrigida para nomear a dívida |
| `MAPA_ESTADO.md` | §4.1 atualizado (30 de 35); §4.2.1 (4 arquivos reais); §4.2.4 (Fase 3b concluída; dívida real é a UI do escaneado) |
| `SESSOES/REVISAO_GERAL_2026-09-17.md` | este documento |

Nenhum arquivo de código foi tocado. Nenhum teste ou golden foi alterado.

## 9. Riscos para quem abrir a próxima janela

1. **Não tratar este documento como substituto de revisão de sessão.** S19 e S20a continuam sem revisão.
2. **O corpus é o teto do que a S22 consegue provar.** Sem as duas amostras da Etapa 3, a linha "tabela longa com quebra de página" do DoD da S22 vai ser *presumida*.
3. **Não afrouxar o limiar de parágrafo** da S21 (`WrappedLineFillRatio`): o defeito que a sessão corrigiu era o inverso, e o caso atual é ausência de informação.
4. **A suíte verde não é prova de correção** — 994 testes estavam verdes quando o `/Rotate` corrompia arquivo.
