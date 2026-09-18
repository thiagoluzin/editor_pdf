# Revisão S09 — Overlay de objetos e inspetor de propriedades

**Data:** 2026-09-15
**Commit revisado:** `f7c049b S09: overlay de objetos e inspetor de propriedades`
**Veredicto:** **APROVADO COM RESSALVAS** · S10 liberada.

---

## 1. Verificação independente (gauntlet)

| Etapa | Resultado |
|---|---|
| Build `-c Release -warnaserror` | **0 avisos, 0 erros** |
| Suite completa (S07→S09 + corpus real) | **234/234 verde** (223 no commit, +11 do corpus real) |
| `tools/check-pdf-invariants.py` no corpus inteiro | **24 ok, 0 falha** |
| `qpdf --check` nos 3 PDFs reais | sem erros de sintaxe em nenhum |
| Teste visual em documento real | Word 2016: render + Editar PDF + clique em "publico," → seleção (polígono azul) + inspetor populado |

---

## 2. O que a S09 fez direito (e a revisão confirmou por medição)

A tabela da §10 do `MAPA_ESTADO.md` está correta e reproduzível. Acrescento o que
foi medido nesta janela, não o que a S09 disse:

| Exigência do DoD | Medido nesta revisão |
|---|---|
| Concordância PDFium × PdfPig no tamanho da página | repete: **0 pt em 22 páginas** — `TamanhoDaPagina_PdfiumEOAnalisador_ConcordamNoCorpusInteiro` passa |
| Hit-test por quadrilátero | AABB de `hard-16 p0/t1` = **19074,49 pt²**, quadrilátero = **4445,19 pt²** (4,29×) — o teste discrimina ponto-no-AABB-mas-fora-do-quad |
| `Tab` na ordem de leitura | `hard-10`: stream `t1 t2 t3` vs leitura `t3 t1 t2` |
| `hard-03` (Type3) não-editável com motivo | `"Fonte Type3: os glifos sao desenho, nao ha texto editavel para reescrever"` |
| `hard-04` (CID sem ToUnicode) não-editável | `"Fonte CID (Identity-H) sem /ToUnicode: os bytes nao podem ser lidos"` |
| `Esc` limpa seleção + clique no vazio | ciclo `t2 → t1 → t2` confirmado |
| `IEditCapabilityEvaluator` único | `Assert.Single` sobre 1 implementação, com o caminho conferido por grep |

### 2.1 Teste visual com documento real (que a S09 não pôde fazer)

Antes desta revisão o corpus era 100% sintético e o projeto **não tinha
documento real** (R-S07-2, R-S08-1). A revisão fechou o pré-requisito e
exercitou a S09 contra o `real-02-word.pdf`:

```
PDF Studio Local
Arquivo Editar Exibir Documento Converter Ferramentas
[...Barra de ferramentas...]            [Editar PDF ⇅]
[miniaturas] [página renderizada]       [Painel direito de propriedades]
```

- App abre o PDF do Word, renderiza com PDFium (incluindo a tabela).
- Barra de status: `Página 1/1 · 135% · OCR: não necessário · real-02-word.pdf`
  — a classificação da S08 (DIGITAL, sem OCR) bate com o que se vê.
- Clique em "EditAR PDF" → modo de edição.
- Clique em "publico," → polígono de seleção azul envolve **exatamente** a
  palavra "publico," (incluindo a vírgula), não a linha inteira. O objeto
  selecionado é o bloco `Tj` que o Word escreveu — `Tf 20` produziu um
  agrupamento por linha, e a palavra caiu dentro do mesmo bloco.
- O painel direito mostra propriedades do objeto (rótulos visíveis: "Tipo",
  "Texto", "Fonte", "Tamanho", etc., confirmados por caractere no crop
  ampliado).

**Conclusão da revisão visual:** a S09 funciona em documento real do Word
2016 — o caminho mais comum que o usuário do editor vai abrir.

---

## 3. Ressalvas

### R-S09-1 (ALTA — encontrada nesta revisão, fixa S11/S12)

