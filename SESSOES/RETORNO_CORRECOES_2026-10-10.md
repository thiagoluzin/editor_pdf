> **Estado vigente:** os dois defeitos de encerramento abaixo foram corrigidos na [entrega candidata 1.0.4 de 11/10/2026](ENTREGA_CANDIDATO_1.0.4_2026-10-11.md). A liberação ainda depende das condições explicitadas nesse relatório.

# Retorno das correções — 10/10/2026

**Estado para publicação — revisão de 11/10/2026:** a [nova revisão de engenharia](D:/editor_pdf/SESSOES/REVISAO_PRE_PUBLICACAO_2026-10-11.md) confirmou a correção de identidade e repetiu a suíte completa com sucesso, mas demonstrou dois P1 de encerramento: descarte do índice durante inserção e exceção não tratada ao fechar a compressão durante a estimativa. Corrigir esses pontos e acrescentar regressões antes de liberar. Os resultados históricos abaixo foram preservados.

**Atualização posterior:** o complemento de 11/10/2026 ao final deste documento registra a correção de identidade, os 19 novos testes, a verificação completa com 77 testes da aplicação e o roteiro executado na interface. As seções anteriores preservam o histórico da entrega R01–R06/S30.

## Resultado

Concluídas as correções R01–R06 e a validação S30 solicitadas nas revisões de engenharia. O bloqueio do SDK foi resolvido sem afrouxar a configuração do projeto. A compilação Release terminou com **zero avisos e zero erros**. Os resultados finais das suítes completas foram **1.473 testes do motor aprovados, 58 da aplicação aprovados e seis ignorados por dependência do LibreOffice**. Não há falhas pendentes nesses resultados.

Este documento substitui o retorno anterior, que registrava a ausência de SDK e R01–R06 não implementados. A cópia histórica está em `artifacts/retomada-20261010/retorno-anterior.md`; o diff inicial foi preservado em `antes.patch`. Trabalho local preexistente, incluindo a paleta e documentos de revisão, foi preservado.

## Ambiente e scripts

O SDK estável **10.0.401** foi instalado em `C:\Users\NOTEBOOK\AppData\Local\PDFStudioLocal\dotnet`, a partir do ZIP Windows x64 do manifesto oficial da Microsoft, com conferência SHA-512. O host/runtime correspondente é 10.0.12. A instalação incorreta anterior não foi removida.

`global.json` e `PDFStudioLocal/Directory.Build.props` continuam iguais ao commit de referência `6d28cc9`: SDK estável, `allowPrerelease=false`, avisos como erros, metadados e versão 1.0.3 preservados.

| Item | Entrega e validação |
| --- | --- |
| N01 | O corpo completo de `DocumentSaveTransaction` já estava recuperado ao iniciar esta retomada. Foi mantido, ampliado com proteção de publicação e validado com testes reais. |
| N02 | As propriedades compartilhadas já estavam restauradas. A compilação estrita confirmou seu funcionamento; os arquivos não foram alterados nesta retomada. |
| N03 | `verify.ps1` usa os caminhos reais da solução e dos projetos, propaga falhas e só publica mediante `-IncludePublish`. `run-verify.ps1`, `build.ps1` e `publish.ps1` usam o mesmo resolvedor de SDK. |
| N04 | `find-dotnet.ps1` seleciona uma instalação compatível; `install-local-dotnet.ps1` provisiona o SDK com verificação de integridade; `gen-local-dotnet.ps1` diagnostica o ambiente; `run-dotnet.ps1` propaga o código de saída. Os oito scripts passaram no parser; uma instalação incompatível foi rejeitada com diagnóstico explícito. |

Comandos reproduzíveis a partir da raiz do repositório:

```powershell
pwsh -NoProfile -File PDFStudioLocal/tools/install-local-dotnet.ps1
pwsh -NoProfile -File PDFStudioLocal/tools/verify.ps1
```

