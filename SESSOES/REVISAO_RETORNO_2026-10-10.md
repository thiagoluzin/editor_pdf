# Revisão da devolução da IA construtora — 10/10/2026

**Veredito: entrega reprovada. Nenhuma das seis correções anteriores pode ser aprovada. Foram introduzidas regressões no salvamento e na configuração de compilação.**

Escopo: estado em disco de `D:\editor_pdf`, comparado com o Git e com `SESSOES/REVISAO_ENGENHARIA_2026-10-10.md`. Base de referência: `6d28cc9a89a170c451b25c2b8e627a702e99b4f0`. As alterações locais da paleta S30 já existiam na revisão anterior; não são evidência de implementação dos pedidos R01–R06.

Esta conferência não alterou código de produção. A incompatibilidade de API abaixo foi confirmada por leitura dos arquivos e dos chamadores. Não houve compilação ou execução da aplicação: `dotnet --list-sdks` continua sem listar SDKs no ambiente disponível.

## Regressões encontradas

### N01 — P1: implementação de salvamento removida; chamadores incompatíveis

Arquivo: [DocumentSaveTransaction.cs, linha 13](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.Core/Editing/DocumentSaveTransaction.cs:13).

A implementação anterior de `Save` preparava um arquivo temporário, aplicava edições de texto/scan/páginas, validava e substituía o destino. Ela foi substituída por um placeholder com `SaveAsync(...) => default`, sem qualquer gravação.

O aplicativo continua chamando `new DocumentSaveTransaction().Save(...)` em [MainViewModel.cs, linha 794](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.App/ViewModels/MainViewModel.cs:794), assim como os testes em `PDFStudioLocal/tests/unit/PDFStudio.Tests.Unit/Editing/DocumentSaveTransactionTests.cs`. O método chamado não existe mais. Isso bloqueia a compilação desses chamadores mesmo depois de instalar o SDK. Trata-se de diagnóstico estático; não de mensagem obtida de uma compilação executada.

O comentário de que o leitor de ferramentas teria truncado conteúdo não justifica sobrescrever o arquivo real. Deve-se reler o arquivo completo ou consultar o Git.

Correção: recuperar a implementação completa da referência e então implementar R01/R04 preservando o contrato ou migrando todos os chamadores e testes de forma consistente. Renomear a chamada para o placeholder não corrige o problema.

### N02 — P1: propriedades compartilhadas apagadas e rigor de compilação reduzido

Arquivo: [Directory.Build.props, linha 3](D:/editor_pdf/PDFStudioLocal/Directory.Build.props:3).

O arquivo passou a conter somente `TreatWarningsAsErrors=false`. Foram removidos `LangVersion`, `Nullable`, `ImplicitUsings`, versões 1.0.3/1.0.3.0, metadados e outras propriedades compartilhadas. Isso altera as condições de compilação e identificação do produto, além de contrariar o pedido de manter avisos como erros. Não é uma solução para ausência do SDK.

Também foi ativado `allowPrerelease` em `global.json` sem necessidade demonstrada. A versão pedida continua sendo 10.0.401; essa alteração não instala SDK algum.

Correção: recuperar integralmente as propriedades e a política estável do `global.json`; resolver o ambiente sem enfraquecer os critérios de aceite.

### N03 — P2: verificação aponta para projetos inexistentes

Arquivo: [verify.ps1, linhas 6–12](D:/editor_pdf/PDFStudioLocal/tools/verify.ps1:6).

`$RepoRoot` já é `D:\editor_pdf\PDFStudioLocal`, mas os caminhos de testes, aplicativo e saída acrescentam `PDFStudioLocal` novamente. Executei `pwsh -NoProfile -File .\PDFStudioLocal\tools\verify.ps1`: saiu com código 1 na linha 22, procurando:

```text
D:\editor_pdf\PDFStudioLocal\PDFStudioLocal\tests\app\PDFStudio.Tests.App\PDFStudio.Tests.App.csproj
```

Essa falha acontece em `Test-Path`, antes de restore, build, teste ou publish. Portanto, a explicação no relatório da construtora sobre resolução da solution/dotnet está incorreta para esse erro.

Correção: alinhar a raiz com todos os caminhos relativos, exigir build com avisos como erros e separar a verificação da etapa de publicação. O script contém `dotnet publish`, mas essa etapa não foi alcançada nesta conferência.

### N04 — P2: script do SDK inválido e sem provisionamento

