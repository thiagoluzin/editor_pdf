# S20a — Correção da revisão S20: página com `/Rotate`

**Fase 6 · Tamanho: P · Depende de: S20 · Risco: médio**

## Objetivo

Fechar a **R1** da revisão (`SESSOES/REVISAO_S20.md`): numa página com `/Rotate`
o planejador **aceita** a edição (a dimensão confere) e a gravação escreve a
fotografia inteira **girada**. Nada de feature nova — o que esta sessão entrega é
o **portão que falta**, com o motivo na mão.

> **Decisão de escopo (registrada de propósito).** O *tratamento completo* —
> levar a região do espaço exibido para o espaço do XObject, girar as amostras na
> gravação e reposicionar a camada pesquisável — é **feature**, não correção: ele
> passa a aceitar uma classe de documento que hoje é recusada, mexe na API pública
> da S19 (`SearchableTextLayerLine` não tem como representar texto girado; a
> camada precisaria de `Tm`) e não cabe num P. Esta sessão faz o caminho barato e
> **seguro** que a própria pendência recomenda — recusar — e o resto fica
> registrado em `PENDENCIAS.md`. Recusar é estritamente melhor que hoje: hoje o
> arquivo do usuário é corrompido em silêncio.

## O que a revisão mediu (não repetir a sonda)

Sonda descartável, gravando o **próprio bitmap renderizado** de volta como
XObject, sem editar nada:

| Caso | Bitmap renderizado | Planejador | Gravação identidade |
|---|---|---|---|
| retangular, `/Rotate 0` | 600×800 | aceita | **100,00 % idêntico** (controle) |
| retangular, `/Rotate 90` | 800×600 | **recusa** (dimensão trocada) | não grava |
| retangular, `/Rotate 180` | 600×800 | **aceita** | **100,00 % igual ao giro de 180°** |
| quadrada, `/Rotate 0` | 600×600 | aceita | **100,00 % idêntico** (controle) |
| quadrada, `/Rotate 90` | 600×600 | **aceita** | **100,00 % igual ao giro de 90°** |

O prefixo do arquivo continuou byte-idêntico nos cinco casos: **não é defeito do
gravador incremental**, é do espaço de coordenadas. O bitmap do PDFium é a
**vista exibida** (rotação aplicada); o XObject está no espaço do **conteúdo**.

Medido também nesta janela (sonda `%TEMP%\s20rot\ctm`), para o portão sair de
número e não de suposição:

- `ImageObject.Ctm` **não** carrega o `/Rotate`: é `[300 0 0 400 0 0]` nos cinco
  casos (o comentário do campo diz que carrega — está errado, ver `PENDENCIAS`).
- `ImageObject.BoundingBox` **carrega**: `300×400` com `/Rotate 0`/`180` e
  `400×300` com `/Rotate 90`. Como `180` dá a **mesma caixa** que `0`, nenhum
  par de caixas do `ImageObject` distingue 180 de 0 — é exatamente por isso que o
  portão por dimensão deixa o caso mais grave passar.
- `PageModel.Rotation` traz o valor certo (90 e 180 conferidos). É **de lá** que
  a rotação tem de entrar no planejador.

## Tarefas

1. **Portão no planejador** (`src/PDFStudio.ScannedEdit/ScannedEditPlanner.cs`):
   `Plan` passa a receber `int pageRotation` (**obrigatório**, não opcional: um
   parâmetro com padrão `0` é um portão que o próximo chamador esquece em
   silêncio — foi assim que o defeito nasceu). A recusa entra **antes** da
   comparação de dimensão, para que o motivo fale de rotação e não de resolução:
   hoje o `/Rotate 90` retangular é recusado **por acidente** de dimensão, com uma
   mensagem que manda renderizar na resolução da imagem — conselho que não
   resolve, porque a resolução já estava certa.
   - Mensagem: causa + consequência + a regra, em ASCII, no estilo do arquivo.
   - Comentário explicando **necessário × suficiente**: dimensão igual é condição
     necessária para "mesma grade de amostras" e **não** suficiente — não diz nada
     sobre orientação.
2. **Fiação dos chamadores**: `S20Support.Regiao` e as seis chamadas diretas dos
   testes da S20 passam `0` (a página sintética da sessão não tem `/Rotate`).
3. **Teste por rotação** (novo `tests/unit/.../ScannedEdit/S20RotacaoTests.cs`):
   - recusa em `90`, `180` e `270`, com o motivo nomeando o valor;
   - o caso que hoje passa: imagem **quadrada** com `/Rotate 90` (o portão por
     dimensão aceita, porque 600×600 não muda de tamanho ao girar);
   - controle: `/Rotate 0` continua aceitando.
