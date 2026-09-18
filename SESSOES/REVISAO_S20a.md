# Revisão S20a — Correção da revisão S20: página com `/Rotate`

Data: **2026-09-17** · Janela: **revisão** (não é execução de sessão)
Commit revisado: `1b61ecd` — *S20a: correcao da revisao S20 — pagina com /Rotate
recusada pelo planejador* (13 arquivos, +431/−13) · HEAD: `467f4bb` · 70 commits

## Veredito: **APROVADO COM RESSALVAS**

A sessão faz **exatamente** o que a R1 da revisão da S20 mandava fazer, e faz pelo
caminho que a própria pendência recomendava — **recusar** em vez de aceitar-e-corromper.
O portão está no lugar certo (antes do casamento de imagem), é **obrigatório** no
contrato do método, tem teste por rotação, tem evidência em arquivo real e a medição
do achado virou **teste versionado** — que era o que a `PENDENCIAS.md` exigia, "não uma
sonda paralela".

As ressalvas **não** são sobre o que a sessão entregou: são sobre o que ela
**deliberadamente** deixou de fora (e registrou) e sobre dois buracos que só aparecem
quem olha de fora — a **mesma causa raiz continua viva no caminho do OCR** (R1) e o
**corpus continua incapaz de pegar a regressão** (R3). Nenhuma das duas é defeito desta
janela; as duas são o que a próxima precisa saber.

---

## 0. O que esta revisão **reproduziu** por conta própria

Não aceitei número de relatório.

| Verificação | Resultado |
|---|---|
| `dotnetw build PDFStudioLocal.slnx -c Release -warnaserror` | **0 avisos, 0 erros** (1 m 20 s) — compila a solution inteira, inclusive `PDFStudio.App` |
| `dotnetw test --filter "FullyQualifiedName~ScannedEdit"` | **44 aprovados, 0 falhas** — 36 da S20 **+ 8 novos** (5 `Fact` + 1 `Theory` de 3 casos) |
| `dotnetw test` (suíte completa) | **1206 aprovados, 0 falhas, 0 ignorados** (1 m 34 s) |
| `artifacts/mut/run-s20a.log` | **R01/R02/R03 todas PEGA** (5, 5 e 36 testes), `RESTAURACAO: identica (nenhum byte mudou)`, build final `--no-incremental` 0 erros, suíte 1002 verdes |
| `git show --name-status 1b61ecd` | 13 arquivos: 1 de código, 1 de teste novo, 5 de teste/suporte alterados, 6 de documento |
| Asserção de teste enfraquecida? | **Não** — ver §1, item 3 |
| Corpus: algum arquivo com imagem **e** `/Rotate`? | **Não** — medido com `qpdf --json`: `hard-10` e `sample-03` têm `/Rotate 90` e **zero** `/Subtype /Image` |

Os 3 mutantes **não** foram reexecutados por mim (o harness custa ~6 min por sessão): o
que fiz foi conferir que o log é o último estado, que a restauração ficou idêntica
(mesmo `md5` de `ScannedEditPlanner.cs` antes e depois) e que a suíte final fecha. O
harness **não está versionado** (`git ls-files PDFStudioLocal/artifacts/` → vazio).

**Uma execução da suíte completa falhou nesta janela e a segunda passou.** A falha foi
`S26BatchTests.Paralelismo_respeita_o_limite` — ver **R2**. Não é da S20a.

---

## 1. Escopo

- [x] **Fez só o que a sessão pedia.** Um arquivo de código (`ScannedEditPlanner.cs`),
      um arquivo de teste novo (`S20RotacaoTests.cs`) e cinco arquivos de teste/suporte
      alterados — todos eles nomeados nas tarefas 2, 3, 4 e 5 da especificação. Nada
      fora disso.
