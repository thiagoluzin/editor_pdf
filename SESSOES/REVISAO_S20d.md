# Revisão da S20d — ajustes manuais no painel de regiões

**Modo rápido (§6b) · 2026-09-20, turno noturno · uma rodada de verificação**
**Escopo:** os 6 commits da S20d (`b9758b2`..`22003b9`) contra o código em disco.

## O que foi lido

- `ScannedEditOptionsParser.cs` (inteiro) + `S20dParserTests.cs` (inteiro)
- `ScannedRegionPanelViewModel.cs` (inteiro — fiação dos campos, gate de identidade, promoção das opções previstas)
- Estatísticas e mensagens dos 6 commits

## Achados

### R1 — `NaN`/`Infinity` escapavam do gate de positivo do parser (real, corrigido)

`double.TryParse` com `NumberStyles.Float` aceita `"NaN"`, `"Infinity"` e
`"-Infinity"` como valores especiais — e o gate `positivo && valor <= 0` **não
pega `NaN`** (`NaN <= 0` é `false`). `FontSize = NaN` entraria sem erro e o
`SKPaint.TextSize = NaN` desenha indefinido, fora do que o preview a 400%
mostrou. Quebra o contrato do parse documentado ("erro de campo legível,
nunca exceção/valor estranho"). **Correção:** `double.IsFinite(valor)` no
mesmo gate; teste novo recusa os três valores especiais. Commit `6591bc8`.

### Observação 1 — prévia antiga permanece na tela quando o parse passa a falhar

Se o usuário Prever com campos válidos, depois estraga um campo e clica
Aplicar, a prévia antiga (ainda exibida) é promovida com as opções antigas —
coerente (o que foi visto é o que entra), mas a tela mostra erro de parse e
prévia ao mesmo tempo. **Decisão:** comportamento aceitável para modo rápido;
o candidato em pé é sempre o que foi visto. Registrada aqui, não vira pendência.

### Observação 2 — offsets gigantes finitos não são cercados

`OffsetX = 1e308` é finito e passa; o desenho fica fora do recorte da região
(invisível no preview, sem efeito na gravação). O preview mostra o resultado —
o usuário vê o vazio e não aplica. Não é defeito de correção.

## O que conferiu sem defeito

- **Cultura (armadilha 10):** parse invariante com teste sob `pt-BR` e `en-US`
  forçadas (R4 da S27a aplicada); vírgula recusada sem reinterpretar.
- **Fronteira VM→motor:** a VM carrega **textos** e o parser do motor é a
  única fronteira texto→número; o Aplicar promove as **opções previstas**
  (nunca re-parseia) — o que o usuário viu é o que entra na decisão.
- **Gate de identidade:** mesmo texto sem ajustes é recusado na porta, sem
  criar sessão nem bitmap de ~33 MB (o parse vem antes do render).
- **Teste do offset na sessão** (marco 3): comparação por metades do bitmap —
  lida pelo contrato "sem posse" (captura antes do `DescartarCandidato`).

## Verificação

- Filtro `S20dParser`: **9/9** (8 + 1 novo do R1), build 0/0.
- Commit do R1: `6591bc8`. Este doc + índices: commit próprio.

## Veredito

Aprovada. O parser é a peça certa no lugar certo (motor, testável, cultura
invariante), a fiação não duplica fronteira e o leg `s20d` (3/3) cobre os três
riscos reais da sessão. R1 era o único defeito encontrável por leitura.
