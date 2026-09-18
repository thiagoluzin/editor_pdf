# S14 — Reconstrução de fonte (nível 3)

**Fase 3 · Tamanho: M · Depende de: S13 · Risco: médio**

## Objetivo

Permitir digitar caracteres que não existem no subset embutido do PDF.

## Tarefas

1. `IFontResolver.Resolve(FontInfo, char[] needed)`:
   - fonte original instalada no sistema → usa ela;
   - senão equivalente métrica (mesma família / métricas próximas);
   - senão família tipograficamente compatível (serif/sans/mono, largura similar);
   - senão fallback genérico.
   Sempre registrar `FontSubstitution { Original, Used, Reason }` no `EditPlan`.
2. Detectar glifos ausentes **antes** de aplicar (comparando `needed` com o subset).
3. Embutir a nova fonte (ou novo subset) no patch incremental, como recurso novo.
   Se não for possível embutir (licença da fonte): avisar explicitamente que o texto
   pode não aparecer igual em outro computador.
4. Avisar na UI quando houver substituição (ícone + tooltip), e bloquear silenciosamente
   nunca.
5. `EditCapability = REBUILT` com confiança reportada.

## Armadilhas da reconstrução de fonte

1. **Substituir fonte muda a largura do glifo — e isso reflui o resto da linha.**
   Se a candidata não tiver as mesmas larguras, todas as posições seguintes
   (`Td`/`TJ`) ficam erradas. Duas saídas: recalcular as posições restantes
   (entra na S13) ou recusar a edição. "Escolher uma fonte parecida" e não mexer
   no resto da linha é o erro que produz texto sobreposto.
2. **Não existe "adicionar um glifo" a um subset embutido.** O subset tem
   `CIDToGIDMap`, array `W` e CMap próprios. A única saída correta é **fonte
   nova como recurso novo**. Editar a fonte existente quebra todos os outros
   usos dela no documento.
3. **Ler `fsType` do `OS/2` da fonte embutida antes de re-embutir.** `fsType`
   = 2 (restrito) ou 4 (preview & print) **proíbe** a re-embutida. Não é
   "avisar": é recusar. Também checar o bit `Editable` (bit 3) do
   `/FontDescriptor /Flags`.
4. **O nome da fonte mente.** `/BaseFont /ABCDEE+ArialMT` é Arial por convenção,
   mas o subset pode ter sido re-embutido com outro nome (e "Arial" instalada
   hoje ≠ a Arial que gerou o PDF). Não confiar no nome: comparar **métricas
   medidas** (largura de 'n', altura-x, avanço de 'o') com a candidata.
5. **`char` não é glifo.** O .NET trabalha em UTF-16; a fonte trabalha em GID
   via cmap. 'ç' pode ser `U+00E7` (precomposto) ou `c` + cedilha (composto).
   **Normalizar para NFC** antes de procurar e comparar por **GID**, não por
   caractere. Um caractere pode ter glifo e o vizinho não.
6. **CIDFontType0 (CFF) é mais caro que TrueType.** Embutir CFF novo exige
   subset CFF. Preferir TTF/OTF simples quando houver escolha.
7. **O recurso novo vai para quem desenha o texto.** Se o texto editado está
   dentro de um Form XObject, a fonte nova entra no `/Resources` **do XObject**,
   não no da página. Se a página está em `ObjStm`, criar recurso novo (não
   editar o comprimido).
8. **A substituição não pode contaminar o texto não editado.** O contrato de
   fidelidade vale: a fonte nova atende **só o texto novo**; o resto do
   documento mantém a fonte original. Trocar a fonte da linha inteira é uma
   decisão do usuário (S11b), não um efeito colateral daqui.
9. **Pixel diff tem que ser medido na região do texto novo**, não na página
   toda — senão a mudança esperada "passa" como se fosse fidelidade.
10. **Sem candidata adequada: recusar com mensagem clara.** Nunca digitar com
    glifo faltando — o resultado é `.notdef` (quadrado vazio) ou o caractere
    simplesmente não aparece, e o usuário descobre depois de salvar.
11. **`Tz` (escala horizontal), `Tc` e `Tw` interagem com a largura da fonte
    substituta.** A largura final é `advance × Tz/100 + Tc (+ Tw se espaço)`.
    Medir com a mesma fórmula da S13.
12. **Registrar a substituição de forma reprodutível** no `EditPlan`: nome,
    versão, origem (sistema/arquivo), métricas medidas e o motivo da escolha.
    Sem isso, reabrir o documento e editar de novo pode escolher outra fonte e
    o resultado muda entre sessões.

## Definição de pronto

- [ ] Digitar "ç" em PDF cujo subset não tem "ç" funciona e o caractere aparece
- [ ] A substituição é registrada e visível na UI
- [ ] O PDF salvo abre em outro leitor mostrando o caractere (teste com Chrome/Edge)
- [ ] Fonte não embutível: aviso claro, sem corromper o arquivo
- [ ] Pixel diff continua passando para as regiões não editadas

## Definição de pronto — complemento

- [ ] `fsType` restrito (2 ou 4) → **recusa**, não aviso
- [ ] Teste com 'ç' precomposto (U+00E7) e com 'c' + cedilha composta → mesmo
      resultado
- [ ] Teste em que a candidata tem largura diferente: as posições seguintes da
      linha são recalculadas (ou a edição é recusada) — e o teste prova qual dos
      dois aconteceu
- [ ] Fonte do texto **não editado** no mesmo bloco permanece a original
      (verificar no PDF salvo, não no render)
- [ ] Texto editado dentro de Form XObject: a fonte nova está no `/Resources` do
      XObject
- [ ] Pixel diff medido **na região do texto novo** (não na página toda)
- [ ] Substituição registrada com métricas medidas; repetir a mesma edição duas
      vezes escolhe a **mesma** fonte
- [ ] Nenhum `.notdef` no PDF salvo (procurar GID 0 nos caracteres digitados)

## Não fazer

- Não gerar subset com `fontTools` em runtime (só ferramenta de dev).
- Não baixar fontes da internet.
- Não reconstruir texto que é vetor (S20).

## Commit

`git commit -m "S14: reconstrução de fonte nível 3"`
