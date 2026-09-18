# Revisão — S08 (classificação de página e diagnóstico)

Data: 2026-09-14 · Revisor: engenheiro (esta janela)
Commit: `5727f5e` — "S08: classificação de página e diagnóstico"
Pré-requisito: `b5ac45f` — "revisão S07: REVISAO_S07.md (aprovada com ressalvas)"
Relatório da execução: `MAPA_ESTADO.md` §9 (escrito pela janela que executou)

## Veredito

**APROVADO COM RESSALVAS.** A **S09 pode abrir**. Nenhuma ressalva abaixo exige
retrabalho da S08: a mais séria (**R-S08-1**) é a mesma lacuna que já é
pré-requisito declarado da **S12** (corpus real), e a segunda (**R-S08-2**) já
está registrada em `PENDENCIAS.md` como pendência assumida.

## O que eu conferi (executado, não presumido)

| Item | Resultado |
|---|---|
| Build `-c Release -warnaserror` | **0 avisos, 0 erros** (rodei sobre o commit) |
| Testes | **142/142 verdes**, 0 falhas (eram 114 antes da S08 → **28 novos**) |
| Goldens de `tests/golden/analysis/` | **não tocados no commit** — era a condição de segurança escrita na revisão da S07 para a mudança de `CropBox` |
| `qpdf --check` nas `hard-11..15` | 0 warnings nas 5 (rodei) |
| `tools/check-pdf-invariants.py` nas 19 | todas `ok` (rodei) |
| `FPDF_Save*` em `src/` | nenhum (só o comentário que proíbe) |
| Arquivos no commit | 25, **nenhum** `bin/`, `obj/`, `native/`, `workspace/`; nada fora do escopo da S08 |
| `git status` | limpo |
| Evidência de UI | **inspecionei os PNGs eu mesmo** (`artifacts/s08-*.png`), não só o relatório |

### Medições que eu refiz

- **Classificação de 500 páginas: 9 ms** (0,018 ms/página) contra o teto de 2 s do
  DoD. O §9 registra 3 ms; a diferença é ruído de medição, e as duas estão ~200×
  abaixo do teto — classificar na abertura, de forma síncrona, está justificado.
- **`hard-15` (MIXED)** — o motivo agora diz "texto visível **sobre ela**",
  confirmando que a sobreposição está sendo medida e não presumida.
- **Barra de status e painel F8** — li as capturas: `Página 1/1 · 107% · OCR
  recomendado (confiança 92%)` e o painel `p1 SCANNED 92% OCR` com o motivo
  completo e as contagens separadas (`1 texto(s) visível(is) · 2 invisível(is)`).

## Cobertura das 12 armadilhas da sessão

Cada armadilha virou item verificável. Onde ela é coberta **por teste que pode
falhar**, não só por código:

| # | Armadilha | Onde é coberta | Veredito |
|---|---|---|---|
| 1 | `Tr 3` não é texto visível | `PageModel.VisibleTextCount`/`InvisibleTextCount`; `Hard11_...` e `Hard05_TextoInvisivelNaoInflacionaAContagem` | **ok** |
| 2 | Cobertura ≠ `width × height` | `UnionArea` + recorte no CropBox; `CoberturaDeImagem_UsaUniao_NaoSoma`, `..._RecortaNaPagina` | **parcial** → R-S08-2 |
| 3 | Área = CropBox, `/Rotate` troca | `ResolveCropBox` + `DisplayedSize`; `Hard10_Rotacao_AreaVemDoCropBox...` | **ok** |
| 4 | `MIXED` é interseção, não coexistência | `OverlapsImage` + `ImagemGrandeSemTextoPorCima_NaoE_Mixed` / `...ComTextoPorCima_E_Mixed` | **ok** (corrigida nesta revisão — ver §Correções) |
| 5 | `/AcroForm` vazio não é formulário | `FormWidgetCount > 0`; `AcroFormVazio_NaoEFormulario` | **ok** |
| 6 | `TABLE_HEAVY` é indício | `DetectGrid` ≥ 3×3; `Hard14_...` exige a palavra "indício" no motivo | **ok** |
| 7 | Página em branco existe | `PageKind.Blank`; `PaginaEmBranco_Blank_NaoDigital` | **ok** (por modelo, ver R-S08-4) |
| 8 | Falha parcial não vira classe otimista | `AnalysisFailed`; `FalhaSimulada_Unknown_NuncaDigitalNemBlank` | **ok** (ver R-S08-5) |
| 9 | `Confidence` é razão medida | DIGITAL = blocos confiáveis/total; SCANNED = cobertura; `ConfiancaDeScanned_EhACoberturaMedida` | **ok** com ressalva → R-S08-3 |
| 10 | Determinístico e cacheado | `PageClassificationIndex`; `MesmoPdf_MesmaClasse_Sempre`, `Index_DevolveOMesmoObjetoDoCache` | **ok** |
| 11 | Imagem grande pode ser fundo decorativo | SCANNED exige `!hasSufficientText`; MIXED exige sobreposição | **ok** |
| 12 | Faixa de texto do driver | cobertura domina presença de texto; `Hard11` (rodapé visível + `SCANNED`) | **ok** |

