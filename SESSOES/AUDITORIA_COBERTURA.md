# Auditoria de cobertura — plano de sessões × `projeto.md`

Data: 2026-09-14 · Feita pelo revisor, depois da revisão de S01–S03.

Objetivo: conferir se as 26 sessões cobrem a lista do `projeto.md` §38
("primeira versão que eu considero séria"). O que não está coberto aqui vira
surpresa lá na frente, quando já houver código para refazer.

## Resultado

23 de 26 itens cobertos. **3 lacunas**, todas já transformadas em sessão nova:

| # | Item do projeto.md | Situação | Sessão criada |
|---|---|---|---|
| 1 | Troca de fonte / tamanho / cor | **não coberto** — S09 só *mostra*, S11 só *preserva* | `S11b` |
| 2 | Inserção de texto novo | **não coberto** — S11 edita texto existente | `S11b` |
| 3 | Inserção / substituição de imagem | **não coberto** — nenhuma sessão mexe em imagem como objeto editável | `S14b` |
| 4 | DOCX/XLSX/PPTX → PDF | **frágil** — depende de LibreOffice, que não está instalado | `S16a` |

## Detalhamento

### Lacuna 1 e 2 — estilo e inserção de texto (S11b)

A S11 troca o *conteúdo* preservando fonte/tamanho/cor. Mas o usuário também quer
**mudar** a fonte, o tamanho e a cor de um bloco — e **criar** um bloco novo onde
não existia nenhum. São caminhos de código diferentes:

- mudar estilo: reescrever `Tf` / cor (`rg`, `g`) do bloco, recalcular largura e
  refazer reflow;
- inserir texto: criar `TextObject` novo, escolher fonte disponível (ou embutir),
  gravar um trecho de content stream novo no patch incremental.

Sem isso, o editor "edita o que existe" mas não "escreve no PDF" — e o projeto.md
lista inserção de texto na primeira versão séria.

### Lacuna 3 — editor de imagens (S14b)

O `projeto.md` tem um módulo `Image Editor` inteiro. As sessões atuais tratam imagem
só como entrada (merge, OCR) ou como fundo de página escaneada. Falta tratar imagem
como **objeto editável**: inserir, substituir, redimensionar, girar, extrair, remover.

Isso é relativamente barato (é o caso mais simples de patch incremental: trocar um
XObject) e dá muito valor — "trocar o logo do documento" é um dos usos mais comuns.

### Lacuna 4 — Office → PDF (S16a)

A S16 (merge) precisa converter DOCX/XLSX/PPTX → PDF, e o plano diz "usar LibreOffice
headless". Só que **o LibreOffice não está instalado nesta máquina** (verificado na
leitura de ambiente). Ou seja: a S16 como está escrita vai falhar no item Office.

Duas saídas, e a decisão é do usuário:

- **(a) instalar LibreOffice** e usar headless — barato, mas é ~500 MB de dependência
  e licença MPL-2.0 (fora do processo, OK para uso pessoal);
- **(b) conversor próprio** — caro (reproduzir layout de Word/Excel em PDF é,
  na prática, um produto separado).

Minha recomendação: (a), com detecção em runtime e **degradação honesta** — se o
LibreOffice não existir, o item Office é marcado como "não convertido" no relatório
do merge, em vez de falhar o lote inteiro. A S16a existe para deixar isso explícito.

## Observações menores (não viraram sessão)

- **S21 (PDF→DOCX) em PDF escaneado** depende do OCR (S19). Se o documento for
  `SCANNED`, o export deve usar os `OCRObject`, não os blocos de texto. Vale
  reforçar isso na hora de escrever a S21 — anotado aqui para não esquecer.
- **Busca (S06) e OCR (S19)**: depois da S19, a busca precisa encontrar texto de
  páginas escaneadas. A S19 já prevê; conferir na revisão.
- **Marcadores (bookmarks)** ficaram de fora do escopo inicial. `projeto.md` coloca
  na segunda camada. OK.

## Conclusão

O plano continua válido. As 4 sessões novas não mudam a ordem principal:
`S11b` entra logo depois de S11, `S14b` depois de S14, `S16a` depois de S16
(pode ser feita antes, se quiser destravar o merge com Office).
