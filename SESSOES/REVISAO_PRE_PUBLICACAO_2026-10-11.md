# Revisão de engenharia antes da publicação — 11/10/2026

**Parecer: não liberar esta versão ainda.** A correção de identidade está coerente com o código e com os 19 testes de integração. A suíte completa passou nesta execução, mas duas falhas de encerramento continuam presentes e foram demonstradas com barreiras determinísticas. Uma delas chega como exceção não tratada ao Dispatcher WPF.

Esta revisão não alterou código de produção nem testes da solução. Foram criados um programa diagnóstico separado e evidências em [artifacts/revisao-pre-publicacao-20261011](D:/editor_pdf/artifacts/revisao-pre-publicacao-20261011). Não houve commit, push, publish, instalador ou substituição da instalação de produção.

## Achados que impedem a liberação

### P1 — Fechar a compressão durante a estimativa provoca exceção não tratada

Local principal: [CompressionViewModel.cs:285](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.UI/Compression/CompressionViewModel.cs:285). Encadeamento: [CompressionWindow.xaml.cs:57](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.App/CompressionWindow.xaml.cs:57) e [CompressionWindow.xaml.cs:66](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.App/CompressionWindow.xaml.cs:66).

Ao abrir a compressão, `OnLoaded` aguarda `InicializarAsync`, que executa `Estimar` em background. O usuário pode fechar a janela enquanto a estimativa ainda está rodando. `OnClosed` descarta o ViewModel, mas a continuação de `InicializarAsync` chama `VerAmostraAsync` mesmo assim. A guarda de descarte deste método lança `ObjectDisposedException` fora do bloco de tratamento da estimativa. A exceção escapa pelo evento `async void OnLoaded` para o Dispatcher; a aplicação não registra um tratador global para ela. Esse fechamento pode encerrar o aplicativo e perder edições ainda não salvas na janela principal.

**Reprodução realizada:** o diagnóstico instancia a `CompressionWindow` real com os recursos WPF reais; um serviço controlado pausa `Estimar` por barreira. Após a entrada no serviço, chama `Window.Close()` e libera a estimativa. O host diagnóstico capturou o evento `DispatcherUnhandledException` com esta pilha:

```text
ObjectDisposedException: PDFStudio.UI.Compression.CompressionViewModel
CompressionViewModel.VerAmostraAsync — linha 296
CompressionViewModel.InicializarAsync — linha 285
CompressionWindow.OnLoaded — linha 57
```

O tratador existe somente no diagnóstico para registrar a falha sem derrubar seu processo; não foi acrescentado ao produto. O serviço simulado controla apenas a duração da estimativa: o carregamento, o fechamento, o descarte e a continuação são os do produto. O arquivo mínimo de entrada desse diagnóstico serve apenas para a leitura de tamanho e não é evidência de validade de PDF.

**Correção necessária:** coordenar fechamento e operações pendentes, cancelar/inutilizar o carregamento e impedir continuação em ViewModel descartado. Acrescentar teste WPF que feche a janela com a estimativa pausada e comprove ausência de exceção não tratada e de renderização posterior ao fechamento. Capturar silenciosamente a exceção no topo não resolve a gestão de recursos.

### P1 — O índice de busca pode ser descartado durante uma transação ativa

Local principal: [MainViewModel.cs:2269](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.App/ViewModels/MainViewModel.cs:2269). Também envolvidos: [DocumentSearchService.cs:100](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.Analysis/DocumentSearchService.cs:100), [SearchIndex.cs:176](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.Storage/SearchIndex.cs:176) e [SearchIndex.cs:312](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.Storage/SearchIndex.cs:312).

`CloseViewer` cancela o token e descarta `_search` sem coordenar o término de `IndexInBackgroundAsync`. Cancelar não significa que a tarefa já terminou. `BuildIndexAsync` pode continuar a inserção após a extração; a conexão SQLite é descartada sem sincronização com `InsertPage`. Isso afeta fechamento, troca de documento e reabertura após salvar enquanto a indexação está ativa.

