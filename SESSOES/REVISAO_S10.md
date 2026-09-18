# Revisão S10 — Command stack, journal e workspace

Data: **2026-09-18** · Janela: **revisão** (não é execução de sessão)
Commit revisado: `dbf9a40` — *S10: command stack, journal e workspace (273 testes, 0 falhas)*
(20 arquivos, **17 A** / **3 M**, +2057 linhas) · HEAD: `7af6cbc` · 85 commits

## Veredito: **APROVADO COM RESSALVAS**

É a **sessão mais antiga da dívida de revisão** — e a primeira das sessões de
infraestrutura, executada quando o harness de mutação ainda não existia. O código
que ficou de pé é **sólido**: memento em vez de replay inverso, execução antes do
coalesce, `Push` que só empilha depois do `Execute()` retornar, SHA-256 do original
capturado antes da cópia, e `File.Move` de mesmo volume para a cópia do workspace.
Os 39 testes passam e **nenhum teste existente foi alterado**.

O problema da S10 não é o que ela escreveu — é **o que ela disse que provou**. Três
asserções centrais do DoD **não podem falhar** ou **não medem o que o nome diz**:

- a atomicidade do workspace é afirmada contra um **curinga literal**
  (`File.Exists(ws.Path + ".tmp-*")` — o `*` é um caractere, a resposta é sempre
  `false`) — R2;
- o journal **não valida `version` na leitura**, então "nunca carrega formato antigo
  como se fosse novo" é falso, e o teste homônimo da armadilha 11 **nunca faz bump** — R3;
- a **janela de 200 ms** do coalescing aparece em **zero** testes, e o "coalesce na
  pilha" só é medido com um `FakeCommand` — R4.

E, como as duas revisões anteriores, **não há leg de mutação** — e aqui há um
agravante próprio: **`FullyQualifiedName~S10` casa 0 testes**, porque os testes desta
sessão são nomeados por assunto (`CommandStackTests`, `WorkspaceTests`, …) e não por
sessão. Uma janela futura que rode "o filtro da S10" não roda nada e não percebe — R1.

Boa parte do que estava faltando **já está registrada** no bloco da S10 do
`MAPA_ESTADO.md` (§"Limitações conhecidas"): armadilhas 8, 9, 10 e 13 e o snapshot
do autosave. Esta revisão **não** as re-reporta como achado — apenas confere cada
uma com medição e as endereça para a sessão curta. O que é novo está marcado.

---

## 0. O que esta revisão **reproduziu** por conta própria

| Verificação | Resultado |
|---|---|
| `dotnetw build PDFStudioLocal.slnx -c Release -warnaserror` | **0 avisos, 0 erros** (33 s) |
| `dotnetw test` (suíte completa) | **1307 aprovados, 0 falhas, 0 ignorados** |
| Filtro da sessão (explícito — ver R1) | **39 aprovados, 0 falhas, 0 ignorados** (4 s) |
| `dotnetw test --filter "FullyQualifiedName~S10"` | **0 testes** — o filtro da sessão não existe |
| `git show --name-status dbf9a40` | 20 arquivos: **17 A**, **3 M** — **nenhum teste existente alterado** |
| Log de mutação da S10 | **não existe** (`ls artifacts/mut/ \| grep -c s10` → **0**; `run.sh` tem 17 sessões, a mais antiga é `s11c`) |
| `FileShare` em `src/` | **2 ocorrências** — `CommandJournal.cs:108` (o próprio journal) e `ThumbnailDiskCache.cs:161`. **Nenhuma no source do usuário** |
| `DriveInfo` / `AvailableFreeSpace` em `src/` (fora de `obj/`) | **0** |
| `Task.Run` em `Editing/` (autosave) | **0** — a única menção a "autosave" é um comentário em `EditableDocument.cs:70` |
| `CoalesceWindow` em `tests/` | **0** |
| `CommandStack.Snapshot()` chamado por produção | **não** — o único `.Snapshot()` de produção é `PageSequence.Snapshot()` (`PageCommands.cs:30`) |
| `new CommandJournal(...)` em `src/` | **0** — só a própria declaração e o construtor |
| `Workspace` referenciado fora de `Workspace.cs` | só `CommandJournal.cs` (campo + ctor). **Nenhum chamador de produção** |
| Quem a UI liga | `MainViewModel.cs:723` → `_stack = new CommandStack();` — só a pilha |

