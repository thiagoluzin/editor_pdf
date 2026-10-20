# Entrega do candidato local 1.0.4 — 11/10/2026

**Resultado: candidato portátil produzido e validado no ambiente local; publicação ainda não aprovada.** Os dois defeitos de encerramento foram corrigidos, a recuperação de publicação foi implementada e a última verificação completa passou. Faltam a instalação em ambiente limpo e quatro partes do roteiro manual, discriminadas nas seções 7 e 9. Não houve commit, push, publicação externa ou substituição da instalação de produção.

Evidências desta entrega: [artifacts/candidato-estavel-20261011](../artifacts/candidato-estavel-20261011/). Caminhos abreviados neste relatório são relativos a essa pasta, salvo indicação contrária. O código de referência do Git é `6d28cc9a89a170c451b25c2b8e627a702e99b4f0`; a entrega inclui alterações recebidas e as correções desta execução.

## 1. Escopo desta versão

- Encerramento coordenado do índice SQLite, serviço de busca e sessão da aplicação.
- Fechamento seguro da janela real de compressão durante estimativa, renderização e escrita.
- Registro persistente e recuperação de publicações interrompidas, com preservação de conflitos.
- Preservação de R01–R06, S30 e identidade de caminhos de exportação/compressão.
- Mensagens de capacidades e limitações, versão 1.0.4 e publicação self-contained em destino novo.
- Correções encontradas durante esta validação: rotação de páginas novas/duplicadas; custo quadrático na atualização do índice; mensagem de Word editável; estrutura do PowerPoint que exigia reparo no consumidor real.

O estado recebido foi preservado em `estado-recebido.zip`, `estado-recebido.patch`, `status-recebido.txt` e `hashes-recebidos.json`. Falhas e pacotes intermediários foram mantidos. O histórico dos documentos não foi substituído por declarações retroativas de aprovação.

O inventário [INVENTARIO.md](../artifacts/candidato-estavel-20261011/INVENTARIO.md), os arquivos `inventory-all.csv/json`, o diff `review-all.patch` e `sources-review.zip` incluem todos os fontes rastreados e novos não ignorados, inclusive os testes e o processo auxiliar de interrupção. Os artefatos ignorados pelo Git precisam acompanhar a entrega separadamente. O arquivo avulso com nome igual ao hash da base já existia e foi preservado, sem papel no build.

## 2. Causa e correção dos dois defeitos de encerramento

### SQLite e indexação

O fechamento cancelava a indexação e descartava a conexão antes de a tarefa terminar. A inserção podia continuar dentro de uma transação com a conexão já fechada; também havia risco de progresso de uma sessão antiga atualizar a seguinte.

`SearchIndex` agora sincroniza inserção completa, consulta, contagem e descarte. O estado de fechamento impede novas operações antes de aguardar as já admitidas. `DocumentSearchService` possui explicitamente o índice, o extrator, o cancelamento e a tarefa de construção; contabiliza operações admitidas, observa falhas e faz descarte idempotente após sua conclusão. `MainViewModel` invalida referências da sessão antiga e aguarda o encerramento antes de liberar visualizador e miniaturas. A janela principal aguarda esse fluxo sem bloquear o Dispatcher com `Wait()` ou `.Result`.

As regressões com barreiras estão em `SearchLifetimeTests.cs` e `SessionTests.SearchLifetime.cs`: extração em andamento, intervalo antes de inserir, transação pausada, consulta concorrente, cancelamento/descarte repetido, troca de documento, progresso antigo e salvar/reabrir/fechar. Testes de sessão usam o MainViewModel real; não são apresentados como roteiro manual.

Uma verificação completa posterior detectou 32.529 ms no caso de 300 páginas, acima do limite original de 30.000 ms. A investigação identificou exclusões por página sem índice SQL. Foi acrescentado `hits_page`, com migração da versão do esquema de 1 para 2. O limite do teste foi preservado.

### Compressão

A estimativa terminava depois de a janela descartar o ViewModel, e a continuação de `OnLoaded` chamava renderização sobre um objeto descartado. A exceção escapava pelo evento WPF `async void`.

