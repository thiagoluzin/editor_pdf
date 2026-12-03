# Dependências — registro obrigatório

Toda dependência nova (NuGet, binário nativo, modelo de IA) deve ser adicionada aqui pela
sessão que a introduziu: **nome · versão · licença · por que · sessão**.

## Regra

- **Proibido no núcleo:** AGPL, Python embutido, chamadas de rede, telemetria, conta.
- Licença desconhecida = não adiciona, reporta.
- Versão deve ser **fixada** (não `*`), para build reproduzível.

## Planejadas (a confirmar licença no momento de fixar a versão)

| Nome | Uso | Licença declarada | Onde |
|---|---|---|---|
| PdfPig | parsing, análise, fontes, coordenadas | Apache-2.0 | `PDFStudio.Analysis` |
| SkiaSharp | medição, shaping, raster | MIT | `PDFStudio.FontEngine`, composição |
| DocumentFormat.OpenXml | DOCX/XLSX/PPTX | MIT | `PDFStudio.Office` |
| CommunityToolkit.Mvvm | MVVM | MIT | `PDFStudio.UI` |
| Serilog | logs locais | Apache-2.0 | `PDFStudio.Core` |
| Microsoft.Data.Sqlite | storage + FTS5 | MIT | `PDFStudio.Storage` |
| Microsoft.ML.OnnxRuntime | inferência OCR | MIT | `PDFStudio.OCR` |
| ~~Microsoft.ML.OnnxRuntime.DirectML~~ | aceleração opcional | MIT | **não usado** — o pacote para na 1.24.4 e não casa com o runtime 1.30.0; ver nota da S19 |
| OpenCvSharp4 + runtime win | pré-processamento, inpaint | Apache-2.0 (**verificado na S18**) | `PDFStudio.ImageEngine` (namespace `PDFStudio.Imaging` — ver BLOQUEIOS.md) |
| xUnit | testes | Apache-2.0 | `tests/` |
| PDFium (bblanchon/pdfium-binaries) | render | BSD-3-Clause | `native/pdfium` |
| qpdf | merge/split/repair/encrypt | Apache-2.0 | `native/qpdf` |
| RapidOCR (modelos .onnx) | OCR | Apache-2.0 (Paddle models) | `models/ocr` |
| LibreOffice headless | Office → PDF no merge (opcional) | MPL-2.0 | **registrado na S16a** — detecção em runtime, nunca embutido |
| Jev/TypeSafe (adaptador externo) | triagem de OCR das páginas ambíguas (opcional) | comercial (API do usuário) | slot **S27a** — subprocesso via `PDFSTUDIO_JEV_TOOL`, HTTP só dentro do adaptador; nada embutido |
| Inno Setup | instalador | Inno Setup License | `installer/` |

## Registradas durante o desenvolvimento