---

## 1. Escopo

- [x] **Fez só o que a sessão pedia** — com uma exceção silenciosa (R9). `CommandStack`,
      `CommandJournal`, `Workspace`, `ICommand`, `EditableDocument`, `TextObjectCopy`
      e os três comandos, todos em `PDFStudio.Core/Editing/`. Nada de gravação em PDF
      (o "Não fazer" manda esperar a S12) e nenhum comando de página (S15).
- [x] **Não refatorou módulos de outras sessões.** Os 3 `M` são `MainWindow.xaml` e
      `MainViewModel.cs` (a fiação de Ctrl+Z/Ctrl+Y, que a tarefa 5 pede) e
      `TextObject.cs` (o `Clone()`, sem o qual o `CurrentText` vazava para o memento —
      está no corpo do commit).
- [x] **Não alterou teste existente nem golden.** Os 8 arquivos de teste são todos
      `A`. A S10 não usa goldens.
- [x] **A escolha de arquitetura está certa:** o `CommandJournal` recebe o `Workspace`
      por construtor (não monta caminho sozinho) e os comandos carregam o memento no
      construtor, não no `Execute()` — que é exatamente o que a armadilha 1 pede.
- [x] **Dois defeitos reais encontrados e corrigidos na própria sessão** — e ambos
      estão registrados com o teste que os pegou (`MAPA_ESTADO.md` §"Dois defeitos
      reais"). O segundo (`prev.TryCoalesce(new)` com o delta saindo negativo) é
      exatamente o tipo de erro que só um teste com o texto real pega.

## 2. Arquitetura

- [x] **Memento, não replay inverso** (armadilha 1). `EditTextCommand` guarda
      `_originalText`; `MoveObjectCommand`/`DeleteObjectCommand` guardam o objeto
      anterior. `Undo()` restaura estado — não executa o inverso.
- [x] **`Push` executa antes de empilhar e antes de coalescer.** A ordem importa e
      está certa: `Execute()` → `TryCoalesce` → `_redo.Clear()` → limite. O
      `_redo.Clear()` só no caminho não-coalescido é deliberado (uma run de digitação
      é um único passo lógico).
- [x] **`Workspace.Create` é atômico de verdade** — `File.Copy` para
      `document-{GUID}.tmp-{random}` (irmão do diretório, mesmo volume) e
      `File.Move` para `source.pdf`, com o temp removido no `catch`. O código está
      certo; **é a prova que é vácua** (R2).
- [x] **O hash é capturado antes da cópia** (`ComputeSha256(originalPath)` na
      primeira linha de `Create`) e validado em `Workspace.Open` — que devolve
      `SourceChanged` e `Workspace = null` em vez de abrir sobre bytes errados.
- [ ] **O journal não é o que o próprio cabeçalho dele descreve.** Ver R3 — a classe
      documenta snapshot de modelo, escrita atômica e validação de versão; nenhuma das
      três existe no código.
- **Nota:** `CommandJournal` e `Workspace` são **engine-only** — nenhum código de
  produção os instancia. Isso **já está** registrado (`MAPA_ESTADO.md` §"Limitações",
  item 4: "`OpenFileAsync` ainda abre do path original") e é defensável numa sessão
  de infraestrutura, mas a revisão confirma por medição: **`new CommandJournal` → 0
  ocorrências em `src/`**.

## 3. Os testes medem o artefato — e é aí que a S10 se distingue das vizinhas

O que a S10 faz melhor que as sessões da Fase 6 é **ler de volta o que foi gravado**:
`WorkspaceTests` e `CommandJournalTests` abrem os arquivos do disco
(`File.ReadAllLines(_workspace.JournalPath)`, `File.ReadAllBytes`), não os objetos em
memória. `Armadilha11_ManifestComVersaoErrada_ERecusado` reescreve o `manifest.json`
**no disco** com `Version: 999` e confere a recusa — é um teste de recuperação de
verdade, e é o modelo do que falta no journal (R3).

O par positivo/negativo também aparece onde importa:
`Armadilha7_HashDoOriginalECapturadoAntesDaCopia` (hash bate) e
`Armadilha7_SourceAlteradoDuranteSessao_ERecusadoNoRecovery` (o teste **modifica** o
original com `File.AppendAllText` e exige `SourceChanged`). Controle positivo no mesmo
ponto — é o padrão que a `REVISAO_GERAL` §5.1 pediu.

**Onde isso falha:** `Armadilha6_CopiaAtomica` é da mesma família e **não tem dente**
(R2), e `Armadilha11_VersaoFormatada_CarregaTudo` é um teste de round-trip com o nome
de um teste de migração (R3).

## 4. Dependências e licença

- [x] Nenhum pacote novo. `System.Text.Json` e `SHA256` são da BCL.
- [x] Nenhuma chamada de rede, nada de OCR, nenhuma AGPL.

## 5. Build e testes

- [x] `dotnetw build -c Release -warnaserror` → **0 avisos, 0 erros**, reproduzido.
- [x] `dotnetw test` → **1307/1307**, reproduzido.
- [x] Filtro da sessão → **39/39**, reproduzido (com filtro explícito — R1).
- [x] Critérios do DoD **executados**, não presumidos — §7.
- [x] `git status` limpo e commit com o padrão `S10: ...`.
- [ ] **O teste tem dente? Não medido.** Não há log de mutação — R1.

---

## 6. Ressalvas

### R1 — Não existe leg de mutação, e o filtro `~S10` casa **zero** testes — ALTO

`artifacts/mut/run.sh` tem `s11c s14b s14c s14d s15 s16 s17 s18 s19 s20 s20a s21 s22
s23 s24 s25 s26` — **não tem `s10`** (nem `s11b`, `s12`, `s13`). Medido:
`ls artifacts/mut/ | grep -c s10` → **0**; há 20 logs de mutação no diretório e
nenhum é da S10. A sessão é anterior ao harness — a entrada mais antiga é `s11c` —,
então isso não é descuido da execução: é **dívida acumulada**.

**O agravante próprio da S10** (e que nenhuma outra sessão da dívida tem): as outras
sessões ao menos *podem* ser filtradas por sessão. Aqui não:

```
dotnetw test --filter "FullyQualifiedName~S10"   →  0 testes
```

Os testes desta sessão são nomeados por **assunto** — `CommandStackTests`,
`CommandJournalTests`, `WorkspaceTests`, `EditableDocumentTests`,
`EditingIntegrationTests`, `Commands/{EditText,MoveObject,DeleteObject}CommandTests`.
Uma janela que rode "o filtro da S10" vê `0/0` e não tem como saber se é sucesso ou
ausência. **Este é o achado estrutural da revisão**, e é a primeira coisa que a S10a
tem de resolver: escolher o filtro (`~Editing` é amplo demais — pega S11b/S12/S13;
o certo é um `~` composto com os 8 nomes, como esta revisão fez) e registrá-lo no
`run.sh`.

**Onde o custo aparece, medido** — todos os pontos abaixo são asserções que um mutante
derruba hoje ou que nenhum mutante alcança:

- o curinga literal de `Armadilha6` (R2) — nenhum mutante em `Workspace.Create`
  consegue tornar essa linha vermelha, porque ela **nunca** é vermelha;
- a validação de `version` ausente em `ReadAll` (R3);
- a janela de 200 ms (R4);
- a ordem `Push` → `Append` (R5).

**O que fazer:** sessão curta própria, criada nesta janela —
**`SESSOES/S10a_CommandStack_Journal.md`**. Revisão não escreve mutante.

### R2 — `Armadilha6` afirma ausência contra um **curinga literal**: a asserção não pode falhar — ALTO

`WorkspaceTests.cs:50`:

```csharp
Assert.False(File.Exists(ws.Path + ".tmp-*"));
```

O `*` é um **caractere literal** dentro de um caminho, não um glob —
`File.Exists("/…/document-<guid>.tmp-*")` devolve `false` para qualquer estado do
disco. A asserção é **vacuosa por construção**: ela passa se a cópia foi atômica, se
foi interrompida, e se o temp ficou para trás.

O nome real do temporário é `workspacePath + ".tmp-" + Path.GetRandomFileName()`
(`Workspace.cs:75`), e o sufixo aleatório **não é observável** pelo teste. Ou seja, a
forma correta não é adivinhar o nome: é **listar o diretório pai** e exigir que não
exista nenhum irmão com o prefixo `document-<guid>.tmp-` — e, para ter dente de
verdade, provocar uma falha no meio (`File.Move` para um destino ocupado, ou um
`originalPath` que desaparece entre o `Copy` e o `Move`) e conferir que **nem o temp
nem um `source.pdf` pela metade** ficam.

Isto importa porque o `MAPA_ESTADO.md` (linha 480) declara a armadilha 6 **"fechada"**
citando exatamente este teste. A implementação está certa; a **prova** é que não
existe. É o mesmo pecado que a `REVISAO_GERAL` §5.1 nomeia: afirmação de ausência sem
controle positivo.

**O que fazer:** entra na S10a — reescrever a asserção (varredura do diretório pai) e
acrescentar o caso de falha no meio da cópia.

### R3 — O `CommandJournal` documenta três garantias que o código não tem — ALTO

O cabeçalho da classe (`CommandJournal.cs:9-22`) promete três coisas. Medido, nenhuma
existe:

**a) "cada snapshot do modelo e guardado junto com os comandos ate o snapshot, e o
recovery le o snapshot mais recente + os comandos depois dele" (armadilha 2).**
Não há snapshot em lugar nenhum: `ReadAll()` desserializa `CommandRecord` linha a
linha e devolve a lista. Não existe tipo de snapshot, nem escrita, nem "leia o mais
recente + os comandos depois". O `CommandStack.Snapshot()` existe — e **não tem
chamador de produção** (medido: o único `.Snapshot()` de produção é o do
`PageSequence`). Isto **está parcialmente registrado** (`MAPA_ESTADO.md` §"Limitações",
item 5, admite o snapshot não implementado), mas a tabela de armadilhas três telas
acima (linha 476) declara a armadilha 2 **"fechada"** citando `Armadilha7_*` e
`DoD_Reabrir_OfereceRecuperar` — que provam *hash* e *round-trip do journal*, não
replay de qualquer ponto. **O documento de estado se contradiz**, e é ele que a
próxima janela lê.