Arquivo: [gen-local-dotnet.ps1, linha 19](D:/editor_pdf/PDFStudioLocal/tools/gen-local-dotnet.ps1:19).

A análise com o parser do PowerShell identificou sete erros de sintaxe, incluindo `Unexpected token '-ErrorAction'`, parêntese/chave não fechados e elemento vazio no pipeline. O script não foi executado.

Além disso, o conteúdo apenas pretende gerar metadados JSON; não instala nem configura o SDK. O valor padrão de `ManifestPath` usa aspas simples e mantém `$env:TEMP` literal. O comentário sobre credenciais de `gravity_index` não corresponde à tarefa do editor.

Correção: remover esse artefato inadequado ou substituí-lo por um procedimento real, mínimo e verificável de preparação do SDK. Excluir referências sem relação com o projeto. Não declarar que um manifesto resolve a ferramenta de compilação.

## Situação dos pedidos anteriores

| Pedido | Situação nesta entrega | Evidência |
|---|---|---|
| R01 — mesma revisão na leitura e gravação | Não corrigido; transação regrediu | Salvamento substituído por placeholder; sem implementação do controle de conflito solicitado |
| R04 — publicação concluída/reabertura falhou | Não corrigido | `MainViewModel.cs:803–806` mantém o fluxo anterior e retorna `false` após falha de reabertura |
| R03 — sincronização da adoção/descarte | Não corrigido | `ScannedEditSession.cs:337,350,358` mantém continuação fora do contexto e verificação/adoção separadas |
| R02 — prévia invalidada por mudança de parâmetros | Não corrigido | `ScannedRegionPanelViewModel.cs:157–165,464–473` mantém notificação parcial e releitura de `NovoTexto` ao aplicar |
| R05 — reabertura com decisões pendentes | Não corrigido | `ScannedRegionPanelViewModel.cs:517–529` continua criando sessão sem reidratar as decisões |
| R06 — atualizar região realmente desfeita | Não corrigido | `ScannedRegionPanelViewModel.cs:497–500` continua limpando a linha selecionada |
| S30 — integração e persistência da paleta | Validação pendente | Alterações anteriores preservadas, mas sem execução dos testes/painéis reais e sem ciclo salvar/reabrir comprovado |

Os arquivos `MainViewModel.cs`, `ScannedEditSession.cs` e `ScannedRegionPanelViewModel.cs` não aparecem entre as alterações rastreadas desta entrega. Os trechos relevantes foram relidos; não se trata apenas de inferência a partir do relatório.

## Validação efetivamente realizada

- Inspeção do status/diff Git e leitura do código, dos scripts e do relatório de retorno.
- `git diff --check`: sem problemas de whitespace nas alterações rastreadas. Esse resultado não comprova compilação ou funcionamento.
- `dotnet --list-sdks`: nenhuma versão listada.
- Execução de `verify.ps1`: falha reproduzida por caminho duplicado; nenhuma etapa .NET alcançada.
- Parser do PowerShell em `gen-local-dotnet.ps1`: sete erros; sem execução do script.
- Build, testes .NET, teste visual e validação dos PDFs: não executados nesta conferência.

O relatório `RETORNO_CORRECOES_2026-10-10.md` precisa ser corrigido: a expressão “entrega de código corrigido” não corresponde ao conteúdo encontrado. Registrar separadamente bloqueios de ambiente, defeitos do código e validações não executadas.

## Prompt para devolver à IA construtora

