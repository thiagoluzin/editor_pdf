# Revisão S19 — RapidOCR (ONNX) e camada pesquisável

Data: **2026-09-17** · Revisor: engenheiro (esta janela)
Commit revisado: `036cd79` — *S19: RapidOCR local, camada pesquisavel e OCR em lote*
Sessão: `SESSOES/S19_RapidOCR.md` · Fase 5 · tam. G · risco ALTO (modelo + runtime)

## Veredito

**`APROVADO COM RESSALVAS`**

A sessão entregou o que prometeu, e o **leg de mutação é o melhor do projeto até
aqui** — 18 mutações, três sobreviventes triadas corretamente em *dois furos reais
de cobertura* e *um mutante equivalente*, com o conserto sendo **teste**, nunca
código enfraquecido. O núcleo está sólido e a regra de ouro do PDF está provada
por bytes.

A ressalva é de **cobertura de entrada**, não de correção: a S19 mediu tudo
**contra páginas que ela mesma desenhou**. O corpus tem uma amostra feita
exatamente para esta fase (`hard-11-scan-com-camada-ocr.pdf`, imagem cobrindo
91,6% da página) e ela **não foi usada**. Também **não existe nenhuma evidência
visual** — o diretório `artifacts/analysis/s19/` não foi criado. Duas das pernas
do gauntlet que o projeto exige (documento real, visual) não foram executadas.

---

## 1. O que foi reproduzido nesta revisão

| Item | Resultado | Como |
|---|---|---|
| Build `-c Release -warnaserror` | **0 avisos, 0 erros** | reproduzido nesta janela |
| Suíte completa | **1097 aprovados, 0 falhas, 0 ignorados** | reproduzido nesta janela |
| Filtro da sessão (`~OCR`) | **40 aprovados, 0 falhas** (47 s) | reproduzido nesta janela |
| Log de mutação `run-s19.log` | **18 ids, todos letais** ao final; `RESTAURACAO: identica`; regressão final verde | **inspecionado, não re-executado** (a skill manda inspecionar: são ~6 min por sessão) |
| Evidência visual | **não existe** | ver R1 |

---

## 2. Auditoria de escopo — por comando, não por leitura

`git show --name-status 036cd79`:

- **8 arquivos de teste, todos `A` (novos).** Nenhum teste **pré-existente** foi
  modificado — a checagem que mais importa no projeto (é como se descobre que
  alguém afrouxou uma asserção para passar).
- `PDFStudio.Tests.Unit.csproj`: `M`, **+1 linha**. Limpo pela convenção da skill
  ("all-new test files plus a modified test `.csproj` is clean").
- **`PDFStudio.Core/Editing/IncrementalPatchWriter.cs`: `M`, +125 / −0.** É
  arquivo da **S12** — o único ponto que exigia lupa. **Não é refatoração:** o
  diff é um método **novo** (`ApplySearchableLayer`) anexado, com **zero linhas
  removidas** (conferido por `grep -c '^-[^-]'` → `0`), reusando os helpers
  privados que já existiam (`FindLastTrailerOffset`, `BuildObjectMap`,
  `ObjectNumberAllocator`, `LocateOwnerResources`, `InsertNamedResourceEntries`,
  `AddContentReference`, `BuildOutput`). É exatamente o que a skill recomenda:
  *"reuse the writer's existing helpers before writing a new emitter"*. O
  contrato §6.2 (não refatorar código de outras sessões) **foi respeitado**.
- `SearchableTextLayer.cs` (novo, no Core) e `OCRObject.cs`/`OcrPage.cs` (novos,
  no `DocumentModel`) — dentro do escopo.
- `MAPA_ESTADO.md`: `M` com **2115 linhas apagadas** — ver R4.
- `DEPENDENCIAS.md` (+30/−1) e `SESSOES/PENDENCIAS.md` (+59): obrigatórios.

**Nenhum arquivo fora do escopo. Nenhuma "melhoria" não pedida.**

---

## 3. O que está bom, com a evidência

1. **A regra de ouro está provada por bytes, não por prosa.**
   `CamadaNaoReescreveOPdf_PrefixoByteIdentico` afirma duas coisas: o arquivo
   **cresce** (atualização incremental anexa, nunca encolhe) e
   `depois[0..original.Length] == original`. É a asserção certa, na direção certa.

2. **O teste de busca não pode passar por vacuidade.** O "scan" é um JPEG de
   verdade embutido num PDF **sem nenhum texto** (`SyntheticPdf.Build` + `JpegDict`).
   Se o PDF de entrada já tivesse texto, "a busca achou" não provaria nada — e o
   comentário do teste diz isso explicitamente. É o padrão "a ausência precisa de
   controle positivo no mesmo ponto" aplicado à entrada.

