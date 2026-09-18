# S10 — Command stack, journal e workspace

**Fase 3 · Tamanho: M · Depende de: S09 · Risco: médio**

## Objetivo

Infraestrutura de edição: undo/redo, autosave e workspace isolado.
Sem isso, qualquer edição é perigosa.

## Tarefas

1. **Workspace**: ao abrir, copiar o PDF para
   `%LOCALAPPDATA%\PDFStudioLocal\workspace\document-{GUID}\source.pdf`.
   **O original do usuário nunca é tocado durante a edição.**
2. **Command pattern** (`PDFStudio.Core`):
   `ICommand { void Execute(); void Undo(); string Description; }`
   com `CommandStack` (undo/redo ilimitado na sessão, limite de memória configurável).
   Comandos iniciais: `EditTextCommand`, `MoveObjectCommand`, `DeleteObjectCommand`
   (outros entram nas sessões seguintes).
3. **Journal** (`edits.jsonl` no workspace): cada comando aplicado é serializado
   (idempotente, com timestamp e hash do objeto).
   Ao reabrir um workspace com journal não salvo, oferecer recuperação.
4. **Autosave**: a cada N comandos ou 60 s, gravar journal + snapshot do modelo
   (não o PDF). Recuperação em caso de crash.
5. `Ctrl+Z` / `Ctrl+Y` ligados à stack; UI mostra a descrição do próximo undo.
6. Ao salvar: limpar journal, manter backup do original em `.bak` (configurável).

## Armadilhas que derrubam um stack/journal ingênuo

A especificação original não listava estas — e a diferença entre "tem undo/redo"
e "tem undo/redo que não corrompe o documento do usuário em crash" mora aqui:

1. **Undo não pode ser replay inverso.** `Undo()` tem que reverter estado, não
   executar o comando "ao contrário" — comandos simétricos parecem práticos mas
   divergem quando há arredondamento, coalescing ou dependência externa. Cada
   comando carrega o **estado exato antes de executar** (memento) e `Undo()`
   restaura esse estado.
2. **Journal replayable de qualquer ponto.** Não basta serializar a lista de
   comandos para a frente; ao recuperar pós-crash o usuário pode ter aplicado
   500 comandos e caído no 137. O journal tem que registrar snapshots
   intermediários (a cada N ou T) e ser capaz de partir de qualquer um.
3. **Coalescing dos comandos triviais.** Digitar um caracter por vez explode a
   pilha em 1000 entradas para "trocar uma palavra". `EditTextCommand`
   coalesce caracteres até um limite (200 ms sem digitação OU mesma posição
   de caret), e `Undo` reverte o texto original de uma vez.
4. **Novo comando invalida a redo stack.** Empilhar redo após novo execute
   quebra a semântica "linear undo/redo". Limpar a redo stack é obrigatório
   em `Push`.
5. **Crash durante `Apply()`** não pode deixar o modelo em estado
   intermediário nem o journal inconsistente. Padrão: `Apply()` ou altera
   tudo, ou não altera nada; o journal só registra depois do Apply retornar
   com sucesso.
6. **Cópia do workspace tem que ser atômica.** Crash no meio do `File.Copy`
   deixa um workspace pela metade e o source "meio aberto". Copiar para
   `source.pdf.tmp` e renomear; verificar hash antes de marcar pronto.
7. **Hash do original.** Capturar SHA-256 do source **antes** da cópia e
   validar no journal (`originalHash`). Crash que corrompa o source vira
   recusa de abrir em vez de edição silenciosa sobre bytes errados.
8. **Lock do source.** Enquanto o workspace existe, o PDF original não pode
   ser modificado por outro processo. Abrir com `FileShare.Read` apenas;
   ao salvar, criar `.bak` e gravar fora do path original.
9. **Verificação de espaço em disco** antes de copiar / snapshot. Snapshot do
   modelo não pode falhar de disco no meio do autosave.
10. **Autosave fora do thread de UI.** `Task.Run` em background; o journal
    escreve de forma assíncrona e atômica (`.tmp` + rename).
11. **Journal tem `version`.** Mudar o formato exige `version` novo + caminho
    de migração; sem versão, journal antigo corrompe a sessão.
12. **Limite de undo configurável, mas não silencioso.** Chegando no limite,
    descartar a entrada mais antiga e mostrar aviso na UI (não destruir o
    histórico do usuário sem aviso).