**b) "Escrita atomica: append vai para `edits.jsonl.tmp` e rename. O journal NUNCA
fica pela metade (armadilha 5)."**
`EnsureWriter` abre `_workspace.JournalPath` **direto** com `FileMode.Append` e
`Append` faz `WriteLine` + `Flush()`. **Não há `.tmp`, não há rename.** Um crash no
meio de um `WriteLine` deixa uma linha parcial no arquivo — exatamente o que a
armadilha 5 proíbe. (A ausência de escrita atômica aparece em `MAPA_ESTADO.md` linha
525, mas atrelada ao item de autosave/thread; o **comentário que afirma o contrário**
não está registrado em lugar nenhum.)

**c) "Um bump exige migracao ou recusa — carregar formato antigo como se fosse novo
corromperia a sessao" (armadilha 11).**
`ReadAll()` faz `Deserialize<CommandRecord>` e **adiciona o registro sem olhar
`record.Version`**. Um journal com `"version":99` é carregado em silêncio, como se
fosse o formato atual — literalmente o que o texto proíbe. E o item do DoD
complementar diz o mesmo: *"bump dispara migração ou recusa, **nunca carrega formato
antigo como se fosse novo**"*.

O teste que deveria pegar isso é `Armadilha11_VersaoFormatada_CarregaTudo` — e ele
**nunca faz bump**: grava dois registros com `Version = 1`, lê de volta e confere os
`Payload`. É um teste de round-trip com nome de teste de migração. O contraste com o
manifesto é direto e incômodo: para o **manifesto** existe o teste de recusa
(`Armadilha11_ManifestComVersaoErrada_ERecusado`, com `Version: 999` escrito no
disco); para o **journal**, o análogo não foi escrito.