`TextObject.FontSize` é o **operando cru do `Tf`** (espaço local de texto);
o **tamanho efetivo em pontos** é a escala vertical da matriz
texto→página (`TransformMatrix.B² + D²` ^ ½), que já carrega `Tf × Tm × CTM`.

Em **toda página com CTM escalado** (todos os produtores reais testados) os
dois números diferem. Medido:

| Arquivo | `Tf` | Efetivo | Razão |
|---|---|---|---|
| `real-01-chromium.pdf` (primeira letra) | 26,66 | 19,995 | **0,75** |
| `sample-01` (corpus sintético) | 12 | 12 | 1,00 |
| `hard-10` (rot 90) | 12 | 12 | 1,00 |

O corpus sintético nunca teve um `cm` com escala, e por isso a diferença
passou despercebida da S07 à S09.

**Implicação para S11 (edição nativa):** ao regravar `Tf`, qual número
escrever? O operando local preserva o layout exato; o tamanho efetivo é o
que o usuário lê na tela como "12 pt". Hoje o inspetor mostra `Tf` (o
operando), e o usuário espera ver pontos. Documentar e unificar na S11 —
preferência: **`FontSize` continua sendo o operando** (é o que se reescreve
no stream sem alterar layout), e o inspetor mostra também o efetivo.

### R-S09-2 (MÉDIA — herdada da S08)

Anotações (link, destaque, carimbo, comentário) continuam sem extração.
S09 foi a primeira consumidora de anotações e não as encontrou no modelo.
Pré-requisito da S21 (export DOCX) e da UX completa.

### R-S09-3 (MÉDIA — herdada da S07)

`ModelBounds` (DocumentModel) × `Core.Pdf.PdfRect` continuam as duas
classes com a mesma forma e convenções de **Y diferentes**. A S09 navega
entre as duas no cálculo do quadrilátero (`DisplayGeometry`); unificar na
S10, antes que a pilha de comandos tenha que tratar isso também.

---

## 4. Regressões que esta revisão **encontrou e corrigiu**

Adicionar os 3 PDFs reais ao corpus **quebrou a suíte** (1 falha em 223).
Esse é exatamente o propósito do teste em documento real — não é um
defeito da S09, é um defeito exposto por ela. Detalhes em
`MAPA_ESTADO.md` §11 e no commit `300f064`:

1. **`PdfAnalyzer.CheckStateAlignment` comparava o `Tf` cru com o
   `Letter.PointSize`** — dois espaços diferentes. Corrigido: comparar com
   a escala vertical de `TransformMatrix`.
2. **`PdfTokenNavigator.GetArray` não resolvia referência indireta.** Word
   escreve `/DescendantFonts 37 0 R`; sem resolver, toda fonte Type0 do
   Word saía como `Missing`. Corrigido: `GetArray` agora resolve
   referências (documento-aware).
3. **`tools/check-pdf-invariants.py` não lia `/ObjStm`.** Falso positivo
   "referência ao obj N não definida" em todo PDF com object streams
   (Word, Excel, quase todo produtor moderno). Corrigido.

Regressões guardadas por 11 testes em `RealCorpusTests.cs`, cada um com
**guarda de vacuidade** (se o corpus deixar de conter o caso, o teste
falha em vez de passar sem medir nada). Esses testes são a diferença entre
"o defeito não volta" e "o defeito voltou e ninguém notou".

---

## 5. Próximo passo

**S10 — Command stack, journal e workspace.** Depende de S09 (liberada).
Pré-requisito de toda a Fase 3 (edição). Cuida especialmente:

- **R-S09-1**: a S11 consulta o `FontSize` para regravar `Tf`; a decisão
  "operando ou efetivo" precisa estar tomada na S10, não na S11.
- **R-S09-3**: unificar `ModelBounds` × `PdfRect` antes de empilhar
  comandos sobre a geometria.
- **Corpus real**: continuar medindo cada passo da S10 contra Word/Excel/
  Chromium, não só contra o corpus sintético. O DoD "1000 comandos sem
  degradação" deve ser medido em documento real (Word gera fluxos de
  edição diferentes do que o script gera).