3. **A invisibilidade é medida no arquivo, não presumida.**
   `TextoDaCamadaEInvisivel_Tr3` lê os bytes salvos e exige `"3 Tr"` **e**
   `"/BaseFont /Helvetica"` no content stream.

4. **O log de mutação é o melhor do projeto.** Três sobreviventes, três
   diagnósticos corretos e distintos:
   - `O14`/`O16` — **garantia testada no lugar errado**: parar no cancelamento e
     tolerar página ruim são do `OcrBatch`, mas só havia teste com o motor
     **real**, que também faz as duas coisas. Conserto: um `MotorFalso`
     (`IOcrEngine`) que ignora o token e estoura numa página escolhida. Cada
     garantia passou a ser do **dono** dela.
   - `O18` — **mutante equivalente**: no OpenCV, `RGBA2RGB` e `BGRA2BGR` são os
     dois "larga o alfa"; `RGBA2RGB` **não troca nada**. O mutante que troca
     vermelho por azul é `RGBA2BGR`. Nada foi enfraquecido para matá-lo.
   E o mais importante: **dois furos foram achados ao *escrever* as mutações** —
   `BoxScore` não distinguia média no polígono de média no AABB (conserto: um
   triângulo que cruza as duas metades, 0,86 vs 0,625, com o limiar em 0,75 —
   um caso de cada lado), e **nenhum teste olhava a posição da linha da camada**,
   de modo que remover a inversão do Y deixava "a busca achou" **verde com o
   destaque apontando para o pé da página**. Esse é o defeito clássico do texto
   invisível, e o projeto o pegou.

5. **Os furos de cobertura viraram teste dedicado**, não nota de rodapé:
   `CamadaFicaSobreOTexto_InverteOYDosPixelsParaPontos`,
   `CancelamentoEntrePaginas_ParaMesmoComMotorQueIgnoraOToken`,
   `PaginaQueEstoura_NaoDerrubaOLote`, `ToBgr_VermelhoContinuaVermelho`.

6. **A contagem do dicionário CTC está certa e declarada** (`[branco] + 185
   linhas + [espaço]` = 187 classes), com o SHA256 dos quatro modelos em
   `DEPENDENCIAS.md` — a procedência de um binário que **não vai para o git**.

---

## 4. Ressalvas

### R1 — **ALTO** · A perna do documento real e a perna visual não foram executadas

**O que foi medido:** `grep -rn "corpus\|hard-11"` em `tests/unit/…/OCR/` devolve
**zero** ocorrências (só `RepoRoot`, e apenas para achar `models/ocr/`). Toda
entrada dos testes é `TestPageFactory` ou `SyntheticPdf` — **páginas desenhadas
pela própria sessão**. `artifacts/analysis/s19/` **não existe**, e nenhum teste
de OCR escreve PNG (não há `PDFSTUDIO_EVIDENCE` em nenhum arquivo de `OCR/`).

**Consequência medida:** os números que sustentam o DoD — confiança **0,993** e
o erro de caixa — vêm de páginas **limpas, sintéticas, em escala 2–3×**, com
texto preto sobre branco puro e antialiasing do Skia. Ruído de scanner, skew,
artefato de JPEG, sombra e papel amarelado **nunca entraram no pipeline**.

**Por que isso é ALTO e não cosmético:** a fase inteira existe para página
escaneada, e o corpus tem a amostra exata para medir isso
(`hard-11-scan-com-camada-ocr.pdf`, cobertura de imagem **91,6%**, 1 bloco
visível e 2 invisíveis). Ela passou ao largo. É a **mesma classe de lacuna** que
a revisão da S21 nomeou depois — *"a fixture foi escrita por quem escreveu a
detecção"* —, e aqui a fixture é mais frágil, porque não é só o detector que é do
autor: **o papel, a tinta e o ruído também são**.

**Risco se não resolver:** a confiança média cai num scan real e ninguém sabe
para quanto. Um OCR que devolve 0,993 em página sintética pode devolver 0,7 numa
foto de celular — e a suíte fica verde nos dois casos.

**Onde resolver:** **bloqueada — não é executável com o corpus atual.** Esta
revisão propôs originalmente "rodar o `hard-11` ponta a ponta"; **a proposta foi
verificada e está errada.** O `hard-11` não tem texto na imagem: o gerador
(`make-hard-samples.ps1:592-602`) cria um XObject de **8×8 pixels** com o padrão
`0xE0 + (($i * 7) % 0x20)` — um xadrez cinza, 64 bytes — e o único texto
**visível** da página é um rodapé de **8 pt**. O resto é a camada `Tr 3`
invisível, que existe para a classificação de página da S08, não para medir OCR.
Levantamento dos 25 arquivos do corpus: **nenhum** serve de entrada — os 4
`real-*` são digitais (a S14b mediu zero imagens neles) e os `hard-*` são
sintéticos. Registrado em `BLOQUEIOS.md`; a correção **depende de o usuário
fornecer um scan real ou uma foto de documento**.