4. **Evidência em arquivo real**: um PDF de verdade com imagem **e** `/Rotate 180`
   (o corpus não tem nenhum — gap registrado pela S14c), construído pelo mesmo
   escritor dos testes (`SyntheticPdf`, que ganha um parâmetro opcional de
   rotação; um segundo escritor de PDF no repositório seria pior). A prova tem de
   fechar a cadeia inteira: `PageModel.Rotation == 180` **e** o planejador
   recusando com esse valor.
5. **A medição do achado, versionada.** A revisão mediu o defeito com uma sonda
   descartável em `%TEMP%` e registrou em `PENDENCIAS.md` que o achado tinha de
   virar **teste** na correção, "não uma sonda paralela". Então: gravar a própria
   grade exibida de volta como XObject (o que o caminho sem portão faz) e medir
   contra o giro de 180° e contra o original, no mesmo teste.
   - A fixture tem de ser **assimétrica nos dois eixos**. A página das outras
     classes de teste é quase toda branca, e girar 180° uma página branca dá
     outra página branca: medido, **99,42 %** dos pixels batem com o original e
     as duas asserções passam **sem medir nada** — foi o que a primeira versão
     deste teste fez. O padrão é o mesmo da sonda da revisão (barra no topo +
     blocos em cantos opostos), para os números serem comparáveis.
   - Este teste **fixa um defeito**, não um comportamento desejado: no dia em que
     alguém implementar o tratamento, ele fica vermelho de propósito e deve ser
     substituído pelo teste de identidade por rotação.
6. **Harness de mutação**: caso `s20a` novo, com a mutação que desliga o portão
   (idioma da casa para condição impossível: `pageRotation > int.MaxValue`, que
   compila sob `-warnaserror` e não é literal) e a que tira o número da mensagem.
7. **Documentação**: `PENDENCIAS.md` (fechar a entrada da S20a e registrar o que
   ficou de fora), `MAPA_ESTADO.md` (armadilha + bloco da S20), `INDICE.md`.

## Definição de pronto

> **Marcada pela revisão** (`SESSOES/REVISAO_S20a.md`, veredito
> **`APROVADO COM RESSALVAS`**, 2026-09-17). Ressalvas: **R1** a mesma causa raiz
> continua viva no caminho do OCR (`SearchableTextLayerBuilder`, S19) e o portão
> daqui não a alcança; **R2** um teste da S26 (`Paralelismo_respeita_o_limite`) é
> temporalmente frágil e fez a suíte completa falhar uma vez sob carga — não é
> desta sessão; **R3** o corpus continua sem amostra de imagem **com** `/Rotate`;
> **R4** o comentário errado do `ImageObject.Ctm` continua lá; **R5** o número
> "65,0000 % igual ao original" existe só no comentário do teste; **R6** dois
> `Assert` na mesma linha (`S20RotacaoTests.cs:173`). **Leia a revisão antes de
> fiar a interface.**

- [x] `dotnetw build -c Release -warnaserror` → 0 avisos, 0 erros
- [x] `dotnetw test` → tudo verde, incluindo os testes novos
- [x] Um teste por rotação (`90`/`180`/`270`) provando a recusa, com o motivo
      nomeando o valor
- [x] O controle: `/Rotate 0` continua aceitando (os 36 testes da S20 seguem
      verdes, sem alteração de asserção)
- [x] O teste **tem dente**: desligar o portão deixa os testes novos vermelhos
      (mutação `R01` do harness, log no relatório)
- [x] Evidência em arquivo real com `/Rotate 180`: o analisador reporta 180 e o
      planejador recusa com esse valor
- [x] A medição do achado **versionada**: a grade exibida gravada de volta como
      XObject sai **idêntica ao giro de 180°** (pixel a pixel) e **diferente do
      original** — com fixture assimétrica, senão a asserção passa sem medir nada
- [x] `PENDENCIAS.md` atualizado (entrada fechada + dívida remanescente)
- [x] `MAPA_ESTADO.md` e `INDICE.md` atualizados
- [x] `git status` limpo e commit feito

## Não fazer

- Não implementar o tratamento completo (girar as amostras na gravação e
  reposicionar a camada pesquisável). É feature; fica em `PENDENCIAS.md`.
- Não mexer em `SearchableTextLayerBuilder.FromOcr` (S19) nem no
  `IncrementalPatchWriter` (S12).
- Não alterar asserção de teste nenhum para fazer algo passar.
- Não corrigir o comentário errado do `ImageObject.Ctm` (é código da S14b): a
  medição fica registrada e o achado vai para `PENDENCIAS.md`.
- Não adicionar dependências.

## Commit

`git commit -m "S20a: correcao da revisao S20 — pagina com /Rotate recusada pelo planejador"`
