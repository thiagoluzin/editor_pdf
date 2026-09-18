# Revisão — S04, S05 e S06

Data: 2026-09-14 · Revisor: engenheiro (esta janela)
Commit: `90f19e5` (único, com as três sessões)
Relatório da execução: `docs/relatorios/S04-S06.md`

## Veredito

**APROVADO COM RESSALVAS.** Pode seguir para S07. Fique de olho na R1a (gate global do PDFium) — é a única que pode virar problema de UX antes da S07 terminar.

## O que eu conferi

| Item | Resultado |
|---|---|
| Build `-c Release -warnaserror` | **0 avisos, 0 erros** (rodei agora) |
| Testes | **79/79 verdes** em 16 s |
| R1 da revisão anterior | **resolvida com medição** (`PageRenderService`) |
| R2b (Unpremul) | aplicado |
| R2c (GetPixels ==0) | aplicado |
| `async void` | nenhum |
| Injeção SQL na busca | parametrizada |
| `FPDF_Save*` declarado | nenhum |
| DEPENDENCIAS.md | PdfPig 0.1.16, Microsoft.Data.Sqlite 10.0.0 |
| Evidência visual | `S06-busca-rot90.png` — destaque alinhado em página rotacionada |

O `HighlightAlignmentTests` é o teste que mais me impressionou nesta onda: ele
mede **densidade de tinta** dentro da caixa prevista e compara com a tinta média
da página. Não é auto-indulgente — se a rotação/zoom estiverem errados por alguns
pixels, a caixa cai no branco e a densidade despenca. 100% das palavras sobre
tinta em 0/90/180/270.

## Ressalvas

### R1a — gate global do PDFium vai virar gargalo (S04)

A decisão de R1 (filha + gate global) é correta, mas o mesmo gate serializa
**também** as miniaturas e qualquer outro render. Em PDF de 500 páginas:
~120 miniaturas competem com a primeira página visível do viewer.

Onde decidir: S05a (miniaturas dedicada) ou no início da S07. Solução barata:
fila com prioridade (viewer > thumbnails) ou thread dedicada de miniaturas que
segura o gate em momentos de ociosidade. Medir quando abrir a S07.

### R1b — índice de busca **não** compete com render ✓

Positivo: a indexação usa PdfPig (parser puro C#), não PDFium. Indexação em
background não bloqueia render nem é bloqueada.

### R2 — ThumbnailDiskCache cresce sem teto

Append-only com índice em memória (republicação sobrescreve). Sem teto/compactação.
Re-renderizar miniaturas com largura diferente faz o `.pack` crescer. Aceitável
para uso pessoal; chave de cache incluindo `targetWidth` impede duplicação.

### R3 — Microsoft.Data.Sqlite 10.0.0 com NU1903 suprimido

Vulnerabilidade conhecida no `SQLitePCLRaw.lib.e_sqlite3`. Suprimida só no csproj
do Storage com justificativa. Acompanhar quando subir versão.

### R4 — S04/S05/S06 num único commit (desvio do contrato)

Justificado no relatório (compartilham classes; 3 commits quebrariam o build).
Aceito desta vez. **Lição**: S04/S05/S06 deveriam ter sido **uma única sessão**
("viewer + miniaturas + busca"). Para ondas futuras, só dividir em fronteiras
que compilam sozinhas.

### R5 — PDFs com senha não indexam hoje

Pendência legítima para a S25 (segurança). Anotado pela execução; ok.

### R6 — Largura da palavra no destaque ≈ `letter.Width`

Caixa cobre uns 3 pt a mais à direita do glifo real. Em entrelinha apertada pode
encostar na próxima palavra. Aceitável; melhorar se virar reclamação.

## Próximos passos, na sua mão

1. **Antes da S07** — popular `tests/corpus/pdf/` com PDFs reais (Word, Excel,
   Chrome, ERP, scan, foto, tabela, subset, assinado, PDF/A). Sem isso o
   `PdfAnalyzer` da S07 é validado só contra 4 PDFs sintéticos.
2. **S07** — abrir normalmente; durante ela, medir o impacto da R1a com o corpus
   real.
3. Quando me chamar para revisar a S07, me lembre de verificar se a R1a virou
   problema concreto (latência > 200 ms na primeira rolagem de PDF grande).

## Positivos que valem destaque

- `PageGeometry` virou realmente a única classe que conhece a fórmula de rotação
  (era recomendação da revisão, está cumprida).
- Teste empírico de alinhamento (densidade de tinta), não auto-indulgente.
- Medição antes da decisão (gate vs pool, append vs one-file-per-page).
- Relatório honesto sobre o desvio do contrato e a justificativa.