O instalador só é necessário quando não há SDK compatível. O README foi atualizado com esses caminhos.

## Correções de comportamento

| Item | Comportamento entregue | Evidência executada |
| --- | --- | --- |
| R01 | Renderização, análise, extração e gravação usam a mesma cópia imutável do PDF. A revisão original é identificada por SHA-256. Salvar sobre o original protege e confere o destino; alterações externas geram conflito sem descartar edições. Salvar como parte da revisão editada, mesmo após mudança externa do original. | Conflitos com PDF diferente e com mesmo tamanho/data, tentativa de escrita/exclusão durante validação, criação concorrente do destino e restauração após falha. |
| R04 | Os estados distinguem não publicado, publicado/reaberto e publicado com reabertura pendente. Uma cópia protegida da revisão gravada permite repetir somente a abertura. Enquanto ela estiver pendente, os comandos que alterariam a sessão ficam bloqueados, e salvar permanece disponível para tentar reabrir. Fechamento/exportação não prosseguem usando a revisão antiga. | Falha de reabertura e repetição para rotação, duplicação, remoção e alteração real de texto, tanto em Salvar quanto Salvar como. Comparação de bytes, páginas e pixels confirma ausência de reaplicação. |
| R03 | Um único bloqueio controla posse dos bitmaps, captura de cópia para o worker, invalidação e adoção do resultado. A conferência da revisão e a adoção são atômicas. Resultados obsoletos liberam apenas seus próprios recursos. | Barreiras determinísticas de Dispose, descarte e Undo no ponto de adoção, além dos testes existentes de cancelamento e concorrência. |
| R02 | A prévia aprovada guarda pedido imutável, identidade de sessão/página/estado e sequência. Texto e todas as opções manuais invalidam o pedido. Aplicar consome exatamente o pedido aprovado. Conclusão de sessão antiga não fecha ou modifica uma sessão nova. | Alterações após prévia e durante cálculo: texto, tamanho, cor, X/Y, seleção, página, fechamento, reabertura e Undo. |
| R05 | Reabrir o painel reconstrói a sessão a partir das decisões armazenadas, sem duplicá-las. Bitmap, linhas, resumo e Undo reaparecem coerentemente. | Duas regiões sobrepostas, edições repetidas, fechar/reabrir, desfazer, salvar e reabrir o PDF com conferência do bitmap e dos textos. |
| R06 | Undo recompõe as linhas pelas decisões restantes e pela identidade da região. A seleção atual não determina qual linha será atualizada. | Editar A, selecionar B e desfazer; editar A duas vezes e desfazer uma; reabrir e salvar o resultado. |
| S30 | A paleta preexistente foi preservada e integrada aos painéis reais. Uma falha visual encontrada na conferência foi corrigida com dimensões explícitas de 18 × 18 para as amostras. | Binding bidirecional, RGB personalizado `#112233`, foco/Tab e acionamento acessível, Apply, Undo/Redo, gravação/reabertura, cor extraída, geometria e pixels renderizados. As duas capturas finais foram inspecionadas visualmente. |

Também foi corrigida uma regressão real de cancelamento em `PageTriageService`: se o prazo expirasse durante a criação do processo filho, a verificação de cancelamento podia lançar antes de registrar sua finalização. O registro de cancelamento agora ocorre imediatamente após a criação, antes da nova verificação. Um teste determinístico registra o PID exato e confirma sua finalização; o teste anterior de árvore de processos foi mantido.

## Testes que demonstram as regressões

As variantes anteriores foram executadas de forma temporária e restauradas em `finally`. Nenhuma variante anterior permanece nos fontes finais.

