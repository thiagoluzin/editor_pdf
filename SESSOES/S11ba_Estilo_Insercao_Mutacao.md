# S11ba — mutação, filtro e subset da S11b

**Fase 3 (fechamento) · Tamanho: P · Depende de: S11b · Risco: baixo**
**Achado em 2026-09-18** na revisão da S11b (ver `SESSOES/REVISAO_S11b.md`).

## Objetivo

Fechar as lacunas que a revisão da S11b mediu. A sessão é a **mais bem testada da
dívida** (79 testes, corpus real, par positivo/negativo, evidência em disco desde a
execução) — o que falta é **medição de mutação**, o **filtro** e uma decisão
registrada sobre o tamanho da fonte embutida.

O código de produção **não precisa mudar** para R1/R3. R2 é uma decisão (registrar ou
implementar), não um defeito.

## Os achados, medidos

1. **R1 (ALTO) — não existe leg de mutação, e o filtro casa 2 dos 79 testes.**
   `run.sh` não tem `s11b` (`grep -c` → **0**). Pior que a S10: lá `~S10` casava
   **0** (visível); aqui `~S11b` casa **2** — só o `S11bEvidenceTests` — e sai verde.
   Um filtro que roda 2 testes e passa é **mais perigoso** que um que roda zero.
   Candidatos a âncora (os pontos que o levantamento chama de prova):
   a restauração do operador de cor; o `q`/`Q` balanceado; a recusa com estado gráfico
   não neutro; a quebra por caractere em CJK; `RecusaEmVezDeReduzirSozinho` contra
   `RefluiMantendoOCorpoPedido`.
