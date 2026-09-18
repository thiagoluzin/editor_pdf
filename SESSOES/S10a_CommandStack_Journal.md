# S10a — correções da revisão S10 (asserções sem dente e journal não validado)

**Fase 3 (fechamento) · Tamanho: M · Depende de: S10 · Risco: médio**
**Achado em 2026-09-18** na revisão da S10 (ver `SESSOES/REVISAO_S10.md`).

## Objetivo

Fechar as lacunas que a revisão da S10 mediu. Diferente das outras sessões curtas
(S22a/S23a, que eram só teste), **esta mexe em código de produção** — porque duas
garantias que o DoD exige **não estão implementadas**, e o cabeçalho do
`CommandJournal` afirma que estão.

Nada de gravação em PDF (isso é a S12) e nenhum comando de página (S15).

## Os achados, medidos

1. **R1 (ALTO) — não existe leg de mutação, e o filtro da sessão não existe.**
   `artifacts/mut/run.sh` tem 17 sessões e **não tem `s10`**; `ls artifacts/mut/ |
   grep -c s10` → **0**. O agravante próprio: `dotnetw test --filter
   "FullyQualifiedName~S10"` → **0 testes**, porque os testes são nomeados por
   assunto (`CommandStackTests`, `WorkspaceTests`, …). Uma janela que rode "o filtro
   da S10" vê `0/0` e não distingue sucesso de ausência.
2. **R2 (ALTO) — a asserção de atomicidade não pode falhar.**
   `WorkspaceTests.cs:50`: `Assert.False(File.Exists(ws.Path + ".tmp-*"))`. O `*` é um
   **caractere literal** num caminho — a resposta é sempre `false`. O `MAPA_ESTADO.md`
   declara a armadilha 6 "fechada" citando este teste. O nome real do temp é
   `workspacePath + ".tmp-" + Path.GetRandomFileName()` (`Workspace.cs:75`).
3. **R3 (ALTO) — o `CommandJournal` documenta três garantias que o código não tem.**
   (a) snapshot de modelo / replay de qualquer ponto (armadilha 2) — não existe
   snapshot nenhum, e `CommandStack.Snapshot()` não tem chamador de produção;
   (b) "append vai para `edits.jsonl.tmp` e rename" — `EnsureWriter` abre
   `JournalPath` direto com `FileMode.Append` + `Flush()`, sem `.tmp` nem rename;
   (c) "um bump exige migração ou recusa" — `ReadAll` **nunca lê `record.Version`**,
   então `"version":99` carrega em silêncio, exatamente o que o DoD complementar
   proíbe ("nunca carrega formato antigo como se fosse novo"). O teste
   `Armadilha11_VersaoFormatada_CarregaTudo` **nunca faz bump** — é round-trip com
   nome de migração. Para o **manifesto** o teste de recusa existe
   (`Armadilha11_ManifestComVersaoErrada_ERecusado`, `Version: 999` no disco).
4. **R4 (MÉDIO) — a janela de 200 ms nunca é exercitada.** `CoalesceWindow` aparece
   **0 vezes** em `tests/`. `DoD_TDigitarThiago…` empilha em sucessão imediata (prova
   só o lado "dentro"). `Armadilha3_CoalesceAposJanela_NaoJunta` força
   `Coalesce = prev => false` — mede o encanamento da pilha, não a janela. E o guarda
   de monotonicidade `delta < TimeSpan.Zero` (`EditTextCommand.cs:108`), criado por
   causa do defeito nº 1 da própria S10, não tem teste. O DoD pede "combinados em uma
   entrada só **na pilha**": não há teste com dois `EditTextCommand` **reais** através
   do `CommandStack`.
5. **R5 (MÉDIO) — a ordem "journal depois do `Execute`" (armadilha 5) vive num
   fixture.** O único lugar que combina `Stack.Push` + `Journal.Append` é
   `EditingIntegrationTests.cs:182-186` (classe `Session`), com a regra num comentário
   XML. `Push_NaoEmpurra_QuandoExecuteLanca` testa a **pilha**, não o journal — e
   nenhum teste exige journal vazio depois de um `Execute` que lançou.
6. **R6 (MÉDIO) — "crash simulado (matar processo)" é fechamento limpo.**
   `DoD_Reabrir_OfereceRecuperar_ComHashValido` faz `Journal.Close()` e reabre.
   Nenhum processo morre; o buffer sujo no meio de uma linha não é exercitado.
7. **R7 (MÉDIO) — recovery sem diálogo e sem default "Não" (armadilha 13).** Já
   registrado como "fica para a janela que for revisar a S10" — esta. Confirmado por
   medição: `WorkspaceRecoveryStatus` é enum de status, não prompt.
