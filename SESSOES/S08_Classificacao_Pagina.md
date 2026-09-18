# S08 — Classificação de página e diagnóstico

**Fase 2 · Tamanho: P · Depende de: S07 · Risco: baixo**

## Objetivo

Ao abrir, classificar cada página (DIGITAL / SCANNED / MIXED / VECTOR / FORM / TABLE_HEAVY)
e mostrar o diagnóstico. É isso que decide se o OCR será necessário.

## Tarefas

1. `IPageClassifier.Classify(PageModel)` → `PageClassification` com:
   `Kind` (enum), `Confidence`, `TextBlockCount`, `ImageCount`, `VectorCount`,
   `HasLargeImage`, `ImageCoverageRatio`, `RequiresOcr`, `Reason`.
2. Heurísticas (simples e auditáveis):
   - imagem cobrindo > 80% da página e ~0 blocos de texto → `SCANNED`;
   - imagem grande + blocos de texto sobrepostos → `MIXED`;
   - muitos paths e quase nenhum texto → `VECTOR`;
   - presença de `/AcroForm` + widgets → `FORM`;
   - muitos alinhamentos em grade → `TABLE_HEAVY`;
   - texto normal → `DIGITAL`.
3. Pipeline de abertura na ordem: integridade → segurança → scan de páginas →
   classificação. Falha em uma etapa não derruba as outras.
4. Barra de status mostra: `Página 2/12 · 125% · OCR: não necessário` (ou
   `OCR recomendado (confiança 91%)`).
5. Painel de diagnóstico (atalho `F8`) listando por página a classificação e o motivo.

## Armadilhas que fazem a classificação mentir

A heurística "tem texto → DIGITAL" está errada no caso mais comum do mundo real:
**PDF escaneado com camada OCR**. Ele tem centenas de blocos de texto — todos
invisíveis (`Tr 3`). Contados ingenuamente, um scan passa por DIGITAL e o OCR
nunca é sugerido, que é exatamente o contrário do objetivo da sessão.

1. **`Tr 3` (invisível) não é texto visível.** Todo `TextObject` precisa carregar
   `IsVisible` (vindo do modo de render da S07). `TextBlockCount` conta só os
   visíveis; guardar `InvisibleTextBlockCount` separado. Scan com camada OCR →
   `SCANNED` + `HasOcrLayer = true`.
2. **Cobertura de imagem não é `width × height`.** A imagem pode estar dentro de
   um Form XObject, escalada por CTM, com `/SMask`, recortada por `/Clip` ou por
   `re W n`, ou desenhada em mosaico. Compor a CTM (mesma recursão da S07) e
   subtrair a área recortada. Sem isso o ratio é chute.
3. **Área da página = CropBox, não MediaBox** — e com `/Rotate` 90/270 a largura
   e a altura **trocam**. Um A4 rotacionado com ratio calculado no MediaBox dá
   1,41× de erro.
4. **Sobreposição imagem × texto** para `MIXED` é interseção de retângulos com
   tolerância (não "existe imagem e existe texto"), e texto invisível **não**
   conta como sobreposição.
5. **`/AcroForm` vazio não é formulário.** Muitas bibliotecas deixam o
   `/AcroForm` no Catalog com `/Fields` vazio. Só é `FORM` se houver pelo menos
   um widget, e widgets podem estar herdados de `/Pages`, não só em `/Annots`.
6. **`TABLE_HEAVY` é indício, não diagnóstico.** Duas colunas de texto também
   "alinham". Exigir ≥3 linhas **e** ≥3 colunas alinhadas dentro da tolerância,
   e registrar no `Reason` que é indício (a S22 é quem decide).
7. **Página em branco existe** (capa, verso). `BLANK`/`UNKNOWN` é estado real —
   classificar como DIGITAL por padrão esconde o problema.
8. **Falha parcial não pode virar classe otimista.** Se a contagem de imagens
   falhar, a página vira `UNKNOWN`, **nunca** `DIGITAL`. Default otimista é o que
   faz o usuário descobrir o problema na S19.
9. **`Confidence` tem que ser uma razão medida**, não um número escolhido no
   `switch`. A barra de status mostra "confiança 91%" — se o 91% for arbitrário,
   a UI mente. Se não houver medida, devolver `Confidence = 0` e o `Reason`
   explicando.