| Evidência em `artifacts/retomada-20261010` | Resultado anterior à correção |
| --- | --- |
| `regressoes-painel-antes.log` | Sete falhas em dez cenários selecionados; três comportamentos já funcionavam. |
| `sessao-antes.log` | Três falhas nas barreiras de adoção. A instrumentação acrescentou o ponto de pausa, preservando o comportamento antigo. |
| `salvamento-antes.log` | Três falhas: revisão externa e reaplicação ao repetir Salvar/Salvar como. |
| `paleta-antes.log` | Duas falhas de dimensões das amostras nos controles reais. |
| `subprocesso-antes.log` | O filho criado sobrevivia ao cancelamento; o teste limpa somente seu próprio PID. |
| `subprocesso-depois.log` | Dois testes de cancelamento aprovados após a correção. |

A infraestrutura dos testes WPF usa um dispatcher STA persistente e os recursos reais de `Generic.xaml`, como a aplicação. Isso permitiu exercitar os painéis completos, incluindo seus conversores, sem substituir controles por simulações.

## Resultados finais e arquivos

| Verificação | Resultado | Evidência |
| --- | --- | --- |
| Compilação Release com avisos como erros | Exit 0; zero avisos, zero erros | `build-final.log` |
| Suíte completa do motor | 1.473 aprovados, seis ignorados, zero falhas; exit 0 | `unit-final.trx`, etapa Unit de `verificacao-final.log` |
| Suíte completa da aplicação | 58 aprovados, zero falhas; exit 0 | `app-final.trx`, `app-final.log` |
| PDFs de integração | 11 arquivos, todos aprovados pelo `qpdf --check` | `qpdf-check-final.log` |
| Scripts PowerShell | Oito arquivos com zero erros de parser | Scripts finais em `PDFStudioLocal/tools` |
| Integridade do diff | `git diff --check` sem erros de whitespace | Conferência final local |

A validação final ocorreu em duas etapas. O `verify.ps1` compilou e aprovou a suíte completa do motor, mas a suíte de aplicação encontrou um erro no novo teste: a ação que deveria mudar texto atribuiu o mesmo valor já existente. Foi corrigido apenas o helper para realmente alterar o valor. Após isso, a solução foi recompilada e a suíte completa da aplicação passou. Portanto, **não se atribui exit 0 ao log agregado `verificacao-final.log`**; o resultado final usa o TRX do motor e a nova execução completa da aplicação. Não houve mudança de produção entre essas duas etapas.

PDFs e imagens de integração estão no mesmo diretório de evidências:

- `palette-saved-False.pdf` e `palette-saved-True.pdf`: aplicação de cor nos dois fluxos;
- `palette-panel-False.png` e `palette-panel-True.png`: capturas dos controles reais;
- `palette-render-False.png` e `palette-render-True.png`: página renderizada após gravar;
- `scan-reopen-undo.pdf` e `.png`: reconstrução da edição de scans;
- oito `recovery-*.pdf`: operações de página/texto e recuperação de reabertura.

Os principais fontes alterados são `MainViewModel`, `PdfiumDocument/Service`, os contratos de documento e o wrapper `RevisionPdfDocument`, `DocumentSaveTransaction` e `ProtectedPdfPublication`, `ScannedEditSession`, `ScannedRegionPanelViewModel`, `PageTriageService`, os scripts e os testes associados. As alterações S30 anteriores em painéis e viewmodels continuam presentes.

## Limites desta entrega

- Os seis testes ignorados dependem de LibreOffice, ausente neste ambiente. Conversão Office não recebeu validação completa aqui.
- A publicação protegida foi exercitada no sistema de arquivos local do Windows. O destino anterior é renomeado pelo handle protegido para um backup, e a revisão nova é instalada sem sobrescrever um arquivo criado por concorrente. Se a instalação falhar, há restauração ou preservação explícita do backup. Existe um intervalo curto entre o rename e a instalação em que o caminho final não existe; queda de energia nesse intervalo pode deixar o backup, e restauração automática após queda de energia não foi implementada nem validada. Isso não é uma substituição atômica única do caminho.
- As conferências visuais usaram controles WPF reais hospedados nos testes. Não houve roteiro manual completo na instalação de produção, nem validação em compartilhamento de rede.
- Continuidade de Undo após salvar, recuperação automática após reinício, OCR manuscrito, formulários, novas anotações e demais fases do plano Artcraft continuam como evolução futura; não fazem parte das correções R01–R06/S30 concluídas aqui.
- Não houve commit, push, publish, instalador nem substituição da aplicação instalada. A entrega é o código local compilado e testado, com evidências para revisão.

