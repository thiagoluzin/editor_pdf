# Análise de engenharia e plano de melhorias do PDF Studio Local

Data: 10/10/2026. Base local: commit `6d28cc9a89a170c451b25c2b8e627a702e99b4f0`, incluindo as alterações de trabalho presentes na análise. Referência externa: PdfCraft, commit `1c33e6f851fc4a75805c9d3504c578a7623bbac5`.

Revisão posterior: os seis pedidos de correção da [revisão de engenharia](D:/editor_pdf/SESSOES/REVISAO_ENGENHARIA_2026-10-10.md) têm precedência sobre a refatoração ampla e os recursos novos deste plano. Ela identifica cenários específicos de salvamento e edição de scans a corrigir e testar na próxima entrega.

O editor tem uma base funcional relevante: renderização, análise, edição de texto e imagens, páginas, OCR, exportação Office e salvamento transacional. O maior problema de engenharia é a distância entre os módulos existentes e um fluxo de edição contínuo, recuperável e previsível na interface. A prioridade é concluir e validar esse fluxo antes de ampliar o catálogo de ferramentas.

Este plano incorpora [possiveis melhorias.md](<D:/editor_pdf/possiveis melhorias.md>) e corrige seu diagnóstico à luz do código atual. As fases abaixo são trabalho proposto; esta análise não implementa os recursos nem certifica a aplicação instalada.

### Refinamento de implementação — 21/10/2026

O usuário confirmou a ordem: concluir a entrega 1.0.4 e depois implementar
sessão, desfazer e recuperação. O fechamento atual está em
[FECHAMENTO_1.0.4_2026-10-20.md](../SESSOES/FECHAMENTO_1.0.4_2026-10-20.md).
Os pontos a seguir refinam as fases antigas; ainda não foram implementados.