**O que fazer:** entra na S10a — (i) `ReadAll` recusa (ou migra) registro com
`Version != FormatVersion`; (ii) teste de recusa com `"version":2` no disco, no
formato do teste do manifesto; (iii) corrigir o cabeçalho da classe para descrever o
que o código faz, e reconciliar a tabela de armadilhas do `MAPA_ESTADO.md` com a
lista de limitações.

### R4 — A janela de coalescing (200 ms) nunca é exercitada, e "na pilha" só é medido com um `FakeCommand` — MÉDIO

`CoalesceWindow` aparece **0 vezes** em `tests/`. O `MAPA_ESTADO.md` (linha 477)
declara a armadilha 3 fechada citando `DoD_TDigitarThiagoDepoisCtrlZ_DevolveExatamente`
— que empilha comandos **em sucessão imediata**, ou seja, prova o lado "dentro da
janela" e **nunca o lado "fora"**. A metade que a armadilha existe para proteger
("200 ms sem digitação" ⇒ entradas separadas) não tem medição.

E o teste que tem o nome certo não mede o tempo: `Armadilha3_CoalesceAposJanela_NaoJunta`
constrói os dois comandos com `Coalesce = prev => false` — isto é, força a recusa
pelo **delegate**, não pela janela. O que ele prova é o encanamento da pilha
("quando o comando recusa, ficam duas entradas"), não a regra de tempo.

