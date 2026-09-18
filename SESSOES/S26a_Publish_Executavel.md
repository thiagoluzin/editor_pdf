# S26a — `publish.ps1` executável e idempotente

**Fase 7 (empacotamento) · Tamanho: P · Depende de: S26 · Risco: baixo**
**Achado em 2026-09-18** na verificação estática do instalador (ver
`PENDENCIAS.md`, seção "S26 — verificação em máquina limpa").

## Objetivo

O passo que produz a entrada do `ISCC` (`artifacts/publish`) não executa nesta
máquina. Consertar isso — e só isso.

## O defeito, medido

O cabeçalho do script diz `Uso: pwsh tools/publish.ps1`. **Não há `pwsh`** — a
máquina tem apenas Windows PowerShell **5.1** (26100.9444). O caminho alternativo
morre no **parser**, antes de executar uma linha:

```
throw "esperado '$from' ? rode tools/fetch-native.ps1 antes de publicar."
Token 'rode' inesperado na expressão ou instrução.
```

Causa: o arquivo é **UTF-8 sem BOM** e o 5.1 lê como ANSI. Os bytes não-ASCII
estão nas linhas 1, 7, 8, 14 (comentários) e **42 (dentro de uma string** — é a
que quebra o terminador). Os vizinhos mostram que a compatibilidade é deliberada:
`build.ps1` e `fetch-native.ps1` têm **0** bytes > 127; `publish.ps1` tem 14 e
`make-hard-samples.ps1` tem 97.

## Tarefas

1. Tornar `tools/publish.ps1` **100% ASCII**, alinhando com `build.ps1`.
2. Medir a **segunda execução**: `Copy-Item -Path <dir> -Destination <destino>`
   com o destino **já existente** copia o diretório **para dentro** dele, o que
   aninharia `native/native` e dobraria 30 MB a cada publicação. Medir antes de
   afirmar; se acontecer, consertar (o objetivo é o script **funcionar**, e um
   script que degrada o pacote a cada uso não funciona).

## Definição de pronto

- [ ] `powershell -File tools\publish.ps1` roda **sem erro de parser**, exit 0.
- [ ] O layout sai completo: `PDFStudio.App.exe`, `native/pdfium/pdfium.dll`,
      `native/qpdf/qpdf.exe`, `models/{ocr,layout,tables}`.
- [ ] A **segunda** execução produz o mesmo layout (mesma contagem de arquivos) —
      sem `native/native`.
- [ ] `git diff` do script mostra só a mudança de bytes (nenhuma lógica nova
      além do necessário para a idempotência).

## Não fazer

- **Não** mexer no `setup.iss`: ele está correto e o bloqueio dele é outro.
- **Não** tentar instalar Inno Setup nem `pwsh` — o DoD do instalador continua
  não fechável (máquina limpa), e este não é o lugar.
- **Não** mudar **o que** é publicado (self-contained, `native/`, `models/`).

## Escopo de verificação

Nenhum arquivo C# muda, então build e suíte não são afetados; ainda assim a suíte
roda no fim, para registrar que a árvore está verde. Não há mutante: o alvo é um
script de empacotamento, e o que se mede é a **execução** dele.

## Commit

`S26a: publish.ps1 100% ASCII (roda no PowerShell 5.1) e idempotente`
