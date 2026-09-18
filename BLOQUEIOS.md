# Bloqueios

Registro de tudo que travou uma sessão. A janela de execução escreve aqui e **para** —
não improvisa arquitetura nova.

Formato:

```
## SXX — título curto
Data:
Onde: (arquivo / linha / comando)
O que aconteceu:
O que foi tentado:
Hipótese:
Decisão necessária: (usuário/revisor)
```

---

## S18 — o nome de projeto `PDFStudio.ImageEngine` colide com a classe `ImageEngine` da S14

Data: 2026-09-16
Onde: `src/PDFStudio.ImageEngine/` (projeto novo da S18) ×
`src/PDFStudio.Core/Editing/ImageEngine.cs` (classe estática, S14)

O que aconteceu:
O spec da S18 manda criar o projeto `PDFStudio.ImageEngine`. Criado o projeto com
o namespace padrão `PDFStudio.ImageEngine`, o build quebrou em **código de outras
sessões**: `PDFStudio.UI/Viewing/PdfViewerViewModel.cs` (usa
`ImageEngine.LowResolutionWarning(...)` e `ImageEngine.PlanTransform(...)`) e os
testes `S14cEvidenceTests` / `S14dInsertedBlockTests`. Erro:
`CS0234 – o tipo ou namespace "PlanTransform" não existe no namespace
"PDFStudio.Tests.Unit.ImageEngine"`.

Causa: `ImageEngine` já existe como **classe** em `PDFStudio.Core.Editing`. O nome
simples `ImageEngine` é resolvido primeiro nos namespaces que **envolvem** o
arquivo (`PDFStudio.Tests.Unit` → `PDFStudio.Tests` → `PDFStudio`) e só depois nos
`using` da unidade de compilação. Um namespace `PDFStudio.ImageEngine` é membro de
`PDFStudio`, portanto é achado **antes** do `using PDFStudio.Core.Editing;` — e a
classe fica inalcançável pelo nome simples.

O que foi tentado:
Renomear a classe da S14 — recusado (contrato §6.2: não refatorar código de
outras sessões; §6.3: não alterar testes).

Decisão tomada (e por quê): manter o **nome do projeto/assembly**
`PDFStudio.ImageEngine` (é o que o spec pede) e deslocar só o **namespace** C#
para `PDFStudio.Imaging` (`RootNamespace` no csproj). O mesmo para os testes:
`PDFStudio.Tests.Unit.Imaging`. Nenhum arquivo de outra sessão foi tocado. O
desvio está comentado no csproj e aqui.

Decisão necessária (usuário/revisor): se preferir o namespace `PDFStudio.ImageEngine`,
é preciso renomear a classe `PDFStudio.Core.Editing.ImageEngine` (S14) — decisão
que mexe em código entregue e por isso **não** foi tomada aqui.

---

## S19a — o corpus não tem nenhuma entrada possível para OCR (R1 da revisão S19)

Data: 2026-09-17
Onde: `PDFStudioLocal/tests/corpus/pdf/` · `tools/make-hard-samples.ps1:592-602`

O que aconteceu:
A revisão da S19 (`REVISAO_S19.md`, R1) mediu que a sessão **nunca rodou em
documento real nem gerou evidência visual** — a confiança de 0,993 que sustenta o
DoD vem de páginas que a própria sessão desenhou (`TestPageFactory`,
`SyntheticPdf`). A revisão propôs corrigir isso rodando o OCR no
`hard-11-scan-com-camada-ocr.pdf`, "o único scan do corpus".

**A proposta está errada, e foi verificada antes de executar.**

O `hard-11` não tem texto na imagem. Lendo o gerador: a imagem é um XObject de
**8×8 pixels**, 64 bytes, com o padrão `0xE0 + (($i * 7) % 0x20)` — um xadrez
cinza que o próprio comentário do script chama de *"papel com ruído leve"*. O
único texto **visível** da página é um rodapé de **8 pt** (`Digitalizado em
14/09/2026`). Todo o resto é a camada `Tr 3` **invisível**, que existe justamente
para representar "scan com camada OCR" na classificação de página da **S08** — a
amostra foi desenhada para provar cobertura de imagem, não acurácia de OCR.

