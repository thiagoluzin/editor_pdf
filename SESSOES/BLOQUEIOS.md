# Bloqueios e sessões incompletas

Contrato §6.4 e §6.5: **não improvisar** solução nova quando o plano estiver
errado ou a sessão não couber na janela. Registrar aqui, parar e chamar o
revisor. É melhor uma sessão incompleta e honesta que uma sessão que finge que
funcionou.

---

## S11c — Entrelinha de texto recomposto

**Corrigido em 20 de novembro de 2026.** O motor converte a distância entre linhas para unidades do operador `Td` usando a transformação da página e do texto antes do tamanho aplicado por `Tf`. O teste reabre o arquivo `hard-09`, mede 24 pt entre as linhas de base da fonte de 20 pt e verifica a altura da tinta renderizada. O relato abaixo registra o comportamento anterior.

### O que se mediu

A perna "documento real" da S11c pediu **corpo 20 pt** (de 16) num bloco de
`hard-09` e salvou. O arquivo é estruturalmente válido (`qpdf --check`: *No
syntax or stream encoding errors found*; `check-pdf-invariants.py`: `ok`), o
prefixo é byte-idêntico, o reflow acontece (`Reflow`, 5 linhas, `FontScale`
1,0) e o aviso aparece. **Mas a tinta ficou errada:**

| Medida | Valor |
|---|---|
| Linhas no plano | 5 |
| Corpo | 20 pt |
| Altura da caixa da diferença (pixel diff) | **20,5 pt** |
| Altura esperada do bloco | 124 pt |

Cinco linhas de 20 pt desenhadas dentro de 20,5 pt: **estão uma em cima da
outra**. O PNG `reflow-depois.png` mostra a última linha como um borrão, e não
como cinco linhas legíveis.

### O trecho gravado

```pdf
BT /F4 16 Tf 60 660 Td /F4 20 Tf
(Courier) Tj
0 -1.2 Td
(monoespacada) Tj
0 -1.2 Td
(com um rabo bem) Tj
0 -1.2 Td
(comprido) Tj
0 -1.2 Td
(acrescentado) Tj
0 4.8 Td
/F4 16 Tf
ET
```

### A causa

`Td` traduz a matriz de linha em **unidades de texto não escaladas** — o `Tf`
escala os glifos, **não** o sistema de coordenadas. O `cm` escala.

- O `LayoutEngine` calcula `LineStepTextUnits = LineStepPt / vScale` com a
  justificativa escrita no código: *"1 unidade de texto na vertical vale
  `vScale` pontos na página"*.
- Essa justificativa só é verdadeira quando **existe um `cm` escalando antes do
  `BT`**. No `hard-09` — e no PDF comum — a escala vem do `Tf`
  (`BT /F4 16 Tf 60 660 Td …`), sem `cm` nenhum. Aí `0 -1.2 Td` desce **1,2 pt**
  em vez de **24 pt**.
- O modelo não distingue os dois casos: o analyzer dobra o `Tf` dentro de
  `TransformMatrix` (`[16 0 0 16 60 660]`), então `vScale` é 16 nos dois — e o
  writer não tem como saber, pela matriz, se o stream tem `cm`.

### Por que a S13 não pegou (e por que este é o achado que importa)

`ReflowPixelDiffTests` assere duas coisas:

1. fora da região do bloco, ≤ 0,5 % dos pixels mudaram;
2. **dentro** da região do bloco, **algo** mudou (`DiffRatioInside > 0`).

A região é a caixa do bloco mais `BlockHeightPt` para baixo — generosa de
propósito, e portanto capaz de engolir as cinco linhas empilhadas. As duas
asserções passam com o reflow quebrado. Falta a asserção de **separação**.

