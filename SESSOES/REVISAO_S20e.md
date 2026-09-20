# Revisão da S20e — Prever fora da thread da UI

**Modo rápido (§6b) · 2026-09-20 · uma rodada de verificação**
**Escopo:** o commit `a33da8d` (PreverAsync na sessão, fiação da VM, cancelamento) contra o código em disco.

## O que foi lido

- `ScannedEditSession.cs` (Prever, PreverAsync, AdotarCandidato, Aplicar, Desfazer, RecomporEstado, DescartarCandidatoInterno, Dispose — inteiro)
- `ScannedRegionPanelViewModel.cs` (PreverAsync, Aplicar, Desfazer, DescartarPrevia, FecharSessao — inteiro)
- Testes da sessão (`S20cSessaoTests`, 17)

## Achados

### R1 — guarda de adoção cego ao Prever sincrono: corrupção de decisão (real, corrigido)

A adoção do `PreverAsync` provava a corrida comparando só `_bitmapCorrente` —
mas o `Prever` **sincrono** troca o **candidato** sem tocar o corrente. Com um
`PreverAsync` em voo e um `Prever` (ou outro `PreverAsync` vencedor) na UI, o
vencido adotava **por último** na sessão: `TemCandidato`/`Aplicar` carregavam a
decisão da região **A** enquanto a tela mostrava a **B** — o Aplicar gravaria a
decisão da região da tela com o bitmap editado de outra. **Correção:** época da
sessão (`_epoca`) incrementada em todo mutador de bitmap/candidato
(`AdotarCandidato` — agora ponto **único** de instalação, também do Prever
sincrono —, `Aplicar`, `Desfazer`, `DescartarCandidato`, `Dispose`); a adoção
exige época intacta. Teste determinístico via costura one-shot
(`PosCopiaParaTeste`, `internal`): a primeira versão do teste, por `Task.Delay`,
**falhou intermitente e provou o próprio R1** — a lição ficou no comentário.

### R5 — a cópia do worker lia `_bitmapCorrente` dentro do `Task.Run` (real, corrigido)

O `Task.Run(() => Copiar(_bitmapCorrente), ct)` lia o campo **no worker**: um
`Aplicar` na UI (que dá `Dispose` no corrente) podia estourar no meio do
`DrawBitmap` — 0xC0000005, a família B03 (derruba o host). **Correção:** a
cópia é tomada **sincronamente**, na thread que chama; o worker não lê campo
nenhum da sessão. Custo: ~30–70 ms de cópia na UI — até 100× menos que o Edit
que saiu dela.

### Observação 1 — `Task.Run(..., ct)` não cancela o Edit em andamento

O `ct` como segundo argumento só evita *iniciar* o worker; o `Edit` roda até o
próximo `ct.ThrowIfCancellationRequested` interno (os passos pesados checam).
Cancelamento cooperativo correto; o `finally` da cópia cobre os caminhos.

### Observação 2 — fechar o painel durante o PreverAsync deixa a adoção morrer com a VM

`FecharSessao` dispara a sessão; o `PreverAsync` da VM adota ou recusa nele
sem NullReference (a guarda de época pega), mas a tela não é atualizada —
correto: não há tela.

## O que conferiu sem defeito

- **Cancelamento na VM:** token cancelado e renovado por Prever; adoção
  exclusiva pelo sequencial (só a última previsão pedida toca a tela).
- **Posse:** o candidato adotado é da sessão; a prévia vencida não é descartada
  pela VM (seria dupla posse) — o próximo ciclo da sessão cuida.
- **Sem regressão do R1 da S20c** (previews promovidos): o `AdotarCandidato`
  mantém o par de descartes.
- **Costura de teste** é `internal` + nula em produção (`InternalsVisibleTo` no
  molde da casa).

## Verificação

- Filtro `S20cSessao`: **17/17** (14 + 1 do R1 + 2 de corrida re-feitos com a
  costura).
- Build completo App: **0/0**; suíte inteira: **1423/1423**.
- Commit do R1+R5: `b9eb58f`; este doc + índices: commit próprio.

## Veredito

Aprovada **com correção aplicada**. A mecânica cópia→worker→adoção guardada é a
arquitetura certa para tirar o Edit da UI; os dois defeitos eram nas bordas do
guarda e na fronteira worker→sessão — exatamente onde corridas vivem.