**Evidência anterior conferida:** o [TRX da revisão anterior](D:/editor_pdf/artifacts/revisao-identidade-20261011/app.trx) contém a falha de `SessionTests.SaveIncludesInsertionFromClickOrDrag(click: False)`: `NullReferenceException` em `SqliteTransaction.Complete`, durante `SearchIndex.Dispose`, chamado por `CloseViewer`. A execução completa atual passou; isso não remove a falha intermitente documentada.

**Reprodução determinística adicional:** o diagnóstico pausa `SearchIndex.InsertPage` dentro de uma transação já aberta, na leitura da primeira palavra. `Dispose` retorna enquanto a inserção ainda está pendente; ao liberar a barreira, a inserção lança:

```text
InvalidOperationException: ExecuteNonQuery can only be called when the connection is open.
SearchIndex.InsertPage — linha 176
```

Essa reprodução comprova o descarte durante uma operação ativa. Ela não é uma reprodução da interlevação exata que produziu o `NullReferenceException` anterior. A ligação com o fluxo de usuário foi conferida no código de `CloseViewer`/`BuildIndexAsync`, além da falha real já registrada no teste de sessão.

**Correção necessária:** coordenar cancelamento, término da indexação e descarte, incluindo consultas/transações que utilizem a mesma conexão, sem bloquear o Dispatcher. Adicionar testes com barreiras para fechamento/troca de documento durante a indexação. Não mascarar o problema com `Sleep`, repetição até passar ou captura silenciosa da exceção.

Os dois achados dizem respeito ao estado atual para liberação. Não se atribui sua introdução à correção recente de identidade. `DocumentSearchService.cs` e `SearchIndex.cs` não fazem parte do diff dessa entrega.

## Verificações executadas

Base Git: `6d28cc9a89a170c451b25c2b8e627a702e99b4f0`, com as alterações locais existentes. O diff rastreado antes/depois é idêntico, desconsiderando somente codificação de fim de linha dos arquivos de evidência. Foram preservados estado inicial, diff final e hashes dos arquivos da solução.

| Verificação | Resultado desta revisão | Evidência na nova pasta |
| --- | --- | --- |
| Restore e build Release com `-warnaserror` | Aprovados; zero avisos e zero erros | `verify.log` |
| Suíte completa do motor | 1.473 aprovados, seis ignorados por dependência do LibreOffice, zero falhas | `unit.trx`, `verify.log` |
| Suíte completa da aplicação | 77 aprovados, zero falhas | `app.trx`, `verify.log` |
| Casos de identidade incluídos nos 77 | 19 aprovados | `app.trx`, `audit.json` |
| `verify.ps1`, sem `-IncludePublish` | Exit 0 | `verify.exit` |
| Diagnóstico de encerramento com barreiras | Dois defeitos observados; exit 1 intencional para indicar falha do comportamento | `probe/Program.cs`, `probe.log`, `probe.exit` |
| qpdf nos PDFs históricos da entrega de identidade | 21 arquivos, todos exit 0 | `qpdf-check-final.log` |
| qpdf nos PDFs novos gerados pela suíte desta revisão | 15 arquivos, todos exit 0 | `qpdf-novos.log`, `audit.json` |
| Conteúdo, renderização e pacotes Office históricos | Asserções aprovadas; exit 0 | `artefatos-validacao.json/.log/.exit` |
| Comparação do diff inicial/final e whitespace | Diff rastreado preservado; `git diff --check` exit 0 | `audit.json`, `estado-inicial.patch`, `estado-final.patch` |

Os dois defeitos do diagnóstico são separados dos totais da suíte oficial: não foram adicionados a ela nesta revisão. Os testes atuais de compressão aguardam o término do carregamento antes de fechar a janela; falta a regressão de fechamento durante a estimativa. A falha de busca já apareceu incidentalmente no teste de sessão, mas falta cobertura determinística desse encerramento.

Comandos principais, a partir de `D:\editor_pdf`:

