# Checklist — verificação do instalador em máquina limpa (S26, DoD final)

**Última trava de entrega do plano.** O que JÁ está provado (não repetir aqui):
o app publicado via `dotnet publish` + cópia de `native/` e `models/` abre e
funciona fora do `bin/` (pdfium renderiza, qpdf grava — medido em 2026-09-18);
`publish.ps1` parseia no PowerShell 5.1 pós-S26a; `setup.iss` é estático e
limpo (sem rede, sem `[Registry]`, sem `[Run]`). O que este checklist FECHA:
a compilação pelo **ISCC** e a instalação/execução numa **máquina limpa**.

## 0. O que levar (máquina de build)

- [ ] Este repositório (commit ≥ `bad24fd`) com `native/` e `models/` presentes
      (`native/pdfium/pdfium.dll`, `native/qpdf/qpdf.exe`,
      `models/{ocr,layout,tables}` — precondições do `publish.ps1`).
- [ ] **Inno Setup 6** instalado (o `ISCC.exe` é o único elo que falta no build).
      Download manual — o instalador do Inno não valida nada sobre o nosso app.
- [ ] Pendrive/pasta com o `PDFStudioLocal-Setup.exe` gerado + o hash SHA-256 dele.
- [ ] Um PDF de teste real (de preferência um scan) para abrir na máquina limpa.

## 1. Gerar o instalador (máquina de build)

- [ ] `powershell -ExecutionPolicy Bypass -File tools/publish.ps1` — deve terminar
      com `pronto: artifacts/publish`. **Não** usar `pwsh` (não existe aqui; o
      script é 5.1-compatível pós-S26a).
- [ ] Conferir a contagem: **~489 arquivos / ~374 MB** (470 do publish + nativos
      + modelos; se der mais, suspeitar da aninhada `native/native` — a
      idempotência corrigida na S26a impede, mas é o sintoma clássico).
- [ ] Conferir o layout que os resolvedores exigem:
      `artifacts/publish/native/pdfium/pdfium.dll`,
      `artifacts/publish/native/qpdf/qpdf.exe`,
      `artifacts/publish/models/ocr/...` (caminho relativo, NÃO aninhado).
- [ ] `ISCC.exe installer/setup.iss` — deve gerar
      `artifacts/installer/PDFStudioLocal-Setup.exe` (lzma2/max: demora, é normal).
- [ ] Anotar tamanho do instalador e **SHA-256** (comparar depois com a cópia).

## 2. Máquina limpa (a verificação em si)

Condição: Windows **sem** .NET SDK, **sem** Inno Setup, **sem** VC++ redist
instalado por você, sem nada deste projeto. Anotar a versão do Windows.

### 2.1 Antes de instalar (a parte de privacidade — o DoD pede medida)

- [ ] Desligar o Wi-Fi/cabo OU ligar o monitor de rede (Task Manager → Desempenho
      → Ethernet, ou Resource Monitor → Rede). DoD: **nenhuma requisição de rede
      detectada** — do instalador e do app.
- [ ] Capturar o estado: `C:\Users\<usuário>\AppData\Local` (lista de pastas) e
      `HKCU\Software` (lista de chaves) — para conferir o que a instalação criou.

### 2.2 Instalação

- [ ] Verificar o hash do instalador copiado (igual ao anotado no passo 1).
- [ ] Rodar o `PDFStudioLocal-Setup.exe` como usuário normal (sem admin).
- [ ] **Duas formas válidas** (o `/VERYSILENT` foi consertado em 2026-09-21:
      `PrivilegesRequiredOverridesAllowed=dialog` saiu do `setup.iss` — era ela
      que fazia o setup parar no diálogo de escolha de modo e reiniciar elevado,
      sem instalar nada).
      **Assistente:** exercita o que se quer ver (ícone, idioma, tarefas).
      **Silencioso:** `/VERYSILENT /NORESTART /LOG=%TEMP%\pdfstudio-inst.log` —
      medido em ~20 s, exit code 0, sem UAC.
- [ ] O que **prova** a instalação silenciosa (não é "não apareceu janela"):
      `exit code 0` **e** no log do setup `User privileges: None` +
      `Administrative install mode: No` + `Installation process succeeded.`
      **e** os arquivos do destino **idênticos ao `artifacts\publish`** (hash).
      Truque barato que não mente: apagar `PDFStudio.App.dll` e mais um do
      destino antes de instalar — se voltarem com o hash do publish, o setup
      escreveu de verdade.
- [ ] Conferir no assistente: idioma único pt-BR (sem tela de idioma — ShowLanguageDialog=no),
      destino padrão `{localappdata}\Programs\PDFStudioLocal`,
      tarefa "atalho na área de trabalho" **desmarcada por padrão** (Flags: unchecked).
