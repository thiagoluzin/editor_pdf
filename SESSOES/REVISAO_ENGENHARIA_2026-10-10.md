# Revisão de engenharia e pedido de correções à IA construtora

Data: 10/10/2026. Entrega revisada: estado atual de `D:\editor_pdf`, conforme indicação do usuário. Base Git: `6d28cc9a89a170c451b25c2b8e627a702e99b4f0`, com alterações locais da S30 e documentos ainda não versionados.

**Veredito: solicitar correções antes de aprovar uma nova release.** Há caminhos de inconsistência entre prévia, estado de edição e arquivo salvo, além de uma falha de sincronização na adoção de resultados de edição de scans. As correções imediatas abaixo têm precedência sobre a refatoração ampla e os recursos novos do plano anterior.

A revisão é estática. Os cenários descritos são testes de regressão a executar, não reproduções já realizadas na interface. `dotnet --list-sdks` não listou SDKs no ambiente disponível; build e testes não foram executados. `git diff --check` não apontou erros nas alterações rastreadas. Nenhum código de produção foi modificado nesta revisão.

## Pedido para a IA construtora

Revise e corrija os itens R01 a R06 abaixo. Comece com a preparação de uma baseline reproduzível e testes que demonstrem cada comportamento antes da correção. Preserve as alterações locais da paleta S30 e os arquivos do usuário. Entregue as correções em mudanças pequenas e independentes, com resultado por item e evidência de teste. Não marque um item como resolvido apenas por inspeção de código ou por alterar comentários.

Se algum cenário não for reproduzível, apresente o teste, o caminho real executado e a evidência que refuta o achado. Não introduza uma sessão nova, grafo COS, assinatura, MCP ou tarja permanente como requisito para corrigir estes defeitos. Uma refatoração local é aceitável quando necessária à correção.

## R01 P1 Usar a mesma revisão do documento na leitura e na gravação

**Evidência:** [PdfiumDocumentService.OpenSnapshot](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.Rendering/PdfiumDocumentService.cs:15) cria uma cópia privada para renderizar, mas mantém o caminho original como `FilePath`. [SaveAsync](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.App/ViewModels/MainViewModel.cs:384) passa esse caminho ao writer. A [transação](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.Core/Editing/DocumentSaveTransaction.cs:15) copia os bytes que estiverem no caminho naquele momento, sem comparar com a revisão usada na sessão.

Se outro programa substituir o PDF enquanto ele está aberto, o usuário continua vendo a cópia antiga, mas seus planos podem ser aplicados sobre um documento diferente. A substituição final também pode sobrescrever alterações externas. Além disso, os serviços de análise que leem por caminho precisam compartilhar a mesma revisão do renderer.

**Correção solicitada:** usar uma fonte imutável de sessão para renderização, análise e construção da saída. Rastrear a revisão do destino e detectar conflito antes da publicação. Oferecer salvar a edição em outro arquivo ou recarregar, preservando o trabalho pendente. Não usar apenas a chave de cache de `DocumentFingerprint` como prova de igualdade: ela deriva de caminho, tamanho e data, não do conteúdo. Definir proteção contra alteração entre a conferência e a substituição, por exclusão de escrita compatível ou estratégia equivalente.

**Aceite:** abrir A, editar, substituir A externamente por B e tentar salvar. B deve permanecer intacto, a sessão deve informar conflito e a cópia alternativa deve conter as edições sobre A. Cobrir também alteração externa de mesmo tamanho/data e falha na aquisição da proteção de escrita. Salvar como deve usar a revisão da sessão.

## R02 P1 Invalidar prévia de scan quando os parâmetros mudam

**Evidência:** o setter de [NovoTexto](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.UI/Viewing/ScannedRegionPanelViewModel.cs:157) apenas notifica `PreverCommand`; tamanho, cor e deslocamentos também não invalidam o candidato. Em [Aplicar](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.UI/Viewing/ScannedRegionPanelViewModel.cs:464), o código lê o texto atual do campo, promove o candidato anteriormente renderizado e grava uma nova decisão com esse texto atual. O salvamento recompõe os patches a partir das decisões do store.

Cenário: prever o texto A, trocar o campo para B e clicar Aplicar sem gerar outra prévia. O bitmap promovido corresponde a A, enquanto o store recebe B. Na gravação, B pode aparecer no PDF sem ter sido a prévia aprovada. O problema também existe se o texto mudar enquanto a previsão estiver em execução.

