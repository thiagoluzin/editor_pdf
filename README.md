# FolioForge

**FolioForge** é uma suíte completa de edição, leitura, assinatura digital, pré-impressão, acessibilidade e automação de PDFs para **Windows 10/11 x64** em **C# / .NET 10 + WPF**, operando **100% offline**, sem conta na nuvem e sem telemetria.

- **Cobertura funcional verificada**: **830 / 858** recursos mapeados na matriz [RECURSOS_LOCAIS.tsv](docs/RECURSOS_LOCAIS.tsv) (**100% dos recursos offline viáveis no Windows** entre `P0`, `P1`, `P2` e `P3` — os 28 restantes são exclusivos de macOS, app web ou serviços proprietários de nuvem da Adobe).
- **Privacidade por padrão**: nenhum envio de documento, provedores externos de IA desativados por padrão, instalação por usuário em `%LOCALAPPDATA%\Programs\FolioForge` sem exigir administrador (UAC).

## Principais capacidades

- **Leitura, navegação e visualização**: abas, miniaturas, marcadores/outlines, anexos, destinos nomeados, busca avançada, comparação de documentos, captura de tela/região, leitura em voz alta local (SAPI) e modo escuro/acessível.
- **Edição real de conteúdo e estrutura**: edição direta de texto e fontes no stream PDF, imagens, marca d'água, cabeçalho/rodapé, numeração Bates, caixas de página (`MediaBox`/`CropBox`/`TrimBox`), objetos de formulário AcroForm/XFA, modelos de página e conversão de polilinhas em curvas.
- **OCR, digitalização e compressão**: RapidOCR offline (`pt-BR`, `en`, entre outros), limpeza/endireitamento/deskew/despeckle de fotos e digitalizações (quadro branco, cartão de visita, formulário), compressão adaptativa **MRC em 3 camadas** (`/ImageMask` 1-bit Flate) e otimização avançada de espaço.
- **Assinaturas, segurança e conformidade**: assinatura PAdES-B / PAdES-T / PAdES-LTV, EUTL offline (QES / QSeal / AdES), certificados Windows, criptografia AES-128/256 e RC4, envelopes de segurança (`/EFF`), tarjas definitivas reais, diretório LDIF/LDAP, rótulos Microsoft Purview MIP, preservação `/UR3` e sanitização.
- **Padrões e pré-impressão**: validação e exportação **PDF/A** (`1b`, `2a/2b/2u`, `3a/3b/3u` inclusive faturas eletrônicas XML Factur-X/ZUGFeRD validadas pelo **veraPDF**), **PDF/X-1a/3/4/5**, **PDF/E-1**, **PDF/VT-1**, **PDF 2.0 `/DPartRoot`**, **PDF/UA-1 e PDF/UA-2**, Ghostscript, separações de tintas, `.joboptions`, JDF, trapping e droplets em lote.
- **Multimídia, 3D, IA local e impressora virtual**: comentários de áudio `/Sound` (WAV/microfone), `/Screen`, `/RichMedia` com pôsteres, modelos 3D **U3D/PRC** com árvore de modelo e vistas, assistente/tradução/análise contratual/gráficos/apresentação/áudio-resumo offline e fila de impressora PDF virtual local.

## Instalação (Windows 10/11 x64)

1. Baixe o instalador em **Releases** (`FolioForge-Setup.exe` ou `FolioForge-Setup-Mini.exe` + `FolioForge-Setup-Compact.zip`).
2. Execute o instalador (`%LOCALAPPDATA%\Programs\FolioForge` por padrão — **não precisa de privilégios de administrador** e permite personalizar o ícone do aplicativo ao vivo).
3. Para instalar silenciosamente via terminal:
   ```powershell
   .\FolioForge-Setup.exe --silent --desktop-shortcut --startmenu-shortcut
   ```

## Compilar a partir do código-fonte

Requisitos: Windows 10/11 x64, Git, PowerShell e [.NET SDK 10](global.json).

```powershell
# 1. Baixar binários nativos e modelos OCR verificados por SHA-256 (fora do Git)
powershell -ExecutionPolicy Bypass -File PDFStudioLocal/tools/fetch-native.ps1
powershell -ExecutionPolicy Bypass -File PDFStudioLocal/tools/fetch-models.ps1

# 2. Compilar solução completa (19 projetos, warnings como erros)
dotnet build PDFStudioLocal/PDFStudioLocal.slnx -c Release -warnaserror

# 3. Executar testes
dotnet test PDFStudioLocal/tests/unit/PDFStudio.Tests.Unit/PDFStudio.Tests.Unit.csproj -c Release --no-build
dotnet test PDFStudioLocal/tests/app/PDFStudio.Tests.App/PDFStudio.Tests.App.csproj -c Release --no-build

# 4. Gerar instaladores offline em PDFStudioLocal/artifacts/installer/
powershell -ExecutionPolicy Bypass -File PDFStudioLocal/tools/build-installer.ps1 -ForceRepublish
```

## Estrutura e documentação

- `PDFStudioLocal/src/`: código-fonte do aplicativo (`PDFStudio.App`, `PDFStudio.Core`, `PDFStudio.UI`, `PDFStudio.Rendering`, `PDFStudio.Security`, `PDFStudio.OCR`, `PDFStudio.Compression`, etc.).
- `PDFStudioLocal/tests/`: suítes de testes unitários (`PDFStudio.Tests.Unit`), testes de interface STA (`PDFStudio.Tests.App`) e scripts de verificação offline.
- `PDFStudioLocal/tools/`: empacotamento, download verificado de dependências nativas e construtor do instalador Windows.
- `docs/PARIDADE_ACROBAT_PDFCRAFT.md` e `docs/RECURSOS_LOCAIS.tsv`: detalhamento completo de recursos e ensaios.
- `DEPENDENCIAS.md` e `docs/PRIVACIDADE.md`: licenças de terceiros e garantias de privacidade local.

## Licença

Distribuído sob a licença [MIT](LICENSE). Componentes nativos e bibliotecas de terceiros seguem suas respectivas licenças documentadas em [DEPENDENCIAS.md](DEPENDENCIAS.md).