8. **R8 (BAIXO) — `DoD_1000Comandos` mede a máquina.** `elapsed < 30_000` contra
   ~20 ms medidos (1500× de folga) e `new CommandStack(undoLimit: 2000)`, que **não é
   o default de produção (500)**.

## Tarefas

1. **Escolher e registrar o filtro da sessão.** `~Editing` é amplo demais (pega
   S11b/S12/S13). Usar um `~` composto com os 8 nomes de classe — o mesmo que a
   revisão usou para reproduzir os 39 — e gravar no `run.sh` com um comentário
   explicando por que `~S10` não serve.
2. **Dar dente à atomicidade (R2).** Substituir a asserção vacuosa por uma varredura
   do **diretório pai** exigindo que não exista irmão com o prefixo
   `document-<guid>.tmp-`. E acrescentar o **caso que produz o temp**: forçar a falha
   do `File.Move` (destino ocupado) ou remover o original entre o `Copy` e o `Move`,
   exigindo que **nem o temp nem um `source.pdf` pela metade** fiquem. Asserção de
   ausência sem o caso que a produz não vale.
3. **Validar `version` no `ReadAll` (R3-c).** Recusar (ou migrar) registro com
   `Version != FormatVersion`, com **exceção tipada** e mensagem que diga qual versão
   veio e qual era esperada. Teste no formato do teste do manifesto: escrever
   `"version":2` no disco e exigir a recusa — mais o controle positivo (`version:1`
   carrega) no mesmo ponto.
4. **Reconciliar o cabeçalho do `CommandJournal` com o código (R3-a/b).** O
   comentário promete snapshot, `.tmp` + rename e migração. Decidir item a item:
   implementar ou **corrigir o texto**. A decisão sobre escrita atômica precisa
   considerar que o `Append` é síncrono dentro do `Apply` (armadilha 10, registrada
   como pendente) — se o autosave sair do thread de UI depois, o `.tmp` + rename
   passa a ser obrigatório, não opcional.
5. **Exercitar a janela de coalescing (R4).** Um caso logo **dentro** e um logo
   **fora** da janela (a regra do projeto para limiares), exigindo `UndoCount == 1` e
   `== 2`; o guarda `delta < TimeSpan.Zero` com um caso de timestamp fora de ordem; e
   um teste de pilha com **dois `EditTextCommand` reais** exigindo `UndoCount == 1`
   (o item literal do DoD complementar).
6. **Medir a armadilha 5 de verdade (R5).** Comando que lança no `Execute` →
   `Assert.Empty(journal.ReadAll())`. Se o `Append` continuar síncrono direto, o teste
   tem de cobrir também a linha parcial (ver tarefa 4).
7. **Crash de verdade (R6).** Um journal truncado à mão no meio de uma linha (sem
   subprocesso, é mais barato) exigindo que `ReadAll` **não** exploda e que o recovery
   ainda ofereça a recuperação. Se o caminho do subprocesso for escolhido, seguir a
   S16a: orçamento curto, amostrar o **pico** de processos e exigir a volta ao basal.
8. **Recovery com default "Não" (R7).** A decisão mora no **motor** (um método que
   responda "há trabalho não salvo?" e qual o default); a fiação de UI em
   `net10.0-windows` não é testável pela suíte `net10.0` e fica provada por captura de
   tela, como nas S14c/S16. **Cuidado:** `PDFStudio.App`/`UI` é território disputado
   entre agentes — conferir `git status` antes.
9. **Trocar o teto absoluto de tempo (R8)** por uma referência medida **na mesma
   execução** (razão entre 100 e 1000 comandos), e decidir explicitamente se o limite
   default sobe de 500 — registrando o porquê.
10. **Mutação**: entrada `s10` no `run.sh` com o filtro da tarefa 1 e âncoras no
    `apply.py`. Candidatos: remover o `delta < TimeSpan.Zero`; trocar `>` por `>=` na
    janela; tirar a validação de `Version` do `ReadAll`; inverter a ordem
    `Push`/`Append`; trocar `File.Move` por `File.Copy` no `Workspace.Create`.
    **Regra do harness:** o mutante tem de compilar sob `-warnaserror` — nada de
    `x is not null && x.Foo()` → `x is null && x.Foo()` (CS8602).
11. **Evidência em disco** em `artifacts/analysis/s10/`: o journal com um registro
    válido e o arquivo de recusa; a saída do teste de atomicidade. Um número que não
    sai da execução vira número presumido.

## Definição de pronto

- [x] Filtro da sessão escolhido, registrado no `run.sh` e **provado não-vazio**
      (`~S10` dá 0; o composto dá 39 + as classes novas)
