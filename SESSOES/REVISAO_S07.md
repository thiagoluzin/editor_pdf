# Revisão — S07 (PdfAnalyzer)

Data: 2026-09-14 · Revisor: engenheiro (esta janela)
Commit: `3c9811b` — "S07: PdfAnalyzer — modelo de objetos e extração"
Relatório da execução: resposta final da janela que executou a S07 (esta mesma janela)

## Veredito

**APROVADO COM RESSALVAS.** A S08 pode abrir — mas **duas** ressalvas abaixo
mexem no escopo dela (R-S07-1 e R-S07-2). Não é retrabalho: são extensões
pequenas que a S08 já precisaria fazer de qualquer forma.

## O que eu conferi (executado, não presumido)

| Item | Resultado |
|---|---|
| Build `-c Release -warnaserror` | **0 avisos, 0 erros** (rodei agora, 12,4 s) |
| Testes | **114/114 verdes**, 0 falhas (relatório dizia 114 — confere) |
| `FPDF_Save*` / `FPDF_SaveAsCopy` em `src/` | **nenhum** (só o comentário que proíbe) |
| Guardas de regressão declaradas | existem: `Corpus_Inteiro_SemFonteNaoResolvida`, `Hard01_TextoEmXObject_ResolveFonteDoProprioXObject`, `Hard01_TextoDentroDoFormXObjectEstaVisivel`, `PdfAnalyzerTrapTests.Hard10_RotacaoComXObject` |
| Achados falsos removidos | conferido por grep em `tests/corpus/pdf/README.md`, `PENDENCIAS.md`, `S07_PdfAnalyzer.md` |
| Golden versionado | `tests/golden/analysis/` com 4 arquivos (hard-01, -04, -05, -09) |
| Evidência | `artifacts/analysis/{json,overlay}` — 14 JSON + 13 PNG |
| Medição independente | 14 amostras / 16 páginas analisadas; `hard-10` → `w=842 h=595 rot=90 mediaBox=595x842` |

### Medição independente que eu fiz (nos JSON de `artifacts/`)

| Amostra | txt | img | path | invisíveis |
|---|---|---|---|---|
| hard-01-form-xobject | 3 | 0 | 2 | 0 |
| hard-02-contents-array | 4 | 0 | 1 | 0 |
| hard-03-type3 | 2 | 0 | 0 | 0 |
| hard-04-identity-h-sem-tounicode | 2 | 0 | 0 | 0 |
| **hard-05-tr3-tr7** | 4 | 0 | 1 | **2** ✓ |
| hard-06-tabela-tj-kerning | 6 | 0 | 2 | 0 |
| hard-07-recursos-herdados | 2 | 0 | 0 | 0 |
| hard-08-imagens-inline-xobject | 1 | **2** | 0 | 0 |
| hard-09-fontes-std14-subset | 4 | 0 | 0 | 0 |
| hard-10-rotacionado-misto | 3 | 0 | 1 | 0 |
| sample-02-texto-3paginas | 12 | 0 | 9 | 0 |
| sample-04-protegido | 0 | 0 | 0 | 0 |

`hard-05` devolvendo exatamente **2 invisíveis** e `hard-08` devolvendo as **2
imagens** é a prova de que as armadilhas 5/6 da S07 não foram só "não quebrou":
foram medidas.

## O que está bom

- **O bug do escopo de recursos foi pego pelo próprio teste.** A fonte do texto
  dentro de Form XObject vinha `null` enquanto o *texto* saía certo. A correção
  (`TextOperatorSite` carrega o `PageResources` do escopo do operador) é a
  armadilha nº 1 da S07 e agora tem guarda. Lição registrada: **"o texto saiu
  certo" não prova que a fonte foi resolvida** — é o que a S12 vai usar.
- **A confiança não é número escolhido no `switch`.** `Classify` devolve `0` com
  motivo estável para fonte não resolvida, Type3, CID sem `/ToUnicode`, operador
  sem letras e bytes indecodificáveis; `1.0` para texto normal — **inclusive
  invisível** (`Tr 3`), que é o comportamento correto: invisível não é menos
  editável, é menos desenhável. Diagnóstico `InvisibleText` é `Info`, não `Warning`.
- **Espaço de coordenadas documentado e coerente.** `TextObject.BoundingBox` e
  `TransformMatrix` no espaço exibido (rotação aplicada), o mesmo do PDFium —
  o overlay só inverte o Y. `hard-10` confirma na prática (`TransformMatrix.B != 0`).
- **Nenhum PDF derruba o analyzer.** `AnalyzePage` isola a exceção por página,
  registra `AnalysisCodes.ObjectFailed` e devolve a página vazia.

## Ressalvas

### R-S07-1 — `PageModel` não expõe `CropBox` (MÉDIO · toca o escopo da S08)

