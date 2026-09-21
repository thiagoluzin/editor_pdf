# Privacidade — PDFStudioLocal

**O aplicativo é local. Isso é uma afirmação verificável, não uma intenção.**

## O que o PDFStudioLocal faz com os seus arquivos

Nada sai da máquina. Todo documento que você abre é copiado para uma pasta de
trabalho em `%LOCALAPPDATA%\PDFStudioLocal\workspace` e editado ali. O arquivo
original **nunca é reescrito**: o editor grava por atualização incremental, e
cada alteração é anexada ao PDF — o que permite voltar atrás sem depender de
nenhum serviço externo.

## O que o aplicativo **não** faz

| Afirmação | Como está garantido |
|---|---|
| **Sem internet** | Nenhuma operação abre conexão. Não há uma única URL no código do instalador (`installer/setup.iss`) nem no aplicativo. |
| **Sem nuvem** | Os documentos ficam em `%LOCALAPPDATA%\PDFStudioLocal\workspace`. Não há sincronização, não há pasta vigiada por serviço de nuvem, não há atalho de nuvem criado na instalação. |
| **Sem upload** | Nenhum trecho do código envia bytes do documento para fora do processo. |
| **Sem telemetria** | Não há SDK de métricas, não há contador de uso, não há relatório de erro remoto. Os logs (Serilog) vão **somente para arquivo**, em `%LOCALAPPDATA%\PDFStudioLocal\logs`. |
| **Sem conta** | Não há login, não há cadastro, não há licença online. O aplicativo não pede e-mail em lugar nenhum. |
| **Sem serviço em background** | A instalação não cria serviço do Windows, nem tarefa agendada, nem entrada de inicialização. |
| **Sem auto-update silencioso** | Não há verificador de atualização. Uma versão nova exige que você instale. |

## Instalação

- **Onde:** `%LOCALAPPDATA%\Programs\PDFStudioLocal` — instalação **por usuário**,
  sem privilégio de administrador (`PrivilegesRequired=lowest`). O instalador
  **não oferece escolha de modo de instalação** (nenhum
  `PrivilegesRequiredOverridesAllowed`): ele nunca eleva e nunca pede UAC — nem
  no assistente, nem em `/VERYSILENT`. Medido em 2026-09-21 no log do próprio
  setup: `User privileges: None`, `Administrative install mode: No`,
  `Install mode root key: HKEY_CURRENT_USER`.
- **O que grava fora da pasta:** nada. Nenhuma chave de registro de execução
  automática, nenhuma associação forçada de arquivo.
- **O que vem junto:** os binários nativos (`native\`: pdfium para renderizar,
  qpdf para operações de arquivo) e os modelos de OCR (`models\`, ~14 MB).

  Os modelos vão **juntos de propósito**: baixá-los no primeiro uso faria o
  aplicativo depender da internet exatamente no momento em que você mais
  confiaria que ele é local. Reconhecimento de texto funciona com a rede
  desligada.

## Desinstalação

Desinstalar remove a pasta do aplicativo. Os seus dados ficam em
`%LOCALAPPDATA%\PDFStudioLocal` (documentos em edição, logs e preferências) e
**não são apagados automaticamente** — apagar trabalho do usuário junto com o
programa seria pior que deixá-lo lá. Para remover tudo, apague essa pasta
manualmente depois de desinstalar.

## Como verificar

O DoD da S26 pede verificação, não promessa:

1. Instale e **desligue a internet**. Abra o aplicativo, abra um PDF, rode OCR,
   comprima, exporte. Tudo funciona.
2. Monitore a rede (firewall ou monitor de processo) durante o uso: **nenhuma
   requisição**.
3. Procure no código: `grep -rn "HttpClient\|WebRequest\|WebClient" src/` **não
   retorna nada**. O `grep` por `http://` acha exatamente duas ocorrências, em
   `PDFStudio.Office` — e são **namespaces XML do OOXML**
   (`schemas.openxmlformats.org/...`), identificadores de schema que nunca são
   resolvidos pela rede. Nenhuma delas é um endereço buscado.

## Escopo desta afirmação

Vale para o aplicativo e para o instalador produzidos por este repositório.
Componentes de terceiros embutidos (pdfium, qpdf, RapidOCR/ONNX Runtime) são
usados **localmente** e não são alterados para se comunicar com a rede. As
licenças deles estão em `DEPENDENCIAS.md`.
