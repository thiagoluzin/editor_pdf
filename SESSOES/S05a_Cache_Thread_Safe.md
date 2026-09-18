# S05a — `PageBitmapCache` thread-safe

**Fase 4/5 (visualizador) · Tamanho: P · Depende de: S04/S05 · Risco: baixo**
**Achado em 2026-09-18** (ver `PENDENCIAS.md`), fora de qualquer revisão: lendo o
**log do aplicativo** durante a verificação do instalador da S26.

## Objetivo

Parar a corrupção de estado em `PDFStudio.UI.Viewing.PageBitmapCache`, que é
mutado por até quatro renders concorrentes sem nenhuma sincronização.

## O defeito, medido

**28 ocorrências em quatro dias** de uso, sempre o mesmo frame:

```
System.InvalidOperationException: Operations that change non-concurrent
collections must have exclusive access.
   at System.Collections.Generic.Dictionary`2.set_Item(...)
   at PDFStudio.UI.Viewing.PageBitmapCache.Put(Int32, Double, BitmapSource)
        src/PDFStudio.UI/Viewing/PageBitmapCache.cs:85
   at PDFStudio.UI.Viewing.PdfViewerViewModel.RenderAsync(Int32)
        src/PDFStudio.UI/Viewing/PdfViewerViewModel.cs:3505
```

| log | ocorrências |
|---|---|
| `pdfstudio-20260914.log` | 14 |
| `pdfstudio-20260915.log` | 8 |
| `pdfstudio-20260916.log` | 5 |
| `pdfstudio-20260918.log` | 1 |

Mecanismo (lido no código):

- `PageBitmapCache` não tem lock nenhum: `_index` (`Dictionary`), `_lru`
  (`LinkedList`) e `_currentBytes` são mutados em `TryGet`/`Put`/`Clear`/`Trim`.
- `PdfViewerViewModel.MaxConcurrentRenders = 4` e o pump lança
  `_ = RenderAsync(page)` **fire-and-forget** (linha 3462).
- `RenderAsync` escreve no cache **depois** de `ConfigureAwait(false)` — thread do
  pool — e **antes** do `_dispatcher.InvokeAsync`. Só a tela é marshalada.
- `_cache.Clear()` no fechamento do documento corre com render em voo.

## Tarefas

1. Um lock privado em `PageBitmapCache` envolvendo `TryGet`, `Put`, `Clear` e as
   leituras de `Count`/`CurrentBytes`. `Trim` é privado e roda com o lock tomado.
2. Provar a corrida **antes** e a ausência dela **depois**, com um harness que
   martela a classe real de 4 threads (`artifacts/cache-race/`, não versionado).
3. Não mudar comportamento observável: mesma política de LRU, mesmo orçamento.

## Definição de pronto

- [ ] Harness reproduz a exceção na versão **sem** o lock (controle positivo: se
      ele não reproduzir, o harness não mede o que diz medir).
- [ ] Harness roda **sem** exceção na versão com o lock, e os invariantes do cache
      continuam valendo (`Count` == entradas vivas, `CurrentBytes` == soma real).
- [ ] `dotnetw build -warnaserror` 0/0 e suíte completa verde (sem regressão).
- [ ] `PENDENCIAS.md` atualizado; commit feito.

## Não fazer

- **Não** mover a classe para outro projeto nem criar projeto de teste novo: isso
  é mudança de arquitetura (§6.4 do contrato) e este achado não a autoriza.
- **Não** mexer no pump de render nem em `MaxConcurrentRenders`: o defeito é a
  falta de sincronização no cache, não a concorrência.
- **Não** "consertar" chamando `Put` no dispatcher — resolve este sítio e deixa a
  classe perigosa para o próximo chamador.

## Por que não há mutante nesta sessão

O harness de mutação exige código **coberto por teste**, e o projeto de teste é
`net10.0` enquanto `PDFStudio.UI` é `net10.0-windows` — a suíte não enxerga a
classe. A prova é o A/B do harness de corrida, não um mutante. Registrado para
não parecer esquecimento.

## Commit

`S05a: lock no PageBitmapCache (corrupcao de Dictionary por 4 renders)`