- [ ] Concluir SEM que o app abra sozinho (o `[Run]` é vazio de propósito).
- [ ] Conferir o que mudou: só `{localappdata}\Programs\PDFStudioLocal` + grupo
      no Menu Iniciar + (se marcado) atalho no desktop. **Nenhuma chave nova** em
      `HKCU\Software` além do desinstalador; nada em `HKLM` que não seja o
      padrão do Inno.
- [ ] **Nada em `HKLM`**: não deve existir
      `HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\{B4F2A1C8-6D3E-4A57-9C21-5E8D7F0A1B62}_is1`
      — o setup é `PrivilegesRequired=lowest` e escreve **só** em `HKCU`. Se
      aparecer, houve instalação elevada (o modo de falha antigo) e ela precisa
      de admin para sair; ver a entrada S26 do `PENDENCIAS.md`.

### 2.3 O app abre e funciona (offline, máquina sem SDK)

- [ ] Abrir o app pelo Menu Iniciar. Deve abrir sem instalar nada mais
      (self-contained: não depende de runtime .NET instalado).
- [ ] Com a rede AINDA desligada, abrir o PDF de teste: renderiza (pdfium)?
- [ ] Abrir a página de OCR e rodar em uma página: a camada pesquisável aparece?
      (os modelos em `models/ocr` vão junto no instalador — é o que se está provando).
- [ ] Comprimir uma cópia do PDF (qpdf): grava e reabre?
- [ ] Buscar um texto dentro do PDF (camada pesquisável).
- [ ] Editar região numa página escaneada (S20c): Prever → Aplicar → Salvar.
- [ ] Monitor de rede durante TUDO: nenhum byte enviado/recebido pelo app.
- [ ] Abrir e fechar 2× seguidas (workspace/logs criados em local próprio, sem erro).

### 2.4 Desinstalação

- [ ] Desinstalar pelo Painel de Controle/Configurações ("Desinstalar PDFStudioLocal").
- [ ] Conferir: a pasta `{localappdata}\Programs\PDFStudioLocal` some
      (`[UninstallDelete]` com filesandordirs), o grupo do Menu Iniciar some,
      nenhum resíduo em `HKCU\Software` além do esperado.
- [ ] Nota honesta: os arquivos de usuário criados pelo app (workspace/logs,
      PDFs salvos pelo usuário) PODEM ficar — a promessa do `setup.iss` é
      "remove a pasta e só"; decidir se isso está ok e registrar.

## 3. Registrar o resultado

- [ ] Versão do Windows da máquina limpa, tamanho/hash do instalador, contagem
      de arquivos, e cada caixa acima como [x] com o valor medido (ou a falha).
- [ ] Atualizar `SESSOES/PENDENCIAS.md` (entrada "S26 — verificação em máquina
      limpa") e o `MAPA_ESTADO.md` — a dívida de entrega fecha com este registro.
- [ ] Se algo falhar: registrar o passo exato, a mensagem, e NÃO consertar por
      cima da evidência — abrir a sessão de correção com o fato medido.

## Armadilhas JÁ MEDIDAS (para não perder tempo na máquina limpa)

1. **O assistente do Inno NÃO é uma janela `#32770`.** A classe é **`TWizardForm`**
   e a janela pertence a um **processo filho** (`PDFStudioLocal-Setup.tmp`), não ao
   `PDFStudioLocal-Setup.exe` que se lança — procurar por `#32770` ou pelo `pid`
   do processo lançado devolve "janela não apareceu" com o assistente na tela.
   Medido com `EnumWindows` + `AutomationElement.FromHandle`.
2. **Processos do assistente ficam elevados.** Quando o setup reinicia elevado,
   `taskkill /F` responde **"Acesso negado"** e o UIA do assistente só enxerga a
   janela de topo (0 botões, 0 textos — UIPI). Ou seja: um assistente aberto e
   esquecido **trava as tentativas seguintes** (o setup novo sai com código 2
   porque já existe instância) e só o usuário o fecha.
3. **O `+` do carregador é o `.tmp`.** O `PDFStudioLocal-Setup.exe` extrai e
   relança; o que se vê na barra de tarefas é o `.tmp`.

## Riscos conhecidos a observar (não são defeitos comprovados)

1. **`models/ocr` é grande no instalador** — se o lzma2/max estourar a paciência,
   registrar o tempo de build; não trocar compressão sem medir.
2. **SmartScreen/Defender** pode marcar o instalador não-assinado ("Windows
   protegeu o computador") — é o custo de não ter certificado de código; medir
   e registrar (decisão de publicação, não do DoD).
3. **OCR na máquina limpa** é o teste mais rico: modelo, Tesseract nativo e
   pdfium juntos fora do ambiente de desenvolvimento.
