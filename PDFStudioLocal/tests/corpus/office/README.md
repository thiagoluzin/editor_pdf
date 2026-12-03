# Corpus Office (S16a)

Amostras de verdade para o conversor Office → PDF (`LibreOfficeConverter`).
**Não** são geradas em tempo de teste: o conversor é justamente quem está sob
teste, e um fixture produzido por ele não provaria nada. As dez amostras têm conteúdo conhecido e são lidas do corpus durante os testes.

| Arquivo | O que exercita |
|---|---|
| `nota.docx` | texto simples (Writer) — filtro `writer_pdf_Export` |
| `tabela.xlsx` | planilha com cabeçalho e números (Calc) — `calc_pdf_Export` |
| `slide.pptx` | apresentação de 1 slide (Impress) — `impress_pdf_Export` |

Os arquivos `nota.doc`, `nota.odt` e `nota.rtf` preservam o conteúdo de `nota.docx`. Os arquivos `tabela.xls` e `tabela.ods` derivam de `tabela.xlsx`. As apresentações `slide.ppt` e `slide.odp` derivam de `slide.pptx`. Essas sete conversões foram geradas com o LibreOffice privado antes dos testes.

## Como foram gerados

Pelo próprio LibreOffice, a partir de fontes mínimas — o conversor escolhe o
filtro **pelo tipo do documento**, então cada um exercita um caminho diferente
do LibreOffice:

```bash
SOFFICE="/c/Program Files/LibreOffice/program/soffice.exe"

# DOCX <- texto simples
printf 'Nota fiscal S16a\nValor total: R$ 500,00\n' > nota.txt
"$SOFFICE" --headless --convert-to docx --outdir out nota.txt

# XLSX <- CSV
printf 'Produto,Quantidade,Preco\nCaneta,10,2.50\nCaderno,3,19.90\n' > tabela.csv
"$SOFFICE" --headless --convert-to xlsx --outdir out tabela.csv

# PPTX <- apresentação em XML plano (.fodp)
"$SOFFICE" --headless --convert-to pptx --outdir out slide.fodp
```

O `.fodp` de origem é um XML plano de uma página com uma caixa de texto
("Teste S16a") — o formato plano é lido nativamente pelo LibreOffice e evita ter
de montar um `.odp` (que é um zip).

## Procedência

Gerados em 2026-09-17 com o LibreOffice instalado em
`C:\Program Files\LibreOffice\program\soffice.exe`. Os três são OOXML válidos
(`[Content_Types].xml` com os mimetypes corretos de wordprocessingml,
spreadsheetml e presentationml) — o teste `S16aConversorTests` confere isso
antes de converter, para um fixture corrompido falhar como fixture e não como
conversor.

A origem ser o próprio LibreOffice é aceitável de propósito: o que a S16a testa
é a **invocação** (localizar o `soffice.exe`, perfil privado, timeout, matar o
processo), não a capacidade do LibreOffice de ler OOXML. Arquivos gerados por
ele são OOXML comum, aceitos por qualquer leitor.