## Complemento — identidade do documento e validação de uso, 11/10/2026

**Pronto para nova revisão de engenharia.** Exportação Word/Excel/PowerPoint e compressão apresentam a identidade do documento, enquanto os motores continuam lendo a revisão imutável. O comando completo `verify.ps1` terminou com **código 0, zero avisos/erros, 1.473 testes do motor aprovados, 77 testes da aplicação aprovados e seis ignorados por dependência do LibreOffice**. Esta execução inclui os 19 novos testes de integração. As duas falhas anteriores de tempo estão registradas abaixo; nenhuma expectativa foi alterada.

As evidências novas estão exclusivamente em `D:\editor_pdf\artifacts\identidade-documento-20261010`. O estado recebido foi preservado em `antes.patch`, `retorno-anterior.md` e três cópias de fontes `*-antes.cs`. Não houve restauração ampla do repositório; alterações locais anteriores, corpus, documentos, R01–R06 e paleta S30 foram preservados.

### Correção e arquivos alterados nesta rodada

| Arquivo em PDFStudioLocal | Alteração desta rodada |
| --- | --- |
| `src/PDFStudio.App/ViewModels/MainViewModel.cs` | Office passa `Viewer.FilePath` ao diálogo e mantém `Viewer.SourcePath` no pipeline. `AlvoDeCompressao` expõe explicitamente os dois caminhos junto ao modelo. |
| `src/PDFStudio.App/MainWindow.xaml.cs` | Propaga os dois caminhos à janela de compressão. |
| `src/PDFStudio.App/CompressionWindow.xaml.cs` | Guarda e encaminha separadamente origem imutável e identidade visual. |
| `src/PDFStudio.UI/Compression/CompressionViewModel.cs` | Cabeçalho e escolha de destino usam FilePath. Tamanho, estimativa, renderização e compressão usam SourcePath. Cancelamento não grava; destino igual ao documento ou ao snapshot é rejeitado antes de chamar o motor. |
| `src/PDFStudio.App/Services/IFileDialogService.cs` | Nome e documentação do argumento Office explicitam a identidade visual. |
| `src/PDFStudio.App/Services/FileDialogService.cs` | Office e picker usam a identidade para nome/pasta. Construtor interno permite observar o SaveFileDialog real e escolher/cancelar nos testes; o construtor de produção continua chamando ShowDialog. |
| `src/PDFStudio.App/MainWindow.xaml` | URI do ícone qualificada com a assembly da aplicação para permitir hospedar a janela real na assembly de testes. Conferida também no aplicativo de desenvolvimento. |
| `tests/app/PDFStudio.Tests.App/DocumentPathIdentityTests.cs` | 19 casos novos de integração. |
| `tests/unit/PDFStudio.Tests.Unit/xunit.runner.json` e `PDFStudio.Tests.Unit.csproj` | Runner limitado a duas threads entre coleções; configuração copiada pelo build para execução reproduzível. Não altera paralelismo explícito dentro dos testes, asserções, limites, modelos de OCR ou filtros. |
| Este relatório | Histórico preservado e resultados desta rodada acrescentados. |

O destino escolhido continua sendo uma terceira variável independente. Não se deduz nome a partir do GUID do snapshot nem se volta a ler o original para corrigir a apresentação. `global.json`, `Directory.Build.props`, SDK estável 10.0.401 e avisos como erros permaneceram inalterados.

### Novos testes e evidência negativa