**Correção solicitada:** capturar um pedido imutável contendo documento, página, região, texto, opções e revisão. Qualquer mudança relevante deve cancelar/inutilizar a prévia e desabilitar Aplicar. Aplicar deve consumir exatamente a decisão associada ao candidato, sem reler campos mutáveis. Proteger também troca de seleção, página e fechamento. Um resultado antigo não pode limpar ou substituir uma sessão nova.

**Aceite:** testar A → Prever → B → Aplicar, alteração durante o cálculo e mudança de cada opção. Aplicar deve ficar indisponível até uma nova prévia válida. A decisão promovida, o bitmap exibido e o texto extraído do PDF salvo devem corresponder.

## R03 P1 Serializar a adoção de resultados e o descarte de bitmaps

**Evidência:** em [ScannedEditSession.PreverAsync](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.ScannedEdit/ScannedEditSession.cs:337), o `await Task.Run(...)` usa `ConfigureAwait(false)`. A continuação verifica `_epoca` e chama `AdotarCandidato`, alterando estado e referências de bitmaps, sem sincronização. O comentário seguinte diz que a execução voltou à thread da UI, mas isso não é garantido. O `ConfigureAwait(true)` no chamador externo não restaura o contexto dentro deste método.

A verificação de época e a adoção são passos separados. Se a continuação executar na pool, `Dispose`, `DescartarCandidato`, `Aplicar` ou `Desfazer` podem intercalar nesse intervalo. O contador de época sozinho não torna o trecho atômico. Isso compromete a posse e a validade dos bitmaps nativos; não foi reproduzido um crash nesta revisão.

**Correção solicitada:** escolher e documentar um modelo de sincronização. O worker deve calcular sobre uma cópia; conferir a revisão e adotar o resultado devem ocorrer juntos sob o mesmo mecanismo que protege os demais mutadores. É possível manter um único contexto proprietário ou usar sincronização explícita. Corrigir também a política de cancelamento/fechamento do ViewModel para que a conclusão de uma sessão antiga não descarte a atual.

**Aceite:** testes determinísticos com barreiras no ponto entre cálculo e adoção, cobrindo descarte, troca de sessão e Undo. A operação obsoleta deve descartar somente seus próprios recursos; nenhum candidato pode ser instalado depois de Dispose. Testar com Dispatcher WPF e no ambiente sem SynchronizationContext usado pelo motor. Evitar testes que dependam apenas de `Sleep`.

## R04 P1 Distinguir publicação concluída de reabertura malsucedida

**Evidência:** a transação já publicou o arquivo quando [WriteAndReloadAsync](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.App/ViewModels/MainViewModel.cs:803) tenta reabrir. Se a reabertura falhar, o método retorna `false` e mantém os planos e a sequência de páginas anteriores. Em Salvar sobre o próprio arquivo, a próxima tentativa lê uma fonte que já contém as operações, mas reaplica os deltas antigos.

Rotação e outras operações de páginas são exemplos de deltas que podem ser aplicados duas vezes. Planos de texto ainda podem carregar offsets da revisão antiga. Preservar a sessão é necessário, mas não basta para torná-la segura para uma nova gravação.

**Correção solicitada:** representar pelo menos três resultados: não publicado, publicado e reaberto, publicado com reabertura pendente. Depois da publicação, registrar a revisão efetivamente gravada e impedir a reaplicação dos mesmos deltas. Oferecer repetir a reabertura ou recuperar a visualização, sem executar novamente a transação já concluída. Manter cópia recuperável do estado necessário.

**Aceite:** injetar falha de reabertura somente depois da publicação, girar uma página, salvar e repetir a ação. A rotação deve ocorrer uma única vez. Repetir com duplicação, remoção e texto cujo comprimento muda. Verificar tanto Salvar quanto Salvar como e o comportamento de exportação/fechamento após esse resultado.

## R05 P2 Reabrir o painel de scans com as decisões pendentes

**Evidência:** [Abrir](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.UI/Viewing/ScannedRegionPanelViewModel.cs:256) fecha a sessão transitória e recria as linhas a partir do plano OCR original. [CriarSessao](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.UI/Viewing/ScannedRegionPanelViewModel.cs:517) renderiza o original e cria uma sessão vazia, sem reaplicar `estado.Decisoes`. O store preserva essas decisões e as reaplica posteriormente para salvar.

