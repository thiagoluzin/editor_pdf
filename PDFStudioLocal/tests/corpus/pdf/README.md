# Corpus de teste

## Amostras geradas (deterministicas)

Geradas por `tools/make-sample-pdfs.ps1`. Servem para provar o basico:
contagem de paginas, texto legivel e orientacao correta.

| Arquivo | O que exercita |
|---|---|
| `sample-01-texto-1pagina.pdf` | 1 pagina de texto |
| `sample-02-texto-3paginas.pdf` | 3 paginas de texto |
| `sample-03-rotacionado-90.pdf` | pagina com `/Rotate 90` |
| `sample-04-protegido.pdf` | criptografado — senha: `pdfstudio` |

`sample-04` nao e gerado pelo script (qpdf usa dados aleatorios na
criptografia). Foi criado com:

```
native\qpdf\qpdf.exe --encrypt pdfstudio pdfstudio-owner 256 -- ^
    tests\corpus\pdf\sample-01-texto-1pagina.pdf tests\corpus\pdf\sample-04-protegido.pdf
```

## Amostras dificeis (sinteticas, deterministicas)

Geradas por `tools/make-hard-samples.ps1`. Constroem as armadilhas da
`SESSOES/S07_PdfAnalyzer.md` (`hard-01..10`) e da `SESSOES/S08_Classificacao_Pagina.md`
(`hard-11..15`) byte a byte — sem dependencia externa, identicas em qualquer
maquina.

Validacao:

- `native\qpdf\qpdf.exe --check <arquivo>` — 0 warnings em todas as 15.
- `tools/check-pdf-invariants.py` — confere `/Length` de cada stream contra os
  bytes reais (invariante que a S12 vai ter que garantir).
- `tests/unit/PDFStudio.Tests.Unit/Rendering/HardCorpusSamplesTests.cs` —
  abre com PDFium, renderiza, mede tinta e extrai com PdfPig.
- PNGs de evidencia: `PDFSTUDIO_EVIDENCE=1 dotnetw test` grava em
  `artifacts/hard-corpus/` (sem a variavel, o teste nao escreve nada).

### Medicao atual (2026-09-14, apos a correcao de cor)

`tinta` = pixels nao-brancos; `escuro` = pixels com R,G,B < 128 (o que texto
preto produz). Numeros de `RenderPage(0, 1.0)`.

| Arquivo | O que exercita | Medicao |
|---|---|---|
| `hard-01-form-xobject.pdf` | Texto **dentro** de Form XObject (recursao em `Do`) | tinta 16,23% · escuro 0,46% · 12 palavras. **PDFium renderiza o texto do XObject** (verificado por pixel: 1,96% de escuro dentro do retangulo do XObject). PdfPig acha "Dentro do Form XObject" e "Recurso proprio do XObject". |
| `hard-02-contents-array.pdf` | `/Contents` como array de dois streams | tinta 8,72% · escuro 0,54% · 24 palavras. Ambos os streams aparecem no render e na extracao. |
| `hard-03-type3.pdf` | Fonte **Type3** com glifos por procedimento | tinta 0,39% · escuro 0,26% · 7 palavras. `AB` sai pelo **nome de glifo** (AGL), nao por `/ToUnicode`. A S07 precisa marcar `Confidence = 0`. |
| `hard-04-identity-h-sem-tounicode.pdf` | CID `Identity-H` **sem** `/ToUnicode` | tinta 0,33% · escuro 0,15% · 9 palavras. **PdfPig devolve `"\x01\x02\x03\x04"`** — exatamente o lixo que a S07 tem que recusar em vez de devolver como se fosse texto. |
| `hard-05-tr3-tr7.pdf` | `Tr 3` (invisivel) e `Tr 7` (clipping) | tinta 0,98% · escuro 0,24% · 10 palavras. "Texto invisivel Tr3" nao aparece no render (correto); "CLIP" so existe como recorte do retangulo vermelho. PdfPig extrai as 4 strings, inclusive as invisiveis. |
| `hard-06-tabela-tj-kerning.pdf` | TJ com kerning + Tz + Ts + Tc + Tw | tinta 17,22% · escuro 0,51% · 29 palavras, 5 linhas visiveis. Medir largura por `fontSize * n` erra as linhas com `Tz`. |
| `hard-07-recursos-herdados.pdf` | `/Resources` herdado de `/Pages` (pagina sem `/Resources`) | tinta 0,55% · escuro 0,30% · 10 palavras; fonte resolvida via cadeia `/Pages` -> `/Font` -> `/F1`. |
| `hard-08-imagens-inline-xobject.pdf` | Imagem inline (`BI/ID/EI`) + imagem XObject | tinta 4,17% · escuro 1,68% · 5 palavras. As duas imagens renderizam. |
| `hard-09-fontes-std14-subset.pdf` | Standard-14 (Helvetica, Times, Courier) nao embutidas + subset `ABCDEE+ArialMT` + `/Encoding /Differences` | tinta 1,62% · escuro 0,91% · 17 palavras; as 4 fontes aparecem distintas no render. |
| `hard-10-rotacionado-misto.pdf` | `/Rotate 90` + Tm rotacionado 90 + Form XObject + recursos herdados | tinta 9,59% · escuro 0,42% · 24 palavras. Render 842x595. **As letras por operador vem na ordem correta** — ver a correcao da S07 abaixo. |

