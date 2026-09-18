# S03 — PDFium nativo: P/Invoke e render

**Fase 0 · Tamanho: M · Depende de: S02 · Risco: médio (é a primeira dependência nativa)**

## Objetivo

Carregar `pdfium.dll`, abrir um PDF e renderizar páginas para bitmap.
**Sem UI, sem edição.** Só provar que a cadeia nativa funciona e isolar o risco.

## Tarefas

1. Garantir `native/pdfium/pdfium.dll` (S01 baixou; se não, registrar bloqueio e parar).
2. `PDFStudio.Rendering`:
   - `Native/PdfiumNative.cs`: `[DllImport]` para `FPDF_InitLibrary`, `FPDF_DestroyLibrary`,
     `FPDF_LoadDocument`, `FPDF_GetPageCount`, `FPDF_LoadPage`, `FPDF_GetPageWidthF`,
     `FPDF_GetPageHeightF`, `FPDFBitmap_CreateEx`, `FPDFBitmap_FillRect`,
     `FPDF_RenderPageBitmap`, `FPDFBitmap_Destroy`, `FPDF_ClosePage`, `FPDF_CloseDocument`,
     `FPDF_GetLastError`.
   - Usar `NativeLibrary.SetDllImportResolver` para resolver o caminho de `native/`.
   - **Nunca** declarar `FPDF_SaveAsCopy` / `FPDF_SaveWithVersion` (contrato §2).
   - Mapear `FPDF_GetLastError` para exceções tipadas:
     `PdfPasswordException`, `PdfCorruptedException`, `PdfUnsupportedException`.
3. `IPdfDocumentService.Open(string path, string? password)` → `IPdfDocument`
   com `PageCount`, `GetPageSize(i)` (em pontos PDF) e
   `RenderPage(i, double scale, CancellationToken)` → `SKBitmap` (SkiaSharp).
4. `IPdfDocument` é `IDisposable`; guard de inicialização única da biblioteca (thread-safe).
5. **Corpus de teste inicial**: se `tests/corpus/pdf` estiver vazio, gerar 3 PDFs mínimos
   determinísticos via script em `tools/make-sample-pdfs.ps1` (PDFs escritos à mão:
   1 página de texto, 1 com 3 páginas, 1 com rotação 90°). Também pedir ao usuário para
   colocar ali 5–10 PDFs reais (Word, Chrome, scanner) — anotar isso no relatório.
6. Teste de fumaça (`tests/unit/Rendering`): abrir cada PDF do corpus, imprimir contagem
   de páginas e salvar PNG da página 1 em `artifacts/smoke/`.

## Definição de pronto

- [ ] `pdfium.dll` carrega sem `DllNotFoundException`
- [ ] Contagem de páginas correta para todo o corpus
- [ ] 3+ PNGs gerados e **visualmente corretos** (texto legível, orientação certa)
- [ ] PDF com senha lança `PdfPasswordException` (não crash)
- [ ] Sem vazamento: abrir/fechar 50 documentos não cresce memória sem controle

## Não fazer

- Nenhuma janela WPF além do teste.
- Nenhuma edição, nenhum save.
- Não usar a API de texto do PDFium ainda (isso é S06).

## Commit

`git commit -m "S03: PDFium P/Invoke, render de página e smoke test"`