Depois de editar uma região, fechar o painel e reabri-lo, as decisões continuam pendentes para gravação, mas a prévia e o histórico local começam do original. O botão Desfazer pode ficar indisponível para trabalho que ainda será salvo; edições sobrepostas podem ser previstas sobre um estado diferente daquele usado na gravação.

**Correção solicitada:** reconstruir a sessão transitória a partir das decisões já registradas, ou manter a sessão de edição com ciclo de vida independente do painel. Reidratar texto aplicado, resumo, estado de Undo e bitmap. A reconstrução não deve adicionar novamente decisões ao store.

**Aceite:** aplicar uma edição, fechar/reabrir o painel, conferir texto e resumo, desfazer e salvar. Repetir com duas regiões e duas edições sobrepostas. Não duplicar decisões; prévia e PDF salvo devem partir do mesmo estado.

## R06 P2 Atualizar a região realmente desfeita

**Evidência:** [Desfazer](D:/editor_pdf/PDFStudioLocal/src/PDFStudio.UI/Viewing/ScannedRegionPanelViewModel.cs:489) remove a última decisão da sessão/store, mas chama `MarcarPendente` na linha atualmente selecionada. A linha selecionada pode ser diferente da região da decisão removida. Além disso, se houver duas edições na mesma região, limpar a linha não restaura o texto da decisão anterior.

**Correção solicitada:** identificar a decisão desfeita e recalcular o estado visível das regiões afetadas a partir das decisões restantes. Seleção de UI não pode determinar qual região foi desfeita. Preservar o valor anterior quando houver mais de uma edição na mesma região.

**Aceite:** aplicar A, selecionar B, desfazer e conferir ambas as linhas. Depois aplicar A duas vezes e desfazer uma vez; a linha A e o PDF salvo devem refletir a primeira edição.

## Revisão das alterações da paleta S30

A solução usa controle compartilhado, preserva o binding com `SetCurrentValue` e concentra a escolha RGB em uma atualização. Não foi identificado nesta leitura um defeito funcional específico que justifique reescrever a paleta.

A validação permanece pendente. Os testes novos instanciam a paleta isoladamente e usam motor controlado em parte dos casos; isso não valida a integração real dos dois painéis nem a cor dos pixels gravados. Completar a evidência existente da S30:

- Carregar `ObjectInspectorPanel` e `InsertTextPanel` reais, com seus DataContexts, e conferir os bindings da paleta.
- Usar o motor real para aplicar cor, salvar, reabrir e verificar o resultado, preservando texto e geometria.
- Conferir teclado, foco e leitura dos nomes acessíveis.
- Como ajuste de UX, considerar indicação persistente da cor selecionada; tratar como melhoria, não como defeito comprovado de gravação.

## Ordem da próxima entrega

1. Resolver o SDK e produzir baseline do estado atual, registrando falhas preexistentes.
2. Corrigir R01 e R04, que afetam a fonte e a repetição do salvamento.
3. Corrigir R02 e R03 em conjunto, pois a validade da prévia depende da sincronização.
4. Corrigir R05 e R06, que afetam a reconstrução e o Undo do painel de scans.
5. Concluir a validação da paleta S30 e executar a suíte completa.
6. Entregar código, testes e relatório para nova revisão de engenharia, antes de publicar instalador.

Undo global de OCR, histórico após salvar, recuperação, formulários e prévia completa continuam no [plano de melhorias](D:/editor_pdf/docs/ANALISE_E_PLANO_MELHORIAS_ARTCRAFT.md). Eles não devem esconder os defeitos específicos desta revisão. Os bugs históricos B01 a B12 não devem ser reabertos em bloco: manter seus testes e distinguir regressões novas de limitações já conhecidas.

## Evidências exigidas na devolução

Para cada R01 a R06, informar arquivos alterados, teste que falhava antes e passou depois, comportamento final e limitações restantes. Se o teste não puder ser executado, deixar o item como pendente de validação.

Executar o build com avisos como erros, testes de motor e testes de aplicação. Os comandos existentes estão em `PDFStudioLocal/tools/build.ps1` e nos projetos de testes. Após passarem, conferir os fluxos afetados em uma cópia do corpus pela interface e validar os PDFs resultantes com qpdf, extração de texto e render onde pertinente. Não usar documentos pessoais como fixtures versionadas.

Não há nova release aprovada por este documento. O pedido de correções está pronto para ser encaminhado à IA construtora; nenhum chat externo foi identificado como destinatário e nenhuma mensagem externa foi enviada.
