# S03a — Correções da revisão S01–S03

**Fase 0 · Tamanho: P · Depende de: S03 · Risco: baixo**

## Objetivo

Fechar as três ressalvas de código apontadas na revisão (`SESSOES/REVISAO_S01-S03.md`).
Nada de feature nova — só endurecer o que já existe.

> Não inclui a R1 (lock do render). Aquela é decisão de arquitetura e pertence à S04.

## Tarefas

1. **R2 — provar que o render desenhou algo** (`tests/unit/.../Rendering/PdfiumSmokeTests.cs`):
   - em `RenderizarPagina1_DeveGerarPngNaoVazio`, contar pixels não-brancos no
     `SKBitmap` e exigir uma razão mínima (ex.: > 0,1% dos pixels);
   - novo teste: 100 renders com `using` do bitmap, conferindo crescimento de memória
     abaixo de um limite (a S04 vai renderizar milhares de páginas).
2. **R2b — alpha type**: trocar `SKAlphaType.Premul` por `SKAlphaType.Unpremul`
   em `PdfiumDocument.RenderPage`, já que o PDFium escreve BGRA **não**-premultiplicado.
   Comentar o porquê na linha. Se houver motivo técnico para manter `Premul`,
   documente-o e me avise — mas então inclua um PDF com transparência no corpus.
3. **R2c — falha silenciosa**: antes de `FPDFBitmap_CreateEx`, conferir
   `bitmap.GetPixels() != IntPtr.Zero`; lançar `PdfUnsupportedException` se for zero
   (hoje o PDFium aloca o buffer dele e o bitmap sai em branco sem erro).
4. **R6**: registrar em `SESSOES/PENDENCIAS.md` que `FPDF_DestroyLibrary` não é
   chamado (biblioteca vive pelo processo).

## Definição de pronto

- [ ] `dotnetw build -c Release -warnaserror` → 0 avisos, 0 erros
- [ ] `dotnetw test` → todos passando, incluindo os 2 novos
- [ ] O teste de pixel não-branco **falha** se você renderizar uma página em branco
      de propósito (provar que o teste tem dente)
- [ ] `PENDENCIAS.md` atualizado

## Não fazer

- Não mexer no lock de `PdfiumDocument` (é a R1, decisão da S04).
- Não alterar a assinatura de `IPdfDocument`.
- Não adicionar dependências.

## Commit

`git commit -m "S03a: correcoes da revisao — alpha type, teste de render e falha silenciosa"`