### Correcao de 2026-09-14 (S07): a "ordem inversa" do hard-10 nao existe

Uma versao anterior deste README afirmava que o texto da `Tm` rotacionada do
`hard-10` saia com as letras em ordem inversa ("m T r o p o d a..."). **Nao sai.**
Medido com o probe da S07 sobre `page.Letters` agrupadas por `TextSequence`:

```
seq   1:  29 letra(s)  "XObject em pagina rotacionada"
seq   2:  19 letra(s)  "Texto girado por Tm"
      x da baseline: 400 411 421 430 435 445 450 460 ... 547,1   (crescente)
seq   3:  32 letra(s)  "Texto normal em pagina Rotate 90"
```

Dentro de cada `TextSequence` a ordem de `page.Letters` **e** a ordem de leitura,
e a `x` da baseline cresce monotonicamente. O que degrada em pagina rotacionada
e `page.GetWords()`: ele devolve **uma palavra por letra** (`"T"`, `"e"`, `"X"`,
`"x"`, `"O"`, ...) e, concatenadas na ordem devolvida, as duas colunas se
misturam — o que da a impressao de texto invertido. E o mesmo defeito ja
registrado em `SESSOES/PENDENCIAS.md` (S06: "de 18 -> 127 palavras em uma A4
rotacionada 90").

Consequencia para a S07: **nao normalizar nada — respeitar a transformacao.** O
analyzer junta as letras por operador (`Letter.TextSequence`), nao por
`GetWords()`, e por isso o texto sai correto
(`PdfAnalyzerTrapTests.Hard10_RotacaoComXObject`).

### Correcao de 2026-09-14: texto invisivel (nao era bug do renderizador)

A primeira versao de `make-hard-samples.ps1` desenhava um retangulo de fundo com
`rg` e **nunca voltava o preenchimento para preto** antes do `BT`. Em modo de
render 0, o `rg` tambem e a **cor do texto** — entao o texto saiu na mesma cor do
fundo em quatro amostras:

| Amostra | Efeito |
|---|---|
| `hard-01` | texto do Form XObject invisivel (azul-claro sobre azul-claro) |
| `hard-02` | stream 4 inteiro invisivel (amarelo-claro sobre amarelo-claro) |
| `hard-06` | **as 5 linhas da tabela invisiveis** (cinza-claro sobre cinza-claro) |
| `hard-10` | texto do Form XObject invisivel |

O texto estava no arquivo e o PdfPig o encontrava — so nao aparecia no render.
A conclusao errada "PDFium nao renderiza texto de Form XObject" chegou a ser
registrada no README, na `SESSOES/PENDENCIAS.md` e na `SESSOES/S07_PdfAnalyzer.md`,
e foi **removida** depois da correcao. Licao: medir tinta escura, nao "abriu sem
crash" — foi para isso que as assercoes de `DarkRatio` entraram no teste.

### Amostras da S08 (classificacao de pagina)

Uma amostra por classe — sem um caso real de cada classe a Definicao de pronto
da S08 so poderia ser *presumida*, e o contrato §8 proibe isso. Os numeros de
`cobertura` sao a uniao das areas das imagens medida sobre o CropBox (nao
`width x height`).

| Arquivo | O que exercita | Medicao (classe · motivo) |
|---|---|---|
| `hard-11-scan-com-camada-ocr.pdf` | **O caso mais comum do mundo real**: imagem cobrindo a pagina + camada de texto `Tr 3` por cima + rodape visivel do scanner | `SCANNED` · cobertura **91,6%** · 1 bloco visivel (o rodape), **2 invisiveis** · `RequiresOcr = true`. Contar "tem texto → DIGITAL" erraria aqui; a cobertura de imagem domina a presenca de texto. |
| `hard-12-vetorial-sem-texto.pdf` | 40 retangulos preenchidos/contornados + 8 linhas, **nenhum** texto | `VECTOR` · **88 paths** · 0 bloco de texto visivel. Unico jeito de provar a classe. |
| `hard-13-formulario-widgets.pdf` | `/AcroForm` no Catalog **com** 2 widgets `/Tx` em `/Annots` | `FORM` · 2 widgets. `/AcroForm` com `/Fields` vazio **nao** conta (varias bibliotecas deixam o dicionario la sem campo) — o caso negativo e testado com `PageModel` a mao. |
| `hard-14-tabela-grade.pdf` | 9 blocos de texto em grade 3x3 | `TABLE_HEAVY` · 3 linhas x 3 colunas alinhadas. E **indicio**, nao diagnostico: duas colunas de texto tambem "alinham", por isso a exigencia de >= 3 nas duas direcoes. Quem confirma tabela e a S22. |
| `hard-15-misto-imagem-texto.pdf` | imagem de 400x760 (60,7%) **com** 5 blocos de texto visivel por cima | `MIXED` · cobertura 60,7% · 5 blocos visiveis. Grande o bastante para ser "imagem grande", pequena demais para ser scan. |

Nota: o corpus **nao** tem amostra de pagina em branco nem de falha de analise —
os dois casos que produzem `BLANK` e `UNKNOWN` sao testados com `PageModel`
construido a mao em `PageClassifierTests`, que e o unico jeito de simular a falha
sem quebrar um arquivo de proposito.

Regras de ouro:

1. **Tudo ASCII puro.** Sem acentos: o objetivo e medir geometria/matriz/
   encoding, e bytes multibyte aqui so adicionariam ruido.
2. **MediaBox fixo em 595 x 842** (A4 inteiro). Coordenadas redondas.
3. **Nenhuma das 15 e criptografada nem linearizada** — a S12 precisa de
   amostras "limpas" antes do incremental update.
4. **Sempre voltar o preenchimento para `0 0 0 rg` antes de escrever texto.**
5. **Os PNGs em `artifacts/hard-corpus/` sao descartaveis.** Servem de
   evidencia visual; nao sao fonte de verdade.

## Corpus real (parcial)

Nao gerados por script do projeto: sao exportacoes de aplicativos de verdade.
Nomes descrevem a origem, como pede a regra 2.

| Arquivo | Origem | O que exercita |
|---|---|---|
| `real-01-chromium.pdf` | impresso pelo Chromium/Edge | 219 objetos de texto (um por glifo), titulos, tabela de 3 linhas |
| `real-02-word.pdf` | Word 2016 | titulo em 5 objetos, negrito, tabela, texto acentuado |
| `real-03-excel.pdf` | Excel 2016 | tabela de 13 linhas x 4 colunas, celulas estreitas (lacuna de 5,3 pt) |
| `real-04-word-2paginas.pdf` | Word 2016, **duas paginas** | paragrafo de texto alinhado a esquerda (margem direita irregular), titulo, negrito, quebra de pagina |

`real-04` foi gerado por `artifacts/analysis/s21/make-word-sample.ps1` (Word via
COM), e existe porque a Definicao de pronto da S21 pede "PDF de 2 paginas do Word"
e o corpus nao tinha nenhum PDF de Word com mais de uma pagina. Ele nao e
deterministico byte a byte (o Word embute subset de fonte), como o `sample-04`
tambem nao e; o arquivo gerado e versionado.

## PREENCHER — corpus real

As amostras acima **nao** sao suficientes. O editor so sera confiavel quando
este diretorio tiver PDFs reais. Coloque aqui de 5 a 10 arquivos agora, e va
ampliando:

- [ ] Word exportado (.docx -> PDF)
- [ ] Excel exportado (.xlsx -> PDF)
- [ ] PowerPoint exportado
- [ ] Impresso pelo Chrome ("Salvar como PDF")
- [ ] Impresso pelo Edge
- [ ] Nota fiscal / boleto / relatorio de ERP
- [ ] Scan de scanner de mesa
- [ ] Foto de celular (documento fotografado)
- [ ] PDF com tabela
- [ ] PDF multicoluna
- [ ] PDF com subset de fonte (`ABCDEE+ArialMT`)
- [ ] PDF com fonte nao embutida
- [ ] PDF com texto rotacionado
- [ ] PDF com texto vertical
- [ ] PDF assinado digitalmente
- [ ] PDF/A
- [ ] PDF antigo (1.3 ou anterior)
- [ ] PDF danificado (para testar recuperação)

Regras:

1. Nada de dado sigiloso de terceiros — use documentos seus ou sinteticos.
2. Nomeie os arquivos descrevendo a origem (`erp-nota-fiscal.pdf`,
   `chrome-artigo.pdf`, ...).
3. Nao apague nem renomeie os `sample-*` e os `hard-*`: os testes dependem
   deles. As `hard-*` sao regeradas por `tools/make-hard-samples.ps1` se
   voce mudar o script.
