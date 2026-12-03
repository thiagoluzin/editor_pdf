# Avaliação do PDF Studio Local

18 de novembro de 2026 · Windows x64 · .NET SDK 10.0.401 · commit `deb64a5`

## Resultado após as correções

Os seis defeitos descritos abaixo foram corrigidos na cópia de trabalho. A compilação Release terminou sem avisos ou erros. Com o veraPDF 1.30.4 ativo, passaram 1.527 testes do motor e 117 do aplicativo. Seis testes dependentes de LibreOffice foram ignorados.

Na amostra com e-mail fictício, o pypdf encontrou uma página com uma única imagem, sem texto extraível e sem referência a uma revisão anterior. A renderização mostrou a tarja e o texto ao redor. A publicação por tarja transforma todas as páginas em imagens. Para PDFs publicados com a versão antiga, é preciso gerar uma nova cópia a partir do original.

Os testes de sessão cobrem duas abas modificadas, as três respostas ao fechar a janela, rotação, exclusão, reordenação e uma falha de publicação com edições pendentes. O comparador localizou a alteração na página 3 da amostra e a busca de termo curto alcançou o último caractere da linha. O veraPDF rejeitou o arquivo que tinha recebido somente metadados e aprovou as amostras rasterizadas com tarja.

## Situação encontrada na avaliação inicial

O editor já permite ler, pesquisar, editar, anotar e organizar PDFs localmente. O maior obstáculo para usá-lo como alternativa profissional ao Acrobat está no arquivo entregue ao usuário. A publicação com tarja conserva dados que a tela deixou de exibir, e dois fluxos encerram a sessão com edições pendentes.

## Bugs reproduzidos

| Prioridade | Recurso | Cenário e resultado observado | Critério para aceitar a correção |
|---|---|---|---|
| Crítica | Tarja e publicação | Em uma cópia da amostra de uma página, inseri um e-mail fictício no texto original e executei **Publicação LGPD Segura**. O motor encontrou uma ocorrência e informou três etapas concluídas. O texto extraído da página final já ocultava o endereço, mas a saída começava com uma cópia integral do PDF de entrada, incluindo o e-mail. O gravador incremental conserva as revisões anteriores. | Publicar uma cópia sanitizada mediante regravação completa. Conferir com leitor independente o texto, os objetos e as revisões do artefato entregue. Para conteúdo ou camadas que o motor não consegue sanitizar, interromper a publicação e indicar o motivo. |
| Alta | Fechar a janela com várias abas | Abri A e B, adicionei uma nota em B e voltei para A. B continuava marcada como modificada. A rotina chamada pela janela autorizou o encerramento. Ao encerrar, a aplicação descarta as sessões das outras abas e remove seus pontos de recuperação. | Ao sair com B modificada, oferecer salvar, descartar ou cancelar. Se o usuário cancelar ou o salvamento falhar, B deve continuar aberta com a nota. Testar também duas abas modificadas. |
| Alta | Assistente de ações | Girei a primeira página de um PDF de três páginas. A miniatura indicou 90°. Executei **Preparar Processo Jurídico**. O assistente confirmou três etapas concluídas, reabriu o documento com as três páginas a 0° e limpou a indicação de mudanças. O gravador recebe a sequência de páginas como `null`. | Executar sobre uma revisão que inclua as páginas na ordem e orientação exibidas. Preservar a sessão se a publicação falhar. Verificar rotação, exclusão e reordenação após reabrir. |
| Alta | Conformidade PDF/A-2b | Converti a amostra com Helvetica e a validação interna retornou sucesso. A leitura independente encontrou a fonte usada sem incorporação e o trailer sem identificador `/ID`. A rotina avalia poucas condições e considera sua aprovação suficiente. | Usar um validador independente para declarar conformidade. Até lá, apresentar a operação como aplicação de metadados e informar quais verificações foram efetivamente feitas. |
| Média | Comparar documentos | Em duas cópias válidas do PDF de três páginas, troquei apenas “Pagina 3 de 3” por “Trecho 3 de 3”, de mesmo comprimento. O motor chamado pelo botão marcou a página 1. A interface só apresenta um resumo da diferença entre arquivos. | Indicar a página 3 e a mudança textual. Uma alteração exclusiva de metadados deve ter indicação própria. Incluir casos de conteúdo repetido e páginas adicionadas. |
| Média | Busca de termo para tarja | Na amostra de uma página, pesquisei o termo personalizado `1.`, que encerra a linha sobre o script gerador. O motor lançou `ArgumentException` ao calcular a largura da tarja. O mínimo fixo supera o espaço restante no fim da linha. | Encontrar termos de um ou dois caracteres até o fim da linha, inclusive na última posição, e manter o retângulo dentro dos limites do texto. |