- [x] **Não refatorou módulos de outras sessões.** `SearchableTextLayerBuilder`
      (S19) e `IncrementalPatchWriter` (S12) **não foram tocados**, como o "Não fazer"
      exigia — confirmado por `git show --name-status`. O comentário errado do
      `ImageObject.Ctm` (código da S14b) também **não** foi corrigido: a medição ficou
      registrada e o achado foi para `PENDENCIAS.md`. Decisão certa.
- [x] **Não alterou asserção de teste para passar — este era o risco real desta
      revisão, e ele passa.** Três arquivos de teste **existentes** aparecem como
      `M` no commit, que é o sinal clássico de enfraquecimento. Li o diff inteiro:
      as alterações são **só** o argumento novo nas chamadas —
      `pageRotation: 0` em `S20GravacaoTests` (1 chamada), `S20IntegracaoTests`
      (1), `S20RegiaoTests` (4), `S20Support` (1) — **nenhum `Assert` foi tocado,
      removido ou afrouxado**. Conferido linha a linha contra `git show 1b61ecd`.
      Duas alterações merecem registro porque **mexem em suporte compartilhado**:
  - `S20Support.Pagina(params OCRObject[])` foi desdobrado em
    `Pagina(int, int, params OCRObject[])`. A assinatura antiga **continua existindo**
    e delega com `Largura`/`Altura` — comportamento idêntico para todos os chamadores
    anteriores.
  - `SyntheticPdf.Build` ganhou `int rotation = 0` **omitindo a chave quando é zero**
    (`Rotate(int) => rotation == 0 ? string.Empty : …`). É o detalhe que impede a
    alteração de contaminar a suíte: escrever `/Rotate 0` explícito mudaria o arquivo
    de **todo** teste que usa `Build` (S14b inclusive). O comentário diz isso.