10. **Classificação determinística e cacheada.** Mesmo PDF → mesma classe, sempre.
    Classificar 500 páginas na abertura trava; classificar a cada rolagem causa
    flicker. Cachear por página (a classificação só muda se o documento mudar).
11. **A imagem "grande" pode ser um fundo decorativo.** Exigir cobertura alta
    **e** ausência de texto visível suficiente; senão uma página com faixa de
    cor de fundo + texto vira SCANNED.
12. **Scan com faixa de texto do driver** (data, número de página impresso pelo
    scanner): tem texto real e visível, mas a página é SCANNED. O critério de
    cobertura de imagem tem que dominar o de presença de texto.

## Pré-requisito desta sessão (achados da revisão da S07)

A revisão da S07 (`REVISAO_S07.md`) encontrou **duas lacunas que a S08 tem que
fechar dentro do próprio escopo** — sem elas o DoD abaixo não é verificável.

### P1 — `PageModel` precisa de `CropBox`

Hoje `PageModel` só tem `MediaBox`; `WidthPt`/`HeightPt` vêm de
`page.Width/Height` do PdfPig (MediaBox, já com `/Rotate` aplicado — conferido:
`hard-10` → 842×595 com MediaBox 595×842). A armadilha nº 3 exige a **área do
CropBox**. Adicionar `CropBox` ao `PageModel`, populado de `page.CropBox`, e
derivar `WidthPt`/`HeightPt` dele com `/Rotate` aplicado. Amostras sem CropBox
herdam o MediaBox — os 4 goldens de `tests/golden/analysis/` **não mudam** (os
valores de `widthPt`/`heightPt` são idênticos). Se algum golden mudar, pare: é
sinal de que a derivação está errada.

### P2 — o corpus não tem amostra SCANNED, VECTOR nem FORM

`hard-11/12/13` (geradas por `tools/make-hard-samples.ps1`, mesmo padrão):

| Amostra | O que tem que ter | Por quê |
|---|---|---|
| `hard-11-scan-com-camada-ocr` | imagem cobrindo ≥ 90% da página **e** uma camada de texto `Tr 3` por cima | é **o** caso da armadilha nº 1: scan com OCR. Sem imagem grande, `hard-05` testa só metade |
| `hard-12-vetorial-sem-texto` | muitos paths preenchidos/contornados, 0–1 bloco de texto visível | único jeito de provar `VECTOR` |
| `hard-13-formulario-widgets` | `/AcroForm` no Catalog **com** 2 widgets em `/Annots` | provar `FORM`; e o caso negativo (`/AcroForm` com `/Fields` vazio → **não** é FORM) |

Regra de ouro do gerador (já custou um achado falso uma vez): **voltar
`0 0 0 rg` antes de escrever texto**. Em modo de render 0 o `rg` também é a cor
do texto.

## Definição de pronto

- [ ] Todo PDF do corpus classificado corretamente (revisão manual, registrar no relatório)
- [ ] PDF escaneado de verdade → `SCANNED` / `RequiresOcr = true`
- [ ] PDF do Word → `DIGITAL` / `RequiresOcr = false`
- [ ] Diagnóstico visível na UI sem abrir janela extra
- [ ] Teste com 6 PDFs representativos (um de cada classe)

## Definição de pronto — complemento

- [ ] `hard-05` (contém `Tr 3`) **não** é classificado como DIGITAL por causa do
      texto invisível
- [ ] `hard-10` (`/Rotate 90`): área da página calculada com largura/altura
      trocadas; registrar o valor medido
- [ ] Página em branco → `BLANK`/`UNKNOWN`, não DIGITAL
- [ ] Falha simulada na contagem de imagens → `UNKNOWN`, não DIGITAL
- [ ] Duas execuções sobre o mesmo PDF dão a **mesma** classificação (determinismo)
- [ ] Tempo de classificação medido em documento de 500 páginas e registrado no
      relatório (se > 2 s, é cacheada, não síncrona na abertura)
- [ ] Todo `Reason` é legível por humano ("imagem cobre 94% da página e há 0
      blocos de texto visível"), não um código de erro

## Não fazer

- Não rodar OCR aqui (S19).
- Não detectar tabelas de verdade (S22) — só o indício `TABLE_HEAVY`.

## Commit

`git commit -m "S08: classificação de página e diagnóstico"`
