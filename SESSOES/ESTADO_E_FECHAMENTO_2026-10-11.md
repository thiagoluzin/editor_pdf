# Estado consolidado e fechamento da versão atual — 11/10/2026

**Não liberar ainda: existem dois defeitos de encerramento reproduzidos, apesar de a suíte atual passar.** Não foi alterado código de produção nesta conferência.

## Evidência nova

Executei novamente `PDFStudioLocal/tools/verify.ps1`: código 0; build Release com zero avisos/erros; 1.473 testes do motor aprovados e seis ignorados; 77 testes da aplicação aprovados.

Li e recompilei o diagnóstico separado em `artifacts/revisao-pre-publicacao-20261011/probe`, sem recompilar suas dependências. Executei contra as assemblies atuais, usando uma pasta nova de dados. Resultado: código 1, dois defeitos reproduzidos:

1. `SearchIndex.Dispose` retorna enquanto `InsertPage` está pausado dentro de uma transação. Após liberar a barreira, a inserção lança `InvalidOperationException`: a conexão foi fechada. O fluxo de `CloseViewer` continua cancelando e descartando sem acompanhar o término. A correção solicitada ainda não está implementada.
2. Fechar a `CompressionWindow` real com `Estimar` pausado descarta o ViewModel. A continuação chama `VerAmostraAsync` e lança `ObjectDisposedException`, que chega ao Dispatcher como exceção não tratada. O diagnóstico captura essa exceção apenas para registrá-la; o produto continua vulnerável.

Evidências desta rodada:
- [Verificação completa](D:/editor_pdf/artifacts/fechamento-engenharia-20261011/verify.log).
- [Motor](D:/editor_pdf/artifacts/fechamento-engenharia-20261011/unit.trx).
- [Aplicação](D:/editor_pdf/artifacts/fechamento-engenharia-20261011/app.trx).
- [Diagnóstico dos dois defeitos](D:/editor_pdf/artifacts/fechamento-engenharia-20261011/probe.log).

## Situação global

| Área | Situação atual e ação |
| --- | --- |
| Ambiente/build | SDK resolvido e build rigoroso funcionando. Preservar. |
| Texto, imagens, páginas, OCR e scans | Implementações e regressões existentes; validar a matriz de capacidades no pacote final, sem prometer suporte universal. |
| R01–R06 e paleta | Correções anteriores presentes e exercitadas pela suíte. Preservar. |
| Exportação/compressão: nomes e pastas | Separação FilePath/SourcePath corrigida; 19 casos de identidade incluídos nos testes. |
| Encerramento SQLite | P1 aberto, reprodução determinística disponível. |
| Fechamento da compressão | P1 aberto, reprodução determinística disponível. |
| Publicação de PDF | Proteção de conflito existe, mas há intervalo entre renomear o original e instalar a saída. Falta recuperação integrada de publicação interrompida. |
| Histórico e recuperação de edições | Salvar cria nova pilha; OCR usa histórico local; não foi encontrada integração do journal/recuperação no fluxo principal. São limitações que devem constar do escopo, não recursos concluídos. |
| Office | Exportações e integração testadas; seis casos do LibreOffice ignorados. Fidelidade em consumidor Office exige validação separada. |
| Formulários/anotações/assinatura/tarja | Classificação e detecção não equivalem a implementação completa. Permanecem evolução, com limitações claras na interface. |
| Lote | O catálogo mantém OCR/Office indisponíveis. Não apresentar como concluídos. |
| Distribuição | Scripts e instalador existem. Falta evidência de pacote final correspondente a todas as correções, instalação isolada sem SDK e operação offline. |
| Documentação | MAPA_ESTADO e PENDENCIAS misturam retratos históricos e limitações atuais. Consolidar status sem apagar o histórico. |
| Git | Muitas alterações e fontes novos ainda não versionados. Preparar inventário completo para entrega; não incluir dados pessoais, binários, modelos ou resultados por engano. |

## Escopo de fechamento proposto

Fechar uma versão estável das funções atuais, sem iniciar a implementação integral das expansões ArtCraft. A sequência é:

1. Corrigir SQLite e acrescentar regressões determinísticas integradas à suíte.
2. Corrigir fechamento/cancelamento da compressão e cobrir janela WPF real.
3. Tratar recuperação de publicação interrompida de forma persistente e testável. Isso é distinto de recuperar toda edição ainda não salva; não anunciar a segunda capacidade como consequência da primeira.
4. Conferir capacidades disponíveis e tornar explícitas as limitações de formulário, assinatura, lote, OCR, Undo e recuperação. Corrigir falhas comprovadas dos fluxos prometidos.
5. Executar suíte completa, repetições limitadas dos cenários concorrentes e roteiro de interface em cópias do corpus.
6. Gerar candidato local self-contained e instalador em pasta isolada; validar dependências, identidade/hashes, instalação e desinstalação em ambiente descartável, sem tocar na instalação de produção.
7. Consolidar documentação, matriz de suporte, evidências, inventário de arquivos e instruções de instalação/retorno à versão anterior.

Se não houver máquina/VM adequada, registrar a validação de instalação como pendente. Build no ambiente de desenvolvimento não comprova funcionamento em máquina limpa. Não declarar o projeto inteiro equivalente a um editor PDF completo apenas por encerrar essa versão.

## Evolução posterior, explicitamente fora desta versão

Histórico global incluindo OCR, Undo após salvar, recuperação de edições não salvas, formulários editáveis, novas anotações, preservação estrutural ampliada, tarja permanente, assinatura criptográfica, OCR/Office no lote, CLI e MCP continuam no plano de melhorias. Essa lista representa trabalho de produto, não motivo para reescrever a base antes de resolver os bloqueios atuais.