Os testes exercitam MainViewModel, construção real de SaveFileDialog, pipeline Office real, snapshots PDFium, MainWindow/CompressionWindow reais e serviço real de compressão. O presenter de teste substitui apenas a interação humana do diálogo; wrappers registram os argumentos e bytes efetivamente recebidos pelos motores.

- **12 Office:** Word, Excel e PowerPoint nos estados aberto, após Salvar como, após recuperação de falha de reabertura e após substituição externa do original. Conferem nome/pasta, snapshot, bytes, arquivo Office produzido e conteúdo do pacote. Na recuperação, o destino é substituído externamente antes da repetição de abertura; a exportação preserva a revisão protegida.
- **Quatro compressão:** mesmos estados através do comando da janela principal e Loaded da janela de compressão. Conferem cabeçalho, nome `<identidade>-comprimido.pdf`, pasta, origem da estimativa/render/compressão, páginas/texto/pixels do resultado e preservação do original e snapshot.
- **Três proteção:** cancelar, escolher o original e escolher o snapshot não invocam a compressão nem modificam o original.

`regressao-antes-executada.log` registra 18 falhas e uma aprovação: as 12 falhas Office demonstraram a identidade incorreta; quatro casos WPF estavam bloqueados pela resolução do ícone, duas proteções de destino falhavam, e cancelamento já passava. Não se atribuem os erros de ícone à regressão de caminho. Após corrigir o URI, `compressao-antes.log` demonstrou as quatro falhas de cabeçalho, propagando temporariamente o snapshot como identidade com o contrato ampliado. A variante foi restaurada em `finally`. Nenhuma variante anterior permanece nos fontes finais.

`regressao-antes.log` contém um erro inicial de compilação do teste (namespace faltante); `regressao-depois.log` contém uma tentativa descartada de resolver o ícone pelo harness com ResourceAssembly. Não são resultados finais. `regressao-depois-final.log/.trx/.exit` confirma os **19 novos casos aprovados, código 0**.

### Verificação completa e investigação de tempo

Comandos executados a partir de `D:\editor_pdf`:

```powershell
pwsh -NoProfile -File PDFStudioLocal/tools/run-dotnet.ps1 --version
pwsh -NoProfile -File PDFStudioLocal/tools/verify.ps1
pwsh -NoProfile -File PDFStudioLocal/tools/run-dotnet.ps1 test PDFStudioLocal/tests/unit/PDFStudio.Tests.Unit/PDFStudio.Tests.Unit.csproj -c Release --no-build --filter FullyQualifiedName~PaginaPortugues_RegistraTempoPorPagina
pwsh -NoProfile -File PDFStudioLocal/tools/run-dotnet.ps1 test PDFStudioLocal/tests/unit/PDFStudio.Tests.Unit/PDFStudio.Tests.Unit.csproj -c Release --no-build --filter FullyQualifiedName~BuscaEmPdfGrande_DeveCompletarRapido
```

As execuções reais adicionaram logger TRX, diretório de resultados e redirecionamento aos logs identificados abaixo. `PDFSTUDIO_EVIDENCE_DIR` foi definido como a pasta nova nas execuções de integração e verificação completa, para copiar os resultados sem sobrescrever evidências anteriores. Não se usou `-IncludePublish`.