| Nome | Versão | Licença | Por que | Sessão |
|---|---|---|---|---|
| .NET SDK | 10.0.401 | MIT | Toolchain do projeto (C# 14 / net10.0) | S01 |
| PDFium (bblanchon/pdfium-binaries) | chromium/8044 (`pdfium-win-x64.tgz`) | BSD-3-Clause | Render de páginas, geometria, coordenadas. **Nunca** salvar | S01 |
| qpdf | 12.4.1 (`qpdf-12.4.1-msvc64.zip`) | Apache-2.0 | merge, split, rotate, repair, encrypt (subprocesso) | S01 |
| Visual C++ Runtime x64 | 14.51.36247.0 (qpdf) e 14.44.35211.0 (LibreOffice) | Microsoft Visual C++ Redistributable | O instalador coloca as bibliotecas do qpdf junto do OCR e do Ghostscript. O LibreOffice recebe as bibliotecas de seu próprio pacote na pasta do executável. | Instalação independente |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | MVVM (ObservableObject, RelayCommand, Messenger) | S02 |
| Microsoft.Extensions.Hosting | 10.0.12 | MIT | Host de DI, ciclo de vida, configuration | S02 |
| Microsoft.Extensions.Hosting.Abstractions | 10.0.12 | MIT | Contratos de host nos projetos de dominio | S02 |
| Serilog | 4.4.0 | Apache-2.0 | Logging local em arquivo (sem sink de rede) | S02 |
| Serilog.Extensions.Hosting | 10.0.0 | Apache-2.0 | Integracao Serilog ↔ IHost | S02 |
| Serilog.Sinks.File | 7.0.0 | Apache-2.0 | Sink de arquivo em %LOCALAPPDATA%\PDFStudioLocal\logs | S02 |
| SkiaSharp | 4.152.0 | MIT | Medicao, shaping e raster de pixels novos | S03 |
| SkiaSharp.NativeAssets.Win32 | 4.152.0 | MIT | Binarios nativos do SkiaSharp em Windows | S03 |
| xunit | 2.9.3 | Apache-2.0 | Framework de testes unitarios | S03 |
| xunit.runner.visualstudio | 4.0.0 | Apache-2.0 | Adapter xunit para `dotnet test` | S03 |
| Microsoft.NET.Test.Sdk | 18.10.0 | MIT | Host de testes do .NET | S03 |
| coverlet.collector | 10.0.1 | MIT | Coleta de cobertura | S03 |
| PdfPig | 0.1.16 | Apache-2.0 | Extracao de texto por pagina (WordBox com bounds no MediaBox). Unica fonte de texto por contrato §2 | S06 |
| Microsoft.Data.Sqlite | 10.0.12 | MIT | Indice FTS5 por documento. Atualizado na S29: SQLitePCLRaw 2.1.12, removida a supressao NU1903 | S06 / S29 |
| OpenCvSharp4 | 4.10.0.20241108 | **Apache-2.0** (verificado no nuspec: `<license type="expression">Apache-2.0</license>`) | Pre-processamento de imagem para OCR (S18): cinza, deskew, denoise, CLAHE, binarizacao, orientacao, perspectiva. Wrapper gerenciado sobre OpenCV | S18 |
| OpenCvSharp4.runtime.win | 4.10.0.20241108 | **Apache-2.0** (verificado no nuspec) | Binarios nativos do OpenCV (`opencv_world4.dll`, win-x64). Sem ele o wrapper compila mas estoura em runtime | S18 |
| Microsoft.ML.OnnxRuntime | 1.30.0 | **MIT** | Inferencia dos modelos do RapidOCR (detector, classificador, reconhecedor). Roda **em processo, na CPU, offline** — nenhuma chamada de rede e nenhum servico em nuvem. O pacote `Microsoft.ML.OnnxRuntime.DirectML` (aceleracao por GPU) **nao foi adicionado**: sua ultima versao e 1.24.4 e nao casa com o runtime 1.30.0, e emparelhar versoes diferentes de ORT quebra o carregamento do modelo. Reavaliar quando sair um DirectML pareado | S19 |
| DocumentFormat.OpenXml | 3.3.0 | **MIT** | Escrita do DOCX na exportacao PDF -> Word (S21): paragrafos com `Run`/`RunProperties`, tabelas, imagens embutidas, secoes e cabecalho/rodape. A licenca foi conferida no `.nuspec` do pacote (`<license type="expression">MIT</license>`), e o pacote **nao** faz chamada de rede. O `DEPENDENCIAS.md` ja reservava este nome para o `PDFStudio.Office` — o dono previsto e o dono que a S21 construiu | S21 |
| LibreOffice (headless) | 26.8.3 x64 | MPL-2.0 e avisos incluídos na distribuição | Motor privado para converter DOCX, XLSX e PPTX em PDF. O instalador inclui os binários e as licenças da distribuição oficial. | Office |
| Ghostscript | 10.08.0 x64 | AGPL, licença e fontes correspondentes incluídas no pacote | Separações de cores TIFF usando o dispositivo tiffsep. | Impressão |
| System.Security.Cryptography.Pkcs | 10.0.15 | MIT | Assinatura e verificação CMS e PAdES no computador. O instalador inclui a licença e os avisos do pacote. | Assinatura digital |
| BitMiracle.LibTiff.NET | 2.4.660 | BSD de três cláusulas e avisos dos componentes incluídos | Leitura dos quadros de digitalizações TIFF. O instalador inclui o texto da licença. | Digitalização |
| ZXing.Net | 0.16.11 | Apache-2.0 | Geração local de QR Code, PDF417 e Data Matrix e verificação de leitura nos testes. | Formulários |
| System.Security.Cryptography.Pkcs | 10.0.15 | MIT | Criação e verificação local de envelopes CMS com os provedores criptográficos do Windows. | Assinaturas |
| veraPDF CLI e Java | 1.30.4 e jdk4py 25.0.5.0 | Licenças do JAR e do runtime incluídas | Validação local de PDF/A e PDF/UA na janela principal. | Conformidade |
| PdfCraft | 0.21.1 | MIT ou Apache-2.0 e avisos dos recursos | Distribuição web para edição e motor CLI para inspeção de tarjas. | Edição |
| WebView2 Fixed Version | 158.0.4370.33 x64 | Distribuição Microsoft | Runtime privado quando o Windows não possui uma versão igual ou superior. | Edição |

### Ferramentas isoladas de validação da 1.0.4 (2026-10-20)

Estas ferramentas ficam em `artifacts/fechamento-1.0.4-20261020/tools`; não são
dependências do aplicativo nem entram no ZIP ou instalador:

| Nome | Versão | Licença | Uso |
|---|---|---|---|
| Inno Setup | 6.7.3 | Inno Setup License | Compilar o instalador a partir do pacote congelado; assinatura Authenticode do distribuidor conferida |
| QEMU para Windows | 11.1.0, distribuição 20260811 | GPL-2.0 e licenças dos componentes | Máquina virtual descartável e offline; SHA-512 conferido contra o distribuidor |
| pycdlib | 1.14.0 | LGPLv2 | Preparar mídias somente de leitura para o laboratório |
| pyfatfs | 1.1.0 | MIT | Criar a mídia FAT removível com o roteiro de instalação do Windows |
| fs / appdirs / six / setuptools | 2.4.16 / 1.4.4 / 1.17.0 / 80.9.0 | MIT | Dependências isoladas da preparação FAT; setuptools fixado abaixo de 81 para compatibilidade com pkg_resources |
| dissect.ntfs / dissect.cstruct / dissect.util | 3.16 / 4.7 / 3.24 | AGPL-3.0-or-later / Apache-2.0 / Apache-2.0 | Inspeção somente de leitura dos logs NTFS da VM pausada; ferramentas isoladas do laboratório, sem importação, cópia ou distribuição no núcleo/aplicativo |
| dissect.regf / python-evtx / hexdump | 3.14 / 0.8.1 / 3.3 | AGPL-3.0-or-later / Apache-2.0 / domínio público | Leitura de cópias de hives/eventos da VM descartável; apenas laboratório, fora do produto e do publish |
| LibreOffice | 26.8.1 | MPL-2.0 | Instalação administrativa isolada para testar a integração opcional; SHA-256 oficial conferido; 15 testes direcionados passaram |
| Windows 11 Enterprise LTSC Evaluation | 26100.1742 | Termos de avaliação da Microsoft | Sistema convidado do laboratório, obtido no Evaluation Center; não redistribuir com o produto |

### S16a — nenhum pacote novo, um programa externo novo (detalhes)

A conversao de Office → PDF **nao** acrescenta pacote NuGet. O que ela
acrescenta e uma **dependencia de runtime opcional**: o `soffice.exe` do
LibreOffice, descoberto em ordem (variavel `PDFSTUDIO_SOFFICE_PATH` → registro
`HKLM\SOFTWARE\LibreOffice\UNO\InstallPath` → as duas pastas de programa →
`PATH`).

O desenho e o mesmo do qpdf, de proposito:

- **porta no Core, implementacao fora.** A interface `IExternalConverter` mora
  no `PDFStudio.Core` (porque e o `MergePipeline` quem a consome), mas a
  **implementacao** `LibreOfficeConverter` mora no `PDFStudio.Office`, junto do
  `DocumentFormat.OpenXml`. Se o Core referenciasse o Office, o SDK da Microsoft
  entraria no Core pela porta dos fundos — o Core referencia somente o
  `DocumentModel` hoje, e e isso que o mantem sem nativa e sem terceiros.
- **subprocesso, nunca biblioteca.** Nenhuma chamada de rede, nenhum binario
  embutido, nenhuma linkagem: o MPL-2.0 do LibreOffice e uma licenca de arquivo,
  e um executavel chamado por linha de comando nao cria obra derivada do nosso
  codigo.
- **ausencia e estado legitimo.** `IExternalConverter?` e opcional no
  `MergePipeline`: sem conversor, o item Office nao entra, com motivo, e o lote
  segue (armadilha 22 da S16).

Um detalhe que custou uma medicao: `soffice.exe --version` **nao imprime nada**
(e o launcher grafico), enquanto `soffice.bin --version` devolve
`LibreOffice 26.8.0.3 bce0998...`. Uma implementacao que perguntasse ao `.exe`
relataria "versao desconhecida" em silencio.

### S21 — dois projetos novos, uma dependencia nova

A exportacao para Office **nao** virou codigo do Core nem do Analysis, e a
dependencia nova ficou isolada em **um** projeto-folha:

- **`PDFStudio.Office`** (novo, dono do `DocumentFormat.OpenXml`) — escrita:
  `LayoutDocument` → DOCX. E onde a S22 (XLSX) e a S23 (PPTX) entram.
- **`PDFStudio.LayoutEngine`** (novo, **sem** dependencia nova) — leitura: PDF →
  linhas, colunas, paragrafos, titulos, tabelas, cabecalho/rodape. Codigo
  gerenciado puro: **nenhuma** referencia ao Open XML nem ao PDFium, e a leitura
  inteira roda em teste sem carregar DLL nativa.
- A separacao **leitura × escrita** e o motivo de a dependencia do Open XML nao
  chegar ao `PDFStudio.Analysis`: quem quiser so ler layout (busca, indice,
  reflow) nao paga o pacote.

Nota de nomenclatura (segunda vez no projeto, ver S18): o **namespace** do
projeto de leitura e `PDFStudio.Layout`, e nao `PDFStudio.LayoutEngine` — ja
existe a **classe** `PDFStudio.Core.Editing.LayoutEngine` (S13, o reflow) e um
namespace membro de `PDFStudio` vence o `using` da unidade de compilacao dentro de
qualquer namespace que comece com `PDFStudio`. Medido: 14 erros `CS0234` em
codigo que nao mudou uma linha. A justificativa completa esta no cabecalho do
`src/PDFStudio.LayoutEngine/PDFStudio.LayoutEngine.csproj`.

### S20 — nenhum pacote novo, um projeto novo

A edição de página escaneada **não** acrescenta dependência: reusa
`OpenCvSharp4` + `OpenCvSharp4.runtime.win` (máscara da tinta e reconstrução do
fundo) e `SkiaSharp` + `SkiaSharp.NativeAssets.Win32` (desenho do texto novo).
O que ela acrescenta é o projeto-folha **`PDFStudio.ScannedEdit`**, o primeiro a
referenciar `PDFStudio.ImageEngine` **e** `PDFStudio.Core` ao mesmo tempo — é
por isso que ele existe em vez de a reconstrução morar no Core (o Core passaria a
arrastar o OpenCV nativo para Analysis, Storage e UI). O Core continua sem
referenciar **OpenCV** nem usar Skia nesta feature: a fronteira é
`ScannedEditPatch`, que carrega amostras RGB já convertidas. (Precisão,
corrigida pela revisão da S20: o `PDFStudio.Core.csproj` referencia `SkiaSharp`
desde a S11, para medir largura de string no `TextEngine` — a frase "sem
referenciar OpenCV ou Skia" era falsa ao pé da letra.) A justificativa completa
está no cabeçalho do `src/PDFStudio.ScannedEdit/PDFStudio.ScannedEdit.csproj`.

### S27a — nenhum pacote novo, um slot externo novo

A triagem de OCR da S27/S27a **não** acrescenta pacote NuGet e não toca rede. O
que ela acrescenta é um **slot opcional de decisão**: o decisor Jev (API
comercial do TypeSafe), alcançado por um **adaptador externo** que o usuário
configura em `PDFSTUDIO_JEV_TOOL` (ex.: `pwsh -NoProfile -File
"C:\caminho\jev-triage.ps1"`).

- **subprocesso, nunca biblioteca; HTTP nunca no app.** O payload (só features
  numéricas medidas — nada de conteúdo da página) vai no stdin e a resposta sai
  no stdout; a chamada HTTP vive dentro do adaptador. O guardião do contrato §5
  (`ContractSemRedeTests`) continua valendo sem exceção.
- **sem o slot, nada muda.** `JevOptions.DoAmbiente()` sem a variável devolve
  o modo desativado: zero subprocesso, decisão idêntica à heurística da S08.
- **o transporte é código de produção testado** (S27a): stdin/stdout com
  encoding UTF-8, dreno de stderr, exit ≠ 0 vira recusa com o motivo na barra,
  teto mata o filho com kill de árvore (lição da S16a) e o cancelamento do
  chamador propaga. Leg de mutação `s27a`: 13/13 mutantes pegos.

### Modelos de OCR (S19) — **fora do git, registro obrigatório**
Os modelos ficam em `PDFStudioLocal/models/ocr/` (14 MB) e o `.gitignore` ignora `models/`.
Como o binário não vai para o repositório, **este registro é a única prova de procedência**:
quem clonar o projeto baixa os arquivos e confere o SHA256 contra esta tabela.

- **Origem:** ModelScope, repositório `RapidAI/RapidOCR`, revisão `v3.9.2`
  (`https://www.modelscope.cn/models/RapidAI/RapidOCR`). Não estão nos *releases* do GitHub
  nem no Hugging Face — só no ModelScope.
- **Licença:** Apache-2.0 (modelos do PaddleOCR convertidos pelo projeto RapidOCR).
- **Conferência:** os quatro SHA256 abaixo batem com os publicados no
  `default_models.yaml` do próprio RapidOCR, e `OcrModelSet.Verify()` os recalcula em disco.

| Arquivo | Bytes | SHA256 | Uso |
|---|---|---|---|
| `ch_PP-OCRv4_det_mobile.onnx` | 4.745.517 | `d2a7720d45a54257208b1e13e36a8479894cb74155a5efe29462512d42f49da9` | **detector** (DBNet): onde ficam as linhas na página |
| `latin_PP-OCRv3_rec_mobile.onnx` | 8.978.191 | `e9d7a33667e8aaa702862975186adf2012e3f390cc0f9422865957125f8071cf` | **reconhecedor** (CTC): a linha recortada em texto |
| `ch_ppocr_mobile_v2.0_cls_mobile.onnx` | 585.532 | `e47acedf663230f8863ff1ab0e64dd2d82b838fceb5957146dab185a89d6215c` | **classificador**: 0° ou 180° (página de cabeça para baixo) |
| `latin_dict.txt` | 468 (185 linhas) | `8e6d4e3629788c35c31f7e530287d6147b549bb7a265bd6708bb281134429e2c` | dicionário do CTC; as 187 classes são `[branco] + 185 linhas + [espaço]` |

**Lacuna conhecida do dicionário:** ele cobre o português minúsculo acentuado e as
maiúsculas `Á É Í Ó Ú Â Ê Ô Ã`… **com exceção do `Ã` maiúsculo**, que não existe no
arquivo. O reconhecedor devolve o caractere mais próximo. Há teste dedicado
(`S19CtcDecoderTests.Dicionario_CobreMaiusculasDoPortuguesMenosOTil`) que **falha de
propósito** se um modelo futuro passar a incluí-lo — é o sinal de que esta nota tem de
ser revista. Registrado também em `SESSOES/PENDENCIAS.md`.