Rodar o OCR no `hard-11` devolveria, na melhor das hipóteses, o rodapé. Não mede
acurácia de nada.

O que foi tentado:
Verificar o conteúdo da amostra antes de escrever a correção — ler o gerador e
ler o PNG de overlay já existente
(`artifacts/analysis/overlay/hard-11-scan-com-camada-ocr.png`, da S09). O PNG
mostra o xadrez cinza e, sobre ele, **duas caixas azuis tracejadas** do overlay:
são os dois blocos invisíveis, não texto.

Levantamento do corpus inteiro (25 arquivos):

| Grupo | Quantidade | Serve como entrada de OCR? |
|---|---|---|
| `sample-01..04` | 4 | não — texto digital (e um protegido por senha) |
| `hard-01..17` | 17 | não — sintéticos, desenhados por script do próprio projeto |
| `real-01..04` | 4 | **não** — Word/Excel/Chromium, todos digitais; a S14b mediu **zero** imagens neles |

Ou seja: **não existe no repositório nenhum arquivo com texto em imagem que
possa medir a acurácia do OCR.** O `hard-11` é o único que tem imagem cobrindo a
página, e a imagem dele não tem texto.

Hipótese:
A lacuna é de **dado de entrada**, não de código. Nenhuma ressalva da revisão
apontou defeito de correção na S19 — o motor funciona; o que falta é um alvo
honesto para medir. E gerar mais uma amostra sintética **agravaria** o problema
em vez de resolvê-lo: o defeito do R1 é exatamente que a fixture é escrita por
quem escreveu o detector. Uma amostra nova feita por mim teria o mesmo vício,
com o agravante de parecer cobertura.

Decisão necessária (usuário):
Fornecer **1 a 3 arquivos** em `PDFStudioLocal/tests/corpus/pdf/`, com nome
descrevendo a origem (regra 2 do README do corpus):

1. **um scan real** — página passada em scanner de mesa (mesmo que de um
   documento trivial, gerado por você só para isto); e/ou
2. **uma foto de documento** tirada com o celular — é o caso que mais estressa
   (perspectiva, sombra, ruído de sensor, fundo amarelado);
3. opcionalmente, um **scan com carimbo ou assinatura à mão**, que exercita a
   máscara de tinta da S20.

Sem isso, a R1 fica aberta e a acurácia do OCR continua **não medida** em
documento real. Enquanto estiver aberta, a S20 (edição de região) segue
construída sobre uma caixa cuja precisão só foi provada em papel sintético.

---

## S24 — dois agentes na mesma árvore disputam o diretório de build

Data: 2026-09-17
Onde: `PDFStudioLocal/tests/unit/PDFStudio.Tests.Unit/bin/Release/net10.0/`

O que aconteceu:
Com duas janelas executando sessões diferentes na mesma árvore, o build de uma
falha enquanto a outra está rodando testes:

```
error MSB3021: Não é possível copiar "....PDFStudio.Compression.dll"
The process cannot access the file because it is being used by another process.
O arquivo é bloqueado por: "testhost (9192)"
```

O `testhost` é o host de teste do **outro** agente. O projeto de teste é um só e
o diretório de saída é compartilhado, então o teste dele mantém a DLL aberta
enquanto o meu build tenta sobrescrevê-la.

O que foi tentado:
1. Esperar o `testhost` sair (`tasklist | grep testhost`) e rodar em seguida —
   **funcionou** (liberou em 20 s; suíte 1145/0). É a solução.
