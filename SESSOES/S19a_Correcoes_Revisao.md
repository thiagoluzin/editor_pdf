# S19a — Correções da revisão S19

**Fase 5 · Tamanho: P · Depende de: S19 · Risco: baixo**

## Objetivo

Fechar o que dá para fechar da revisão `SESSOES/REVISAO_S19.md`. Das seis
ressalvas, **uma está bloqueada** e é a mais grave — o R1 não pode ser executado
com o corpus que existe (ver abaixo). O que esta sessão entrega é a **R2**, que é
uma guarda de contrato, mais as correções de documentação.

> **A R1 está bloqueada, e o motivo é medido.** A revisão propôs rodar o OCR no
> `hard-11-scan-com-camada-ocr.pdf` para medir a confiança num "scan de verdade".
> **A proposta estava errada e foi verificada antes de executar.** O `hard-11`
> não tem texto na imagem: `tools/make-hard-samples.ps1` (linhas 592-602) gera
> uma imagem de **8×8 pixels** com o padrão `0xE0 + (($i * 7) % 0x20)` — um
> xadrez cinza de "papel com ruído leve", 64 bytes. O único texto **visível** da
> página é um rodapé de **8 pt** (`Digitalizado em 14/09/2026`); o resto é a
> camada `Tr 3` **invisível** que a própria amostra existe para representar.
> Rodar OCR nele devolveria, na melhor das hipóteses, o rodapé — não mede
> acurácia de nada. **O corpus não tem nenhum arquivo que sirva de entrada para
> OCR**: os quatro `real-*` são digitais (a S14b mediu: **zero** imagens) e os
> `hard-*` são sintéticos. Registrado em `BLOQUEIOS.md`; a correção depende de o
> usuário fornecer um scan real ou uma foto de documento.

## Tarefas

1. **R2 — guarda de rede** (novo
   `tests/unit/PDFStudio.Tests.Unit/Contract/ContractSemRedeTests.cs`):
   varredura de `src/**/*.cs` recusando API de rede. O contrato §5 proíbe
   "qualquer chamada de rede" no núcleo, e hoje **nada verifica isso** — a
   revisão provou por `grep` manual, que não sobrevive à próxima janela.
   - Tokens recusados: `HttpClient`, `System.Net.`, `WebRequest`, `WebClient`,
     `new Socket`, `TcpClient`, `Dns.GetHost`.
   - **Controle positivo obrigatório**: asserção de que a varredura **viu** os
     arquivos (contagem mínima). Sem isso, um glob quebrado passa por vacuidade —
     é o defeito que o projeto já pagou caro duas vezes (S14c, S20).
   - A varredura exclui `bin/` e `obj/` e reusa `LargePdfFactory.FindRepoRoot()`.
2. **R3 — redação do DoD da S19**: a linha "Caixas alinhadas com o texto na
   imagem (erro < 3 px)" descreve um erro de **borda**; o que foi medido é
   **centro a centro** mais cobertura da tinta. Correção de documentação
   (a única categoria que a revisão pode editar).
3. **R1 — registrar o bloqueio** em `SESSOES/BLOQUEIOS.md`, com a medição do
   `hard-11` e o que exatamente o usuário precisa fornecer.
4. **Documentação**: `REVISAO_S19.md` (a proposta do §7.1 estava errada — não
   deixar um mapa que mente), `PENDENCIAS.md` (a entrada do R1 ganha o bloqueio),
   `INDICE.md` e `MAPA_ESTADO.md`.

## Definição de pronto

- [ ] `dotnetw build -c Release -warnaserror` → 0 avisos, 0 erros
- [ ] `dotnetw test` → tudo verde, incluindo o teste novo
- [ ] O teste **tem dente**: acrescentar um `using System.Net.Http;` a um arquivo
      de `src/` deixa o teste vermelho (verificado e revertido)
- [ ] O controle positivo funciona: a varredura reporta os arquivos que leu, e um
      caminho errado de raiz faz o teste **falhar** em vez de passar vazio
- [ ] `BLOQUEIOS.md` registra a R1 com a medição do `hard-11` e o pedido ao usuário
- [ ] `REVISAO_S19.md` §7.1 corrigido (não propor o `hard-11`)
- [ ] `PENDENCIAS.md`, `MAPA_ESTADO.md` e `INDICE.md` atualizados
- [ ] `git status` limpo e commit feito

## Não fazer

- **Não** corrigir código da S19 (nem `RapidOcrEngine`, nem `TextDetector`, nem
  `SearchableTextLayerBuilder`): nenhuma ressalva apontou defeito de correção.
- **Não** gerar uma amostra sintética nova para tapar o buraco do R1. Seria
  circular: o defeito do R1 é exatamente que a fixture é escrita pelo autor.
- **Não** mexer em `MAPA_ESTADO.md` para "consertar" o CRLF — é decisão de
  política do repositório (`.gitattributes`), não desta sessão.
- **Não** alterar asserção de teste nenhum para fazer algo passar.
- Não adicionar dependências.

## O que fica de fora (e por quê)

| Ressalva | Situação | Por quê |
|---|---|---|
| **R1** (ALTO) | **bloqueada** | o corpus não tem scan real; depende do usuário |
| **R2** (MÉDIO) | **entregue** | guarda de rede |
| **R3** (MÉDIO) | **entregue** | documentação |
| **R4** (BAIXO) | decisão do usuário | `.gitattributes` é política do repositório |
| **R5** (BAIXO) | não resolvível aqui | exige reconstruir o commit `036cd79` para recontar 957 × 958 |
| **R6** (BAIXO) | decisão do usuário | versionar `artifacts/mut/` |

## Commit

`git commit -m "S19a: correcoes da revisao S19 — guarda de rede e bloqueio do R1"`
