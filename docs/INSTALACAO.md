# Instalação do PDF Studio Local

Execute **PDFStudioLocal-Setup.exe**. O instalador completo traz o aplicativo Windows x64 e os componentes de edição, OCR, conversão e validação. Os documentos são processados no computador.

## Componentes incluídos

| Função | Componente instalado com o PDF Studio |
|---|---|
| Edição, leitura, organização e impressão | Editor nativo e PDFium |
| Ferramentas do PdfCraft | Distribuição web 0.21.1 e WebView2 para execução local |
| Verificação de possíveis tarjas falsas | PdfCraft CLI 0.21.1 |
| Importação de DOCX, XLSX e PPTX no organizador | LibreOffice 26.8.3 em modo headless |
| Validação de PDF/A e PDF/UA | veraPDF 1.30.4 e runtime Java privado |
| OCR | Modelos locais incluídos |
| Chapas CMYK e cores especiais | Ghostscript com perfis ICC locais |

A instalação padrão fica em `%LOCALAPPDATA%\Programs\PDFStudioLocal`. Os componentes de terceiros ficam na subpasta `native`. O editor usa o WebView2 atualizado do Windows quando sua versão é igual ou superior à incluída no pacote.

### Verificar o instalador em um Windows limpo

Em 21 de novembro de 2026, o Windows Sandbox deste notebook recusou o instalador testado antes de sua abertura. O log **CodeIntegrity/Operational** registrou os eventos 3077 e 3033 e identificou a exigência de assinatura da política ativa. A validação da instalação nessa configuração continua pendente.

Para montar um instalador com assinatura de editor, passe `-SigningCertificateThumbprint` ao script `PDFStudioLocal\tools\build-installer.ps1`. Use um certificado de assinatura de código com chave privada disponível no repositório pessoal do usuário ou do computador. O script confere a assinatura dos executáveis do editor, do instalador e do desinstalador antes de publicar o pacote. Se o emissor fornecer um serviço de carimbo do tempo, informe o endereço com `-TimestampServer`. A organização que administra o Windows de destino define quais editores sua política aceita.

Com o Windows Sandbox ativado, execute `PDFStudioLocal\tools\test-standalone-windows.ps1` no PowerShell a partir da pasta do projeto. O teste inicia um Windows temporário sem rede, instala o editor e abre um PDF de exemplo. No motor integrado, altera um título, desloca o texto e confere a fonte, o tamanho e a posição ao reabrir. Também verifica uma tarja e um campo XFA após salvar, exporta uma chapa de cor especial, converte um DOCX e verifica um PDF de controle com o veraPDF. O PowerShell mostra o caminho do relatório `report.json`.

## Converter documentos Office

No organizador, adicione os arquivos DOCX, XLSX ou PPTX e escolha o destino do PDF. O conversor usa um perfil temporário próprio. Para verificar a instalação, procure `native\libreoffice\program\soffice.exe` na pasta do editor. O suporte técnico pode selecionar outra versão pela variável `PDFSTUDIO_SOFFICE_PATH`.

## Validar um PDF

No painel de conformidade, escolha o perfil PDF/A ou PDF/UA e clique em **Validar documento**. O relatório lista as regras que exigem atenção. A verificação automática de PDF/UA precisa ser complementada por avaliação humana do conteúdo e da ordem de leitura.

Em **Segurança → Cópia para arquivo ou gráfica**, escolha **PDF/A-1b**, **PDF/A-2b** ou **PDF/A-3b** conforme o requisito de arquivamento ou o formato **PDF/X** solicitado pela gráfica. Clique em **Exportar cópia PDF** e escolha um novo nome. Para PDF/X, selecione também o perfil ICC CMYK fornecido pela gráfica. Para inspecionar cada tinta em separado, escolha a resolução em **Segurança → Separações de cores** e clique em **Exportar chapas TIFF**.

### A primeira conversão demorou quase um minuto

Esperado. Medido nesta máquina: a **primeira** execução do LibreOffice na vida
da instalação levou **66 s** (inicialização de sistema); depois disso, cada
conversão fica em **7 a 8 s**. O teto de espera do PDFStudio é de **5 minutos**,
justamente para a primeira conversão não estourar.

Se uma conversão passar do teto, o processo do LibreOffice é **encerrado
inteiro** (a árvore de processos, não só o lançador) e aquele arquivo é marcado
como não convertido. O lote continua com os demais.

### Isso manda meus documentos para a internet?

Não. A conversão roda **em subprocesso, na sua máquina, offline**: o PDFStudio
monta o comando, espera e lê o arquivo que o LibreOffice gravou numa pasta
temporária. Nenhum endereço de rede entra na linha de comando (há teste que
confere isso), e nenhuma chamada de rede é feita em nenhuma das etapas.