2. **R2 (MÉDIO) — a tarefa 2 pedia subset; o medido é fonte inteira.** O levantamento
   da inserção: original **4048 B** → salvo **574 265 B** (**+570 217 B**, "fonte
   inteira + stream novo") para **uma linha**. A política (fonte inteira, sem subset)
   é deliberada e vem da S14, e está registrada em `PENDENCIAS.md` sob **S16** — mas a
   **tarefa 2 da S11b** diz "embutir subset se necessário" e nunca foi reconciliada.
   O número também só vive no levantamento, que **não é versionado**.
3. **R3 (BAIXO) — "abre em outro leitor" tem dois leitores na inserção e nenhum no
   estilo.** `Writer_Insercao_TextoApareceParaOPdfPigEOPdfium` usa PdfPig **e** PDFium;
   para a troca de estilo a prova é o par de PNGs (render do próprio projeto) +
   `qpdf --check`.

## Tarefas

1. **Escolher e registrar o filtro.** `~S11` pega S11 + S11b juntas; `~S11b` pega 2.
   Usar um `~` composto com os 5 nomes (`TextStyleTests`, `TextInsertionTests`,
   `TextStylePixelTests`, `InsertionLayoutTests`, `S11bEvidenceTests`), gravar no
   `run.sh` com comentário, e **provar que casa > 0** (esperado: 79).
2. **Âncoras de mutação** no `apply.py`, cada uma mudando o COMPORTAMENTO:
   - trocar a cor de volta pelo operador **errado** (ou omitir a restauração) — deve
     morrer em `RestauracaoDaCor_*` **e** em `NaoAlteraNadaForaDaRegiaoEditada`;
   - omitir o `q`/`Q` do trecho novo — `EstadoGraficoNaoNeutro_Recusa` /
     `EstadoNeutro_ComQBalanceado_Passa`;
   - trocar a quebra de CJK por quebra em espaço;
   - trocar "recusa" por "reduz sozinho" em `RecusaEmVezDeReduzirSozinho`;
   - inverter o alinhamento à direita/centro (o par de `InsertionLayoutTests` deve
     discordar).
   **Regras do harness:** compilar sob `-warnaserror` (nada de
   `x is not null && x.Foo()` → `x is null && x.Foo()`, que dá CS8602); âncora única;
   mutante **equivalente** é imortal e sai como SOBREVIVEU.
3. **Decidir o subset e registrar (R2).** Duas saídas aceitáveis: (a) manter a fonte
   inteira e **corrigir a tarefa 2** + trazer o número (+570 KB) para dentro do
   documento da sessão; ou (b) implementar subset. **(a) é a recomendada** — a política
   é deliberada, vem da S14 e está registrada; introduzir um subsetter em runtime é
   risco novo por um ganho que o `PENDENCIAS.md` já aceitou. O que não pode continuar é
   o texto da tarefa dizer subset e o artefato medir o contrário.
4. **Segundo leitor no caminho do estilo (R3).** Reusar o padrão de
   `Writer_Insercao_TextoApareceParaOPdfPigEOPdfium` sobre o PDF salvo pelo teste de
   estilo: abrir com PdfPig **e** PDFium e afirmar que o texto continua legível e com a
   cor nova (a cor não é legível pelo texto; afirmar o texto e a contagem).
5. **Evidência**: `artifacts/analysis/s11b/` **já existe** e é boa — só acrescentar o
   que a mutação produzir (o log) e o `export.txt` com os números de R2/R3, para o
   número sair do levantamento não-versionado.

## Definição de pronto

- [x] Filtro da sessão registrado no `run.sh` e **provado não-vazio** (**81** —
      os 79 da revisão + 2 criados aqui; `~S11b` casa 2)
- [x] Mutação `s11ba`: **7 âncoras (E01..E07), 7 mortas**, `RESTAURACAO: identica`,
      build final 0 erros, suíte **1345/1345**
- [x] Decisão sobre o subset **registrada** no documento da S11b, com o número
      (+570 217 B) dentro do documento e não só no levantamento
- [x] Teste de estilo com **dois leitores** (PdfPig + PDFium) sobre o PDF salvo
- [x] `build -c Release -warnaserror` 0/0 e suíte completa verde
- [x] Evidência atualizada em `artifacts/analysis/s11b/` (`export-s11ba.txt`)

## O que a execução achou (além do previsto)

Duas âncoras só morreram porque um teste foi **corrigido ou criado** aqui — as
duas lacunas que a revisão não tinha como ver sem mutação:

1. **`RestauracaoDaCor_SegueOOperadorQueEstavaNoArquivo` era vacuo.** Escolhia
   RGB 51/102/153, que dão exatamente `0.2 0.4 0.6 rg` — o mesmo texto do
   operador do arquivo. Devolver `obj.FillColorOperator` e reconstruir do RGB
   produzem a **mesma string**, então E01 sobreviveu: o teste não media a
   decisão que o nome dele anuncia. RGB passou a 50/100/150 (não representável
   em 4 casas) + asserção de controle contra o texto reconstruído.
2. **Nada via o `q`/`Q` do trecho novo.** A extração de texto não pega a falta:
   o bloco é o último do stream, então "o texto aparece" continua verdadeiro com
   `0 Tr`, `100 Tz`, `0 Ts`, `0 Tc 0 Tw`, `Tf`, cor e `Tm` vazando para o resto.
   Criado `Writer_Insercao_TrechoNovoVemEntreQeQ` (lê o content stream que o
   writer acrescentou: `q` no começo, `Q` no fim).

**Flake visto, fora do escopo:** na verificação final do harness (após 8
builds), `S17EvidenceTests.Split_de_500_paginas_em_um_arquivo_por_pagina` falhou
com "levou 36,0s" contra um teto absoluto de 30 s. É o mesmo defeito que o
projeto já corrigiu em `DoD_1000Comandos` (S10a) e em outro ponto (ver
`PENDENCIAS.md`): **teto absoluto mede o hardware**. Isolado passou 5/5; a suíte
em repouso fechou 1345/1345. Registrado em `PENDENCIAS.md` para a S17.

## Não fazer

- **Não** implementar um subsetter de fontes em runtime para satisfazer a tarefa 2 sem
  decisão explícita — a política da S14 é fonte inteira e está registrada.
- **Não** mexer em `PDFStudio.App`/`UI` (a fiação é a **S11c**, que já existe e está
  `[x]`).
- **Não** tocar em `IncrementalPatchWriter` para "melhorar" a gravação: a sessão é de
  medição, e o writer é território da S12.
- **Não** usar `~S11` como filtro (pega a S11 junto).

## Commit

`S11ba: mutacao e filtro da S11b + decisao do subset registrada`
