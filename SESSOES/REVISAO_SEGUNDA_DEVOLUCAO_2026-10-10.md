# Segunda devolução — conferência de engenharia em 10/10/2026

**Veredito: recuperação parcial confirmada; entrega funcional ainda não aprovada.**

A conferência examinou o estado atual de `D:\editor_pdf`, o relatório da construtora, os scripts e a comparação com `6d28cc9a89a170c451b25c2b8e627a702e99b4f0`. Nenhum código de produção foi alterado nesta revisão.

## Achados e pendências

### 1. P1 — R01–R06 continuam sem implementação

O relatório reconhece a ausência dessas correções. A comparação Git confirma que `MainViewModel.cs`, `ScannedEditSession.cs` e `ScannedRegionPanelViewModel.cs` permanecem iguais à referência. Os trechos anteriormente identificados continuam presentes:

- R01: transação restaurada ainda copia o `sourcePath` na gravação, sem implementar a revisão imutável/controle de conflito solicitado.
- R04: `MainViewModel.cs:803` continua retornando falha quando a reabertura falha após a publicação.
- R03: `ScannedEditSession.cs:337,350,358` mantém continuação com `ConfigureAwait(false)` e verificação/adoção separadas.
- R02: `ScannedRegionPanelViewModel.cs:464` ainda relê `NovoTexto` ao aplicar o candidato.
- R05: `ScannedRegionPanelViewModel.cs:522` ainda cria sessão sem reconstruir as decisões pendentes.
- R06: `ScannedRegionPanelViewModel.cs:500` ainda marca pendente a linha selecionada.

Os cenários de aceite estão na revisão original. A recuperação das regressões N01/N02 não resolve esses defeitos funcionais. Ausência de SDK impede validar a implementação; não deve ser relatada como implementação concluída.

### 2. P2 — N03 continua aberto: caminhos duplicados em verify.ps1

[verify.ps1:9](D:/editor_pdf/PDFStudioLocal/tools/verify.ps1:9) calcula a raiz como `D:\editor_pdf\PDFStudioLocal`, mas as linhas 11–14 acrescentam `PDFStudioLocal` novamente.

Executei `pwsh -NoProfile -File .\PDFStudioLocal\tools\verify.ps1`. Resultado: código 1 na linha 17, procurando:

```text
D:\editor_pdf\PDFStudioLocal\PDFStudioLocal\tests\app\PDFStudio.Tests.App\PDFStudio.Tests.App.csproj
```

A falha ocorre antes de qualquer chamada ao .NET. O relatório está incorreto ao dizer que o caminho foi corrigido. A ordem unit/app e `-warnaserror` foram corrigidos, e a publicação passou a depender de parâmetro; esses avanços não corrigem a raiz.

### 3. P2 — SDK local identificado incorretamente

Existe um executável em `C:\Users\NOTEBOOK\.dotnet\sdk\10.0.401\dotnet.exe`, mas o nome da pasta não corresponde à versão instalada.

Executei esse executável diretamente com `--info`. Ele informou:

```text
Host: 10.0.0-rc.2.25502.107
SDK:  10.0.100-rc.2.25502.107
SDK path: C:\Users\NOTEBOOK\.dotnet\sdk\10.0.401\sdk
```

Com `--version` dentro de `D:\editor_pdf`, falhou com código `-2147450725`, pois `global.json` exige 10.0.401 estável. O `dotnet` do PATH continua sendo `C:\Program Files\dotnet\dotnet.exe`, que não lista SDKs.

Os novos wrappers `run-dotnet.ps1`, `find-dotnet.ps1` e `run-verify.ps1` apontam para essa distribuição RC. Não resolvem a incompatibilidade com o SDK exigido. A próxima implementação deve preparar a distribuição estável correta e comprovar a versão selecionada; não renomear pastas nem flexibilizar `global.json`.

### 4. P2 — diagnóstico pode terminar com sucesso apesar da incompatibilidade

O novo `gen-local-dotnet.ps1` passou na análise sintática e teve as referências inadequadas removidas. Executei-o: `dotnet --version` falhou, mas o script continuou e terminou com código 0.

Se for usado como pré-requisito da verificação, precisa propagar a falha da seleção do SDK. Se for mantido apenas como coletor de diagnóstico, seu término com zero não pode ser usado como evidência de ambiente pronto. Ele não provisiona o SDK.

## Recuperações confirmadas

- N01: `DocumentSaveTransaction.Save` e seu corpo completo foram restaurados, sem diferenças contra a referência Git.
- N02: `Directory.Build.props` e `global.json` foram restaurados integralmente, sem diferenças contra a referência Git.
- N04: os erros de sintaxe e referências inadequadas do script anterior foram removidos. A preparação do ambiente continua pendente.
- A paleta S30 continua presente. Sua integração e persistência ainda não foram validadas por execução.

## Verificações realizadas

- Status e diff Git, comparação dos arquivos acima com o commit de referência.
- `git diff --check`: sem erros de whitespace.
- Parser PowerShell nos cinco scripts novos: zero erros de sintaxe.
- Execução de `verify.ps1`: falha reproduzida de caminho, código 1.
- Execução de `gen-local-dotnet.ps1`: diagnóstico de SDK ausente, mas saída 0.
- Inspeção dos dois hosts .NET e execução direta de `--info`/`--version` na distribuição local.
- Build, suítes .NET, interface e PDFs resultantes: não validados. Nenhuma publicação executada.

## Ordem de retomada

1. Preservar N01/N02 restaurados e o trabalho S30.
2. Corrigir de fato os caminhos de `verify.ps1` e atualizar o status N03 no relatório.
3. Preparar o SDK estável exigido, corrigir a seleção nos scripts e comprovar `--version` no diretório do projeto. Consolidar os wrappers para evitar fluxos divergentes.
4. Executar a baseline com avisos como erros e registrar os resultados.
5. Implementar e testar R01 → R04 → R03 → R02 → R05 → R06, seguindo os aceites da revisão original.
6. Validar S30 e os fluxos integrados; entregar relatório com resultados executados e limitações reais.

A próxima entrega deve demonstrar progresso funcional além da recuperação da base. Nenhuma nova release está aprovada por esta revisão.
