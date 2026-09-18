# Instalação — PDFStudio Local

Este documento cobre o que **não** vem embutido no instalador do PDFStudio e por
isso depende de um passo na sua máquina.

Hoje é um item só: o **LibreOffice**, usado para juntar arquivos do Office
(DOCX, XLSX, PPTX) em um PDF.

---

## Sumário

- [O que funciona sem instalar nada](#o-que-funciona-sem-instalar-nada)
- [LibreOffice (Office → PDF)](#libreoffice-office--pdf)
  - [1. Baixar e instalar](#1-baixar-e-instalar)
  - [2. Conferir que o PDFStudio achou](#2-conferir-que-o-pdfstudio-achou)
  - [3. Se ele não achar](#3-se-ele-não-achar)
- [Perguntas](#perguntas)

---

## O que funciona sem instalar nada

| Função | Precisa de algo externo? |
|---|---|
| Abrir, ler, anotar, assinar, exportar PDF | não |
| Juntar **PDF**, **imagem** (JPG/PNG/WEBP/TIFF/BMP) e **TXT** em um PDF | não |
| Dividir, girar, extrair, comprimir, proteger | não |
| Exportar PDF → DOCX/XLSX/PPTX | não |
| **Juntar DOCX / XLSX / PPTX em um PDF** | **sim — LibreOffice** |

O LibreOffice é **opcional**: sem ele o PDFStudio continua funcionando inteiro,
e a única diferença é que os arquivos do Office não entram no merge. O relatório
mostra exatamente quais ficaram de fora e por quê — nunca é um erro silencioso.

---

## LibreOffice (Office → PDF)

### 1. Baixar e instalar

1. Acesse <https://www.libreoffice.org/download/download-libreoffice/>.
2. Baixe a versão **64-bit** para Windows.
3. Rode o instalador. Pode aceitar todas as opções padrão — inclusive o
   "Typical". **Não** é preciso marcar nada especial.

> **Não há instalação silenciosa feita pelo PDFStudio.** O LibreOffice é um
> programa de terceiros, com licença própria (MPL-2.0), e a decisão de instalá-lo
> é sua. O PDFStudio **não** baixa nada pela internet, em nenhum momento.

### 2. Conferir que o PDFStudio achou

O PDFStudio procura o `soffice.exe` nesta ordem, e usa o primeiro que existir:

1. a variável de ambiente `PDFSTUDIO_SOFFICE_PATH` (veja abaixo);
2. o registro do Windows, em
   `HKEY_LOCAL_MACHINE\SOFTWARE\LibreOffice\UNO\InstallPath`
   — é onde o instalador do LibreOffice escreve, então continua certo mesmo se
   você instalou numa pasta fora do padrão;
3. `C:\Program Files\LibreOffice\program\soffice.exe`;
4. `C:\Program Files (x86)\LibreOffice\program\soffice.exe`;
5. o `PATH` do sistema.

Para conferir **sem depender do PDFStudio**, abra um terminal e rode:

```bat
"C:\Program Files\LibreOffice\program\soffice.bin" --version
```

A saída é uma linha como:

```
LibreOffice 26.8.0.3 bce0998afefdbc355585ca324285661a2170ba77
```

> **Cuidado: é `soffice.bin`, não `soffice.exe`.** O `.exe` é um lançador de
> subsistema gráfico e **não imprime nada** quando perguntado a versão. Se você
> rodar `soffice.exe --version` e não sair nada, o programa está instalado e
> funcionando — foi o comando que perguntou ao arquivo errado.

### 3. Se ele não achar

O jeito mais simples é apontar o caminho na mão:

```bat
setx PDFSTUDIO_SOFFICE_PATH "C:\Program Files\LibreOffice\program\soffice.exe"
```

Depois **feche e abra o PDFStudio de novo** — a variável só vale para processos
iniciados depois dela.

Isso também serve para uma instalação **portátil** do LibreOffice: descompacte em
qualquer pasta e aponte a variável para o `soffice.exe` dela.

---

## Perguntas

### O merge falhou dizendo "não convertido: o LibreOffice não está instalado"

É exatamente o caso descrito acima. O resto do lote **foi** gerado — abra o PDF
de saída e confira: só o que dependia do Office ficou de fora, e o relatório
lista cada um deles com o motivo.

### A primeira conversão demorou quase um minuto

Esperado. Medido nesta máquina: a **primeira** execução do LibreOffice na vida
da instalação levou **66 s** (inicialização de sistema); depois disso, cada
conversão fica em **7 a 8 s**. O teto de espera do PDFStudio é de **5 minutos**,
justamente para a primeira conversão não estourar.

Se uma conversão passar do teto, o processo do LibreOffice é **encerrado
inteiro** (a árvore de processos, não só o lançador) e aquele arquivo é marcado
como não convertido. O lote continua com os demais.

### Isso manda meus documentos para a internet?

Não. A conversão roda **em subprocesso, na sua máquina, offline**: o PDFStudio
monta o comando, espera e lê o arquivo que o LibreOffice gravou numa pasta
temporária. Nenhum endereço de rede entra na linha de comando (há teste que
confere isso), e nenhuma chamada de rede é feita em nenhuma das etapas.

### Por que o LibreOffice e não um conversor escrito aqui?

Escrever um leitor de OOXML com fidelidade suficiente é **outro produto**. O
LibreOffice já lê DOCX, XLSX e PPTX — e escolhe o filtro pelo tipo do documento
(`writer_pdf_Export`, `calc_pdf_Export`, `impress_pdf_Export`), o que é melhor do
que qualquer escolha nossa.

### E a licença? Isso contamina o PDFStudio?

Não. O LibreOffice é **MPL-2.0** e roda **fora** do processo, como o qpdf: não há
linkagem, não há biblioteca embutida e nenhum código do LibreOffice é copiado
para dentro do PDFStudio. É o mesmo desenho usado para o qpdf (Apache-2.0).
O registro completo está em `DEPENDENCIAS.md`.

### Quais formatos funcionam?

**DOCX, XLSX e PPTX** — os três que foram validados com arquivos reais.

Os formatos antigos (`.doc`, `.xls`, `.ppt`), ODT e RTF **não** são tentados:
a mesma infraestrutura os cobriria, mas "o LibreOffice provavelmente abre" não é
medição. Eles aparecem no relatório como não convertidos, com motivo, em vez de
entrarem no PDF de qualquer jeito.