Os pontos de entrada correspondentes estão no [assistente de ações](../PDFStudioLocal/src/PDFStudio.Batch/ActionWizardEngine.cs), no [fechamento da janela](../PDFStudioLocal/src/PDFStudio.App/MainWindow.xaml.cs), na [sessão da aplicação](../PDFStudioLocal/src/PDFStudio.App/ViewModels/MainViewModel.cs), no [validador PDF/A](../PDFStudioLocal/src/PDFStudio.Core/Compliance/PdfAEngine.cs), no [comparador](../PDFStudioLocal/src/PDFStudio.Batch/DocumentCompareEngine.cs) e no [cálculo da tarja](../PDFStudioLocal/src/PDFStudio.Core/Redaction/PdfRedactionEngine.cs). Os requisitos de arquivamento podem ser conferidos nas [regras de validação do veraPDF](https://github.com/veraPDF/veraPDF-validation-profiles/wiki/PDFA-Parts-2-and-3-rules/).

## Prioridades para aproximar o produto das referências

1. **Proteger documentos e trabalho em andamento.** Corrigir a publicação com tarja e os dois descartes de edição. Incluir os três cenários como testes de regressão pela mesma entrada usada pela interface. Para a tarja, verificar o arquivo exportado além do modelo em memória.
2. **Tornar verificáveis os recursos profissionais.** Validar PDF/A fora do editor e mostrar as diferenças por página. Usar PDFs assinados e formulários gerados por outros produtos para medir interoperabilidade. A assinatura deve identificar a revisão coberta, alterações posteriores e o estado de confiança do certificado. Essa última parte é uma proposta de validação adicional.
3. **Refinar os fluxos de leitura e edição.** Manter a página como foco. A captura do modo de edição mostrou uma barra horizontal para acessar as últimas guias do inspetor e pouco contraste no título da aba ativa. Priorizar propriedades do objeto selecionado, dar acesso visível às demais ferramentas e verificar a navegação por teclado. Para cada mudança, testar em janela de notebook e com a escala do Windows aumentada.

Usei como referência o PdfCraft desktop da ArtCraft, já citado no plano do repositório. Suas ferramentas de comentários, formulários e organização de páginas servem de comparação para o uso cotidiano. Para edição, conversão e assinatura, a referência Adobe usada foi o Acrobat Pro. [PdfCraft](https://github.com/storytold/pdfcraft) · [Comparação oficial do Acrobat](https://www.adobe.com/br/acrobat/pricing/compare-versions.html)

## Validação executada

- O `verify.ps1` compilou em Release com zero avisos e erros. Passaram 1.523 testes do motor e 110 da aplicação. Seis testes relacionados ao LibreOffice foram ignorados.
- Exercitei os comandos de sessão por meio da camada que atende a janela WPF. Na tarja, no PDF/A e na comparação, usei cópias temporárias do corpus e inspecionei os PDFs gerados. A leitura independente foi feita com pypdf. A constatação sobre PDF/A se baseia nos objetos do arquivo e nos requisitos do perfil. A suíte completa do veraPDF ficou fora desta execução.
- Executei separadamente a captura WPF de início, documento, edição e ferramentas e inspecionei as telas de documento e edição. O escopo desta avaliação foi o código compilado do commit indicado. Instalação em máquina limpa, impressora física e certificação completa de paridade permanecem sem validação nesta avaliação.