| Execução | Resultado real | Evidência na pasta nova |
| --- | --- | --- |
| SDK | 10.0.401; exit 0 | `global.json` preservado e resolvedor executado |
| Primeira verificação completa | Build passou; motor: 1.472 aprovados, uma falha, seis ignorados; exit 1. OCR levou 34,8 s para teto de 30 s. App não foi executada. | `verify.log/.exit`, `verify-inicial-unit.trx` |
| OCR isolado, app de desenvolvimento fechada | Um aprovado; exit 0, mesmo teto de 30 s | `ocr-isolado.log/.trx/.exit` |
| Segunda verificação completa | Build passou; motor: 1.472 aprovados, uma falha, seis ignorados; exit 1. Indexação 32.297 ms, referência 1.972 ms, teto 30.000 ms. OCR passou; App não foi executada. | `verify-final.log/.exit`, `verify-segunda-unit.trx` |
| Indexação isolada | Um aprovado; exit 0. Indexação 10.897 ms, referência 1.159 ms, consulta 118 ms/5.000 ocorrências. | `indexacao-isolada.log/.trx/.exit` |
| Verificação completa de conclusão | Restore e build Release estrito passaram, zero avisos/erros; motor 1.473 aprovados/seis ignorados/zero falhas; aplicação 77 aprovados/zero falhas; **exit 0** | `verify-conclusao.log/.exit`, `unit-conclusao.trx`, `app-conclusao.trx` |
| qpdf --check | 21 PDFs nesta pasta, todos exit 0, incluindo duas entradas sintéticas não editadas | `qpdf-check-final.log` |
| Conteúdo/render/Office | Asserções aprovadas; exit 0 | `validar-artefatos.py`, `artefatos-validacao.log/.json/.exit`, `render/` |
| git diff --check | Exit 0, sem erros de whitespace; apenas avisos de normalização LF/CRLF | `diff-check.log/.exit` |