A [arquitetura publicada do PdfCraft](https://github.com/storytold/pdfcraft/blob/main/docs/architecture.md)
centraliza documentos e histórico na fachada do motor e mantém estados
anteriores compartilhando dados imutáveis. O PDFStudio deve aproveitar esses
princípios preservando seus projetos .NET/WPF e o salvamento transacional
existente. Não copiar diretamente o modelo de objetos Rust nem seus comandos.

**Sessão e histórico após salvar.** A sessão lógica terá um único histórico e
será proprietária das revisões de trabalho. Cada revisão mantém seu PDF fonte
imutável, modelos analisados, sequência de páginas, estado OCR e recursos
privados. Cada entrada do histórico identifica a revisão cujos modelos seus
comandos modificam. Salvar continua reabrindo/analisando o PDF publicado para
obter offsets válidos e objetos independentes nas páginas duplicadas. A revisão
anterior permanece enquanto houver comandos que a referenciem. Undo/Redo
ativa a revisão correspondente antes de executar o comando.

O histórico recebe identificadores de estado antes/depois e um checkpoint de
salvamento. Marcar como salvo não apaga Redo. Coalescência não atravessa esse
checkpoint nem revisões diferentes. Undo/Redo só movimenta a entrada depois
de a operação retornar com sucesso. O arquivo lógico de destino, seu último
hash publicado e a revisão salva permanecem separados do cursor do histórico:
desfazer conteúdo após Salvar Como não volta a apontar para o nome anterior.

Salvar depois de desfazer tudo pode exigir restaurar bytes da revisão anterior
mesmo sem patches de texto/imagem. Deve respeitar o hash esperado do destino.
Uma falha ao reabrir após publicação continua usando o contrato de retry atual;
o retry não repete a gravação. O limite de histórico também deve considerar
bytes/revisões retidos, com aviso explícito ao aparar entradas antigas. A
revisão ativa e a última salva ficam protegidas da limpeza.

**OCR e recursos.** Aplicar uma decisão e substituir o reconhecimento passam
pela pilha global, com mementos dos registros imutáveis de ScannedEditStore.
Não guardar bitmaps em cada comando. Aplicar promove a prévia já aprovada sem
executá-la novamente. Undo/Redo restaura decisões, imagem e texto pesquisável
e invalida prévias assíncronas antigas. O botão do painel usa o mesmo histórico.
Imagens e fontes escolhidas externamente precisam ser copiadas e verificadas
no espaço privado da sessão, para sobreviver à remoção do arquivo de origem.

**Recuperação.** Preferir checkpoints do estado editável a conectar diretamente
o journal antigo. O journal atual não contém Undo/Redo completos e a pilha
limitada pode ter descartado o prefixo necessário ao replay. O checkpoint
versionado guarda a fonte imutável com SHA-256, modificações por identidade de
objeto, inserções, PageSequence, registros OCR, recursos e rascunho textual.
Não serializar objetos WPF ou referências nativas. Arquivos grandes são blobs
deduplicados; os metadados só são publicados atomicamente após persistência
dos blobs, mantendo a geração anterior válida.

A recuperação prepara uma sessão candidata, verifica schema, hashes, limites,
identidades e caminhos e só então a ativa. Nunca escreve automaticamente no
PDF original. Um hash externo diferente exige preservar o trabalho como cópia.
Um lock exclusivo por sessão evita confundir outra janela ativa com um crash.
No startup, oferecer Recuperar, Depois e Descartar com efeitos claros; Depois
preserva os arquivos. Não guardar senhas de PDF. Dados descriptografados exigem
armazenamento privado protegido, sem telemetria ou acesso de rede.

Após reiniciar, o conteúdo recuperado pode começar com histórico vazio, mas
continua marcado como não salvo até uma publicação confirmada. O checkpoint
deve guardar o estado atual depois de Undo, sem ressuscitar comandos desfeitos.
Falhas de persistência precisam aparecer na interface sem destruir a sessão.

| Cenário de aceitação | Resultado exigido |
|---|---|
| Editar A/B, salvar, desfazer B, salvar A, refazer B | Redo continua disponível; salvamento e reabertura correspondem |
| Salvar Como e desfazer conteúdo | Destino novo permanece; somente o conteúdo muda |
| Duplicar página, salvar, editar somente a cópia, desfazer/refazer | Objetos independentes e ordem coerente entre revisões |
| OCR, decisão de região e edição textual intercalados | Um único Ctrl+Z/Ctrl+Y, com imagem e texto juntos |
| Falha de Undo/Redo ou de reabertura após publicar | Entrada e estado recuperáveis; retry não regrava |
| Apagar a imagem/font externa depois de inseri-la | Undo/Redo, salvar e recuperar usam o recurso privado |
| Encerrar processo após edição, Undo e rascunho | Recupera o último checkpoint confirmado sem reintroduzir a edição desfeita |
| Checkpoint interrompido, corrompido ou de versão desconhecida | Usa a geração válida ou preserva dados e informa a falha |
| Duas janelas e arquivo original alterado externamente | Não toma a sessão ativa nem sobrescreve o arquivo externo |

Encerrar um processo prova recuperação de crash do processo; não prova
resistência a perda de energia. A validação final precisa distinguir esses
limites e medir o intervalo real desde o último checkpoint confirmado.

## O que significa o editor funcionar

Para uma versão utilizável no dia a dia, o usuário deve abrir um PDF suportado, saber o que pode editar, alterar texto ou imagem, ver o resultado, desfazer, salvar e reabrir sem perda de conteúdo. Ao falhar uma operação, a sessão deve continuar utilizável. Ao encerrar inesperadamente, deve ser possível recuperar as alterações que já foram persistidas no workspace.

Preenchimento de formulários é um requisito adicional se o trabalho principal envolve documentos com campos interativos. Tarja permanente, assinatura digital e MCP ampliam o produto; sua ausência não impede o funcionamento do editor básico.

**Conclusão de engenharia:** não falta um motor inteiro. Faltam integração da sessão, continuidade do histórico, prévia coerente com a gravação, recuperação conectada à janela e validação atual de ponta a ponta. Algumas capacidades PDF continuam limitadas e precisam ser explicitadas antes da edição.

## Evidências e limites da análise

Foi feita análise estática dos projetos, composição de serviços, fluxos de abertura e salvamento, viewer, writer, páginas, OCR, segurança, lote, CI e testes existentes. Nenhum `AGENTS.md` foi encontrado na árvore do projeto ou nos diretórios pais consultados.

| Verificação | Resultado em 10/10/2026 | Implicação |
|---|---|---|
| `git status` | Existem mudanças de UI e testes da paleta S30; o arquivo de melhorias também está fora do histórico | Preservar esse trabalho e validar o conjunto antes de refatorar |
| `dotnet --info` | Runtime .NET 8.0.28; nenhum SDK listado pelo executável disponível | Não foi possível recompilar ou executar os testes .NET nesta análise |
| SDK solicitado | `global.json` exige 10.0.401, com atualização de patch permitida | Preparar ambiente compatível é o primeiro passo para desenvolvimento |
| Versão declarada | `Directory.Build.props` declara 1.0.3 | A entrega documentada 1.0.1 não comprova o estado desta versão |
| Dependências locais | PDFium, qpdf e três modelos ONNX estão presentes | Presença dos arquivos não comprova carregamento pelo pacote instalado |
| qpdf | 12.4.1 executou; três fixtures passaram em `--check`, código 0 | Prova disponibilidade do qpdf e integridade estrutural dessas entradas, não edição pela janela |
| Corpus PDF | 25 arquivos, quatro com prefixo `real-` | A diversidade de documentos reais precisa aumentar |
| Build, suíte e interface atual | Não executados nesta análise | Os achados abaixo são estruturais; regressões de execução exigem reprodução |

As fixtures verificadas foram `sample-02-texto-3paginas.pdf`, `hard-13-formulario-widgets.pdf` e `hard-11-scan-com-camada-ocr.pdf`. A entrega [1.0.1](D:/editor_pdf/ENTREGA_1.0.1.md) registra 1.479 testes aprovados naquela entrega. Esse número é histórico, não resultado de uma execução atual. A [S30](D:/editor_pdf/SESSOES/S30_Paleta_Cores.md) declara sua validação pendente.

## Correções ao documento de melhorias

| Proposta original | Avaliação atual | Decisão |
|---|---|---|
| Sessão unificada para eliminar B01 a B08 | A entrega 1.0.1 já corrigiu os bugs citados; o código agrega páginas/OCR ao estado sujo e preserva candidatos de abertura | Refatorar para reduzir acoplamento e suportar continuidade; manter as regressões existentes |
| Tornar salvamento atômico | `DocumentSaveTransaction` já prepara um temporário, valida e publica uma vez | Evoluir e reutilizar essa transação |
| Introduzir grafo COS completo | É uma mudança estrutural de alto custo; overlay não resolve sozinho leitura, criptografia e xref | Introduzir uma camada de objetos limitada, com adapters e expansão por casos de uso |
| Tarja permanente de complexidade média | Precisa remover conteúdo, OCR e revisões antigas, tratar referências compartilhadas e verificar resíduos | Classificar como alta complexidade; criar caminho de regravação completa |
| Substituir assinatura dependente de qpdf | O módulo atual detecta assinatura e trata proteção por senha; não há assinador existente a substituir | Acrescentar assinatura e validação, com escopo definido |
| Assinatura PAdES de complexidade média | `SignedCms` resolve parte criptográfica; não resolve sozinho integração PDF e conformidade PAdES | Começar com assinatura básica interoperável; separar timestamp e validação de longo prazo |
| CLI e MCP de baixa complexidade | Os fluxos de aplicação ainda dependem de WPF e falta sessão comum | Extrair serviços primeiro; CLI depois; MCP por último |
| Adotar recursos do ArtCraft | A referência pertinente a PDF é `storytold/pdfcraft`; `storytold/artcraft` tem outro foco | Usar PdfCraft como referência de padrões e testes, preservando .NET/WPF |

Há outra distinção importante: o projeto já copia content streams ao duplicar uma página, em `PageTreePlanner.BuildDuplicate`. A dívida restante envolve imagens/recursos compartilhados e anotações, não a ausência universal de copy-on-write.

## O que já está implementado

| Área | Evidência local | Situação |
|---|---|---|
| Visualização e navegação | `Rendering`, `PdfViewerViewModel`, miniaturas, cache com limites | Implementado; desempenho e UX atuais precisam de medição |
| Texto, estilo e inserção | `TextEngine`, comandos e painéis de edição | Implementado para os encodings/fontes aceitos |
| Imagens | `ImageEngine`, inserção, extração e transformação | Implementado com recusas para formatos e compartilhamento |
| Páginas | `PageSequence`, `PageTreePlanner`, comandos de páginas | Implementado; preservação de estruturas ainda limitada |
| Salvamento composto | `DocumentSaveTransaction` e `WriteAndReloadAsync` | Implementado com publicação única |
| OCR e edição de scan | `PageOcrService`, `ScannedEditStore`, painel de regiões | Implementado; continuidade com Undo global incompleta |
| Office | `OfficeExportPipeline` e menus Word/Excel/PowerPoint | Implementado individualmente; lote continua incompleto |
| Segurança existente | `PdfProtector`, `PdfUnprotector`, `SignatureDetector`, `SignatureGate` | Senhas e detecção; sem assinatura nativa ou validação criptográfica completa |
| Testes e CI | Projetos de motor/aplicação, corpus, workflow Windows | Boa infraestrutura; precisa de baseline atual e mais documentos reais |

## Achados prioritários de engenharia

### Ambiente e release precisam de uma validação atual

**Prioridade imediata.** Sem o SDK compatível não há como provar que a versão atual compila. Isso bloqueia o desenvolvimento nesta máquina, mas não significa que um pacote self-contained já publicado precise de SDK para executar.

O trabalho de paleta S30 está presente e não tem validação concluída registrada. Antes de gerar um novo instalador, executar build com avisos como erros, suíte do motor, testes WPF e conferência de edição/salvamento no pacote produzido. Não assumir equivalência entre código-fonte, `artifacts/publish` e executável instalado.

### A sessão do documento ainda depende da janela

**Prioridade alta.** O [MainViewModel](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.App/ViewModels/MainViewModel.cs) tem 2.256 linhas e coordena pilha, páginas, OCR, assinatura, abertura e salvamento. O [viewer](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.UI/Viewing/PdfViewerViewModel.cs) tem 3.835 linhas. O [writer](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs) tem 3.248 linhas. Esses tamanhos são sinais de responsabilidades acumuladas, não provas isoladas de defeitos.

A sessão precisa ser proprietária do estado editável e expor operações à janela. Sem isso, cada recurso novo adiciona outro caminho de estado, limpeza, salvamento e cancelamento. A divisão deve seguir responsabilidades; apenas repartir classes grandes em arquivos não resolve o acoplamento.

### Salvar encerra o histórico de desfazer

**Prioridade alta; comportamento confirmado no código.** `WriteAndReloadAsync` chama `OpenDocumentAsync` depois da publicação. A abertura cria um novo `CommandStack`, e o próprio comentário descreve o reinício da pilha.

Consequência: editar, salvar e pressionar Ctrl+Z não oferece a continuidade esperada em um editor. A solução não é conservar comandos antigos apontando para modelos reanalisados: os offsets e objetos mudam. É necessário um checkpoint de salvamento e um mecanismo de rebase por identidade estável ou snapshots de estado.

### Recuperação existe como componente e falta no fluxo principal

**Prioridade alta; integração ausente nos pontos inspecionados.** Existem `Workspace`, `CommandJournal`, `EditSession` e `RecoveryPrompt`, mas a composição e a abertura da janela criam a pilha diretamente. Não foi encontrado uso de `EditSession` ou recuperação no bootstrap/fluxo principal.

Ligar todos os comandos ao journal e registrar também Undo/Redo. O replay não pode reaplicar comandos desfeitos nem interpretar coalescência como duas alterações independentes incorretas. Usar checkpoints versionados, fingerprint do arquivo e tratamento de gravação interrompida. Se a persistência do journal falhar depois de uma edição em memória, informar que a recuperação ficou incompleta e preservar a sessão.

### A prévia e o PDF gravado precisam compartilhar o estado

**Prioridade alta; limitação indicada pelo código e histórico, ainda sem reprodução visual atual.** Alterações de estilo são aplicadas a comandos, mas a renderização deriva do documento aberto; há pendências históricas de imagem cuja moldura se move antes da tinta. Não concluir que toda edição visual está quebrada sem testar os gestos atuais.

Validar separadamente estilo, inserção, movimentação de imagem e edição de região. Quando a prévia divergir, gerar um documento de trabalho a partir da sessão e renderizar somente as páginas afetadas. Cancelar resultados antigos e identificar o render pela revisão da sessão. Não gravar o original a cada gesto.

### OCR ainda tem um histórico diferente do restante da edição

**Prioridade alta; caminho confirmado.** O painel de regiões registra decisões diretamente por `ScannedEditStore.AdicionarDecisao`; esse caminho não entra na pilha global. Camadas OCR também ficam pendentes no viewer.

Converter aplicação/remoção de decisão e substituição de camada em comandos da sessão. Undo precisa restaurar imagem, texto pesquisável e decisão visual juntos. Uma página deve ser identificada por documento e `PageEntry.Id`; posição visível e `SourceIndex` são mapeamentos, não identidades intercambiáveis.

### Estrutura válida não equivale a resultado correto

**Prioridade alta.** A validação passada à transação abre o temporário com `_documentService.Open`. Isso não compara conteúdo, não renderiza todas as páginas e não comprova preservação de campos, destinos ou imagens.

Manter essa abertura rápida e complementar a validação por tipo de operação: páginas esperadas, texto alterado extraível, geometria, integridade de estruturas e render das regiões afetadas. Rodar `qpdf --check` e comparação visual no corpus. O selo mostrado ao usuário deve corresponder exatamente à verificação realizada.

### Formulários e navegação estrutural têm lacunas reais

**Prioridade alta para quem preenche documentos.** Classificar uma página como `FORM` não implementa preenchimento. Falta ler campos, mostrar widgets editáveis, atualizar valores e appearance streams. Até entregar esse fluxo, explicar na interface que o formulário foi detectado e quais ações estão disponíveis.

`MergePipeline` já avisa que campos não são mesclados e destinos de marcadores podem ficar incorretos. `PageTreePlanner` remove anotações de duplicatas e produz avisos. Completar a preservação ou recusar o caso com explicação antes de produzir um documento incompleto.

### A decisão de editabilidade usa informações insuficientes em alguns casos

**Prioridade média.** `SuporteDeGravacao` varre bytes em busca de marcadores; o próprio código reconhece falsos positivos, por exemplo texto literal `/ObjStm`. `EditableCopyPreparer` já oferece normalização e reconfere a cópia.

Substituir gradualmente a detecção por inspeção estrutural via adapter de análise. Mostrar capacidade por operação: pode visualizar, editar texto, editar imagem, preencher ou salvar. A meta é reduzir recusas indevidas sem relaxar as recusas que protegem o resultado.

### Assinatura detectada não significa assinatura validada

**Prioridade média; corrigir a precisão das mensagens.** `SignatureDetector` declara que não valida certificados. A afirmação atual de que qualquer edição invalida toda assinatura é ampla demais: bytes de uma revisão anterior podem continuar assinados, enquanto a nova revisão registra modificações que podem ser permitidas ou proibidas.

Manter a decisão conservadora de edição até existir validação, mas distinguir presença de assinatura, integridade da revisão assinada, confiança do certificado e permissão de mudanças (`DocMDP`/`FieldMDP`). Não prometer preservação de assinatura ao normalizar ou regravar um arquivo.

## O que aproveitar do PdfCraft

O PdfCraft é uma referência útil de desenho, não uma base que exige reescrever este editor em Rust. A versão consultada também usa o renderer `hayro`; portanto, a descrição de implementação própria não deve ser interpretada como ausência de bibliotecas externas. Seu roadmap registra limitações em edição de conteúdo, OCR, Office e outras áreas; recursos anunciados não equivalem a qualidade comprovada para os nossos arquivos. [Manifesto de dependências](https://github.com/storytold/pdfcraft/blob/1c33e6f851fc4a75805c9d3504c578a7623bbac5/Cargo.toml), [roadmap](https://github.com/storytold/pdfcraft/blob/1c33e6f851fc4a75805c9d3504c578a7623bbac5/ROADMAP.md).

| Padrão externo observado | Aplicação proposta aqui |
|---|---|
| Fachada de sessões e histórico | `PdfDocumentSession` comum à UI e à futura CLI |
| Documento de trabalho atualizado após edição | Prévia baseada nos mesmos planos usados no salvamento |
| Overlay de objetos modificados | Writer com alocação central de objetos e alterações por referência |
| Anotações com aparência | Marca-texto e notas persistentes, com `/AP` |
| Formulários com aparência regenerada | Preenchimento consistente em leitores externos |
| Tarja com verificação e regravação | Remoção real e checagem de resíduos antes da publicação |
| Catálogo de ferramentas | Mesmos serviços e contratos para menu, lote, CLI e MCP |

A fachada e o documento de trabalho aparecem no [engine](https://github.com/storytold/pdfcraft/blob/1c33e6f851fc4a75805c9d3504c578a7623bbac5/crates/engine/src/lib.rs). O overlay aparece no [COS](https://github.com/storytold/pdfcraft/blob/1c33e6f851fc4a75805c9d3504c578a7623bbac5/crates/cos/src/document.rs). As implementações de [anotações](https://github.com/storytold/pdfcraft/blob/1c33e6f851fc4a75805c9d3504c578a7623bbac5/crates/annot/src/appearance.rs) e [formulários](https://github.com/storytold/pdfcraft/blob/1c33e6f851fc4a75805c9d3504c578a7623bbac5/crates/forms/src/lib.rs) são referências para interoperabilidade.

Preservar PDFium, PdfPig, qpdf, RapidOCR e os módulos Office enquanto cumprirem seus contratos. Reaproveitar algoritmos e ideias por implementação própria em C#. Uma integração Rust por FFI acrescentaria empacotamento, ABI e suporte; só considerar se uma prova de conceito demonstrar benefício superior ao custo.

O workspace do PdfCraft declara `MIT OR Apache-2.0`; ativos de marca têm licença separada. Se futuramente houver reutilização de código, registrar origem/licença e cumprir os avisos pertinentes. Não reutilizar logotipos ou identidade visual da ArtCraft. [Licença de marca](https://github.com/storytold/pdfcraft/blob/1c33e6f851fc4a75805c9d3504c578a7623bbac5/docs/brand/LICENSE-brand.txt).

## Arquitetura de implantação proposta

```text
WPF e ViewModels                     CLI e futuro MCP
          |                                 |
          +------------ serviços -----------+
                           |
                    PdfDocumentSession
          identidade, revisão, comandos, checkpoint
             páginas, objetos, capacidades e eventos
                           |
             DocumentSaveTransaction existente
                 política de gravação explícita
                           |
       adapters de análise, render, OCR e escrita
```

`PDFStudio.Core` define a sessão e contratos de capacidades, estado OCR e gravação. As implementações OCR/Rendering/Analysis continuam nos projetos específicos. Se a composição exigir um módulo `PDFStudio.Application`, ele referencia esses projetos e o Core; o Core nunca referencia projetos que já dependem dele. A sessão não recebe `Window`, `MessageBox`, controles ou Dispatcher WPF.

Usar `DocumentId` para separar documentos e preservar os `PageEntry.Id` existentes dentro da sessão. Acrescentar identidade de objetos quando necessária ao rebase. Exportação e preview trabalham com snapshots de revisão; publicação confirma a revisão capturada e só então atualiza o checkpoint.

Separar quatro políticas: edição incremental; produção de novo documento; regravação sanitizada; assinatura. Atomicidade se aplica a todas, mas preservação do prefixo original somente ao caminho incremental suportado. PDFs normalizados já têm outra base de bytes.

## Plano por fases com critérios de conclusão

As estimativas são esforço preliminar de um desenvolvedor experiente, com testes e correções, não datas prometidas. Reestimar após a baseline. Fases de alto risco exigem prova de conceito antes de compromisso de entrega.

| Fase | Prioridade | Dependências | Esforço inicial | Resultado |
|---|---|---|---|---|
| 0 Baseline e release atual | Imediata | Nenhuma | 2 a 4 dias úteis | Build/testes/instalação reproduzíveis |
| 1 Sessão e OCR no histórico | Alta | 0 | 6 a 10 dias | Estado central e Undo coerente |
| 2 Prévia e salvamento contínuo | Alta | 1 | 6 a 10 dias | Edição visível e histórico após salvar |
| 3 Recuperação de trabalho | Alta | 1 e 2 | 4 a 7 dias | Checkpoints e recuperação na janela |
| 4 Objetos e preservação estrutural | Alta | 1; estabilizar com 2 | 8 a 15 dias | Base para campos, anotações e recursos locais |
| 5 Formulários e anotações | Alta | 2 e 4 | 10 a 18 dias | Ferramentas diárias interoperáveis |
| 6 Lote e CLI | Média | 1 e 3; operações já prontas | 5 a 10 dias | Automação reutilizando o motor |
| 7 Tarja permanente | Média, alta se exigida pelo uso | 4 e política de regravação | Spike de 3 a 5 dias; reestimar | Remoção verificável de dados |
| 8 Assinatura e validação | Média | 4 e política de assinatura | Spike de 3 a 5 dias; reestimar | Assinatura básica interoperável |
| 9 MCP | Baixa | 6 | 3 a 6 dias | Acesso local opcional aos serviços |

### Fase 0 Baseline e release atual

- Preparar o SDK definido em `global.json`; verificar resolução do executável e dependências nativas.
- Compilar a árvore atual, incluindo S30; executar testes do motor e controles WPF.
- Conferir paleta, bindings e cor no PDF salvo, conforme o roteiro da S30.
- Comparar versão/hashes do pacote produzido com a instalação usada na validação.
- Criar uma lista de capacidades atuais, incluindo edição de scans, campos, fontes e lote.

**Concluída quando:** build com zero erros/avisos, suítes aprovadas, fluxos essenciais conferidos e pacote instalado em Windows limpo sem SDK. Se algum passo falhar, registrar reprodução e corrigir antes da refatoração.

### Fase 1 Sessão e OCR no histórico

- Introduzir a sessão por adaptação dos componentes atuais, mantendo `DocumentSaveTransaction`.
- Centralizar `IsDirty`, eventos, páginas, camadas e decisões OCR.
- Introduzir comandos para decisões de região e substituição de camada OCR.
- Migrar abertura como preparação de candidato seguida de troca da sessão, preservando B08.
- Separar serviços de documento, exportação e OCR do `MainViewModel`.

**Concluída quando:** texto, páginas, imagens e OCR compartilham Undo/Redo; alternar documentos não vaza estado; as regressões B01 a B12 continuam aprovadas. O Core compila sem referência a WPF ou projetos dependentes.

### Fase 2 Prévia e salvamento contínuo

- Materializar uma revisão de trabalho, inicialmente usando o writer existente em arquivo privado.
- Renderizar páginas alteradas; cancelar tarefas e descartar resultados de revisões antigas.
- Preservar posição, zoom e seleção durante refresh.
- Introduzir checkpoint e rebase para manter Undo após salvar, sem reutilizar offsets inválidos.
- Tratar separadamente falha de gravação e arquivo publicado cuja reabertura falhou.
- Manter candidatos/estado vivo até o resultado final, com opção de recuperação/reabertura.

**Concluída quando:** editar → ver resultado → salvar → desfazer → salvar produz a alteração inversa; dois salvamentos consecutivos preservam integridade. Prévia e reabertura correspondem em texto, estilo e imagens no corpus definido.

### Fase 3 Recuperação de trabalho

- Ligar workspace/journal à sessão real, com schema e deserialização de cada comando suportado.
- Persistir checkpoints de estado e eventos de Undo/Redo; definir comportamento da coalescência.
- Oferecer recuperar ou descartar no startup, sem sobrescrever o original automaticamente.
- Detectar original alterado externamente e journal truncado/incompatível.
- Proteger temporários e dados de recuperação de PDFs protegidos; não gravar senhas no journal.
- Expor estado de recuperação ao usuário se o disco falhar.

**Concluída quando:** encerrar o processo após alterações de texto/página/OCR recupera o último checkpoint confirmado. Cancelar recuperação preserva os arquivos. Um comando desfeito antes da falha não volta aplicado.

### Fase 4 Objetos e preservação estrutural

- Definir objetos tipados, referências, alocador e overlay somente para estruturas necessárias.
- Reutilizar parser existente por adapters; não iniciar parser/renderizador completo próprio.
- Substituir detecção por marcadores por inspeção estrutural nos casos já cobertos.
- Implementar clonagem local de imagem e resources compartilhados; manter edição global como opção explícita.
- Remapear destinos, links, campos e anotações em move/delete/duplicate/merge/split.
- Expandir suporte a xref/ObjStm gradualmente; manter normalização via qpdf como fallback explícito.

**Concluída quando:** editar a imagem de uma página não muda outra sem escolha explícita; duplicatas mantêm anotações independentes; destinos e campos sobrevivem às operações cobertas. Casos ainda não suportados são recusados antes de produzir perda silenciosa.

### Fase 5 Formulários e anotações

Implementar formulários primeiro se forem o principal uso do editor. Ler árvore de campos, nomes completos, propriedades herdadas, `/Tx`, `/Btn` e `/Ch`; atualizar `/V`, `/AS` e `/AP`. Testar campos repetidos, Unicode, página rotacionada e valores longos. XFA e JavaScript ficam fora do primeiro escopo e devem ser identificados com explicação.

Adicionar marca-texto, sublinhado e nota; depois retângulo, linha e desenho livre. Persistir appearances, estilos e comentários em comandos da sessão. Flatten de formulário deve compor a aparência na página e remover as estruturas interativas correspondentes; não é apenas apagar `/AcroForm`.

**Concluída quando:** preencher/anotar, salvar e abrir em PDFium, navegador e outro leitor mantém valores e aparência; Undo funciona; flatten preserva visual e remove os campos-alvo. Não depender apenas de `/NeedAppearances`.

### Fase 6 Lote e CLI

- Completar `BatchRequest` com formato Office e opções OCR; reutilizar `OfficeExportPipeline` e `PageOcrService`.
- Validar modelos, destinos, colisões e capacidade antes de iniciar o lote.
- Manter merge como operação de muitos documentos para um, com contrato próprio.
- Criar `PDFStudio.Cli` sem WPF, com operações de info, texto, merge, split, OCR e exportação.
- Expor JSON, códigos de saída, cancelamento e resultado por arquivo.

**Concluída quando:** as mesmas entradas/opções produzem saídas equivalentes pela janela e CLI; OCR e Office deixam de estar indisponíveis no lote. Um item com erro não publica saída parcial nem interrompe todos os demais indevidamente.

### Fase 7 Tarja permanente

O [motor de tarja](https://github.com/storytold/pdfcraft/blob/1c33e6f851fc4a75805c9d3504c578a7623bbac5/crates/redact/src/lib.rs) remove conteúdo e verifica resíduos; ele solicita regravação completa. O [writer](https://github.com/storytold/pdfcraft/blob/1c33e6f851fc4a75805c9d3504c578a7623bbac5/crates/cos/src/writer.rs) possui caminho que grava objetos alcançáveis. Esse é o requisito central que falta à proposta original.

- Separar marcar região de aplicar remoção permanente.
- Remover glifos, camada OCR, imagens e conteúdo em Form XObjects; tratar recursos compartilhados por cópia local.
- Tratar caminhos vetoriais, máscaras, links, campos, metadados e estruturas que exponham o dado.
- Publicar novo arquivo regravado sem revisões antigas e objetos descartados; normalizar com qpdf, isoladamente, não prova sanitização.
- Recusar sem publicar quando não for possível interpretar/verificar o conteúdo-alvo.
- Definir se o primeiro escopo preserva vetores ou usa rasterização explícita das páginas afetadas; rasterização perde capacidades e também precisa excluir os dados originais da saída.

**Concluída quando:** o dado removido não aparece na extração, OCR embutido, objetos antigos ou revisão recuperável do arquivo de saída. Inspecionar streams decodificados e usar extrator independente, além de render. Não confundir sanitização do PDF gerado com apagar backups/originais do usuário.

### Fase 8 Assinatura e validação

O [módulo de assinatura do PdfCraft](https://github.com/storytold/pdfcraft/blob/1c33e6f851fc4a75805c9d3504c578a7623bbac5/crates/sign/src/lib.rs) diferencia CMS, certificados e integração PDF. A proposta .NET precisa manter essa separação.

- Definir primeiro suporte a certificado A1/PFX e store do Windows; A3 exige integração específica posterior.
- Implementar reserva de `/Contents`, `/ByteRange`, digest e CMS detached via biblioteca criptográfica consolidada.
- Distinguir integridade, confiança, validade temporal e modificações permitidas.
- Testar assinatura incremental e falhas de certificado/espaço reservado.
- Não declarar PAdES B-B somente por gerar PKCS#7; comprovar perfil e interoperabilidade.
- Tratar timestamp/TSA, revogação e LTV em escopos posteriores, com rede opcional explícita.

**Concluída quando:** um verificador independente confirma a assinatura; modificar bytes cobertos é detectado; o app não informa confiança sem validação. Imagem de assinatura/carimbo visual nunca é apresentada como assinatura criptográfica.

### Fase 9 MCP

Usar os serviços e catálogo da CLI; iniciar por escolha explícita via `stdio`, sem servidor de rede automático. O [MCP do PdfCraft](https://github.com/storytold/pdfcraft/blob/1c33e6f851fc4a75805c9d3504c578a7623bbac5/crates/automation/src/mcp.rs) fornece uma referência desse transporte.

Restringir arquivos à raiz configurada, incluindo caminhos resolvidos, links e junctions do Windows. Validar schema, distinguir leitura/escrita e exigir operação de save para publicar alterações em memória. Conteúdo do PDF é dado; não deve controlar permissões das ferramentas.

**Concluída quando:** um cliente local consegue inspecionar e executar uma operação suportada; tentativas de acessar fora da raiz falham; cancelamento não publica documento parcial.

## Critérios para considerar o editor básico pronto

| Fluxo | Evidência exigida |
|---|---|
| Abrir PDF digital, scan e protegido | Janela responde; capacidades e limitações são visíveis |
| Editar texto e aplicar estilo/cor | Prévia correta e extração/render do arquivo reaberto |
| Inserir e mover imagem | Tinta e seleção acompanham a operação; páginas não-alvo permanecem corretas |
| Reordenar e duplicar com OCR | Camada e imagem seguem a identidade da página |
| Salvar e salvar novamente | Integridade estrutural e fidelidade fora das regiões alteradas |
| Undo após salvar | História continua e o próximo save grava o estado restaurado |
| Falha de disco ou abertura | Estado e trabalho pendente continuam acessíveis |
| Queda do processo | Recuperação do último checkpoint confirmado |
| Campos interativos | Aviso explícito enquanto indisponível; valores/apparances após implementação |
| Pacote final | Instalação limpa, execução offline e hashes da versão validada |

Não existe garantia útil de funcionar com todo PDF. Definir matriz de suporte e recusar casos fora dela. A qualidade deve ser medida pelos fluxos acima e por documentos representativos, não apenas pelo número de testes.

## Validação e implantação das entregas

Executar os comandos a partir de `D:\editor_pdf`, depois de preparar o SDK:

```powershell
pwsh -File PDFStudioLocal/tools/build.ps1
dotnet test PDFStudioLocal/tests/unit/PDFStudio.Tests.Unit/PDFStudio.Tests.Unit.csproj -c Release --no-build
dotnet test PDFStudioLocal/tests/app/PDFStudio.Tests.App/PDFStudio.Tests.App.csproj -c Release --no-build
```

Os scripts de preparo já existentes devem ser usados quando faltarem dependências. Para os testes de UI, manter regressões de controles/bindings além de testes de ViewModel. Acrescentar casos que demonstram comportamento, especialmente identidade de páginas, falha de publicação e recuperação; não criar testes que apenas repetem a implementação.

Ampliar o corpus com documentos públicos ou autorizados de Word/Excel/browser/scanner, fontes subset, múltiplas colunas, páginas rotacionadas, formulários e assinaturas. Usar limites de tempo/memória e regressões para arquivos defeituosos; não executar corpus hostil sem limites de processo.

Cada fase deve resultar em alteração revisável, testes correspondentes e registro de capacidades. Preservar os arquivos de trabalho existentes. Gerar pacote piloto em pasta separada e validar antes de substituir a instalação de uso diário. Manter o instalador anterior e hashes para voltar à versão anterior, sem converter automaticamente dados de recuperação incompatíveis.

As primeiras entregas devem ser: **baseline atual → sessão com OCR no Undo → prévia e histórico após salvar → recuperação**. Formulários e preservação estrutural vêm em seguida. Essa sequência resolve o funcionamento cotidiano antes de assumir os riscos de tarja permanente, assinatura e automação por agentes.