## Correções feitas **nesta revisão** (já dentro do commit)

Dois defeitos reais foram encontrados e corrigidos antes do commit; os dois estão
em `5727f5e` e cobertos por teste.

1. **`PdfAnalyzer` — O(n²) na abertura.** `DocumentHasAcroForm` era calculado uma
   vez por documento, passado como parâmetro e **ignorado**: `AnalyzePage` chamava
   `TryGetForm` de novo a cada página. `TryGetForm` resolve o formulário inteiro —
   num documento de 500 páginas isso é 500 resoluções do mesmo formulário. O
   comentário do próprio código já dizia que era para ser uma vez só; agora o
   parâmetro é usado.
2. **`PageClassifier` — armadilha nº 4 violada.** `MIXED` só testava "existe
   imagem grande **e** existe texto". A especificação exige **interseção de
   retângulos** imagem × texto, e que texto invisível **não** conte como
   sobreposição. Implementado `OverlapsImage` com tolerância de 1 pt
   (`MixedOverlapTolerancePt`); o motivo de DIGITAL deixou de afirmar "sem imagem
   de página inteira" quando existe imagem grande que apenas não se sobrepõe.
   3 testes novos cobrem os dois lados do par.

## O que está bom

- **A armadilha nº 1 tem prova, não argumento.** `hard-11` é o caso mais comum do
  mundo real (imagem de página inteira + camada `Tr 3`) e sai `SCANNED` com
  `RequiresOcr = true` e cobertura medida de **91,6%**. Contar "tem texto →
  DIGITAL" erraria aqui — que era exatamente o risco.
- **`Confidence` não é número escolhido no `switch`** no caminho que importa: em
  DIGITAL é a fração de blocos que o analyzer conseguiu decodificar de verdade
  (`hard-03`/`hard-04` saem **0,50** porque um dos dois blocos tem confiança
  reduzida — o número conta uma história real).
- **A ordem de decisão está certa e comentada.** Cobertura de imagem antes de
  "tem texto visível" é o que faz o scan com rodapé do driver sair `SCANNED` em
  vez de `MIXED`. A ordem está documentada no cabeçalho da classe, não só no
  código.
- **Os dois defeitos de UI só apareceram porque a evidência foi medida.** A barra
  de status **nunca tinha aparecido desde a S02** (`DockPanel`: o `Grid` sem
  `Dock` valia `Left` e a `StatusBar`, sendo o último filho, ficava com altura
  zero pelo `LastChildFill`). Confirmei no diff: a barra foi movida para antes do
  `Grid`, com o motivo escrito ao lado. Isso não era escopo da S08 — foi achado
  porque a S08 é a primeira sessão a exigir conteúdo **obrigatório** na barra.
- **A extensão `CropBox` respeitou a condição de segurança.** Os 4 goldens não
  mudaram, que era o sinal combinado de "a derivação está certa".

## Ressalvas

### R-S08-1 — "PDF escaneado de verdade" e "PDF do Word" não foram verificados (ALTO)

O DoD pede, literalmente: *"PDF escaneado **de verdade** → SCANNED"* e *"PDF do
Word → DIGITAL"*. O corpus real continua com **0 arquivos**. As duas linhas foram
satisfeitas com **amostra sintética** (`hard-11` e `sample-01/02`), que é o que a
sessão podia fazer — mas não é o que o DoD escreveu.

O que isso custa, concretamente: os limiares (`ScannedCoverageThreshold = 0,80`,
`LargeImageCoverageThreshold = 0,20`, `SufficientTextAreaRatio = 0,02`) foram
calibrados contra imagens que **nós mesmos geramos** com `cm` limpo, sem sombra,
sem borda preta e sem rotação. Um scan real — foto de celular, scanner com sombra
na borda — pode cair fora e a S19 sugerir OCR para a página errada.

**Onde resolver:** é a mesma lacuna já registrada como pré-requisito da **S12**.
Não bloqueia a S09. Se a S19 (OCR) for aberta antes de o corpus real existir, esta
ressalva passa a bloquear.

### R-S08-2 — cobertura de imagem não desconta `/Clip` nem `re W n` (MÉDIO)

A armadilha nº 2 pede "subtrair a área recortada". O código compõe a CTM (as
caixas do PdfPig já vêm com a matriz aplicada, inclusive dentro de Form XObject),
recorta no retângulo da página e **une** as áreas — mas **não** subtrai `/Clip` no
dicionário da imagem nem `re W n` no content stream.

O erro é **para cima**: uma imagem grande desenhada com clip pequeno entra pelo
tamanho cheio, a cobertura infla e a página pode virar `SCANNED` sem ser. É o lado
perigoso (sugere OCR indevidamente).

**Já registrado** em `PENDENCIAS.md` como "S08 — Cobertura de imagem não desconta
`/Clip` nem `re W n`". Fechar junto com o corpus real.

### R-S08-3 — `Confidence` é constante 1,0 em FORM, VECTOR e BLANK (BAIXO)