- [x] **Nenhuma "melhoria" não pedida.** O parâmetro opcional em `SyntheticPdf` foi
      pedido pela tarefa 4 ("o corpus não tem nenhum — construído pelo mesmo escritor
      dos testes").

## 2. Arquitetura

- [x] **O portão está na posição certa.** `if (pageRotation != 0)` entra **depois** do
      portão de classificação e **antes** de `MatchImage` — que é o que a tarefa 1
      pedia, e o motivo está escrito no código: com `/Rotate 90` e imagem retangular a
      comparação de dimensão *também* recusaria, mas com a mensagem errada. Verifiquei
      a ordem no arquivo, não no relatório.
- [x] **`int pageRotation` é obrigatório, não opcional.** É a decisão de desenho da
      sessão e ela se sustenta: um padrão `0` é um portão que o próximo chamador
      esquece em silêncio. **Nota de quem revisa:** hoje **não existe chamador de
      produção** — `grep` por `ScannedEditPlanner.Plan` em `src/` não devolve nada, só
      testes. Ou seja, o valor do parâmetro obrigatório é **futuro**: ele protege a
      janela que fiar a interface (a pendência da Fiação de UI do escaneado). Não é
      defeito, é escopo — mas quem ler "obrigatório" não deve supor que há um caminho
      de produção protegido hoje.
- [x] **Nada de reescrita completa de PDF.** O caminho de gravação não foi tocado.
- [x] **Sem dependência nativa nova, sem chamada de rede, sem lógica na UI** (não há
      UI nesta sessão).
- [x] **Serviço atrás de interface:** não aplicável — é um método estático puro.

## 3. PDF — sinais de cagada clássica

- [x] **Rotação de página: agora tratada — por recusa.** Era o buraco; fechou.
- [x] **A fonte da verdade é `PageModel.Rotation`**, não `ImageObject.Ctm` — e isso
      importa porque o comentário do próprio campo `Ctm` diz que ele carrega o
      `/Rotate` e a **medição provou que não** (`[300 0 0 400 0 0]` nos cinco casos).
      Se a recomendação da revisão da S20 tivesse sido implementada ao pé da letra
      (gate no `Ctm`), o portão seria **cego ao caso mais grave**. A sessão mediu o
      campo antes de confiar nele. Ressalva **R4** mantém isso vivo.
- [x] **Preserva `SourceStreamId` / `ResourceName` / `OperatorRange`:** o gravador não
      foi alterado; a prova de prefixo byte-idêntico continua no teste da S20.
- [x] `Identity-H`, `Tr 3`, PDF com senha: fora do escopo desta sessão.
- [x] **Não assume que 1 `Tj` = 1 palavra:** fora do escopo.

## 4. Dependências e licença

- [x] Nenhum pacote novo. Nenhum `PackageReference` alterado no commit.
- [x] Nenhuma AGPL, nenhuma chamada de rede.
- **Ressalva herdada (não desta sessão):** `PDFStudio.ScannedEdit` usa tipos de
  `OpenCvSharp` sem declarar `PackageReference` (vem transitivo pelo `ImageEngine`) —
  é a R4 da revisão da S20, **continua aberta** e continua fora do escopo de uma
  correção P.

## 5. Build e testes

- [x] `dotnetw build -c Release -warnaserror` → **0 avisos, 0 erros**, reproduzido.
- [x] Critérios de "Definição de pronto" **executados**, não presumidos — os 9 itens
      estão cobertos e marcados em §7.
- [x] Testes que deveriam existir existem: um por rotação (90/180/270), o caso que o
      portão antigo aceitava (quadrada + 90), o **controle** `/Rotate 0`, a ordem dos
      portões (digital antes da rotação) e a evidência em arquivo real **com controle
      no mesmo teste**.
- [x] `git status` limpo e commit com o padrão — **atenção:** a árvore tinha
      arquivos alheios (`PDFStudio.App/PasswordWindow.*`, `IPasswordPrompt.cs`,
      `PasswordPromptService.cs`, `nettest.txt`) que **não** são deste commit e
      **não** foram commitados. É o outro agente na mesma árvore; o commit da S20a
      está correto por não os ter capturado.
- [x] **O teste tem dente:** R01 (desliga o portão) derruba 5 testes, R02 (tira o
      número da mensagem) derruba 5, R03 (inverte o sentido) derruba 36.

## 6. Ressalvas

### R1 — A mesma causa raiz continua viva no caminho do **OCR** (herdada da S19) — ALTO

A revisão da S20 registrou que `SearchableTextLayerBuilder.FromOcr` converte
bitmap→pontos com **inversão de Y e nada mais**, e que o texto invisível é desenhado
no espaço de **conteúdo**. Numa página rotacionada a camada pesquisável cai no lugar
errado. A S20a **não** podia mexer nisso — o "Não fazer" proíbe explicitamente — e
registrou em `PENDENCIAS.md` (linha 1821 e a entrada nova em 1844). **A ressalva é
que o portão da S20a não alcança esse caminho:** quem rodar OCR (S19) numa página com
`/Rotate` continua produzindo camada deslocada, porque o portão vive no
`ScannedEditPlanner`, e o OCR não passa por lá. O usuário recebe uma recusa ao tentar
**editar** a página girada e, ao mesmo tempo, uma camada de busca errada se rodar o
**OCR** na mesma página. Inconsistente do ponto de vista de quem usa — coerente do
ponto de vista de escopo. **Não corrigir nesta janela**; precisa de sessão própria
(S19a ou a de fiação de UI).

### R2 — `S26BatchTests.Paralelismo_respeita_o_limite` é **temporalmente frágil** — MÉDIO

Achado **desta janela**, fora da S20a. A primeira execução da suíte completa deu
**1 falha** (`"com 12 itens e paralelismo 2, nunca houve 2 em voo"`); a segunda deu
**1206/1206**, e **5 execuções isoladas do teste passaram todas**. A causa está no
desenho do teste, não no `BatchRunner`: o delegado é **síncrono**
(`File.WriteAllText` + `return Task.CompletedTask`) e a janela entre
`Interlocked.Increment` e `Decrement` dura microssegundos, então `pico >= 2` é uma
afirmação sobre o **escalonador**, não sobre o contrato. Com a máquina carregada (o
outro agente rodando a suíte ao mesmo tempo — 14 processos `dotnet` vivos) o
`Parallel.ForEachAsync` pode executar cada corpo até o fim antes de agendar o segundo
worker, e o pico fica 1. **O teste é legítimo e ganha o salário dele** — é o **único**
que pega o mutante W07 ("desliga o paralelismo configurável"), conforme
`run-s26.log`. O que falta é o delegado **forçar** a sobreposição (uma barreira /
`TaskCompletionSource` que só libera quando os dois estiverem em voo) em vez de
esperar que o escalonador a produza. Registrado em `PENDENCIAS.md`. **Não corrigido**
— é código da S26, e revisão não corrige código.

### R3 — O corpus continua sem amostra de imagem **com** `/Rotate` — MÉDIO

A sessão provou o caso com um PDF **de verdade**, mas **construído pelo teste**
(`SyntheticPdf` com `/Rotate`), porque o corpus não tem a amostra. Medido por mim
neste janela com `qpdf --json`: dos 25 PDFs, só `hard-10-rotacionado-misto.pdf` e
`sample-03-rotacionado-90.pdf` declaram `/Rotate` — e **ambos têm zero objetos
`/Subtype /Image`**. Ou seja, a frase da revisão da S20 ("o corpus não tem nenhum
arquivo com imagem e `/Rotate`") **continua verdadeira depois da correção**. A S20a
fez o que podia; o que não fecha é a **regressão futura**: nenhuma amostra do corpus
exercita o caminho, então quem reescrever o portão daqui a três sessões não tem
contra o que testar fora dos testes da própria sessão. Mesma família do item que a
`REVISAO_GERAL` já registrou para a S22 ("a detecção foi provada com fixture escrita
pelo autor do detector").

### R4 — `ImageObject.Ctm` continua com o comentário **errado** — BAIXO (correto adiar)

O campo diz que carrega "todo `cm` externo e `/Rotate`"; a medição mostrou
`[300 0 0 400 0 0]` nos cinco casos, **sem** `/Rotate`, e `BoundingBox` dá a **mesma**
caixa para `/Rotate 0` e `180`. É um campo cujo comentário **mente**, e ele já enganou
uma recomendação de revisão (a da S20 sugeriu gatear nele). A S20a **não** corrigiu
(código da S14b) e registrou — decisão certa. Mas o comentário **continua lá**, e é
exatamente o tipo de armadilha que a `REVISAO_GERAL` §3 chama de "um mapa que mente".
Uma linha de comentário resolveria; não é desta janela.

### R5 — O número que sustenta o portão **não sai da execução do teste** — BAIXO

A medição versionada (`Medicao_NaPaginaComRotate180_AGradeExibidaVoltaGirada`) afirma
`Assert.Equal(total, igualAoGiro)` — **exato**, 480 000 pixels, e isso é forte. Mas o
segundo número, "65,0000 % igual ao original", existe **só no comentário do código**:
a asserção correspondente é a folga `total - igualAoOriginal >= total / 4` (≥ 25 %), e
o teste não tem `ITestOutputHelper`, então o valor medido não é impresso em lugar
nenhum. Quem quiser reconferir os 65 % tem de instrumentar o teste. Comparado com a
disciplina do resto do projeto (números medidos que saem pelo logger detalhado), é uma
lacuna pequena — mas é a diferença entre "medido" e "afirmado num comentário".

### R6 — Dois `Assert` na mesma linha — BAIXO (estilo)

`S20RotacaoTests.cs:173`:
`Assert.Equal(S20Support.Largura, imagem.WidthInSamples);        Assert.Equal(S20Support.Altura, imagem.HeightInSamples);`
Compila e mede o que precisa, mas foge do estilo do arquivo (um por linha) e um
`Assert` de largura falhando esconde o de altura.

---

## 7. Definição de pronto — conferida e **marcada**

| Item | Situação |
|---|---|
| `dotnetw build -c Release -warnaserror` → 0 avisos, 0 erros | **cumprido** — reproduzido nesta janela |
| `dotnetw test` → tudo verde, incluindo os testes novos | **cumprido** — 1206/1206 (ver R2 para a primeira tentativa) |
| Um teste por rotação (90/180/270) provando a recusa, com o motivo nomeando o valor | **cumprido** — `Planejador_RecusaPaginaComRotate`, `Theory` de 3 casos, `Assert.Contains($"/Rotate {rotacao}")` |
| O controle: `/Rotate 0` continua aceitando, sem alteração de asserção | **cumprido** — 36 testes da S20 intactos; `Planejador_AceitaPaginaSemRotate` |
| O teste **tem dente** (mutação `R01`) | **cumprido** — R01 PEGA por 5; R02 por 5; R03 por 36 |
| Evidência em arquivo real com `/Rotate 180`: analisador reporta 180 e planejador recusa | **cumprido** — `Evidencia_ArquivoRealComRotate180_…`, com controle sem rotação **no mesmo teste** |
| A medição do achado **versionada**, com fixture assimétrica | **cumprido** — `Medicao_…`; `Assert.Equal(total, igualAoGiro)` (ver R5) |
| `PENDENCIAS.md` atualizado (entrada fechada + dívida remanescente) | **cumprido** — entrada fechada em 1782 + entrada nova em 1844 |
| `MAPA_ESTADO.md` e `INDICE.md` atualizados | **cumprido** |
| `git status` limpo e commit feito | **cumprido** — `1b61ecd`, um commit, mensagem do arquivo da sessão |

---

## 8. O que esta janela mudou nos documentos

| Arquivo | Mudança |
|---|---|
| `SESSOES/REVISAO_S20a.md` | este documento |
| `SESSOES/S20a_Correcao_Rotate.md` | itens do DoD marcados + nota apontando para esta revisão e nomeando as ressalvas |
| `SESSOES/INDICE.md` | a S20a sai da lista de "entregues e nunca revisadas" (treze → **doze**); o parágrafo `Próxima:` passa a apontar a revisão da **S21** como o próximo passo paralelo |
| `SESSOES/PENDENCIAS.md` | **R2** (teste frágil do paralelismo da S26) e **R5** (o número que não sai da execução) |

Nenhum arquivo de código foi tocado. Nenhum teste ou golden foi alterado.

---

## 9. Riscos para quem abrir a próxima janela

1. **A S20a fecha o portão, não a classe de defeito.** O mesmo erro de espaço de
   coordenadas continua no caminho do OCR (R1). Quem fiar a interface da edição de
   escaneado **tem de** ler a entrada nova de `PENDENCIAS.md` (1844) — ela lista, em
   ordem de custo, o que falta para **aceitar** a página girada em vez de recusá-la.
2. **Não "consertar" o teste da medição.** Ele fixa um **defeito** de propósito. No dia
   em que o tratamento for implementado, ele fica vermelho **e deve ser substituído**
   pelo teste de identidade por rotação — não ajustado. O comentário no código diz isso.
3. **Não afrouxar `Planejador_RecusaPaginaComRotate`.** O `Assert.DoesNotContain("resolucao", …)`
   é o que garante que a recusa fala de rotação e não de resolução; conferi que é
   **não-vacuoso** (a mensagem de dimensão, linha 248, contém "resolucao").
4. **R2 é uma falha de suíte que vai reaparecer em máquina carregada.** Não a trate
   como regressão da S20a quando ela aparecer de novo: rode o teste isolado (5/5
   verde) e leia o nome — é `S26BatchTests`.
5. **O corpus é o teto do que qualquer sessão consegue provar** (R3). Duas amostras
   continuam fazendo falta: **imagem com `/Rotate`** (esta) e **multicoluna/tabela que
   atravessa página** (da S22).