O ViewModel agora possui cancelamento de ciclo de vida e controle das operações ativas. Conclusões tardias são rejeitadas; não iniciam renderização nem atualizam estado visual depois do fechamento. Bitmaps e tokens são liberados conforme a posse da operação. A janela acompanha a inicialização e trata/loga falhas na fronteira do evento, exibindo erro somente enquanto está ativa. A escrita usa arquivo intermediário próprio e verifica cancelamento antes de instalar a saída, evitando que uma operação encerrada publique depois.

`CompressionLifetimeTests` abre a janela WPF real, pausa estimativa/renderização/compressão, fecha a janela e libera a operação. Verifica ausência de exceção não tratada e renderização tardia. `CompressionPublicationTests` cobre a escrita cancelada. Os 19 testes de identidade de caminhos permanecem na suíte: `FilePath` orienta nome/cabeçalho, `SourcePath` alimenta o motor e destinos iguais ao original/snapshot são recusados.

## 3. Garantias e limites da recuperação

`PublicationRecovery` registra ID, versão, caminhos e hashes em JSON persistente. O registro é descarregado e mantido sob posse exclusiva enquanto o processo publica. `ProtectedPdfPublication` usa comparação de identidade/conteúdo e operações protegidas de arquivos, sem substituir automaticamente um destino que passou a existir. A inicialização do aplicativo procura transações incompletas e oferece recuperação ou salvamento de cópia quando há conflito.

Foram interrompidos exclusivamente processos auxiliares criados pelo teste, em quatro pontos: antes de mover o destino antigo (`Prepared`), depois do backup (`BackupCreated`), antes de instalar (`BeforeInstall`) e depois de instalar antes da limpeza (`Installed`). O pai aguarda a liberação efetiva da posse do registro: o término do PID sozinho não provou liberação imediata de todos os handles.

As dez regressões de recuperação verificam revisão íntegra recuperável, repetição idempotente, destino ocupado, registro truncado/estranho, alterações externas no destino/backup/arquivo preparado e falhas de escrita/read-only. A cobertura de permissão é de caminhos sem escrita e atributo somente leitura; não representa uma matriz completa de ACLs Windows.

Regras demonstradas:

- Destino existente e divergente é preservado. Não há sobrescrita automática de alteração externa.
- Destino ausente pode ser restaurado usando uma revisão verificada pertencente à transação.
- Nova revisão já instalada e reconhecida permite limpeza dos temporários comprovadamente próprios.
- Registro inválido, arquivo alterado ou dúvida de identidade preservam os arquivos para análise.
- A janela de recuperação foi exercitada no aplicativo: salvou `document-recuperado.pdf` e preservou byte a byte o destino existente. Evidências `ui/crash-startup/` e capturas 22–23.

**Limites:** os testes demonstram interrupção de processo, não resistência a queda de energia, falha física de armazenamento ou todo sistema de arquivos. O mecanismo protege uma revisão já preparada para publicação; não é autosave das edições ainda em memória. Na situação de conflito demonstrada, registro e arquivo preparado foram mantidos deliberadamente.

## 4. Matriz atual de capacidades

O menu **Ajuda > Capacidades e limitações** consolida os limites. A coluna de evidência distingue testes automatizados de interação visual.

