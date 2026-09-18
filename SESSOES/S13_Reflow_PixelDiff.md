# S13 — Reflow (nível 2) e verificação por pixel diff

**Fase 3 · Tamanho: G · Depende de: S12 · Risco: ALTO**

## Objetivo

Quando o texto novo não cabe, recompor **só aquele bloco** sem quebrar o resto da página.
E criar o teste automático que prova que o resto não mudou.

## Tarefas

1. `LayoutEngine.Reflow(TextObject, string newText)`:
   - calcular largura disponível, `glyph advance`, kerning, quebra de linha,
     alinhamento, altura, baseline, entrelinhas;
   - reduzir tamanho de fonte só se necessário e até um limite (ex.: 80% do original),
     registrando a redução no `EditPlan`;
   - nunca invadir caixas de objetos vizinhos — se invadir, recusar (`CanApply = false`)
     e sugerir edição manual.
2. Detecção de colisão com os objetos da página antes de aplicar.
3. **Verificação por pixel diff** (`tests/integration`):
   - render da página original vs. render após edição;
   - comparar apenas a **região editada** (deve mudar) e o **resto** (deve ser
     praticamente idêntico: < 0,5% de pixels diferentes fora da região);
   - falhar o teste se o resto mudar — esse é o nosso "não quebrar nada".
4. Rodar o pixel diff em todo o corpus digital como teste de regressão.
5. Mostrar na UI, após salvar, um selo: "Verificado: resto da página inalterado".

## Armadilhas que derrubam um reflow ingênuo

Largura de glifo, quebra de linha e diff de pixels são os três lugares onde o
reflow "bobo" gera regressões caras. O que a especificação original não
cobria:

1. **Largura ≠ FontSize × n.** `hard-06` no corpus já prova: kerning (TJ),
   `Tz` (escala horizontal), `Ts` (rise), ligaduras, swashes, `font-stretch`
   e fontes variáveis mudam o advance. Quem medir por `fontSize * count`
   erra a quebra antes mesmo de começar.
2. **Quebra por espaço vs quebra por glifo é diferente por idioma.** Em
   CJK/Japonês/Coreano a quebra é por caractere; em RTL (árabe, hebraico) a
   direção inverte; tailandês não quebra entre sílabas. O reflow tem que
   respeitar a classe de escrita do texto — não tratar tudo como latim.
3. **Justificado distribui espaço extra entre palavras**, alterando o advance
   efetivo de cada uma. Reflow de bloco justificado não pode usar a largura
   nominal dos glifos: tem que medir com o `wordSpacing` aplicado.
4. **Reduzir fonte em loop até caber esconde limites.** O limite "80% do
   original" é um **mínimo** — abaixo dele o texto fica ilegível e ainda
   assim pode não caber. Atingiu o limite: parar e recusar, não continuar
   encolhendo.
5. **Reflow parcial que falha no meio** (ex.: 3 linhas quebradas, 4ª não cabe)
   deixa o documento em estado inconsistente. Padrão: medir tudo primeiro
   (`CanApply` sem efeito colateral), só aplicar se passar; rollback do que
   já foi aplicado, se houver.
6. **Colisão por retângulo não basta.** Kerning e glifos com serifas podem
   avançar além do `BoundingBox`. A colisão tem que considerar o path dos
   glifos do novo texto contra os retângulos dos vizinhos.
7. **Subglifo ausente = reflow impossível.** Se a fonte não tem o glifo
   necessário (subset sem a letra, ou CID sem ToUnicode), medir e quebrar
   vai silenciosamente usar `.notdef`. Detectar **antes** do Apply e recusar
   com mensagem útil ("fonte não tem o glifo 'ç'"); nunca devolver texto
   corrompido.
8. **Pixel diff por contagem binária não funciona.** Anti-aliasing produz
   diferença de 1-2 px de canal nos limites de glifo, mesmo quando nada
   mudou. Comparar por **desvio de canal somado por região**, com tolerância
   calibrada no corpus de referência (medir em `hard-06` e similares sem
   edição: qual é o "diff zero"?).
9. **Determinismo do render.** PDFium é determinístico com os mesmos
   parâmetros? Medir antes de confiar no pixel diff: renderizar o mesmo
   PDF duas vezes e medir o diff; se for > 0,1% sem edição, o diff de
   regressão precisa de tolerância maior e o teste vira mentiroso.
10. **GPU vs CPU.** PDFium usa GPU quando disponível. Trocar GPU↔CPU
    pode dar diff grande por causa de anti-aliasing. Fixar modo (CPU) para
    teste de regressão.
11. **Corpos com imagens vizinhas.** Imagem rasterizada re-renderizada pode
    dar diff mesmo sem mudança. Tolerância maior em regiões com imagem.
12. **Render em DPI diferente.** Pixel diff só faz sentido com mesmo DPI e
    mesma posição de origem. Padronizar: render em 144 DPI, origem (0,0).
13. **Não mexer no golden file para o diff passar.** Documente isso no teste:
    se o diff falhar, é bug do reflow, não do golden.
14. **Só reflow do bloco, nunca da página inteira.** Invasão de outro bloco
    é recusa (`CanApply = false`), não ajuste empurrando vizinhos.
15. **Reflow dentro de Form XObject.** O texto pode estar dentro de um
    XObject (caso `hard-01`). Reflow tem que respeitar a hierarquia: ou
    recursa, ou recusa com mensagem específica.

## Definição de pronto — complemento (além dos itens abaixo)

- [ ] `Thiago` → `Thiago Aparecido` reflow dentro do mesmo bloco, sem invadir
      o próximo, em PDF com Helvetica regular
- [ ] Reflow de texto com `Tz` aplicado (do `hard-06`) usa a largura efetiva,
      não a nominal
- [ ] Reflow em texto sem o glifo necessário: recusa com mensagem, **nunca**
      grava `.notdef`
- [ ] Reduzir 20% não cabe: reflow recusa, não encolhe além do mínimo
- [ ] Pixel diff: mesmo PDF renderizado 2× dá diff < 0,1%; com edição só na
      região alvo, resto da página fica dentro dessa tolerância
- [ ] Reflow de texto em Form XObject: ou recursa corretamente, ou recusa
      identificando o XObject
- [ ] Modo de render do teste fixado em CPU + 144 DPI + origem (0,0), documentado

## Definição de pronto

- [ ] `Thiago Luzin` → `Thiago Aparecido Luzin` recompõe sem sobrepor vizinhos
- [ ] Bloco com 3 linhas vira 4 sem deslocar o resto da página
- [ ] Pixel diff: região editada muda, resto < 0,5% de diferença, em todo o corpus
- [ ] QuandoNão couber nem reduzindo: recusa com mensagem clara (não destrói)
- [ ] Testes de colisão com 5 cenários

## Não fazer

- Não reflow de página inteira (só do bloco).
- Não implementar nível 3 (S14).
- Não alterar golden files para o diff passar — se falhar, é bug.

## Commit

`git commit -m "S13: Reflow nível 2 e verificação por pixel diff"`
