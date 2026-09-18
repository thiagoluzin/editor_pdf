# Revisão — S01, S02 e S03

Data: 2026-09-14 · Revisor: engenheiro (esta janela)
Commits: `7e1f97d` (S01) · `4b90c8c` (S02) · `ab2b70e` (S03) · `e0213ac` (relatório)

## Veredito

**APROVADO COM RESSALVAS.** Pode seguir para S04, desde que a R1 seja tratada
dentro da própria S04 e as R2–R3 entrem como pendência registrada.

O que foi verificado de fato (não por leitura de relatório):

| Item | Evidência encontrada |
|---|---|
| SDK 10 instalado | `dotnet --list-sdks` → 10.0.401 |
| Build compilou | DLLs em `src/*/bin/Release/net10.0/` |
| Testes rodaram | 3 PNGs em `artifacts/smoke/` (09:47); 14 asserts = 14 testes do arquivo |
| App abriu e logou | `AppData\Local\PDFStudioLocal\logs\pdfstudio-20260914.log` (09:33) |
| Contrato §2 (não salvar) | nenhum `FPDF_Save*` declarado; `IPdfDocument` sem método de escrita |
| Versões fixadas | `native/pdfium/VERSION.txt` (chromium/8044, BSD-3) e `native/qpdf/VERSION.txt` (12.4.1, Apache-2.0) |
| Licenças registradas | `DEPENDENCIAS.md` com 15 entradas, versão + licença + sessão |
| TFMs | App e UI `net10.0-windows`; demais `net10.0` |
| Solution | `.slnx` com os 7 projetos (6 src + 1 teste) |
| Exceções tipadas | `PdfPassword/Corrupted/UnsupportedException` em Core, sem dependência externa |
| Senha | `sample-04` sem senha → `PdfPasswordException`; com senha → abre |

**Build e testes reproduzidos pelo revisor** (com o helper de ambiente):

```
dotnetw build -c Release -warnaserror  ->  Compilação com êxito. 0 Aviso(s)  0 Erro(s)
dotnetw test                           ->  Aprovado: 14, Com falha: 0, Total: 14
```

O build falhava nesta janela porque o shell não herda `APPDATA`/`PROGRAMDATA` e o
NuGet aborta com `Value cannot be null (path1)` — comprovado ser ambiente (um
`classlib` novo falha igual). **Correção permanente:** criei `tools/env-win.sh`
(versionado) que completa as variáveis e fornece `dotnetw`. Está documentado no
CONTRATO §3b para as próximas janelas não perderem tempo com isso.

## Ressalvas

### R1 — Bloqueante para S04: lock por documento serializa o render

`PdfiumDocument.RenderPage` faz `lock (_sync)` em volta de todo o render, e o viewer
da S04 vai renderizar várias páginas em paralelo. Com um único `IPdfDocument`
compartilhado, os renders enfileiram e o requisito "rolagem fluida" não acontece.

Decisão a tomar **dentro da S04** (não deixar para depois):

- abrir um handle `FPDF_DOCUMENT` por worker (pool de 2–4) e manter o lock por handle; ou
- assumir render serializado com fila + cancelamento, e medir se aguenta 200 páginas.

Já anotei isso no arquivo da S04.

### R2 — Teste de render é fraco (não prova que desenhou)

`RenderizarPagina1_DeveGerarPngNaoVazio` só confere `Length > 0`. Uma página toda
branca passa. Acrescentar:

- razão de pixels não-brancos > limiar (ex.: > 0,1%);
- loop de 100 renders com `using` conferindo que a memória não cresce (S04 vai
  renderizar milhares de páginas — vazamento aqui aparece lá).

### R2b — Alpha type do Skia

`RenderPage` cria o bitmap com `SKAlphaType.Premul`, mas o PDFium escreve BGRA
**não**-premultiplicado. Como o fundo é preenchido de branco e o conteúdo é opaco,
não aparece agora — mas em PDF com transparência a cor sai errada. Avaliar
`SKAlphaType.Unpremul` e incluir um PDF com transparência no corpus.

### R2c — Falha silenciosa se o Skia não alocar

Se `bitmap.GetPixels()` retornar `IntPtr.Zero`, o `FPDFBitmap_CreateEx` cria o buffer
dele e o render vai para lugar nenhum: bitmap em branco, sem erro. Conferir
`GetPixels() != IntPtr.Zero` antes de chamar.

### R3 — Higiene: limpar `tools/_*` — **RESOLVIDO**

`_env-win.sh`, `_exit.txt`, `_kf.py`, `_ver.py` e `_fetch-native.log` eram lixo da janela
de execução: apagados. O relatório foi movido para `docs/relatorios/S01-S03.md`
(com `git mv`, preservando histórico). `tools/` agora só tem `build.ps1`,
`env-win.sh`, `fetch-native.ps1` e `make-sample-pdfs.ps1`.

### R4 — Desvio leve do contrato (aceito)

`TreatWarningsAsErrors` foi ligado para **todos** os projetos; a S02 previa excluir
`PDFStudio.App`. Mais rigoroso é melhor; manter. Se a S04 aparecer um warning
inevitável de XAML, corrigir no `Directory.Build.props`, nunca com `#pragma` solto.

### R5 — Desvio leve (aceito)

`.slnx` em vez de `.sln`. É o padrão do SDK 10 e o `build.ps1` foi ajustado. Manter.

### R6 — Dívida a registrar

`FPDF_DestroyLibrary` nunca é chamado (a biblioteca vive pelo processo). Aceitável
num app desktop; registrar em `PENDENCIAS.md`.

### R7 — Ação do usuário antes da S07 (importante)

O corpus tem só 4 PDFs sintéticos (Helvetica, WinAnsi, sem subset, sem `Identity-H`).
A S07 (PdfAnalyzer) validada só neles **não prova nada** sobre PDF real. Colocar em
`tests/corpus/pdf/` antes de abrir a janela da S07:

- 1 PDF do Word, 1 do Excel, 1 impresso pelo Chrome;
- 1 boleto/nota fiscal de ERP;
- 1 scan e 1 foto de celular;
- 1 com tabela; 1 com subset de fonte; 1 assinado; 1 PDF/A.

O `README.md` do corpus já lista tudo.

## Pontos positivos que merecem registro

- O executante **documentou a armadilha do ambiente** em vez de fingir que o build passou.
- `fetch-native.ps1` não depende de `tar.exe`/7-Zip e valida tamanho mínimo do download
  ("página de erro" de 1 KB não passa como binário).
- Erros do PDFium mapeados para exceções de domínio em Core — a fronteira está limpa.
- `IPdfDocument` não expõe gravação: a arquitetura está protegida contra si mesma.