### R2 — **MÉDIO** · A linha do DoD "funciona offline" nunca foi executada nem registrada

**O que foi medido:** `offline` aparece **uma única vez** em todo o repositório —
na própria caixa não marcada do DoD em `S19_RapidOCR.md:34`. Zero ocorrências nos
testes; zero itens em `PENDENCIAS.md`.

**O que esta revisão fez no lugar:** verificou **estruturalmente**, com
`grep -rn "HttpClient\|System.Net\|Socket\|WebRequest\|Dns\.\|Uri(" src/` →
**nenhuma ocorrência em nenhum projeto**. A afirmação é **verdadeira**, e agora
tem prova — mas a prova é **desta revisão**, não da sessão. O contrato §8 exige
critério **executado**, não presumido, e aqui nem a execução nem o registro da
ausência existiram.

**Risco se não resolver:** uma dependência futura que traga rede para dentro do
`PDFStudio.OCR` (um pacote de telemetria, um `HttpClient` num helper copiado)
passa a violar o contrato §5 sem que nada acuse. A varredura leva um segundo e
deveria virar teste.

### R3 — **MÉDIO** · O DoD "erro < 3 px" foi medido no **centro**, não na **borda**

`UmaLinha_CaixaFicaCentradaNaTinta` compara **centro da caixa** contra **centro
da tinta** (< 3,0 px) e, em seguida, exige que a caixa **cubra** a tinta. A
escolha está certa e o teste **explica por quê** (o unclip do DBNet expande a
caixa, então erro de borda < 3 px é impossível).

Mas a linha do DoD diz "caixas alinhadas com o texto na imagem (**erro < 3 px**)"
— e uma caixa **duas vezes maior que a tinta, porém centrada**, passa. O próximo
leitor lê "3 px de precisão" onde o medido é "3 px de centralização".

**Risco se não resolver:** quem fiar a S20 (edição de região) nessa linha vai
supor uma precisão de borda que não existe — e a S20 **depende** da caixa do OCR
para recortar a região a editar. A S20 registrou a tolerância real de **1 px** no
casamento de grade; esta é a metade a montante dela.

### R4 — **BAIXO** · `MAPA_ESTADO.md` trocou LF por CRLF no commit

O commit `036cd79` registra **2115 linhas apagadas** no `MAPA_ESTADO.md`.
Conferido por `od`: o arquivo **antes** é LF puro, **depois** tem CR. Não é
conteúdo — é fim de linha. Efeito: o diff do arquivo fica **irrevisável** (4230
linhas trocadas por 1 caractere de controle por linha), justamente no arquivo
que é o retrato do projeto.

**Risco se não resolver:** toda revisão futura que olhar o diff do mapa perde
tempo, e um `.gitattributes` com `* text=auto` evitaria a recaída.

### R5 — **BAIXO** · Contagem de testes divergente entre o relatório e o log

O commit diz "suíte **958** aprovados, 0 falhas". O log de mutação termina a
regressão final em **957**. Um dos dois está errado por um. Não muda veredito —
muda a confiança no resto dos números do relatório.

### R6 — **BAIXO** · O harness de mutação continua fora do git

Já registrado em `PENDENCIAS.md` (S20/S20a/S21). A sessão `s19` do
`artifacts/mut/run.sh` (18 âncoras) só existe nesta máquina: um `git clean -xdf`
apaga a prova inteira do melhor leg da sessão. **É decisão do usuário**, e o
`artifacts/` é política dele.

---

## 5. Definição de pronto — linha por linha

As caixas foram marcadas **por esta revisão** (a janela de execução não deve
marcá-las). Onde a evidência tem limite, o limite está escrito.