É a lição da própria S11b ("amostra que passa sem asserção de conteúdo não é
teste") reaparecendo um nível acima: **"algo mudou na região" não é uma
asserção de layout.**

### O que é preciso para destravar

1. Decidir **como** o writer descobre a escala do espaço de texto:
   - ler o `CTM`/`cm` vigente no ponto do operador (o writer já varre tokens
     para checar estado gráfico neutro — a informação existe perto); **ou**
   - emitir o reflow dentro de `q`/`cm`/`Q` explícito que aplique a escala, e
     então `Td` em unidades de texto volta a valer; **ou**
   - guardar no modelo se a escala veio de `Tf` ou de `cm`.
2. Cobrar de `ReflowPixelDiffTests` a asserção de separação: a altura da caixa
   da diferença tem de ser **≥ `BlockHeightPt` menos uma linha**. Sem isso o
   defeito volta sem ninguém ver.
3. Rodar em `hard-09` **e** num arquivo com `cm` — os dois caminhos precisam
   ficar certos, e é por isso que a correção não é "trocar 1,2 por 24".

### Risco se alguém improvisar

Trocar `LineStepTextUnits` por `LineStepPt` conserta o `hard-09` e **quebra**
todo arquivo que escala por `cm` — passaria a descer `vScale` vezes demais. O
defeito é uma ambiguidade do modelo, não um fator errado.

### Enquanto isso

A S11c **não** mexe no writer (proibido pelo escopo da sessão). O levantamento
`artifacts/analysis/s11c/reflow-levantamento.md` traz a medida e o teste de
evidência carrega uma asserção que **falha se o defeito for corrigido** — para
que a próxima janela seja obrigada a atualizar este registro em vez de deixar o
texto mentindo.

---



**Status:** as três tarefas estão entregues; este bloqueio **fecha**. O texto
abaixo fica como registro de por que a tarefa 3 travou na primeira janela e o
que ela exigia — o histórico importa mais que o veredito.

### Como destravou

Os três itens da seção "O que é preciso para destravar" foram feitos:

1. **Writer estendido para criar objetos novos.** O `IncrementalPatchWriter`
   ganhou alocação de números acima do maior existente, anexo de
   `/FontFile2` (deflate + `/Length1`), `/FontDescriptor` e `/Font`, e
   redefinição de `/Resources` — com **`/Size` corrigido no trailer** (sem
   isso os objetos novos ficariam fora do xref). O pixel diff da S13 segue
   verde: `PdfSalvo_RestoDaPaginaNaoMuda`.
2. **Política de subset decidida: fonte inteira.** Não existe "acrescentar um
   glifo" a um subset; gerar subset em runtime está proibido pela especificação
   da sessão; e o bit 8 do `fsType` de algumas fontes *exige* embutir a fonte
   inteira. O custo — medido em `hard-09` — é **570.448 bytes** para a Arial.
   Registrado em `PENDENCIAS.md`.
3. **Verificado com `qpdf --check` e `check-pdf-invariants.py`**, os dois `ok`,
   além de PdfPig e PDFium lerem o arquivo salvo.

Evidência em `artifacts/analysis/s14/` (não versionada, regenerada por
`FontEmbeddingEvidenceTests`): o PDF salvo, os PNGs antes/depois e o
levantamento. **Visual:** a linha passa a exibir `çç` com cedilha correta e as
outras três linhas ficam idênticas.

**Suíte:** 381 testes verdes, 0 regressão (363 antes da parte 3).

### Achado que a parte 3 produziu e que vale mais que a tarefa

Em `hard-09`, o retângulo do modelo da linha termina em **407,86 pt** e a tinta
renderizada vai até **428 pt** — **20 pt** de diferença. Não é defeito do
writer: a fonte `/ABCDEE+ArialMT` não está embutida e **não declara
`/Widths`**, então o analyzer estima a largura pelo dicionário e o PDFium usa as
métricas da fonte que substituiu. Consequência prática: **num arquivo assim, a
caixa do modelo não serve para recortar região de pixel** — foi o que reprovou
o controle da primeira versão da prova de tinta. Registrado em `PENDENCIAS.md`.

---

## S14 — Reconstrução de fonte: bloqueio original (histórico)

**Data:** 2026-09-15 · **Commit:** `aa33165` · **Status:** parte 1 entregue,
tarefa 3 **não** executada.

### O que foi entregue

- `IFontResolver` + `FontResolver`: escolha da fonte substituta por
  **métricas medidas** (avanço do 'n' e do 'o', altura-x, altura de maiúscula),
  não pelo nome (armadilha 4).
- Cobertura por glifo com **NFC** e `.notdef` rejeitado (armadilhas 5 e 10).
- `FontEmbeddingPolicy`: gate de `fsType` que **recusa** licença restrita,
  preview & print e bitmap-only (armadilha 3).
- `FontSubstitution` registrada no `EditPlan`, de forma reprodutível (armadilha 12).
- 16 testes verdes; suíte em 363, 0 regressão.

### O que travou

**Tarefa 3 da S14 — "embutir a nova fonte (ou novo subset) no patch incremental,
como recurso novo" — não foi implementada.**

Sem isso, o plano de edição continua `CanApply = false`: o motor **resolve** a
fonte e diz qual é, mas não grava. O DoD "digitar 'ç' em PDF cujo subset não tem
'ç' funciona e o caractere aparece" **não** está cumprido.

### Por que travou (causa técnica, não desconhecimento)

O `IncrementalPatchWriter` da S12 faz exatamente **uma** coisa: reusa o número
do content stream e anexa uma nova definição dele. Ele **nunca cria objetos
novos** — e embutir uma fonte exige criar vários:

1. `/FontFile2` (stream com os bytes do TTF),
2. `/FontDescriptor` (com métricas e `/FontFile2`),
3. `/Font` (TrueType simples, com `/Widths` e `/Encoding`),
4. e redefinir o dicionário de `/Resources` da página — ou, se o texto estiver
   em Form XObject, o `/Resources` **do XObject** (armadilha 7).

Redefinir `/Resources` é a parte que fura o desenho atual: a S12 reusa o número
do content stream justamente para **não** ter de redefinir a página (foi o que
garantiu o prefixo byte-idêntico). Acrescentar fonte reintroduz essa cascata, e
fazê-lo sem quebrar a garantia da regra de ouro é trabalho de uma sessão
própria, não o resto desta.

Além disso falta: localizar o arquivo da fonte para leitura (o `WindowsFontFileLocator`
existe, mas custa uma varredura da pasta de fontes e não foi validado em teste
real), calcular `/Widths` por glifo e validar o PDF resultante
(`qpdf --check` / `check-pdf-invariants.py`).

### O que é preciso para destravar

1. Estender o `IncrementalPatchWriter` com um modo "criar objetos novos"
   (append de `/FontFile2`, `/FontDescriptor`, `/Font`) + redefinição de
   `/Resources` — **com** o pixel diff da S13 verde ao final.
2. Decidir a política de subset: embutir a fonte **inteira** (evita subsetting,
   mas aumenta o arquivo e esbarra em `fsType` bit 8) versus gerar subset.
   A especificação proíbe `fontTools` em runtime ("Não fazer").
3. Verificar o PDF salvo com `qpdf --check` e abrir em leitor externo (Chrome/Edge).

### Risco se alguém improvisar

Escrever um `/Font` novo sem recalcular `/Widths` corretamente produz texto com
avanços errados — visualmente "aceitável" no editor e quebrado em qualquer
outro leitor. É exatamente o tipo de defeito que o contrato §2 (nunca reescrever,
sempre preservar) existe para evitar.

---

## Sessões aguardando decisão do usuário

| Sessão | Bloqueio | Decisão necessária |
|---|---|---|
| S16a (Office → PDF) | LibreOffice não instalado | instalar (~500 MB, MPL-2.0) ou marcar como "não convertido" |
