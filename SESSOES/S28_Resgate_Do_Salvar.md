# S28 — Resgate do Salvar: /ObjStm e xref stream normalizados pelo qpdf embarcado

**Fase 7 · Tamanho: P · Depende de: S12 (gravador), S26b (qpdf + `SuporteDeGravacao`) · Risco: médio**
**Estado: executada (2026-09-22) — build 0/0, S28 7/7, vizinhança 33/33, suíte completa 1459/1459 (1231 leves + 228 pesadas).**

## Por que esta sessão existe (o caso real)

O usuário abriu `MODELO_Laudo_Caracterizador.pdf` (Word moderno, com `/ObjStm` e
xref stream), editou e perdeu três salvamentos em 2026-09-21: o log registra três
`NotSupportedException: PDF com /ObjStm (objetos comprimidos)` em
`WriteAndReloadAsync` (17:05, 17:08, 17:09). A S26b já oferecia a cópia editável
na **abertura** — mas quem recusa a oferta (ou abre o arquivo por outro caminho)
so descobre o beco sem saída no primeiro Ctrl+S, com o trabalho já feito.

Medido nos PDFs do usuário em 2026-09-22:

| Arquivo | Estrutura | Consequência no app |
|---|---|---|
| `MODELO_Laudo_Caracterizador.pdf` | `/ObjStm` 1, `/Type/XRef` 1 | Salvar recusa (3× no log) |
| idem normalizado pelo qpdf (`--object-streams=disable`) | ambos **0**, `--show-npages` 1 | grava |
| `Laudo Caracterizador.pdf` (foto) | imagem Flate 1603×2289, **0** blocos de texto, `/Rotate 0` | não é caso de salvar: é caso de OCR (S20b/c) |

## O que foi entregue

| Onde | Conteúdo |
|---|---|
| `PDFStudio.Core/Editing/CopiaDeGravacao.cs` | `ICopiaDeGravacao`/`CopiaDeGravacaoPorQpdf` (copia normalizada no **temporário da sessão**, conferida por `SuporteDeGravacao.AvaliarArquivo`) e `GravadorComResgate.Aplicar(sourcePath, aplicar, copia?)` |
| `PDFStudio.App/ViewModels/MainViewModel.cs` | as duas gravações do `WriteAndReloadAsync` (texto/páginas e camada OCR) passam pelo resgate; orientação de página escaneada na barra de status |
| `tests/.../S28CopiaDeGravacaoTests.cs` | 7 testes, incluindo a prova ponta-a-ponta com o qpdf real |

### A decisão de segurança: por que os planos sobrevivem à renumeração do qpdf

Medido antes de implementar (a medição mudou o desenho): o
`--object-streams=disable` **RENUMERA os objetos** — o `/Contents 49 0 R` do
`real-02-word.pdf` virou `11 0 R` na cópia. Normalizar na hora do salvar
invalidaria qualquer plano que referenciasse número de objeto. Não referencia:

1. `SourceStreamId` é **estrutural** — `p0/c0` (página, ordem do stream em
   `/Contents`) ou `p0/c0/Fm1` (nome do recurso no dicionário da página) —
   construído pelo `ContentStreamWalker` (`$"p{_pageIndex}/c{i}"`).
2. O `IncrementalPatchWriter` **resolve os números de objeto dos bytes que
   recebe**, na hora de gravar (`ResolveTarget` → `ResolvePageObjectNumber` →
   `/Pages`/`/Kids` e dicionários). Nada vem do arquivo da análise.

O que o patch precisa preservado — ordem das páginas e bytes decodificados dos
content streams — o qpdf preserva. A prova disso é o teste ponta-a-ponta: o
mesmo objeto de plano (modelo analisado no comprimido) grava na cópia
normalizada, e o texto editado sai legível pelo PdfPig.

### Recusas resgatáveis × não resgatáveis