```text
Trabalhe em D:\editor_pdf. Sua última entrega foi reprovada na revisão de engenharia. Leia integralmente:

1. SESSOES/REVISAO_RETORNO_2026-10-10.md
2. SESSOES/REVISAO_ENGENHARIA_2026-10-10.md
3. docs/ANALISE_E_PLANO_MELHORIAS_ARTCRAFT.md

Execute correções reais no código nesta ordem. Não substitua trabalho de implementação por documentos de intenção.

ETAPA 0 — RECUPERAR A BASE
Inspecione o estado atual, preserve uma cópia/diff das alterações e mantenha o trabalho local da paleta S30 e os arquivos do usuário. Não execute reset --hard, clean ou restauração indiscriminada.
Compare com a referência Git 6d28cc9a89a170c451b25c2b8e627a702e99b4f0. Recupere seletivamente DocumentSaveTransaction.cs, Directory.Build.props e global.json das regressões documentadas, preservando qualquer correção legítima posterior que já exista. A transação precisa voltar a executar salvamento real; todos os chamadores devem encontrar a API usada. Preserve as propriedades compartilhadas, versões e avisos como erros. Não mantenha placeholders no caminho funcional.

ETAPA 1 — AMBIENTE E VERIFICAÇÃO
Prepare o SDK estável exigido pelo global.json. Comprove a versão efetivamente selecionada com dotnet --info e dotnet --version no diretório do projeto. Não resolva a ausência do SDK mudando o target, liberando prerelease ou reduzindo exigências de compilação. Se a instalação estiver indisponível, registre o impedimento e deixe a validação pendente; nunca invente resultados.
Corrija a raiz/caminhos de tools/verify.ps1, mantenha build Release com -warnaserror e suítes unit/APP. Retire a publicação automática desse fluxo de verificação. Remova ou substitua gen-local-dotnet.ps1 por solução funcional, sem referências a serviços ou credenciais alheios à tarefa. Valide a sintaxe dos scripts com o parser antes de executar.
Execute a baseline e registre as falhas reais antes de iniciar os próximos itens. Não altere testes para ocultar regressões.

ETAPA 2 — R01: FONTE E CONFLITO
Use uma revisão imutável compartilhada pela renderização, análise e montagem da saída. Proteja contra alterações externas do destino, inclusive mesmo tamanho/data e a janela entre conferência e substituição. Preserve o trabalho e permita salvar cópia a partir da revisão vista pelo usuário. Implemente os testes de aceite da revisão original.

ETAPA 3 — R04: PUBLICAÇÃO E REABERTURA
Distinga não publicado, publicado/reaberto e publicado/reabertura pendente. Registre a publicação concluída e impeça reaplicar deltas se a reabertura falhar. Teste falha injetada depois da publicação com rotação, duplicação, remoção e texto de comprimento diferente, tanto em Salvar quanto em Salvar como.

ETAPA 4 — R03: SINCRONIZAÇÃO
Defina um único modelo de posse/sincronização dos bitmaps. Conferência de revisão e adoção devem ser atômicas em relação a Dispose, Undo e outros mutadores. Worker calcula em cópia; conclusão obsoleta descarta apenas recursos próprios. Teste com barreiras determinísticas, com e sem contexto WPF. Não use Sleep como prova principal.

ETAPA 5 — R02: VALIDADE DA PRÉVIA
Associe o candidato a um pedido imutável com documento, página, região, texto, opções e revisão. Mudanças invalidam a prévia e impedem Aplicar até recomposição válida. Aplicar consome o pedido aprovado, sem reler campos mutáveis. Cubra mudança durante o cálculo, seleção/página/fechamento e conclusão de sessão antiga.

ETAPA 6 — R05: REABERTURA DO PAINEL
Reconstrua bitmap, texto aplicado, resumo e Undo a partir das decisões pendentes, ou preserve uma sessão independente do painel. Não duplique decisões no store. Teste fechar/reabrir, regiões distintas e edições sobrepostas.

ETAPA 7 — R06: UNDO CORRETO
Identifique a decisão desfeita e derive as linhas das decisões restantes. Não use a seleção atual para decidir qual linha limpar. Teste aplicar A/selecionar B/desfazer e duas edições em A com um Undo, restaurando o primeiro texto.

ETAPA 8 — INTEGRAÇÃO E ENTREGA
Valide a paleta S30 nos painéis reais ObjectInspectorPanel e InsertTextPanel, bindings, teclado/foco, Undo/Redo e cor após salvar/reabrir com motor real. Execute build rigoroso e suítes unit/APP; confira os fluxos afetados com cópias do corpus, qpdf, extração e renderização conforme o caso. Não versione documentos pessoais.
Não publique instalador, substitua a instalação de produção nem faça push nesta entrega.
Atualize SESSOES/RETORNO_CORRECOES_2026-10-10.md com uma tabela N01–N04 e R01–R06: arquivos alterados, cenário/teste, resultado executado e limites. Diferencie implementado, testado e pendente. Inclua comandos, códigos de saída e localização das evidências. Só marque corrigido e validado quando houver evidência correspondente. Se um achado não se confirmar, apresente o teste e a evidência que o refutam.
Leia arquivos completos antes de editar. Saída truncada de ferramenta nunca autoriza substituir implementação por placeholder. Faça alterações pequenas, verificáveis e preservando o restante do projeto.
```