13. **Recovery tem que ser opcional**, nunca automática. "Detectamos trabalho
    não salvo do documento X. Deseja recuperar?" com **Não** como default — o
    usuário pode preferir descartar.
14. **Workspace é por documento**, não global. GUID no caminho; deletar ao
    salvar com sucesso; deletar ao descartar; não deletar se o usuário pediu
    para manter `.bak`.
15. **Cada comando testado em par Execute/Undo isoladamente.** Sem isso, undo
    vira "volta mais ou menos ao estado" e a perda só aparece na quinta edição.

## Definição de pronto — complemento (além dos itens abaixo)

- [ ] `EditTextCommand`: digitar "Thiago" depois `Ctrl+Z` devolve **exatamente**
      o texto anterior, mesmo mid-word, com undo de coalesce funcionando
- [ ] Crash simulado (matar processo) durante edição: ao reabrir, recovery
      aparece com `originalHash` válido
- [ ] Dois comandos `EditText` consecutivos sem coalesce são combinados em
      uma entrada só na pilha
- [ ] Novo comando após undo: redo stack esvaziado (verificado em teste)
- [ ] Source original tem SHA-256 idêntico antes e depois de uma sessão
      completa que termina em "Salvar" (só o `.bak` muda)
- [ ] Cópia workspace é atômica: rename de `.tmp` → `source.pdf`, nunca copy
      parcial
- [ ] Journal com `version`: bump dispara migração ou recusa, nunca carrega
      formato antigo como se fosse novo

## Definição de pronto

- [ ] Editar → `Ctrl+Z` → volta exatamente ao estado anterior (teste automatizado)
- [ ] Fechar e reabrir oferece recuperar o trabalho não salvo
- [ ] O arquivo original do usuário **não é modificado** até o "Salvar" (teste com hash)
- [ ] Journal legível e versionado (campo `version`)
- [ ] 1000 comandos sem degradação perceptível

## Não fazer

- Nenhuma gravação no PDF ainda (S12).
- Nenhum comando de página (S15).

## Commit

`git commit -m "S10: command stack, journal, workspace e autosave"`

---

## Revisão (2026-09-18) — `APROVADO COM RESSALVAS`

Revisada em `SESSOES/REVISAO_S10.md`. Reproduzido: build `-warnaserror` **0/0**,
suíte **1307/1307**, filtro da sessão **39/39** (com filtro **explícito** — ver
abaixo). Nenhum teste existente alterado (os 8 arquivos de teste são `A`).

**Os três achados novos** (o resto do que falta já estava registrado no
`MAPA_ESTADO.md` §"Limitações"):

1. **O `ReadAll` do `CommandJournal` não valida `version`.** Um journal com
   `"version":99` carrega em silêncio — o oposto do que o DoD complementar exige
   ("nunca carrega formato antigo como se fosse novo") e do que o próprio cabeçalho
   da classe promete. O teste `Armadilha11_VersaoFormatada_CarregaTudo` **nunca faz
   bump**: é round-trip com nome de migração. Para o **manifesto** o teste de recusa
   existe (`Armadilha11_ManifestComVersaoErrada_ERecusado`).
2. **A asserção de atomicidade não pode falhar.** `WorkspaceTests.cs:50`:
   `Assert.False(File.Exists(ws.Path + ".tmp-*"))` — o `*` é um **caractere literal**
   num caminho. A implementação (`File.Copy` → temp irmão → `File.Move`) está
   **correta**; a **prova** é que não existe.
3. **O filtro da sessão não existe.** `--filter "FullyQualifiedName~S10"` casa
   **0 testes** — os testes são nomeados por assunto (`CommandStackTests`,
   `WorkspaceTests`, …). Uma janela futura que rode "o filtro da S10" vê `0/0` sem
   saber se é sucesso ou ausência. O harness de mutação também não tem `s10` (a
   entrada mais antiga é `s11c`) — a sessão é anterior ao harness.

**Também medidos:** a janela de coalescing de 200 ms aparece em **0** testes (e o
guarda `delta < TimeSpan.Zero` não tem teste); a ordem "journal só depois do
`Execute`" vive num comentário do fixture `Session`, não em produção; o "crash
simulado (matar processo)" do DoD é, na verdade, um `Journal.Close()` gracioso.

**Encaminhamento:** sessão curta **`SESSOES/S10a_CommandStack_Journal.md`** — revisão
não corrige código. A armadilha 13 (recovery opcional com default "Não"), que o
`MAPA_ESTADO.md` endereçava "para a janela que for revisar a S10", fica nela.
