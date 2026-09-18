# S11 — TextEngine nível 1: Native Edit

**Fase 3 · Tamanho: G · Depende de: S10 · Risco: ALTO (a sessão mais importante)**

## Objetivo

Editar texto de PDF digital **mantendo fonte, cor, tamanho, posição e rotação**, nos casos
em que a nova string cabe na caixa original e todos os glifos existem.

> Se esta sessão sair bem, o projeto é sério. Se sair mal, pare e redesenhe antes de S12.

## Tarefas

1. `ITextEngine.Edit(TextObject obj, string newText)` → `EditPlan` com:
   `Level`, `CanApply`, `NewText`, `RequiredFont`, `MissingGlyphs`, `Warning`, `Confidence`.
2. Decisão do nível:
   - medir a nova string com **SkiaSharp** usando a fonte resolvida;
   - medir a caixa disponível do `TextObject`;
   - todos os glifos existem no subset/encoding? → `Level.Native`
   - não cabe, mas fonte utilizável → `Level.Reflow` (**não implementar agora**, S13)
   - glifo faltando → `Level.FontReconstruction` (**S14**)
   - texto é vetor/curvas → `Level.Reconstruction` (**S20**)
   - Se cair fora de `Native`: **retornar `CanApply = false`** nesta sessão.
3. Edição in-place na UI: no modo edição, duplo clique no objeto abre caixa de texto
   posicionada sobre a região, com fonte/tamanho/cor aproximados; `Enter` commita,
   `Esc` cancela.
4. Geração do novo operador de texto:
   - reescrever `Tj`/`TJ` preservando `Tm/Td`, `Tf`, escala horizontal, `Tr`, `Ts`;
   - preservar escapes de PDF: `(`, `)`, `\`, e encoding (WinAnsi vs `Identity-H`
     com hexstring `<...>`);
   - preservar kerning quando o original usar `TJ` com ajustes.
5. `EditTextCommand` integrado ao command stack e ao journal.
6. Apenas o **plano** de edição é produzido aqui; quem grava no arquivo é S12.
   Deixar a interface `IPatchWriter` pronta (pode ser `NotImplementedException`
   **explícita e documentada**).

## Armadilhas da edição nativa (pelo que um editor vagabundo se denuncia)

1. **`TJ` com ajustes de kerning.** O array `[(A)-250(B)] Tj` carrega posições
   relativas. Ao trocar o texto, os ajustes do original não valem mais: ou recalcula,
   ou cai para `Tj` simples. **Nunca** reaproveitar os números do original.
2. **Bloco ≠ linha.** Um `TextBlock` pode ter vários `Td`/`Tm` (várias linhas).
   A edição tem que atingir **uma** linha, não o bloco inteiro.
3. **A matriz manda, não o `Tf`.** Se houver `Tm` com rotação, skew ou escala não
   uniforme, medir a string só com `FontSize` dá largura errada. Medir no espaço da
   matriz do texto, não no espaço da página.
4. **`Tz` (escala horizontal) e `Ts` (rise).** `Tz` muda a largura; `Ts` faz
   sobrescrito/subscrito. Ambos precisam entrar na conta e ser preservados.
5. **Escape e encoding.** `\`, `(`, `)` escapados para WinAnsi; para `Identity-H`
   (2 bytes por glifo) a string vira hex `<....>`. Tamanho em bytes ≠ tamanho em
   caracteres — nunca medir um pelo outro.
6. **Sem `/ToUnicode`, não edite.** Se o texto só é decodificável por CMap e o CMap
   não cobre o que o usuário vai digitar, o resultado é lixo. `CanApply = false`
   com motivo, em vez de gravar bytes errados.
7. **`Tr 7` (clipping).** Texto usado como máscara de recorte: trocar o conteúdo
   muda **o que aparece na página inteira**. Recusar edição (ou avisar com destaque).
8. **Texto vertical (`WritingMode`).** Medir na vertical; `TJ` behaves diferente.
9. **Duas edições no mesmo objeto.** A segunda parte do `EditPlan` original, não do
   texto já salvo — senão perde a referência ao operador original.

Cada item acima deve ter um teste. Se não der para testar, dizer que não foi testado.

## Definição de pronto

- [ ] Trocar `TOTAL: R$ 950,00` → `TOTAL: R$ 1.250,00` gera plano nível `Native`
- [ ] Fonte, tamanho, cor, posição, rotação e baseline preservados no plano
- [ ] Texto com parênteses/acentos/cedilha escapado corretamente
- [ ] `Identity-H` gera hexstring válida
- [ ] Undo restaura o texto original
- [ ] Testes: 10 casos (simples, acento, parêntese, negrito, rotacionado, escalado,
      sobrescrito, cor, `TJ` com kerning, glifo faltando → `CanApply = false`)

## Não fazer

- **Não gravar no arquivo PDF** (S12).
- Não implementar Reflow (S13) nem reconstrução (S14).
- Não chamar `FPDF_SaveAsCopy`.

## Commit

`git commit -m "S11: TextEngine nível 1 — Native Edit"`