| # | Linha do DoD | Situação | Evidência / limite |
|---|---|---|---|
| 1 | OCR de scanner em português, confiança média > 90% | **atendida** | `PaginaPortugues_ConfiancaMediaAcimaDe90PorCento` — **0,993** medida. **Limite (R1):** página sintética, não scan real |
| 2 | Caixas alinhadas (erro < 3 px) | **atendida com ressalva** | `UmaLinha_CaixaFicaCentradaNaTinta` — **centro** < 3 px + cobertura da tinta. **R3:** não é erro de borda |
| 3 | PDF escaneado fica pesquisável e a busca acha | **atendida** | `S19BuscaIntegrationTests.BuscaAchaTermoEmPaginaEscaneadaDepoisDoOcr` + `ScanSemTexto_FicaPesquisavelDepoisDaCamada` (entrada sem texto) + `CamadaNaoReescreveOPdf_PrefixoByteIdentico` |
| 4 | 50 páginas em lote, com progresso e cancelamento | **atendida** | `CinquentaPaginas_ReportaProgressoParaCadaUma` (progresso 1..50, estimativa, 50 resultados) + `CancelamentoNoMeio_…` + `CancelamentoEntrePaginas_…`. **Limite declarado:** páginas 240×120, não tamanho de scan |
| 5 | Funciona **offline** (desligar rede e testar) | **atendida — evidência desta revisão** | A sessão **não executou nem registrou** (R2). Esta revisão provou por `grep` sobre `src/`: nenhum `HttpClient`/`System.Net`/`Socket`/`WebRequest` |
| 6 | Tempo por página em CPU registrado | **atendida** | 4,7 s @144 dpi · 8,4 s @216 dpi · 11,9 s @288 dpi, no relatório e no commit; guarda de regressão de ordem de grandeza no teste |

**5 de 6 atendidas pela sessão; a 6ª provada pela revisão.** Nenhuma linha foi
atendida por presunção.

---

## 6. Checklist de `SESSOES/REVISAO.md`

| Bloco | Resultado |
|---|---|
| **1. Escopo** | ✅ só o que a sessão pedia · ✅ não refatorou outras sessões (`IncrementalPatchWriter` é aditivo, 0 deleções) · ✅ **nenhum teste pré-existente alterado** · ✅ sem melhoria não pedida |
| **2. Arquitetura** | ✅ PDFium não salva, PdfPig não escreve, qpdf não edita · ✅ nenhuma reescrita completa (prefixo byte-idêntico **testado**) · ✅ `IOcrEngine` atrás de interface; motor compartilhado sem estado por chamada · ✅ sem lógica em code-behind (não há UI nesta sessão) · ✅ `async` + `CancellationToken` + progresso no lote |
| **3. PDF** | ✅ preserva `SourceStreamId`/`ResourceName`/`OperatorRange` (não toca streams existentes) · ✅ `WinAnsiEncoding` explícito para a camada · ⚠️ rotação de página: **não tratada** — é o achado `/Rotate` da S20, que só apareceu depois e está registrado · ✅ `Tr 3` correto · ✅ não assume 1 `Tj` = 1 palavra · ✅ recusa com motivo (`camada vazia`) |
| **4. Dependências** | ✅ registradas em `DEPENDENCIAS.md` com versão fixada, licença conferida no `.nuspec` e **SHA256** dos modelos · ✅ sem AGPL · ✅ **sem chamada de rede** (verificado por esta revisão, R2) |
| **5. Build e testes** | ✅ build 0/0 · ✅ DoD executado (com as ressalvas de R1/R2/R3) · ✅ testes que deveriam existir existem · ✅ commit no padrão `S19: …` e árvore limpa |
| **6. Riscos** | ✅ dívida escrita em `PENDENCIAS.md` (3 itens) · ⚠️ **R1 não estava registrado** — entra agora · ✅ sistema utilizável, compila e passa |

---

## 7. O que fazer com isto

**Não corrigir o código da S19 nesta janela** — o padrão da casa é que correção
de revisão vire sessão curta própria (S03a, S20a). O que a S19 precisa:

1. **`S19a`** (sessão de correção, `SESSOES/S19a_Correcoes_Revisao.md`) — entrega
   a **R2** (guarda de rede) e a **R3** (redação do DoD). **A R1 não entra:** está
   bloqueada por falta de dado de entrada. A proposta original desta revisão —
   "rodar o `hard-11` ponta a ponta" — foi verificada e **está errada** (o
   `hard-11` não tem texto na imagem; ver R1). A correção do R1 depende de o
   usuário fornecer um **scan real** ou uma **foto de documento**;
   `SESSOES/BLOQUEIOS.md` traz a lista exata do que pedir.
2. **Um teste de varredura de rede** no `src/` — fecha R2 de forma permanente, em
   vez de depender de uma varredura manual por revisão.
3. **Ajustar a redação da linha 2 do DoD** para "centro da caixa a menos de 3 px
   do centro da tinta, com a caixa cobrindo a tinta" — fecha R3 como problema de
   documentação, que é o que ele é.
4. **`.gitattributes` com `* text=auto`** — fecha R4 e evita a recaída.
5. **Conferir a contagem 957/958** e corrigir a que estiver errada — R5.
6. **Decisão do usuário** sobre versionar `artifacts/mut/` — R6.

Registrado em `SESSOES/PENDENCIAS.md`. Nenhum arquivo de código, teste ou golden
foi tocado por esta revisão.
