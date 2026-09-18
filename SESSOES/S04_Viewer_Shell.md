# S04 — Shell WPF e viewer de páginas

**Fase 1 · Tamanho: M · Depende de: S03 · Risco: médio**

## Objetivo

Abrir um PDF e ver as páginas de verdade: scroll contínuo, zoom, render assíncrono.
Primeira entrega que o usuário consegue usar.

## Atenção — herança da revisão S01–S03

1. **`PdfiumDocument.RenderPage` faz `lock (_sync)` em volta do render inteiro.**
   Com um único `IPdfDocument` compartilhado, renders paralelos enfileiram e a
   "rolagem fluida" não acontece. Decida já: (a) pool de 2–4 handles
   `FPDF_DOCUMENT` para o mesmo arquivo, com lock por handle; ou (b) fila serializada
   com cancelamento — e então meça com 200 páginas. Registre a escolha no relatório.
2. `SKBitmap` devolvido pelo render **não** é `Freeze`-ável: converta para
   `BitmapSource` e libere o `SKBitmap` imediatamente (ele é memória nativa).
3. Não altere o lock nem a assinatura de `IPdfDocument` sem dizer por quê.

## Tarefas

1. `MainWindow` com: barra de menu (Arquivo/Abrir/Sair), área central de visualização,
   barra de status (página X/Y, zoom, nome do arquivo).
2. `File > Open` → `OpenFileDialog` → `IPdfDocumentService.Open`.
3. Viewer:
   - `ItemsControl` com `VirtualizingStackPanel` (uma `Image` por página);
   - render **sob demanda e assíncrono**: só o visível + 2 de margem;
   - `CancellationToken` por página: rolar rápido cancela renders obsoletos;
   - cache LRU de bitmaps em memória (limitado, ex.: 40 páginas) e `WeakReference` para
     bitmaps fora da janela.
4. Zoom: `Fit Width`, `Fit Page`, 50/75/100/125/150/200% + `Ctrl+scroll`.
   Re-render com debounce de ~150 ms.
5. Conversão de `SKBitmap` → `BitmapSource` (WriteableBitmap, `Freeze()` para permitir
   uso fora da thread de UI).
6. Respeitar rotação da página (`/Rotate`) e `MediaBox` vs `CropBox`.

## Definição de pronto

- [ ] Abre PDF de 200+ páginas sem travar a UI (rolagem fluida)
- [ ] Zoom muda sem flicker e sem vazar memória (abrir/fechar 10 docs: memória estável)
- [ ] Páginas com rotação aparecem na orientação correta
- [ ] Render cancelado não gera exceção nem desenha página errada
- [ ] Build sem warnings novos

## Não fazer

- Sem miniaturas ainda (S05).
- Sem seleção de texto ou busca (S06).
- Sem edição.
- Não usar `RenderTargetBitmap` nem desenhar página a página de forma síncrona.

## Commit

`git commit -m "S04: viewer com render assíncrono, virtualização e zoom"`
