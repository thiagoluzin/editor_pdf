# Terceira devolução — revisão de engenharia em 10/10/2026

**Resultado: avanço funcional confirmado. Build e suítes completas passaram nesta revisão independente. Solicito um ajuste pontual antes de encerrar a entrega; as rejeições anteriores por placeholder, ausência de SDK e R01–R06 sem implementação não descrevem mais o estado atual.**

Escopo: alterações locais em `D:\editor_pdf` em relação à base `6d28cc9`. Esta revisão não modificou código de produção. Os comandos executados compilaram e testaram o estado atual, sem publicar ou substituir a instalação do aplicativo.

## Achado acionável — P2: caminho temporário usado como identidade do documento na interface

Em [MainViewModel.cs:419](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.App/ViewModels/MainViewModel.cs:419), a exportação Office usa corretamente `SourcePath` para ler a revisão imutável. Porém, na linha 421, passa o mesmo caminho ao diálogo `SaveOfficeAs`.

[FileDialogService.cs:205](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.App/Services/FileDialogService.cs:205) deriva o nome sugerido desse argumento e, na linha 221, usa sua pasta como `InitialDirectory`. Como o snapshot possui nome aleatório e fica em uma pasta temporária, abrir `contrato.pdf` e exportar passa a sugerir `<guid>.docx` na pasta de snapshots, em vez de `contrato.docx` na pasta do documento. O problema afeta Word, Excel e PowerPoint. Aceitar o padrão pode deixar o resultado em armazenamento temporário.

O mesmo problema existe na compressão: [MainViewModel.cs:1086](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.App/ViewModels/MainViewModel.cs:1086) entrega somente `SourcePath` para a janela. `CompressionViewModel.NomeDoArquivo` mostra esse nome, e `ConfirmarAsync` passa essa origem a `EscolherDestino`, que deriva dela o nome e a pasta de saída.

**Correção solicitada:** transportar separadamente o caminho de leitura e o caminho apresentado ao usuário. Manter `SourcePath` no motor para preservar R01. Usar `FilePath` para nome, cabeçalho e pasta sugeridos. Na compressão, ampliar o contrato até o ViewModel/diálogo para que ambos os caminhos estejam disponíveis. Não voltar a ler o arquivo original para resolver um problema de apresentação.

**Aceite:** abrir um PDF com nome reconhecível; verificar que exportar sugere esse nome e a pasta original, enquanto o motor recebe o snapshot. Na compressão, o cabeçalho deve mostrar o nome original e a saída sugerida deve ser `<nome>-comprimido.pdf` ao lado dele. Repetir depois de Salvar como e após recuperação de reabertura. Cobrir os argumentos do diálogo e do motor com teste de integração.

Evidência deste achado: leitura do fluxo completo e das funções que constroem os diálogos. Não foi executado um roteiro manual desses diálogos nesta revisão. Os testes atuais de aplicação passam, mas não cobrem essa distinção entre caminho de leitura e identidade visual.

## O que mudou e foi conferido

| Item | Avaliação |
| --- | --- |
| N01/N02 | Salvamento real e propriedades rigorosas preservados; `global.json` e `Directory.Build.props` continuam sem diferenças contra HEAD. |
| N03/N04 | Caminhos corrigidos, resolvedor compartilhado e SDK estável 10.0.401 efetivamente selecionado. Oito scripts com zero erros de sintaxe. `verify.ps1` terminou com código 0 sem publicação. |
| R01 | Fonte imutável exposta pelo documento, SHA-256 e proteção do destino implementados. Os testes de conflito externo, mesmo tamanho/data, exclusão/escrita concorrente e Salvar como passaram. Ajustar a apresentação dos caminhos conforme o achado acima. |
| R04 | Estado de publicação separado da reabertura; cópia de recuperação e bloqueio de mutações implementados. Testes de repetição com rotação, duplicação, remoção e texto passaram para Salvar/Salvar como. |
| R03 | Gate compartilhado protege cópia, revisão, adoção e descarte. Testes determinísticos de concorrência passaram. |
| R02 | Pedido imutável e invalidação por mudanças implementados. Testes de parâmetros, troca de página/sessão e conclusão obsoleta passaram. |
| R05/R06 | Reconstrução a partir das decisões e atualização das linhas pelo histórico implementadas. Testes de reabertura, decisões repetidas e Undo com outra região selecionada passaram. |
| S30 | Testes dos controles reais e persistência passaram. Inspecionei as duas capturas de painel fornecidas: amostras de cor e campos RGB estão visíveis, sem sobreposição aparente. |

Também foi revisada a mudança de cancelamento em `PageTriageService`, acompanhada de teste para finalizar o processo criado. Ela está incluída na suíte executada.

## Verificações executadas por esta revisão

Comando principal, a partir da raiz:

```powershell
pwsh -NoProfile -File PDFStudioLocal/tools/verify.ps1
```

| Verificação | Resultado observado |
| --- | --- |
| SDK selecionado diretamente | 10.0.401 |
| Restore | Sucesso |
| Build Release com avisos como erros | Zero avisos, zero erros |
| Motor | 1.473 aprovados, seis ignorados, zero falhas |
| Aplicação | 58 aprovados, zero falhas |
| Fluxo completo de verify.ps1 | Código de saída 0 |
| qpdf --check nos PDFs fornecidos | 11 arquivos, todos com código 0 |
| Parser PowerShell | Oito scripts, zero erros |
| git diff --check | Sem erros de whitespace; apenas avisos de normalização CRLF/LF |

Evidências desta execução, separadas das evidências da construtora:

- [Log completo](D:/editor_pdf/artifacts/revisao-engenharia-20261010/verify.log).
- [Resultados do motor](D:/editor_pdf/artifacts/revisao-engenharia-20261010/unit.trx).
- [Resultados da aplicação](D:/editor_pdf/artifacts/revisao-engenharia-20261010/app.trx).

Os PDFs e capturas inspecionados vieram de `artifacts/retomada-20261010`. A suíte foi executada novamente nesta revisão; os 11 PDFs fornecidos foram verificados separadamente com qpdf. Essa verificação estrutural não comprova sozinha fidelidade visual de qualquer PDF arbitrário.

## Limites e recomendação

- Seis testes dependentes do LibreOffice ficaram ignorados. Não há validação completa de conversão Office neste ambiente.
- Os testes WPF hospedam controles reais, mas esta revisão não realizou um roteiro manual completo da aplicação instalada.
- A publicação protegida renomeia o destino antigo para backup e depois instala a saída. Não é uma substituição atômica única: existe um intervalo com o caminho final ausente. A construtora documentou corretamente essa limitação. Queda de energia nesse intervalo pode exigir recuperação manual pelo backup; não houve teste de recuperação após interrupção do processo/energia ou em compartilhamento de rede. Não prometer resistência a esses cenários.

**Próxima entrega:** corrigir o uso dos caminhos em exportação/compressão, adicionar o teste correspondente e executar as verificações afetadas. Preservar as correções R01–R06 e o rigor do build. Não há justificativa para reiniciar a implementação ou restaurar novamente a base anterior.