| Área | Disponível | Limites e comunicação na interface | Evidência atual |
|---|---|---|---|
| Visualização e busca | Renderização local, navegação, índice e busca textual | PDFs sem camada textual precisam de OCR; falhas de abertura têm mensagem. Encerramento cancela a sessão | Suíte de renderização/busca, `SearchLifetimeTests`, testes de sessão; captura 02. Busca manual durante indexação ativa pendente |
| Edição e inserção de texto | Editar texto compatível e inserir novos blocos | Objetos/fontes fora do suporte são recusados pelo inspetor; não há promessa de edição arbitrária de qualquer PDF | Regressões de edição/R01–R06; capturas 03–04, texto extraído das saídas |
| Estilo e cores | Controles de estilo e paleta S30 em edição/inserção | Aplicação sujeita ao suporte do objeto/fonte; inspetor e Ajuda informam o limite | `TextColorPaletteTests`, PDFs e imagens `palette-*`; cor vermelha salva no roteiro |
| Imagens | Inserir, extrair, substituir, mover, redimensionar e remover | Alpha/SMask incompatível é recusado com motivo; proporção incompatível é recusada quando preservar proporção está habilitado | Suítes ImageEngine/edição; capturas 31–34, três JSONs `image-*-validation`; pixels extraídos/substituídos comparados |
| Páginas | Girar, mover, duplicar e remover | Duplicação com anotações/campos é recusada ao salvar; tooltip e Ajuda avisam. Formulários completos não disponíveis | S15 e `RotatedNewPageTests`; capturas 09–11, qpdf e rotação. Movimento por gesto manual pendente |
| OCR e scans | OCR local, edição de região, prévia, reaplicação e histórico local | Histórico separado do Undo global; mudar texto invalida prévia. Imagem sem suporte é recusada com explicação | Regressões ScannedEdit/painel; capturas 08 e 12–17, OCR no pacote final na 30; comparação de região |
| Salvar / Salvar como | Revisão protegida, nova identidade, recuperação de publicação interrompida | Salvar reinicia Undo; tooltips informam. Conflitos preservam arquivos e oferecem cópia. Não recupera edições ainda não salvas | DocumentSaveTransaction, identidade e recuperação; duas gravações, reabertura e SaveAs byte a byte |
| Office | Word, Excel e PowerPoint, com nome/pasta baseados no documento aberto | Pode alterar layout; Excel só exporta tabelas detectadas; avisos e Ajuda pedem conferência no consumidor. Conversão Office→PDF depende de LibreOffice | OfficeExportPipeline/S23, conteúdo XML; Word/Excel/PowerPoint LTSC 2024 abertos. Capturas 24, 26–29. Seis testes LibreOffice ignorados |
| Compressão | Estimativa, amostra e gravação de cópia | Economia depende do conteúdo; destinos original/snapshot recusados, fechamento não publica conclusão tardia | 19 testes de identidade preservados, regressões de ciclo de vida/publicação, captura 05 e qpdf |
| Senha e assinatura | Abertura de PDF protegido e detecção de assinatura no escopo atual | Diálogo pede senha; Ajuda explicita que detectar não assina nem valida criptograficamente | Suíte Security/abertura; captura 07 mostra só o diálogo. Abertura protegida manual não concluída |
| Lote | Operações habilitadas no catálogo existente | OCR e Office indisponíveis no lote; catálogo e Ajuda explicitam | Suíte Batch no verify-6; não foi feita nova execução manual de lote nesta entrega |

Na validação de páginas foi reproduzido `KeyNotFoundException` após girar, duplicar, remover a original e salvar. `PageTreePlanner` passou a atualizar também objetos novos; duas regressões verificam páginas novas/duplicadas, rotação, ordem, qpdf e PDFium. A recusa de duplicação com anotações foi fortalecida para garantir original intacto e ausência de saída parcial.