`PageModel` tem `MediaBox`, `WidthPt`, `HeightPt`, `Rotation` — e **nada de
CropBox**. A S08 exige, na armadilha nº 3, que a área da página seja a do
**CropBox**, não a do MediaBox.

Medição do que existe hoje: `WidthPt/HeightPt` vêm de `page.Width/Height` do
PdfPig e **já trazem `/Rotate` aplicado** (conferido: `hard-10` → 842×595 com
MediaBox 595×842). Ou seja, a troca de largura/altura da armadilha nº 3 **está
resolvida** — mas a base é o MediaBox. Se o CropBox for menor que o MediaBox
(caso comum em PDF de impressão, com marcas de corte), `ImageCoverageRatio` sai
subestimado e uma página SCANNED pode não passar do limiar.

**Onde resolver:** na S08, adicionando `CropBox` (e `WidthPt/HeightPt`
derivados dele) ao `PageModel`. É extensão aditiva, não refatoração.

### R-S07-2 — o corpus não tem amostra SCANNED, VECTOR nem FORM (MÉDIO · toca o escopo da S08)

A S08 tem que provar "6 PDFs representativos, um de cada classe". O corpus atual
**não cobre três das seis classes**:

| Classe | Amostra existente? | Observação |
|---|---|---|
| DIGITAL | sim (`sample-01/02`, `hard-01..07/09/10`) | ok |
| TABLE_HEAVY | indício em `hard-06` (6 blocos, 2 paths) | ok como indício |
| MIXED | `hard-08` (1 texto + 2 imagens, cobertura pequena) | fraco — a imagem não cobre |
| **SCANNED** | **não** | nenhuma amostra tem imagem grande. Máx. de imagens por página: 2, em `hard-08`, e pequenas |
| **VECTOR** | **não** | paths por página: 0 a 3. Não há página "muitos paths e quase nenhum texto" |
| **FORM** | **não** | nenhum PDF do corpus tem `/AcroForm` com widget |

Sem essas três amostras, o DoD da S08 ("PDF escaneado de verdade → SCANNED",
"um de cada classe") **não pode ser executado** — só presumido, que é
exatamente o que o contrato §8 proíbe. E `hard-05` (o caso do scan **com camada
OCR**) é o mais importante da sessão: ele tem texto invisível, mas **não tem
imagem grande**, então hoje ele testa só metade da armadilha.

**Onde resolver:** na S08, estendendo `tools/make-hard-samples.ps1` com
`hard-11` (scan: imagem cobrindo ~95% da página, **com** camada `Tr 3`),
`hard-12` (vetorial: muitos paths, 0–1 bloco de texto) e `hard-13`
(`/AcroForm` com 2 widgets). O usuário já autorizou geração sintética para a S07;
confirmar a mesma autorização para a S08.

### R-S07-3 — `TextObject` tem `IsInvisible`, não `IsVisible` (BAIXO)

A S08 (armadilha nº 1) pede que "todo `TextObject` carregue `IsVisible`". O que
existe é o inverso (`IsInvisible`). Funcionalmente equivalente; a S08 conta
`!IsInvisible`. Não vale mexer no modelo por isso — só registrar para não virar
"achado" na revisão da S08.

### R-S07-4 — `Classify` aceita `EditCapability.Native` para texto invisível (BAIXO · informativo)

`Tr 3` recebe `Native` (não há motivo para rebaixar: o texto é editável). A S09
é quem tem que **não desenhar** a caixa. Registrar para a S09 não tratar
`Native` como "visível".

### R-S07-5 — heranças não medidas (BAIXO)

Continuam abertas as pendências legítimas da S07: fonte embutida (`/FontFile`)
nunca exercitada, nome de imagem correlacionado por ordem, abrir com senha
(escopo S25). Todas já em `PENDENCIAS.md` com o gatilho certo (corpus real antes
da S12). Sem ação agora.

## Próximos passos, na sua mão

1. **S08** — pode abrir. Antes de executar, ela precisa de duas coisas que eu
   listei como escopo da própria sessão: `CropBox` no `PageModel` (R-S07-1) e
   `hard-11/12/13` (R-S07-2). Sem isso o DoD da S08 não é verificável.
2. **R1a continua sem resposta** — o gate global do PDFium nunca foi medido com
   documento grande de verdade. A S08 vai classificar 500 páginas; se a
   classificação precisar de render, o gate entra no caminho. Medir aí.
3. **Corpus real** — segue sendo o pré-requisito da S12, não da S08.

## Positivos que valem destaque

- O teste que mais valeu na S07 foi o de **fonte**, não o de texto — o bug
  estava exatamente onde nenhum teste de texto olhava.
- Achado falso derrubado com medição e **removido dos três documentos** que o
  repetiam. Um achado falso não corrigido contamina a sessão seguinte.
- `check-pdf-invariants.py` já está pronto e é o mesmo invariante que a S12 tem
  que garantir ao gravar.