O filtro do resgate é a **mesma medida** da abertura
(`SuporteDeGravacao.TemCopiaEditavel`): `/ObjStm`, xref stream e `/Linearized`
são resgatados; **criptografado e assinado não** — criptografia tem o fluxo de
senha da S25 e tirar assinatura em silêncio seria decisão de segurança. Recusa
não resgatável (ou exceção que nem é recusa) sobe intacta. Quando o resgate
também falha, a mensagem carrega as duas coisas: a recusa original **e** o
motivo do preparo (teste `ResgateQueFalha_...`).

### Temporário, e não ao lado do original

A cópia da S26b nasce ao lado do original **porque vira o documento da sessão**
(Ctrl+S grava nela). Esta aqui é insumo de uma gravação: o arquivo que o usuário
vê no fim é o `outputPath` que ele pediu; a cópia no temporário
(`%TEMP%\PDFStudioLocal\gravacao\{nome}-{hash}-normalizado.pdf`) pode ser
sobrescrita pela próxima gravação do mesmo arquivo.

### A segunda face do caso real (foto), e o que foi feito por ela

`Laudo Caracterizador.pdf` não é caso de salvar — é caso de **OCR**:
0 blocos de texto, 1 imagem cobrindo a página, classificação `RequiresOcr` no
log de abertura. O fluxo já existe (S20b/c: botão OCR → painel de regiões →
preview 400% → aplicar → salvar), mas o log de 2026-09-22 mostra a sessão
fechada 2 min depois da abertura, sem OCR — e a barra de status não dizia o que
fazer. Entregue: quando a página corrente pede OCR, a barra passa a orientar os
**dois** caminhos — rodar o OCR para editar o texto existente, ou armar
"Inserir texto" e arrastar a caixa num espaço livre (S11d funciona em página
escaneada; `PlanInsertion` não consulta obstáculos por desenho). O aviso some
sozinho depois do salvar (o reanálise vê a camada pesquisável).

## Armadilhas da sessão

1. **Renumeração do qpdf invalidaria planos com número de objeto** — medida
   antes (`49 0 R` → `11 0 R`); o desenho só foi fechado quando confirmado que
   ids e resolução são estruturais. Um `Apply` que usasse número de objeto do
   arquivo original quebraria aqui **em silêncio** (gravaria em outro lugar).
2. **Exit code 0 do qpdf não prova nada** — a cópia é reconferida pela medida
   do gravador (mesma lição da S26b: "copia que ainda não grava é pior que
   nenhuma"); reprovada, é apagada do temporário.
3. **Exceção de leitura não vira recusa resgatável** — `ERecusaResgatavel`
   devolve falso em IO/UnauthorizedAccess; o resgate é opcional e não pode
   mascarar falha de disco.
4. **`doc lipo` do falso** (higiene de teste): um `QpdfFalso` disponível por
   padrão faria o teste "qpdf ausente" passar por vacuidade — o falso tem
   parâmetro `disponivel` e o teste o usa.

## O que esta sessão NÃO fez

- **Não normaliza na abertura nem na hora da edição** — a cópia da S26b
  continua sendo a via preferida (o usuário escolhe); o resgate é a rede de
  baixo. Os dois usam o mesmo qpdf e a mesma medida.
- **Não mexeu no gravador** (`IncrementalPatchWriter`) — zero linhas; o resgate
  é orquestração no consumidor (armadilha 8 da S20c: nenhum segundo caminho de
  gravação).
- **Não resolve `/Rotate` na edição de escaneado** (recusa da S20a permanece) —
  o laudo da foto tem `/Rotate 0`, então o fluxo OCR/edição serve para ele.
- **Instalador em máquina limpa** continua pendente da S26.

## Definição de pronto

- [x] Salvar em PDF com `/ObjStm` grava (prova ponta-a-ponta com qpdf real; original byte-intacto)
- [x] Recusa não resgatável (criptografado) sobe intacta, sem chamar o qpdf
- [x] Resgate que falha carrega recusa original + motivo do preparo
- [x] Cópia no temporário, reconferida, apagada quando reprovada
- [x] Barra de status orienta OCR/inserção em página escaneada
- [x] Build `-warnaserror` 0/0; suíte completa 1459/1459