- [~] `Armadilha6` tem controle positivo **pela metade**: a asserção vacuosa virou
      varredura real do diretório pai, e há controle positivo provando que a
      varredura acha um temp plantado. **Falta o caso que produz o temp** — ver
      "O que ficou aberto", abaixo.
- [x] `ReadAll` recusa `Version` incompatível, com teste de recusa **e** controle
      positivo no mesmo ponto (`JournalVersionException` com a linha)
- [x] O cabeçalho do `CommandJournal` descreve o que o código faz: snapshot e
      `.tmp` + rename foram **removidos do texto**, um por um, com o que existe
      no lugar
- [x] A janela de coalescing tem caso **dentro** e **fora**; o guarda de
      monotonicidade tem teste; dois `EditTextCommand` reais na pilha dão
      `UndoCount == 1`; última linha truncada é tolerada (e a do meio, não)
- [x] Journal vazio depois de um `Execute` que lançou — medido no journal, via
      `EditSession` (produção), não num fixture
- [x] Journal truncado no meio de uma linha: `ReadAll` não explode e o recovery
      continua oferecendo recuperação
- [x] Recovery com default **"Não"** decidido no motor (`Workspace.PromptRecovery()`
      → `RecoveryPrompt`, `PadraoDescartar = false`). **A fiação da UI e a captura
      de tela não entraram** nesta janela.
- [x] `DoD_1000Comandos` compara contra uma referência medida na mesma execução
      (200 vs 2000, razão ≤ 30x; o ideal é 10x)
- [x] Mutação `s10`: 10 âncoras (`J01..J10`), todas mortas, `RESTAURACAO: identica`
- [x] `build -c Release -warnaserror` 0/0 e suíte completa verde (**1342/1342**)
- [x] Evidência em `artifacts/analysis/s10/` (journal válido, recusado, relatório)
- [x] `MAPA_ESTADO.md` sem a contradição: as linhas 2, 5, 6 e 11 da tabela foram
      reescritas com o que o código faz, e a limitação 2 (armadilha 13) registra
      que a decisão foi para o motor

## Execução (2026-09-18)

**O achado que mudou o tamanho da sessão:** `CommandJournal` não tinha **nenhum
chamador em produção**. A armadilha 5 — "journal depois do `Execute`" — existia
só como comentário XML num fixture de teste (`EditingIntegrationTests.Session`).
Medir aquilo mediria o teste, não o produto. A composição foi para
`EditSession.Apply` (novo, em `PDFStudio.Core.Editing`) e o fixture passou a
delegar. Isso também é o que torna o item "journal vazio depois de uma falha"
exigível.

**Acoplamento achado no caminho:** os 10 comandos escreviam
`CommandRecordConstants.CurrentVersion` (= 1) e `ReadAll` passou a validar contra
`CommandJournal.FormatVersion` (= 1) — duas constantes independentes para a mesma
coisa. Enquanto o campo era ignorado, era inofensivo; com a validação, subir só
uma delas recusaria **todo** journal. Agora `CurrentVersion => FormatVersion`.

**O que não foi feito e por quê.** O caso que **produz** o temp da cópia atômica
não saiu: não há como forçar a falha do `File.Move` sem uma costura (o nome do
diretório do workspace é um GUID gerado dentro de `Create`, e o temp leva um
`GetRandomFileName()`). As opções são (a) um overload `Create(original, workspacePath)`
só para teste — API pública que produção não usaria — ou (b) deixar registrado.
Ficou registrado aqui e vale a decisão de quem vier.

## O que ficou aberto

1. **O caso que produz o temp** (acima).
2. **Fiação da UI do recovery** (`net10.0-windows`): o motor já responde "há
   trabalho?" e "qual o default"; falta a janela, provada por captura de tela.
3. **Snapshot do modelo** (armadilha 2, "replay de qualquer ponto") continua não
   implementado — agora o texto diz isso em vez de prometer.

## Não fazer

## Não fazer

- Nenhuma gravação em PDF (S12). Nada de comando de página (S15).
- **Não** implementar o snapshot do autosave chamando `CommandStack.Snapshot()` sem
  ler o XML doc: ele avisa que **o redo não é serializado** — o recovery perderia o
  redo em silêncio.
- **Não** mexer em `PDFStudio.LayoutEngine`/`Tables`/`Office` (Fase 6) nem em
  `Compression`/`Security` (Fase 7) — território de outras janelas.
- **Não** "consertar" a asserção vacuosa só trocando a string do caminho.

## Commit

`S10a: correcoes da revisao S10 (assercoes sem dente, versao do journal, filtro de mutacao)`
