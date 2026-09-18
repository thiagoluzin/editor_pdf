# S06 — Seleção de texto e busca

**Fase 1 · Tamanho: M · Depende de: S05 · Risco: médio (coordenadas)**

## Objetivo

Selecionar texto com o mouse, copiar, e buscar no documento com destaque nos resultados.

## Tarefas

1. Extração de texto por página com **PdfPig** (`PDFStudio.Analysis`), gerando
   `WordBox` com texto + retângulo **em pontos PDF** (atenção: origem inferior-esquerda,
   eixo Y para cima).
2. Camada de conversão de coordenadas única e testada:
   `PdfPoint → Pixel` considerando escala, rotação da página e DPI.
   **Um único lugar no código faz isso** — nada de conversão espalhada.
3. Seleção com mouse: hit-test nos `WordBox`, highlight por palavra/linha,
   `Ctrl+C` copia o texto selecionado.
4. Busca:
   - índice SQLite FTS5 (`PDFStudio.Storage`) construído em background ao abrir;
   - caixa de busca na barra de ferramentas, com contagem "3 de 27";
   - `Enter` / `Shift+Enter` navega resultados; rola até a página e destaca.
5. Destaque (`highlight`) desenhado **sobre** o bitmap da página, alinhado com o texto.

## Definição de pronto

- [ ] Destaque de busca alinhado com o texto renderizado (erro < 2 px em 100% de zoom)
- [ ] Funciona em página com rotação 90°/180°/270°
- [ ] Busca em PDF de 300 páginas retorna em < 300 ms após indexação
- [ ] `Ctrl+C` copia o texto selecionado corretamente, incluindo quebras de linha
- [ ] Teste unitário de conversão de coordenadas (ida e volta)

## Não fazer

- Sem edição de texto.
- Sem OCR (S19) — busca só em PDF digital nesta sessão.
- Não usar `FPDFText_*` do PDFium agora (PdfPig é a fonte; manter uma só).

## Commit

`git commit -m "S06: seleção de texto, busca FTS5 e destaque"`