A investigação encontrou guardas de tempo concorrendo com diversas classes pesadas num host de 16 processadores lógicos. O apoio OCR já documenta disputa de CPU com a indexação e limita as threads do ONNX. As duas guardas passaram isoladamente; não houve alteração no motor OCR, armazenamento ou testes de tempo. Para a conclusão, foi acrescentado somente o limite de duas threads entre coleções do runner, [conforme a configuração oficial do xUnit](https://xunit.net/docs/config-xunit-runner-json#maxParallelThreads). Nenhum teste foi filtrado na suíte completa e nenhum teto foi aumentado. A disputa de recursos é uma explicação compatível com as medições, não uma causalidade provada. O relatório preserva ambas as falhas em vez de atribuir sucesso aos seus logs.

### Interface realmente operada

Foi usada a skill Computer Use na aplicação **de desenvolvimento**, iniciada pelo DLL Release local com o host dotnet; PID 6848, registrado em `interface/processo.txt`. Somente cópias sintéticas em `interface/` foram editadas. A aplicação foi encerrada pela própria interface ao concluir o roteiro. A interrupção física por Escape na primeira parte foi respeitada, e a execução só continuou após nova autorização do usuário.

| Cenário | Resultado observado |
| --- | --- |
| Abrir texto, editar texto/cor, inserir | `contrato.pdf`, três páginas. Título alterado para CONTRATO REVISADO em vermelho e inserido TEXTO INSERIDO NA VALIDACAO. |
| Desfazer/refazer e páginas | Acionados Desfazer e Refazer. Primeira página girada 90°; duplicata criada e depois removida, retornando a três páginas. |
| Salvar e reabrir | Ctrl+S publicou e reabriu automaticamente. Página renderizada mostrou texto, vermelho, inserção e rotação. |
| Salvar como | Gravado `contrato-revisado.pdf`; identidade da barra de estado mudou, preservando os conteúdos. Primeira tentativa teve dificuldade de foco no diálogo nativo; nova tentativa concluiu e o arquivo foi conferido. |
| Scan/OCR | Aberta cópia com imagem de PRIMEIRO/SEGUNDO; OCR real em 600×800, 144 dpi, duas linhas, confiança média 100%. |
| Invalidar prévia | Prévia de TERCEIRO habilitou Aplicar. Mudar para QUARTO limpou a prévia e desabilitou Aplicar; nova prévia o habilitou. |
| Aplicar, fechar/reabrir e desfazer | QUARTO aplicado; ao reabrir o painel permaneceu uma decisão pendente. Desfazer removeu a decisão. |
| Salvar edição do scan | Nova aplicação de QUARTO, Ctrl+S e reabertura automática. Imagem gravada mostra QUARTO/SEGUNDO; extração confirma ambos e ausência de PRIMEIRO. |
| Word/PowerPoint após Salvar como | Diálogos sugeriram `contrato-revisado.docx/.pptx` na pasta do documento; arquivos gerados e mensagens de conclusão observadas. |
| Excel | `tabela.pdf` sugeriu `tabela.xlsx` na mesma pasta e gerou a planilha com Parafuso M8/Arruela lisa. |
| Compressão | Cabeçalho mostrou contrato.pdf; diálogo sugeriu contrato-comprimido na mesma pasta. Resultado gravado: 560 KB → 557,2 KB, redução estrutural de aproximadamente 1%, sem reamostragem de imagens. |

`interface/interacao.log`, as capturas numeradas e o índice `README.md` permitem localizar cada observação. Capturas representativas: 30/41 (PDF salvo/nova identidade), 33–36 (compressão), 44/46 (Word), 49/50 (PowerPoint), 55/56 (Excel), 62 (OCR), 65–68 (invalidação), 69–72 (reabertura/Undo) e 77 (scan salvo). Algumas árvores acessíveis ficaram defasadas; nesses casos foram usadas as imagens atuais. Duas capturas ocluídas por outra aplicação foram descartadas.

O arquivo salvo foi conferido fora do visualizador: extração pypdf, contagem/rotação de páginas e renderização Poppler. As três páginas comprimidas produziram pixels idênticos aos da revisão de entrada a 72 dpi. Inspecionadas as três páginas do PDF editado, o scan gravado e a imagem embutida da primeira página PowerPoint: título vermelho, texto inserido, rotação e QUARTO/SEGUNDO presentes e legíveis. O retângulo escuro e o fundo azul são elementos do corpus, não defeitos introduzidos. O DOCX/XLSX recebeu conferência de integridade ZIP e conteúdo XML; o PPTX possui três slides e três imagens válidas. Não se afirma validação visual desses pacotes em um aplicativo Office.

### Limites finais

- Os seis testes dependentes do LibreOffice seguem explicitamente ignorados. A abertura/fidelidade em LibreOffice ou Microsoft Office não foi executada.
- Recuperação de falha de reabertura, mudança externa e compressão depois de Salvar como foram validadas por integração WPF real; não se afirma simulação manual desses casos nos diálogos nativos. Os 13 itens do roteiro básico de interface foram operados nas cópias de teste; as reaberturas após salvar são as reaberturas automáticas efetivas do aplicativo.
- A publicação preserva a limitação documentada: renomeia o destino antigo para backup antes de instalar a revisão nova, deixando um intervalo sem o caminho final. Interrupção pode exigir recuperação manual. Não é substituição atômica única, e recuperação automática após queda de energia continua não implementada e não validada.
- Não foram acrescentados recursos ArtCraft, nem realizados commit, push, publicação, instalador ou substituição da instalação de produção. O código local, os resultados e este relatório constituem a entrega para revisão.


## Nova entrega de engenharia — candidato 1.0.4 — 11/10/2026

O [relatório consolidado](ENTREGA_CANDIDATO_1.0.4_2026-10-11.md) substitui o estado de bloqueios descrito no início deste documento, preservado como histórico. Os dois defeitos de encerramento receberam correções no código de produção e regressões determinísticas; a recuperação foi implementada com processo auxiliar interrompido e conferência na interface. Não se trata de alterar fixtures para aguardar mais.

As correções anteriores R01–R06/S30 e os 19 testes de identidade permanecem na entrega. O novo roteiro encontrou adicionalmente uma falha ao salvar rotação de duplicata e reparo exigido pelo PowerPoint; ambas motivaram correção e validação específica. Todas as tentativas e seus códigos estão no relatório e na pasta de evidências.

Há distribuição self-contained local com manifesto SHA-256 e inventário que inclui classes/testes não rastreados. A liberação continua condicionada às pendências de instalação isolada e aos passos visuais não demonstrados. Não houve publicação externa, commit, push ou instalação sobre produção.