A armadilha nº 9 diz que a confiança tem que ser razão medida, ou `0` com o motivo.
Em DIGITAL (fração de blocos confiáveis), SCANNED (cobertura) e TABLE_HEAVY
(fração de blocos na grade) isso é verdade. Em **FORM, VECTOR e BLANK** o valor é
`1.0` fixo.

É defensável — nesses três a evidência é um **fato** (há widget / há N paths / não
há nada), não uma heurística sobre limiar. Mas é `1.0` escolhido, não medido, e a
UI mostra "100%" com a mesma autoridade que os 92% medidos. Se quiser rigor total:
`Confidence = 0` nesses três, ou uma medida de verdade (ex.: fração da área
coberta pelos paths em VECTOR). **Não vale mexer agora** — registrar.

### R-S08-4 — página em branco e falha parcial são verificadas só por modelo construído à mão (BAIXO)

As duas têm teste que pode falhar, mas o `PageModel` é montado em código
(`Page(failed: true)`, `Page()`), não vem de um arquivo. Não há PDF em branco nem
PDF "quebrado de propósito" no corpus.

O caminho real existe e é simples (página em branco = zero objetos e
`AnalysisFailed = false` → `Blank`), mas não foi medido ponta a ponta. Uma amostra
`hard-16-pagina-em-branco.pdf` custaria pouco e fecharia o item do DoD com
arquivo, não com objeto.

### R-S08-5 — o DoD diz "contagem de imagens", o código guarda "contagem de widgets" (BAIXO)

O item do DoD é *"Falha simulada na contagem de imagens → UNKNOWN, não DIGITAL"*.
O `PdfAnalyzer` levanta `AnalysisFailed` em dois pontos: a página inteira falhou e
a **contagem de widgets** falhou. Não existe caminho de falha na contagem de
imagens (elas vêm da varredura do content stream, não de uma contagem separada).

O **intuito** está atendido — falha parcial vira `Unknown`, nunca `Digital` —, mas
o gatilho medido não é o que o DoD nomeia. Registrado para não virar achado depois.

### R-S08-6 — política de evidência inconsistente entre testes (BAIXO · informativo)

`HardCorpusSamplesTests` só grava PNG com `PDFSTUDIO_EVIDENCE=1` (correção da
revisão anterior), mas `AnalysisEvidenceTests` (overlay) e `PdfiumSmokeTests`
(smoke) gravam em `artifacts/` **a cada execução da suíte**. Não sujam o repo
(`artifacts/` é gitignored) e nos dois casos a evidência é o ponto do teste — mas
são dois padrões convivendo. Vale unificar quando alguém passar por eles.

### Processo — houve **dois escritores** na mesma sessão (não é defeito de código)

Durante a revisão, arquivos foram gravados por **outro processo** enquanto esta
janela trabalhava: `MainWindow.xaml` (20:45:17), `MainViewModel.cs` (20:49:01),
`PageDiagnosticsViewModel.cs` (20:49:17) e `MAPA_ESTADO.md` (20:53:28) mudaram sem
que esta janela os tocasse — e o `PageDiagnosticsViewModel.cs` **mudou de conteúdo
entre duas leituras** (145 → 143 linhas, `CultureInfo` → interpolação). Em um
momento o `MAPA_ESTADO.md` referenciava um "§9" que ainda não existia: o outro
processo parou no meio da escrita.

Por sorte o resultado foi convergente (as duas correções desta revisão estão no
commit e nada foi perdido), mas foi sorte. **Regra que fica:** antes de commitar,
confirmar que ninguém mais está escrevendo no repositório —

```
find src tests tools ../SESSOES -newermt "-5 minutes" -not -path "*/bin/*" -not -path "*/obj/*"
```

Se algo mudou, **parar**. Commit com escritor ativo captura estado incoerente — e
no meio desta sessão houve um build falhando com `CS0103` que passou a compilar
sem que nada fosse corrigido, sintoma clássico de arquivo lido pela metade.

## Próximos passos

1. **S09 pode abrir** (overlay de objetos e inspetor). Ela precisa, no próprio
   escopo, da extração de **anotações** — hoje o modelo só conta widgets
   (`PENDENCIAS.md`). É também a primeira sessão que encosta em `ModelBounds` e
   `Core.Pdf.PdfRect` ao mesmo tempo, e as duas têm convenções de Y **diferentes**
   (risco já registrado desde a S07).
2. **R1a continua sem medição.** A classificação não usa PDFium (nenhum gate no
   caminho), então a S08 não era o lugar de medir — o item segue aberto no
   `MAPA_ESTADO.md`.
3. **Corpus real** segue como pré-requisito da S12 e, agora, como a única coisa
   que fecha a R-S08-1.

## Positivos que valem destaque

- O pré-requisito herdado foi fechado **com a condição de segurança cumprida**:
  `CropBox` entrou e os goldens não mudaram — o sinal combinado na revisão
  anterior funcionou exatamente como projetado.
- A S08 achou e corrigiu **dois defeitos fora do escopo dela** (barra de status
  desde a S02, formatação de cultura) porque mediu a tela em vez de presumir. A
  lição de método — *capturar, recortar, ampliar e **ler** a imagem* — está
  registrada e é o que pegou os dois.