No PowerPoint, validade OpenXML não bastou: o Microsoft PowerPoint pediu reparo na primeira saída. Faltavam a relação de retorno layout→master e um tema. O exportador agora gera essas relações e tema próprio; testes verificam o grafo e o esquema. Duas apresentações novas, de três páginas e de uma página scan, abriram no consumidor sem reparo. A saída antiga e a captura 25 foram preservadas como falha. A estrutura foi confrontada com a documentação Microsoft sobre [apresentações](https://learn.microsoft.com/en-us/office/open-xml/presentation/working-with-presentations) e [criação de documentos](https://learn.microsoft.com/en-us/office/open-xml/presentation/how-to-create-a-presentation-document-by-providing-a-file-name).

## 5. Testes executados e códigos de saída

Comando de verificação completa: `pwsh -NoProfile -File PDFStudioLocal/tools/verify.ps1`. Build Release com `-warnaserror`; a aplicação não desativa mais avisos como erros. SDK usado: 10.0.401. Cada linha abaixo aponta ao prefixo de `.log`, `.exit` e, quando capturado separadamente, `.trx` na pasta de evidências. Resultados intermediários não substituem a verificação final.

| Execução | Saída | Resultado / investigação |
|---|---:|---|
| sqlite-build | 1 | Teste novo usava overload obsoleto de Assert.Throws para tarefa; corrigido para asserção assíncrona |
| sqlite-unit / sqlite-app | 0 / 0 | 14 motor e 52 aplicação aprovados |
| compression-app | 0 | 22 aprovados |
| recovery-unit | 1 | 22 aprovados, 2 falhas: liberação tardia da posse após encerrar processo e recusa read-only ainda incompleta |
| recovery-unit-2 | 0 | 24 aprovados após correções |
| lifetimes-final | 0 | 57 aprovados no conjunto selecionado |
| verify-1 | 1 | Build bloqueado por DLL em uso pela instância de desenvolvimento desta revisão; instância encerrada normalmente |
| verify-2 | 0 | Build 0/0; 1.488 motor, 6 ignorados; 85 aplicação |
| pages-before-fix | 1 | Duas regressões reproduziram defeito de rotação de páginas novas |
| pages-after-fix | 0 | 61 aprovados após corrigir PageTreePlanner |
| verify-3 | 1 | Build 0/0; 1.489 motor aprovados, 1 falha de desempenho, 6 ignorados; aplicação não executada pelo script após falha |
| index-performance-fixed | 0 | 10 aprovados com índice hits_page; limite original preservado |
| verify-4 | 0 | Build 0/0; 1.490 motor, 6 ignorados; 85 aplicação |
| verify-5 | 0 | Mesmo resultado; mensagem Word corrigida; ainda anterior à correção do grafo PowerPoint |
| **verify-6 — final** | **0** | **Build: zero avisos/erros; motor: 1.490 aprovados, 6 ignorados; aplicação: 85 aprovados** |
| candidate-app-binaries | 0 | Os 85 testes de aplicação aprovados usando as 16 DLLs PDFStudio.* efetivamente distribuídas |
| publish / publish-final | 0 / 0 | Distribuições em duas pastas distintas, anteriores preservadas |
| package-validation-initial | 1 | Comparação inicial detectou App.dll RID diferente do build sem RID; validação ajustada para executar os 85 testes sobre os binários publicados |
| package-validation-final | 0 | Todas as 16 DLLs conferem com a cópia testada; manifesto, ZIP e ausência de dados indevidos conferidos |
| output-validation | 0 | Sete PDFs aprovados pelo qpdf; comparação de texto/páginas/pixels; três pacotes Office XML/ZIP inspecionados |

`package-validation.log/.exit` e `package-validation-initial.log/.exit` preservam a mesma tentativa inicial, não duas tentativas distintas. Verificações adicionais das imagens estão em `image-output-validation.json`, `image-extraction-validation.json` e `image-replacement-validation.json`: qpdf 0, imagem extraída idêntica e imagem substituída idêntica à escolhida.

Os seis ignorados decorrem de LibreOffice não localizado, sem instalação adicional:

1. `S23aEvidenciaTests.LibreOffice_AbreOPptxGerado`.
2. `S16aOfficeTests.Office_do_corpus_converte_em_pdf_de_verdade`.
3. `S16aOfficeTests.Timeout_mata_o_processo_e_nao_deixa_soffice_pendurado`.
4. `S16aOfficeTests.Merge_com_docx_inclui_as_paginas_do_office`.
5. `S16aOfficeTests.Formato_fora_dos_validados_e_recusado_com_motivo`.
6. `S16aOfficeTests.Conversao_nao_depende_de_rede`.

Abertura no Microsoft Office não substitui esses testes de conversão por LibreOffice. `test-results.json` e `exit-codes.json` indexam os resultados preservados.

## 6. Repetições limitadas dos cenários concorrentes

Foram fixadas antes de cada série exatamente três rodadas, conforme `plano-repeticoes.txt` e `plano-repeticoes-final.txt`. A segunda série ocorreu após as correções de páginas/índice. Não houve repetição até passar nem alteração de timeouts, asserções ou paralelismo para obter aprovação.

| Série | Rodada | Motor | Aplicação | Códigos de saída |
|---|---:|---:|---:|---|
| repeat | 1 | 15 aprovados | 8 aprovados | 0 / 0 |
| repeat | 2 | 15 aprovados | 8 aprovados | 0 / 0 |
| repeat | 3 | 15 aprovados | 8 aprovados | 0 / 0 |
| final-repeat | 1 | 15 aprovados | 8 aprovados | 0 / 0 |
| final-repeat | 2 | 15 aprovados | 8 aprovados | 0 / 0 |
| final-repeat | 3 | 15 aprovados | 8 aprovados | 0 / 0 |

Filtros: `SearchLifetimeTests` e `PublicationRecoveryTests` no motor; `ClosingOrSwitchingWhileExtracting`, `QueuedProgressFromOldSession`, `SaveReopenThenImmediateClose`, `CompressionLifetimeTests` e `CompressionPublicationTests` na aplicação. As alterações posteriores foram de exportação Office/mensagens e script de empacotamento; os mecanismos concorrentes permaneceram iguais. A suíte completa final foi executada depois de todas as alterações de produto.

## 7. Fluxos de interface realmente conferidos

Interação com janelas reais em cópias sintéticas do corpus, sem modificar documentos pessoais. Capturas e saídas em `ui/`. Testes automatizados complementam, mas não substituem as quatro lacunas manuais abaixo.

| Nº | Fluxo | Resultado e evidência |
|---:|---|---|
| 1 | Abrir digital, scan e protegido | **Parcial.** Digital e scan abertos. Diálogo de senha exibido na captura 07, mas a automação não conseguiu inserir a senha; abertura protegida foi cancelada e permanece pendente |
| 2 | Buscar durante indexação | **Parcial.** Busca real retornou seis resultados (02); não foi comprovado que a indexação ainda estava ativa nesse instante. A interlevação é coberta por barreiras automatizadas |
| 3 | Texto, estilo e cor | Conferido: título “Revisao local 1.0.4” e cor vermelha persistidos; capturas 03–04 e texto extraído |
| 4 | Inserir texto | Conferido: “Texto inserido na segunda revisao”, salvo e reaberto |
| 5 | Imagens suportadas | Conferido no pacote final: inserir, mover, redimensionar, remover e desfazer, extrair, substituir, salvar/reabrir. Capturas 31–34. Alpha incompatível e proporção divergente foram recusados com motivo antes da substituição RGB válida |
| 6 | Girar, mover, duplicar, remover | **Parcial.** Girar/duplicar/remover/salvar/reabrir conferidos após correção, três páginas, rotações [90,0,0]. Gesto de mover não confirmou mudança de ordem; movimento manual pendente, ordem coberta por testes |
| 7 | Desfazer/refazer antes de salvar | Conferido: quatro miniaturas após Undo e três após Redo (09–10); remoção de imagem também desfeita |
| 8 | Salvar duas vezes e reabrir | Conferido em texto, páginas, scan e imagem. Saídas verificadas; a falha inicial de páginas permanece na captura 06 |
| 9 | Salvar como e identidade | Conferido: `digital-copia.pdf` com bytes iguais à revisão salva e três páginas; sugestões de nome/pasta e identidade também cobertas pelos 19 testes |
| 10 | OCR, região, invalidar prévia, reaplicar | Conferido: QUARTO→QUINTO→SEXTO, mudança invalidou prévia e desabilitou Aplicar; nova prévia permitiu aplicar (12–14, 17) |
| 11 | Reabrir painel e desfazer OCR | Conferido: F9 fechou/reabriu com estado pendente preservado; Undo local removeu a edição, reaplicada e salva (15–17) |
| 12 | Word, Excel, PowerPoint | Conferidos nomes/pastas e abertura nos consumidores. Word contém SEXTO/SEGUNDO editáveis; Excel mantém 001/002 como texto e preços numéricos. PowerPoint inicial pediu reparo; corrigido e reexportado pelo pacote final, aberto sem reparo (24–29) |
| 13 | Comprimir preservando original | Conferido: cópia de 570.535 bytes contra original de 573.121 bytes, qpdf 0 e original preservado (05) |
| 14 | Trocar/fechar durante background | **Parcial.** Troca e fechamento feitos na UI, mas não comprovados sob operação background ativa. Testes determinísticos de sessão/janela cobrem o defeito; roteiro manual sob carga permanece pendente |
| 15 | Recuperação interrompida | Conferido: processo auxiliar interrompido, aplicativo apresentou recuperação na inicialização e salvou cópia sem alterar destino existente (22–23). Outros três pontos cobertos por testes de processo |

Validação além da estrutura: páginas 2 e 3 não alteradas ficaram pixel a pixel iguais; a primeira página girada tem dimensões esperadas, mas diferenças de renderização, portanto não foi declarada igualdade integral. No scan, a comparação a 72 dpi localizou alteração somente em [32,151,104,166], com metade inferior idêntica. Extração preservou todos os pixels RGB da imagem 1273×1800; substituição final contém a imagem escolhida de 596×842 e mantém o texto original da página.

O primeiro fixture raster de OCR foi recusado com mensagem explícita (08); o roteiro prosseguiu em scan suportado. A primeira preparação do auxiliar de recuperação usou caminho de fixture incorreto e foi abortada antes do checkpoint; `ui/crash-startup/preparation-attempt-1.txt` foi preservado. Nenhum desses episódios é contado como fluxo aprovado.

## 8. Pacote, versão e hashes

**Distribuição final:** [PDFStudioLocal-1.0.4-win-x64-final.zip](../artifacts/candidato-estavel-20261011/PDFStudioLocal-1.0.4-win-x64-final.zip).

- Windows x64, self-contained; produto 1.0.4, arquivo/assembly 1.0.4.0, setup.iss 1.0.4.
- ZIP: **162.218.522 bytes**. Árvore descompactada: **508 arquivos**, **415.227.462 bytes**, incluindo manifesto.
- SHA-256 do ZIP: `1DABFA8A59B31CB3A3B67DE74690A2320E4153560EFC6EDA818FA60CB82BF7C0`.
- SHA-256 App.exe: `CFA18A5E5B7AA06D72D6653E838418CBF955BB94CD9B2137DF1CB5EA26C0AB78`.
- SHA-256 App.dll: `22367BDFAD919D0F25F8167B9482064B45718A8469A8A079E36972D47F0AF9E7`.
- SHA-256 Core.dll: `E15E3B5B58E6E23E0D37C66FA9C17BEF0332762F92772121443D9DCA0217FFCA`.
- SHA-256 Analysis.dll: `0C931E1BCD49057F42001867FD816505D3EECD1F95CD2AD720541C616C849C05`.
- SHA-256 Storage.dll: `447A9AC4786D4189122B7D7F41E7D1A85087D4D4BAB72CECE365DDEAC8C4D229`.
- SHA-256 PDFium: `04100C03E41CAC1F979E36E5E26FB860BCB5A7461F53830D3C098716624A27A9`.
- SHA-256 qpdf: `57C003E868FB66CD343FD5AFB91BE8C2277F56434EEA8635762499731BF9F60D`.

Hashes dos demais módulos, runtime e quatro arquivos OCR constam de [candidate-validation.json](../artifacts/candidato-estavel-20261011/candidate-validation.json); o manifesto interno verifica todos os arquivos distribuídos. O ZIP passou verificação de CRC. Não contém PDFs, documentos Office, senhas/certificados privados, bancos de cache, logs ou perfil de teste.

O App.dll específico de `win-x64` difere do build sem RID. Para verificar a correspondência real, as 16 DLLs PDFStudio.* do pacote foram copiadas para uma pasta isolada de execução dos testes de aplicação: **85 aprovados** e todos os 16 hashes iguais ao pacote. Não se declara identidade de hash entre os dois builds distintos do App.dll.

O pacote foi iniciado com `DOTNET_ROOT` apontando para caminho inexistente e `DOTNET_MULTILEVEL_LOOKUP=0`. `package-final-modules.json` comprova hostfxr/coreclr, PDFium, SQLite, ONNX e OpenCvSharp carregados da própria distribuição. OCR reconheceu duas regiões com os modelos embarcados (30); exportação PowerPoint e operações de imagem foram repetidas nessa distribuição.

O diretório intermediário `package/PDFStudioLocal-1.0.4-win-x64` foi preservado para diagnóstico, mas antecede a correção PowerPoint. **Somente o ZIP com sufixo `-final` é o candidato desta entrega. Instalador não foi produzido**, pois Inno Setup não foi localizado.

## 9. Instalação e critérios pendentes

`installation-tools.json` registra ausência de ISCC, LibreOffice e ferramentas/serviço de VM nos locais consultados. Não foi criada VM nem instalado software adicional. `environment-tools.json` registra o consumidor disponível: Microsoft Office LTSC Professional Plus 2024, 16.0.17932.20884.

Ainda necessários para aprovar publicação:

1. Compilar o instalador com Inno Setup e validá-lo em VM/ambiente descartável sem SDK.
2. Testar inicialização e funções principais com rede efetivamente desligada, modelos embarcados e dependências nativas; a execução local self-contained não substitui essa prova.
3. Conferir atalhos, versão, desinstalação, preservação de documentos e retorno à versão anterior nesse ambiente.
4. Completar os quatro trechos manuais: abertura protegida, busca enquanto indexa, movimento de página por UI e troca/fechamento com background ativo.

As seis integrações LibreOffice continuam sem evidência executada neste ambiente. Se essa integração fizer parte do escopo da liberação, executar os seis casos com uma instalação compatível. A validação nos consumidores Microsoft restringe-se às saídas verificadas, sem garantia universal de fidelidade.

## 10. Limitações conhecidas

- Salvar e Salvar como reiniciam o histórico de desfazer.
- OCR possui histórico local separado do Undo global.
- Recuperação de edições ainda não salvas não está integrada.
- Formulários editáveis completos não foram implementados.
- Detecção de assinatura não equivale a assinar nem validar criptograficamente.
- OCR e Office no lote permanecem indisponíveis.
- Edição depende do suporte de objetos/fontes/imagens; casos incompatíveis devem ser recusados. Duplicação de página com anotações/campos é recusada ao salvar.
- OCR pode errar; Word/Excel/PowerPoint podem alterar layout. Excel depende de tabelas detectadas.
- Interrupção de processo recuperável não constitui prova de tolerância a queda de energia.

Reescrita do motor, Rust, grafo COS completo, novos tipos de anotação, tarja permanente, assinatura criptográfica, CLI/MCP, autosave completo e Undo global contínuo permanecem no plano de evolução; não foram marcados como concluídos.

## 11. Uso isolado, instalação futura e retorno

Para revisar o candidato, conferir o SHA-256 do ZIP, extraí-lo em pasta **nova**, abrir um PowerShell e usar um perfil novo. Exemplo, ajustando os caminhos para um diretório de revisão ainda inexistente:

```powershell
Get-FileHash 'D:\editor_pdf\artifacts\candidato-estavel-20261011\PDFStudioLocal-1.0.4-win-x64-final.zip' -Algorithm SHA256
Expand-Archive -LiteralPath 'D:\editor_pdf\artifacts\candidato-estavel-20261011\PDFStudioLocal-1.0.4-win-x64-final.zip' -DestinationPath 'D:\PDFStudio-Revisao-1.0.4\app'
$env:PDFSTUDIO_DATA_ROOT = 'D:\PDFStudio-Revisao-1.0.4\perfil'
$env:PDFSTUDIO_PUBLICATION_JOURNAL_ROOT = 'D:\PDFStudio-Revisao-1.0.4\publicacoes'
& 'D:\PDFStudio-Revisao-1.0.4\app\PDFStudioLocal-1.0.4-win-x64-final\PDFStudio.App.exe'
```

O ZIP contém a subpasta `PDFStudioLocal-1.0.4-win-x64-final`, incluída no caminho de execução acima. A conferência final da entrega detectou e corrigiu a omissão dessa subpasta no primeiro exemplo de uso; a primeira cópia dos fontes foi preservada como `sources-review-pre-path-correction.zip`. Usar cópias do corpus, guardar saídas fora da pasta do aplicativo e consultar **Ajuda > Capacidades e limitações**. As variáveis acima valem para esse processo PowerShell e filhos; não alteram permanentemente o ambiente do usuário.

Para gerar outro candidato a partir dos fontes, executar `verify.ps1` e depois `publish.ps1 -OutputDirectory <pasta-nova>`. O script recusa destino existente, inclui dependências/modelos e gera manifesto. `verify.ps1 -IncludePublish -OutputDirectory <pasta-nova>` também usa esse caminho seguro.

Quando Inno estiver disponível, compilar a partir de `PDFStudioLocal` com `ISCC.exe /DPublishDir=<pasta-do-pacote> /O<pasta-nova-do-instalador> installer\setup.iss`. Executar e desinstalar apenas na VM descartável. O AppId existente foi preservado; não usar o instalador na máquina de produção para simular instalação limpa. A remoção recursiva ampla do diretório do aplicativo foi retirada do script, mas a preservação de documentos durante desinstalação ainda precisa de prova na VM.

Retorno portátil: fechar o candidato, preservar PDFs editados e registros de recuperação, manter as pastas da revisão e iniciar o pacote anterior preservado com seu próprio perfil. Não apagar registros que possam conter publicação incompleta nem presumir que versões anteriores interpretarão dados novos. O procedimento de retorno por instalador e compatibilidade de downgrade permanece pendente da validação isolada.

Para a revisão de código, entregar juntos `review-all.patch`, `inventory-all.csv/json`, `INVENTARIO.md` e `sources-review.zip`; hashes em `review-sha256.json`. Para a revisão funcional, entregar este relatório e a pasta de evidências. Nenhum commit ou push foi executado.
