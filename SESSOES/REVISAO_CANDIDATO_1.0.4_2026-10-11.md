# Revisão independente do candidato 1.0.4 — 11/10/2026

**Parecer: correções anteriores aprovadas no escopo revisado; candidato apto à homologação final. A liberação para distribuição continua pendente.** Não encontrei novo bloqueador demonstrado nos caminhos examinados. Isso não certifica ausência de defeitos em todos os PDFs ou ambientes.

Revisão do estado de `D:\editor_pdf`, sobre HEAD `6d28cc9a89a170c451b25c2b8e627a702e99b4f0`, com as alterações locais e arquivos novos da entrega. Nenhum código de produção foi alterado nesta revisão. Não houve instalação, publicação, commit ou push.

## Verificação executada nesta revisão

Comando: `pwsh -NoProfile -File PDFStudioLocal/tools/verify.ps1`, SDK 10.0.401, uma execução completa, saída **0**.

| Verificação | Resultado independente |
|---|---|
| Restore e build Release com avisos como erros | Aprovados; 0 avisos e 0 erros |
| Motor | 1.490 aprovados, 0 falhas, 6 ignorados; 1.496 casos |
| Aplicação WPF | 85 aprovados, 0 falhas, 0 ignorados |
| Total aprovado | 1.575 testes |
| ZIP final | SHA-256 igual ao relatório da entrega |
| Manifesto do pacote extraído | 507 entradas verificadas; 0 divergências; 508 arquivos contando o manifesto |
| Inventário dos fontes | 698 arquivos verificados; 0 ausências ou divergências antes da criação deste parecer |

Evidências próprias: [artifacts/revisao-candidato-104-20261011](../artifacts/revisao-candidato-104-20261011/), contendo `verify.log`, `verify.exit`, `unit.trx`, `app.trx`, resultado dos casos específicos na execução completa e estado Git.

Os seis ignorados pertencem à integração com LibreOffice. Não são testes aprovados. Os testes de recuperação encerram somente processos auxiliares criados por eles; não simulam falha física de armazenamento.

## Correções conferidas no código e nas regressões

1. **SQLite e busca:** `SearchIndex` protege transações, consultas e descarte com a mesma sincronização e recusa novas operações após o início do fechamento. `DocumentSearchService` cancela e aguarda operações admitidas antes de descartar índice/extrator. `MainViewModel.CloseViewerAsync` aguarda esse encerramento e a continuação da indexação. Os testes com barreiras cobrem inserção ativa, extração, consulta, descarte repetido, troca de documento e progresso antigo.
2. **Compressão:** a inicialização rejeita a conclusão tardia após descarte; renderização e escrita recebem cancelamento, com posse dos bitmaps preservada. O evento WPF observa falhas. Os testes abrem a janela real, pausam operações, fecham e verificam ausência de exceção não tratada e atualização tardia. A publicação cancelada durante a escrita preserva origem e destino preexistente no cenário testado.
3. **Recuperação de salvamento:** registro persistido antes das renomeações, proteção dos arquivos por handles, conferência de hashes e instalação sem sobrescrever destino concorrente. As regressões cobrem interrupção em quatro pontos, cópia para novo destino, conflito, registro inválido e arquivos modificados/ocupados. A recuperação é de revisões já preparadas, não autosave das edições em memória.
4. **Identidade de exportação/compressão:** os 19 casos permanecem na suíte aprovada; `SourcePath` alimenta o motor e `FilePath` orienta nomes e pastas.
5. **Páginas e PowerPoint:** examinadas as correções de rotação em objetos novos/duplicados e das relações layout/master/tema no PPTX. As regressões correspondentes fazem parte da suíte completa aprovada. A duplicação incompatível com anotações é recusada ao salvar, com documentação dessa limitação.

O pacote conferido é exclusivamente `PDFStudioLocal-1.0.4-win-x64-final.zip`, SHA-256 `1DABFA8A59B31CB3A3B67DE74690A2320E4153560EFC6EDA818FA60CB82BF7C0`. O diretório intermediário sem `-final` antecede a correção do PowerPoint e não deve ser usado como entrega final.

## Pendências para concluir a liberação

O [relatório da construtora](ENTREGA_CANDIDATO_1.0.4_2026-10-11.md) reconhece estas lacunas. Elas continuam abertas nesta revisão:

1. Completar quatro verificações na interface: abertura de PDF com senha; busca com indexação comprovadamente ativa; movimentação de página por gesto; troca/fechamento durante operação de background comprovadamente ativa. Cobertura automatizada não substitui a evidência manual pedida.
2. Gerar instalador com Inno Setup e testar em VM/ambiente descartável sem SDK. O ZIP portátil existe; o instalador ainda não foi produzido.
3. Testar com rede realmente desligada, OCR/modelos e bibliotecas nativas embarcados, atalhos, desinstalação, preservação de documentos e retorno à versão anterior nesse ambiente.
4. Executar os seis casos de LibreOffice se Office→PDF fizer parte da liberação. Abertura de arquivos exportados no Microsoft Office não demonstra essa integração.
5. Consolidar a entrega versionada incluindo os arquivos novos. O inventário e os fontes conferem, mas as mudanças ainda estão no diretório de trabalho, sem commit. Commit/push não foram solicitados nesta revisão.

Não refiz interação manual com a interface, abertura no Microsoft Office, instalação ou teste offline nesta revisão. As evidências desses fluxos permanecem atribuídas à entrega da construtora, não a uma nova execução minha.

**Próxima etapa:** fechar as pendências de homologação e distribuição, preservando o escopo do candidato atual. Não é necessário reabrir as correções SQLite/compressão aprovadas nem acrescentar novos recursos para concluir esta versão.