2. Desviar a saída com `-p:BaseOutputPath=bin-s24/
   -p:BaseIntermediateOutputPath=obj-s24/` — **não funciona**: o `obj` novo
   herda o `.AssemblyInfo.cs` gerado no `obj` original e o build quebra com
   CS0579 (atributo duplicado) em todos os projetos. Os diretórios `bin-s24`/`
   obj-s24` criados pela tentativa foram removidos.
3. Buildar só o csproj do projeto novo — funciona para **compilar**, mas não
   roda testes (o projeto de teste referencia todo mundo).

Decisão tomada (e por quê):
Esperar o `testhost` alheio sair antes de rodar a suíte. É perda de tempo
menor que qualquer alternativa, e o sintoma é inequívoco (a mensagem diz o PID
dono do lock).

Regra para as próximas janelas:
- `dotnetw build src/X/X.csproj` compila isolado e passa longe do quebrado.
- `dotnetw test` (solução inteira) exige que o outro agente **não** esteja
  rodando a suíte. Se der MSB3021/MSB3026, é contenção — esperar, não
  "consertar o projeto".


---

## INFRA — `.git` danificado em 2026-09-18: `objects` (packs) e `refs` apagados

Data: 2026-09-18, ~09:53
Onde: `D:\editor_pdf\.git` — sumiram `.git/refs/**` e `.git/objects/pack/*.pack`;
restaram os `.idx`, o `multi-pack-index`, `logs/`, `index`, `config` e `HEAD`.

O que aconteceu:
Sem `refs/` o git passa a dizer `not a git repository` (a validação de diretório
exige `HEAD` + `objects` + `refs`), e sem os `.pack` os objetos somem: primeiro
apareceu `fatal: bad object HEAD`, depois, já com a `ref` recriada,
`error: Could not read f1c7e215…` e `fatal: unable to read tree entries HEAD`.
Não havia `index.lock` válido: existia um lock **obsoleto das 00:55** que
travava `git add`/`git commit` havia horas (e a lixeira tinha quatro
`.git\index.lock` apagados, sinal de processos git mortos no meio).

O que foi tentado:
1. Backup **antes** de qualquer conserto: `D:\_backup_editor_pdf_20260918_0954\
   trabalho.tar` (521 MB, 2.073 entradas: `.git`, `SESSOES`, docs raiz,
   `PDFStudioLocal/{src,tests,tools,installer,artifacts,models,native}`), com
   cópia em `C:\backup_editor_pdf_20260918\trabalho.tar`.
2. Restauração da lixeira do Windows (`D:\$RECYCLE.BIN\<SID>\`, 1.213 entradas
   do `.git`): os quatro `.pack` voltaram. Faltaram **48 objetos**, inclusive
   subárvores do HEAD — o histórico anterior ficou ilegível.
3. Reconstrução: `.git` danificado guardado como `.git-quebrado-20260918/`
   (ignorado pelo git), `git init -b master` e a árvore de trabalho recomitada
   em um commit (`f1d9bf9`, 579 arquivos). O reflog com os 87 commits
   anteriores está em `docs/historico-commits-ate-2026-09-18.md`.

Hipótese:
Processo externo apagou partes do `.git`. Não foi comando git — `git gc` não
remove `refs/` nem deixa `.idx` órfãos — e não foi este agente. O padrão (só os
arquivos **grandes** do `.git` e o diretório de refs) é compatível com limpeza
de disco/antivírus. **Não reapareceu** desde a reconstrução, mas a causa não
está identificada.

Decisão necessária: (usuário)
1. **Versionar `artifacts/mut/`?** O harness de mutação (`run.sh`, `apply.py`,
   ~19 âncoras) é `artifacts/`, que o `.gitignore` exclui. Ele só sobreviveu
   porque entrou no tar. Um `git clean -xdf` o apagaria.
2. **Onde manter o histórico antigo?** O reflog está salvo em texto; o
   `.git-quebrado-20260918/` (~100 MB) pode ser apagado depois de conferido.
3. Investigar o que apagou o `.git` (limpeza de disco agendada? antivírus?)
   antes de abrir a próxima janela de execução.
