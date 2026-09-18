# S01 — Ambiente e repositório

**Fase 0 · Tamanho: P · Depende de: — · Risco: baixo**

## Objetivo

Deixar a máquina capaz de compilar .NET 10 e criar o repositório com a estrutura de
pastas e o script de obtenção dos binários nativos. **Nenhum código de produto ainda.**

## Tarefas

1. Instalar o .NET 10 SDK:
   `winget install Microsoft.DotNet.SDK.10` (ou baixar do site da Microsoft).
   Confirmar com `dotnet --list-sdks` mostrando `10.0.x`.
   Se o winget não estiver disponível: registrar em `BLOQUEIOS.md` com o link e parar.
2. Em `D:\editor_pdf`: `git init` e criar `.gitignore` contendo no mínimo:
   `bin/`, `obj/`, `.vs/`, `native/`, `models/`, `workspace/`, `artifacts/`, `*.user`.
3. Criar a estrutura:
   ```
   PDFStudioLocal/src
   PDFStudioLocal/native/pdfium
   PDFStudioLocal/native/qpdf
   PDFStudioLocal/models/ocr
   PDFStudioLocal/models/layout
   PDFStudioLocal/models/tables
   PDFStudioLocal/tests/unit
   PDFStudioLocal/tests/integration
   PDFStudioLocal/tests/golden
   PDFStudioLocal/tests/corpus/pdf
   PDFStudioLocal/tools
   PDFStudioLocal/installer
   ```
4. Criar `PDFStudioLocal/tools/fetch-native.ps1` que:
   - baixa `pdfium.dll` (win-x64) de `bblanchon/pdfium-binaries` para `native/pdfium/`;
   - baixa o qpdf (build Windows oficial) para `native/qpdf/`;
   - imprime as versões obtidas e **não** falha silenciosamente.
   Se a rede bloquear: registrar em `BLOQUEIOS.md` e deixar instrução manual
   (o usuário baixa e coloca os arquivos nas pastas acima).
5. Registrar versões e licenças em `D:\editor_pdf\DEPENDENCIAS.md`.
6. Criar `D:\editor_pdf\SESSOES\PENDENCIAS.md` (vazio, com cabeçalho) se não existir.

## Definição de pronto

- [ ] `dotnet --list-sdks` mostra SDK 10.0.x
- [ ] `git status` funciona e `.gitignore` está no lugar
- [ ] Todas as pastas acima existem
- [ ] `tools/fetch-native.ps1` existe e documenta origem + versão de cada binário
- [ ] `DEPENDENCIAS.md` atualizado com as versões baixadas (ou bloqueio registrado)

## Não fazer

- Não criar projetos/.sln ainda (isso é S02).
- Não baixar modelos de OCR ainda (isso é S19).
- Não criar corpus de PDFs ainda (isso é S03).

## Commit

`git commit -m "S01: ambiente .NET 10, repositório e estrutura de pastas"`