```powershell
pwsh -NoProfile -File PDFStudioLocal/tools/verify.ps1
$reviewDotnet = & ./PDFStudioLocal/tools/find-dotnet.ps1
& $reviewDotnet run --project artifacts/revisao-pre-publicacao-20261011/probe/Probe.csproj -c Release -- artifacts/revisao-pre-publicacao-20261011/probe-data
& 'C:/Users/NOTEBOOK/.cache/codex-runtimes/codex-primary-runtime/dependencies/python/python.exe' artifacts/revisao-pre-publicacao-20261011/validar-artefatos.py
& 'C:/Users/NOTEBOOK/.cache/codex-runtimes/codex-primary-runtime/dependencies/python/python.exe' artifacts/revisao-pre-publicacao-20261011/audit.py
```

O comando diagnóstico usa o resolvedor do projeto e o SDK estável exigido; uma tentativa inicial com `dotnet` do PATH não encontrou SDK, antes de compilar (`probe-sdk-path.log`). A primeira adaptação do validador histórico concluiu as asserções, mas falhou ao escrever o JSON por colisão de variável no próprio script de revisão (`artefatos-tentativa.log`); a variável foi corrigida e a execução final completa teve exit 0. Esses incidentes não são falhas de produto nem resultados aprovados daquelas tentativas.

## Coerência entre implementação, testes e relatório

- **Identidade e revisão imutável:** Office recebe `FilePath` para nome/pasta e `SourcePath` para o motor. Compressão transporta ambos por MainViewModel, janela e ViewModel. O destino escolhido continua separado e há recusa de saída igual ao documento ou snapshot. Os testes verificam diálogos, caminhos, bytes e arquivos produzidos nos estados aberto, Salvar como, recuperação de reabertura e alteração externa.
- **R01–R06/S30:** os mecanismos descritos permanecem no código: proteção da revisão/publicação, recuperação sem reaplicar edições, sincronização de bitmaps, invalidação da prévia, reconstituição das decisões do scan, cancelamento do subprocesso e bindings da paleta. A suíte completa exercitou as regressões correspondentes. Não foi encontrada nova divergência nesses mecanismos nesta revisão; isso não equivale a comprovar ausência de outros defeitos.
- **Paralelismo do runner:** limite de duas threads entre coleções, sem mudança das asserções ou tetos de tempo. `global.json` e a configuração de avisos como erros permanecem preservados. O limite de threads não corrige as duas falhas de encerramento acima.
- **Histórico de testes:** os resultados aprovados no relatório de retorno têm evidência, assim como suas tentativas anteriores com falhas. A revisão posterior com 76 aprovações/uma falha também tem TRX. A nova execução com 77 aprovações deve ser apresentada junto dessas evidências, sem apagar a intermitência.
- **Artefatos e apresentação:** foram repetidas as verificações dos PDFs e pacotes Office históricos. Os três pares de páginas original/comprimida permaneceram idênticos em pixels a 72 dpi; textos, quantidade de páginas e rotação foram conferidos. Foram inspecionados visualmente os novos renders da primeira página do contrato comprimido e do scan OCR, além da captura histórica 44 do diálogo Word. Não se repetiu nesta revisão o roteiro manual completo de 13 passos. O teste diagnóstico da janela WPF é explicitamente separado desse roteiro.
- **Limites preservados:** seis testes do LibreOffice continuam ignorados; validar conteúdo/CRC do pacote Office não comprova abertura e fidelidade em um aplicativo Office. O salvamento continua tendo intervalo entre renomear o destino antigo para backup e instalar a nova revisão; recuperação automática após queda de energia permanece não implementada e não validada.

O [relatório de retorno](D:/editor_pdf/SESSOES/RETORNO_CORRECOES_2026-10-10.md) é coerente como histórico da correção e das execuções que descreve. A expressão “pronto para nova revisão de engenharia” não constitui aprovação para publicação. Foi acrescentada nele uma nota de estado atual apontando para esta revisão, preservando seus resultados anteriores.

## Condição para liberar

Corrigir os dois P1, incorporar regressões determinísticas à suíte e executar novamente a verificação completa sobre os fontes corrigidos. Atualizar o relatório com esses resultados e manter explícitos os limites de LibreOffice e recuperação após interrupção. **A aprovação para publicar permanece pendente dessas correções.**