Pior: a regra de tempo real inclui o **guarda de monotonicidade**
(`delta < TimeSpan.Zero || delta > CoalesceWindow`, `EditTextCommand.cs:108`), que foi
acrescentado justamente por causa do defeito nº 1 da própria sessão (o delta negativo
que fazia o coalesce recusar sempre). Esse guarda **não é exercitado por nenhum
teste** — um mutante que o removesse (`delta > CoalesceWindow` apenas) sobreviveria, e
o defeito que ele corrige voltaria.

Além disso, o item do DoD complementar pede "dois comandos `EditText` consecutivos
… combinados em **uma entrada só na pilha**". Não há teste que faça isso com comandos
**reais** através do `CommandStack`: `Coalesce_Junta_PreservaMementoOriginal` chama
`segundo.TryCoalesce(primeiro)` direto e o próprio comentário admite ("Undo via stack
nao funciona aqui porque nao usamos stack"); `Armadilha3_CoalesceDeCaracteres_JuntaEmUmaEntrada`
usa a pilha, mas com um `FakeCommand` cujo predicado é `p.Description.Length < 2` —
uma regra arbitrária que não é a do `EditTextCommand`.

**O que fazer:** entra na S10a — (i) teste com o relógio controlado (o timestamp é
parâmetro? verificar) ou com uma espera real > 200 ms, exigindo `UndoCount == 2`;
(ii) caso logo **dentro** e logo **fora** da janela, como manda a regra do projeto
para limiares; (iii) um teste de pilha com dois `EditTextCommand` reais exigindo
`UndoCount == 1`; (iv) mutante que remove o guarda `delta < TimeSpan.Zero`.

### R5 — A ordem "journal só depois do `Execute`" (armadilha 5) vive num fixture de teste — MÉDIO

A regra da armadilha 5 é: o journal **só registra depois** de o `Apply` retornar com
sucesso; se a aplicação falha, não há registro órfão no disco.

Medido: **não existe código de produção que combine as duas coisas.** O único lugar
onde `Stack.Push` e `Journal.Append` aparecem juntos é o fixture `Session` de
`EditingIntegrationTests.cs:182-186`:

```csharp
public void Apply(ICommand command)
{
    Stack.Push(command);
    Journal.Append(command.Serialize());
}
```

e a regra está **num comentário XML desse método**, não em produção. A ordenação está
certa por construção (`Push` lança antes de `Append` ser alcançado), mas:

- o `MAPA_ESTADO.md` (linha 479) declara a armadilha 5 fechada citando
  `Push_NaoEmpurra_QuandoExecuteLanca` — que testa a **pilha** (não empilha), não o
  **journal** (não registra);
- **nenhum teste** verifica que o journal tem 0 registros depois de um `Execute` que
  lançou. Como o journal é um arquivo em disco, isso é trivialmente verificável:
  `Assert.Empty(journal.ReadAll())` após o `catch`.

Some-se que o `Append` **não é atômico** (R3-b), e a garantia da armadilha 5 fica com
as duas metades sem medição: nem a ordem, nem a integridade da linha.

**O que fazer:** entra na S10a — teste com comando que lança no `Execute` exigindo
journal vazio; e, se a decisão for manter o append síncrono direto, **corrigir o
comentário** que promete `.tmp` + rename.

### R6 — "Crash simulado (matar processo)" é, na verdade, fechamento limpo — MÉDIO

O DoD complementar pede: *"Crash simulado (**matar processo**) durante edição: ao
reabrir, recovery aparece com `originalHash` válido"*. O teste
`DoD_Reabrir_OfereceRecuperar_ComHashValido` faz `session.Journal.Close()` e depois
`Workspace.Open(...)` — isto é, um **encerramento gracioso**, com o writer
devidamente descarregado. Nenhum processo é morto; o cenário que o item existe para
cobrir (writer com buffer sujo, arquivo truncado no meio de uma linha) **não é
exercitado** — e é justamente onde o R3-b (append não atômico) morderia.

O projeto **já tem** o padrão para isso: a S16a mediu que um teste de "processo morto"
precisa de orçamento curto **e** de controle positivo (amostrar o **pico** de
processos, senão vale para um processo que nunca subiu). Aqui seria mais simples: um
processo filho que escreve no journal e é morto com `Kill`, ou — sem subprocesso — um
arquivo de journal truncado à mão no meio de uma linha, exigindo que `ReadAll`
**não** exploda e que o recovery ainda ofereça a recuperação.

**O que fazer:** entra na S10a.

### R7 — `Workspace` e `CommandJournal` não têm chamador de produção — MÉDIO (confirma limitação registrada)

Medição: `new CommandJournal(` → **0** ocorrências em `src/`; `Workspace` é
referenciado apenas por `CommandJournal.cs` (campo + construtor) e pelo próprio
arquivo. A UI liga **só a pilha** (`MainViewModel.cs:723`). Isto **está registrado**
(`MAPA_ESTADO.md` §"Limitações", item 4) e é defensável numa sessão de
infraestrutura, mas a revisão confirma que é mais forte do que "abre do path
original": as duas classes são **código morto em produção** — existem, são testadas,
e ninguém as usa.

Consequência para o DoD: o item principal *"Fechar e reabrir oferece recuperar o
trabalho não salvo"* está cumprido **no motor** e não no produto. A armadilha 13
(recovery **opcional**, com **"Não" como default**) está registrada como não
implementada e o `MAPA_ESTADO.md` a endereça literalmente "para a janela que for
revisar a S10" — **esta janela**. Fica endereçada à S10a.

**O que fazer:** entra na S10a — o diálogo `Recuperar / Descartar` com default
**Não**, e a abertura pelo workspace copy. (Nota: é trabalho de UI em
`net10.0-windows`, portanto **não testável** pela suíte `net10.0`; a decisão tem de
morar no motor — um método que devolva "há trabalho não salvo?" e o default —, e a
fiação de UI fica provada por captura de tela, como nas S14c/S16.)

### R8 — `DoD_1000Comandos` mede a máquina, não o código — BAIXO

`EditingIntegrationTests.cs:155`: `Assert.True(elapsed < 30_000, ...)`, com o
comentário medindo "~20 ms". São **1500×** de folga: a asserção passa em qualquer
hardware e em qualquer regressão que não seja de três ordens de grandeza. É
exatamente a lição que a S25 registrou ("teto absoluto de tempo mede o hardware, não
o código"; `SearchIndexTests` ficava vermelho sozinho sob carga de outro agente).

Além disso o teste constrói `new CommandStack(undoLimit: 2000)` — **não o default de
produção (500)** — com o comentário admitindo que o default descartaria metade. Ou
seja, o DoD "1000 comandos sem degradação perceptível" é medido com uma configuração
que o produto não usa.

**O que fazer:** entra na S10a — trocar o teto absoluto por uma **referência medida na
mesma execução** (razão entre 100 e 1000 comandos), e decidir explicitamente se o
limite default deve subir (e por quê).

### R9 — Higiene: três itens que não são achados novos, mas envenenam a leitura — BAIXO

1. **`Armadilha15_CadaComandoTestadoEmParExecuteUndo` testa um `FakeCommand`.** O nome
   promete a armadilha 15 ("cada comando testado em par Execute/Undo isoladamente"); o
   corpo empilha o **mesmo** `FakeCommand` três vezes e conta callbacks. A cobertura
   real da armadilha existe — e o `MAPA_ESTADO.md` (linha 489) aponta corretamente
   para `EditText/MoveObject/DeleteObjectCommandTests` —, então **não há lacuna de
   cobertura**; há um teste com nome enganoso, que faz um leitor futuro achar que a
   armadilha 15 está coberta por ele.
2. **`segundo.Undo(); // ?? mas o coalesce ja descartou o segundo`**
   (`EditTextCommandTests.cs:97`). Uma chamada órfã, com um comentário que é uma
   pergunta, sem asserção e cujo efeito é descartado em seguida. Se ela lançasse, o
   teste falharia pelo motivo errado.
3. **`CommandStack.Snapshot()` é código morto** e o próprio XML doc avisa que
   *"Entradas na redo stack NAO sao serializadas — um recovery sempre parte do zero"*.
   É uma armadilha de S10a: se alguém implementar o snapshot do autosave (R3-a)
   chamando este método, o recovery perde o redo silenciosamente. Ou o método ganha o
   redo e um teste, ou ganha um comentário que impede o uso ingênuo.

**Nota sobre a mensagem de commit (R9, menor):** a sessão manda
`git commit -m "S10: command stack, journal, workspace e autosave"` (linha 111); o
commit real foi *"S10: command stack, journal e workspace (273 testes, 0 falhas)"* —
**"autosave" caiu do título** junto com a tarefa 4. A omissão *está* registrada
(`MAPA_ESTADO.md` §"Limitações", item 5), então não é achado; fica o lembrete de que a
mensagem de commit é um lugar onde o escopo encolhe sem aparecer no diff.

---

## 7. Definição de pronto — conferida e **marcada**

Os 5 itens do DoD principal e os 7 do complemento já estavam `[x]`; conferi cada um
contra um teste nomeado. **Nenhum foi desmarcado** — mas quatro têm a prova mais fraca
do que o `[x]` sugere, e isso está dito abaixo.

### DoD principal

| Item do DoD | Situação |
|---|---|
| Editar → `Ctrl+Z` → volta exatamente ao estado anterior (teste automatizado) | **cumprido** — `DoD_EditarDepoisCtrlZ_VoltaExatamente` sobre `real-02-word.pdf` |
| Fechar e reabrir oferece recuperar o trabalho não salvo | **cumprido no motor** — `DoD_Reabrir_OfereceRecuperar_ComHashValido` (journal com 2 registros, hash bate). **Ressalva R6/R7:** fechamento limpo, não crash; e sem diálogo nem default "Não" |
| O arquivo original **não é modificado** até o "Salvar" (teste com hash) | **cumprido** — `DoD_Original_NuncaModificadoAteSalvar` + `Armadilha7_*`. A metade "só o `.bak` muda" depende do Salvar da S12 |
| Journal legível e versionado (campo `version`) | **cumprido** — `Journal_Append_CriaArquivoEmFormatoJsonl` (`"version":1` na linha) e `Journal_ReadAll_IgnoraLinhasVazias`. **Ressalva R3-c:** o campo é **gravado** e nunca **validado** |
| 1000 comandos sem degradação perceptível | **cumprido com ressalva** — `DoD_1000Comandos_SemDegradacao`, mas com `undoLimit: 2000` e teto absoluto de 30 s (R8) |

### DoD complemento

| Item do DoD | Situação |
|---|---|
| `EditTextCommand`: "Thiago" + `Ctrl+Z` devolve exatamente, mid-word, com undo de coalesce | **cumprido** — `DoD_TDigitarThiagoDepoisCtrlZ_DevolveExatamente`. **Ressalva R4:** só o lado "dentro da janela" |
| Crash simulado (**matar processo**) → recovery com `originalHash` válido | **cumprido pela metade** — o teste fecha o journal graciosamente; nenhum processo é morto (R6) |
| Dois `EditText` consecutivos sem coalesce combinados em uma entrada só **na pilha** | **não medido como escrito** — medido via `TryCoalesce` direto (comandos reais) **ou** via pilha (com `FakeCommand`), nunca os dois juntos (R4) |
| Novo comando após undo: redo esvaziado (verificado em teste) | **cumprido** — `Armadilha4_NovoExecuteAposUndo_LimpaRedoStack` |
| Source com SHA-256 idêntico antes e depois de uma sessão que termina em **"Salvar"** (só o `.bak` muda) | **cumprido na primeira metade** — o hash é provado; **não existe Salvar nem `.bak`** nesta sessão (é a S12, pelo "Não fazer"). A metade faltante não está registrada como tal |
| Cópia workspace é atômica: rename de `.tmp` → `source.pdf`, nunca copy parcial | **implementado corretamente, provado por asserção vacuosa** — `Armadilha6` (R2) |
| Journal com `version`: bump dispara migração ou recusa, **nunca carrega formato antigo como se fosse novo** | **não cumprido** — `ReadAll` não valida `Version`, e o teste homônimo nunca faz bump (R3-c) |

### Armadilhas 8, 9, 10 e 13 — já registradas, confirmadas por medição

Não são achado novo; a revisão apenas confere o registro e o endereça à S10a.

| # | Estado declarado no `MAPA_ESTADO.md` | Medição desta revisão |
|---|---|---|
| 8 (lock do source) | "delegado a S15/S17" | **Não implementado e mal delegado.** `FileShare` em `src/` → só `CommandJournal.cs:108` e `ThumbnailDiskCache.cs:161`. `File.Copy` não recebe `FileShare`. S15/S17 são Page Manager e Split — **não são donos** deste item. A escolha real foi **detectar-e-recusar** pelo hash (armadilha 7), o que é defensável; o que falta é registrar a substituição |
| 9 (espaço em disco) | "delegado a S11/S12" | **Não implementado.** `DriveInfo`/`AvailableFreeSpace` em `src/` → **0**. A pendência equivalente registrada é a da **S16** (armadilha 17, merge), **não** a da S10 — o item da S10 nunca foi explicitamente fechado |
| 10 (autosave fora da UI) | "**NÃO implementado**" | **Confirmado.** `Task.Run` em `Editing/` → 0; a única menção a autosave é um comentário em `EditableDocument.cs:70` |
| 13 (recovery opcional, "Não" default) | "**NÃO implementado** — fica para a janela que for revisar a S10" | **Confirmado — e a janela é esta.** `WorkspaceRecoveryStatus` é um enum de status, não um prompt; não há noção de default |

---

## 8. O que esta janela mudou nos documentos

| Arquivo | Mudança |
|---|---|
| `SESSOES/REVISAO_S10.md` | este documento |
| `SESSOES/S10a_CommandStack_Journal.md` | **novo** — a sessão curta que fecha R1–R8 |
| `SESSOES/S10_CommandStack_Journal.md` | nota apontando para esta revisão e para a S10a |
| `SESSOES/INDICE.md` | a S10 sai da dívida de revisão; a S10a entra na tabela; o `Próxima:` passa para a próxima mais antiga (S11b) |
| `MAPA_ESTADO.md` | nota de revisão no bloco da S10: a tabela de armadilhas contradiz a lista de limitações em 2 e 5; o filtro `~S10` não existe |

Nenhum arquivo de código foi tocado. Nenhum teste ou golden foi alterado.

---

## 9. Riscos para quem abrir a próxima janela

1. **A S10a é maior que as outras sessões curtas (S22a/S23a) e não é só mutação.**
   Ela tem **código** a corrigir — validação de versão no `ReadAll`, diálogo de
   recovery com default "Não", abertura pelo workspace copy —, e é a única das
   sessões curtas da dívida que mexe em `PDFStudio.App` (território disputado, ver
   `MEMORY.md`). Se o vizinho estiver na Fase 6/7, a S10a colide.
2. **Não "consertar" a asserção vacuosa de `Armadilha6` só trocando a string.**
   Passar a listar o diretório pai é necessário e **não suficiente**: sem provocar
   uma falha no meio da cópia, o teste continua provando o caso feliz. A asserção de
   ausência precisa do caso que produz o temp.
3. **A contradição do `MAPA_ESTADO.md` é o achado mais fácil de ignorar e o mais
   caro.** A tabela de armadilhas (linha 476) diz "fechada" para a 2 enquanto a lista
   de limitações (item 5) diz "não implementado". Quem ler só a tabela vai achar que
   o replay de qualquer ponto existe.
4. **`CommandStack.Snapshot()` é uma armadilha armada para a S10a:** o XML doc avisa
   que o redo não é serializado. Se a implementação do snapshot do autosave chamar
   este método, o recovery perde o redo em silêncio — e nenhum teste atual percebe.
5. **A S10 é anterior ao harness de mutação** (a entrada mais antiga do `run.sh` é
   `s11c`). S11b, S12 e S13 também não têm leg. Antes de abrir a S10a, vale decidir se
   as quatro entram no `run.sh` de uma vez — o formato do log é o mesmo e o custo de
   descobrir isso sessão a sessão é o que produziu esta dívida.
