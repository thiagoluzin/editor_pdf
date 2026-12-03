# PDF Studio Local — Plano de Implementação

Documento de planejamento derivado de `projeto.md` (visão + arquitetura).
Objetivo deste arquivo: transformar a visão em **sequência executável**, com decisões
técnicas corrigidas, riscos nomeados e critérios de "pronto" por fase.

Plano inicial de 14/09/2026. A seção 1 registra o diagnóstico daquela data.

## Ponto de retomada de 22/11/2026

**Situação da entrega.** Trabalho pausado a pedido do usuário. A meta continua sendo um editor independente para Windows com os fluxos locais do Acrobat Pro e do PdfCraft, documentos processados no computador e instalação final verificada em Windows limpo. O código está no diretório de trabalho. A versão instalada no notebook ainda é anterior às últimas melhorias.

**Último trabalho verificado.** Na edição de texto, o usuário pode mover trechos e ajustar a largura de parágrafos existentes ou recém-inseridos. A última rodada passou em 77 testes de interface. Incluiu salvar e reabrir um parágrafo com Arial embutida e acentos, preservar uma edição vizinha e redimensionar uma ocorrência entre duas iguais em quatro rotações de página. A bateria anterior passou em 1.643 testes unitários antes da implementação de largura para parágrafos existentes. [Testes de edição](PDFStudioLocal/tests/app/PDFStudio.Tests.App/SessionTests.TextProperties.cs)

**Trabalho interrompido.** O item `comment.connector-lines` está em andamento. As alterações locais em `PdfAnnotationItem.cs`, `PageModel.cs`, `PdfCommentReader.cs`, `AnnotationCommands.cs` e `IncrementalPatchWriter.cs` tratam a leitura da janela de comentário e a gravação da sua posição. Essas alterações ainda precisam de compilação e testes. A interface para abrir e arrastar a janela e desenhar a linha até a anotação ainda está pendente.

### Ordem de retomada

1. Compilar o projeto de testes de interface com `dotnet build PDFStudioLocal/tests/app/PDFStudio.Tests.App/PDFStudio.Tests.App.csproj -c Release`. Conferir a leitura de `/Popup`, `/Open` e `/Rect` e a gravação das referências `/Parent` e `/P` em anotações novas e existentes.
2. Concluir o fluxo no visualizador. Abrir o comentário pela marca na página, mostrar a linha até a janela, acompanhar o arraste e permitir fechar a janela. A simples leitura deve preservar o PDF. Integrar a mudança de posição ao histórico de desfazer e refazer.
3. Testar o fluxo pela interface. Cobrir comentários de texto idêntico em lugares diferentes, página recortada ou girada, zoom, ocultação de comentários, leitura de arquivo bloqueado e posição após salvar e reabrir. Só então associar o ensaio a `comment.connector-lines` na matriz.
4. Retomar as demais funções locais pelo inventário. Há 723 dos 858 itens de referência com ensaio próprio associado. O inventário também inclui funções online e de outras plataformas. Revisar as condições cobertas por cada teste antes de declarar a paridade. [Matriz de recursos](docs/RECURSOS_LOCAIS.tsv)
5. Para a entrega final, repetir os testes de interface e unitários sobre o código final e validar o instalador num Windows limpo sem Acrobat nem PdfCraft instalados. A política do Sandbox deste notebook exigiu uma assinatura de editor e o usuário informou que não possui certificado. A validação sob essa política continua pendente. Instalar no notebook apenas a entrega final. [Registro e procedimento de instalação](docs/INSTALACAO.md)

---

## 1. Leitura do estado atual (o que já existe e o que falta)

### 1.1 O que existe

| Item | Situação |
|---|---|
| `projeto.md` | Visão + arquitetura completa (40 seções). Sólido como **documento mestre**. |
| Pasta do projeto | `D:\editor_pdf` — vazia, apenas os dois arquivos de texto. |
| Git | 2.55 instalado. |
| CPU | 16 threads — bom para OCR em lote. |
| Disco D: | 136 GB livres. |
| Visual Studio | Pasta `18` presente (VS 2026). |

### 1.2 O que falta (bloqueios reais de Fase 0)

| Lacuna | Impacto | Ação |
|---|---|---|
| **Nenhum .NET SDK** (só runtime 8.0.23) | Não compila nada | Instalar .NET 10 SDK (LTS atual: 10.0.301 / mais recente 10.0.401) |
| Nenhum PDFium nativo | Sem render | Baixar `bblanchon/pdfium-binaries` (win-x64) |
| Nenhum qpdf | Sem merge/split estrutural | Baixar binário Windows do qpdf |
| Sem LibreOffice | Conversão de formatos legados (DOC/XLS/RTF/ODT) indisponível | Detectar em runtime; recurso vira "opcional" |
| Sem GPU NVIDIA detectada | CUDA fora de questão | OCR em CPU, com DirectML como acelerador opcional |
| Sem corpus de teste | Não há como provar que a edição não quebra o PDF | Montar corpus desde a Fase 1 |

---

## 2. Reality check: 7 ajustes que eu faria na arquitetura do `projeto.md`

A visão está certa. Sete pontos, porém, custariam meses ou gerariam armadilhas.
São estes os ajustes que este plano adota.

### 2.1 Não escrever um parser/serializador de PDF do zero

Escrever leitor + escritor completo de PDF é projeto de anos (é o que PdfBox, iText e
MuPDF fizeram em décadas).

**Decisão:** dividir responsabilidade.

- **Leitura/análise** → `PdfPig` (Apache-2.0, C# puro). Já resolve parsing de objetos,
  content streams, fonts, CMap, encodings, coordenadas de glifos, paths e imagens.
- **Escrita** → **nosso**, mas *incremental* (ver 2.2).

### 2.2 O coração: Incremental Patch Writer, não "PDF Serializer"

Reescrever o PDF do zero destrói: assinaturas, metadados, estructura de formulários,
objetos desconhecidos, compactação original e ordem de objetos.

**Decisão:** o editor **nunca reescreve** o arquivo durante a edição. Ele:

1. mantém o arquivo original intocado em `workspace/document-{GUID}/source.pdf`;
2. grava as edições num **journal** (`edits.jsonl`) — só deltas;
3. no "Salvar", gera um **incremental update** (append de novos objetos + novo xref),
   exatamente como o Acrobat faz.

Isso significa que **regiões não editadas permanecem byte-idênticas** às do original —
o que é também o nosso principal teste automático (§6).

O `PDF Serializer` do `projeto.md` continua existindo, mas só é usado no caminho
"Salvar Como / Reconstruir" (opcional, explícito, avisado ao usuário).

### 2.3 PDFium: render e geometria, não edição

PDFium tem API de edição (`FPDFPageObj_*`, `FPDF_SaveAsCopy`), mas o *save* reescreve o
documento — conflita com 2.2.

**Decisão:** PDFium fica responsável por render, zoom, miniaturas, seleção,
extração de coordenadas de texto, links, annotations e forms. Nunca por gravar.

Integração: `bblanchon/pdfium-binaries` (licença BSD-3) + camada P/Invoke própria e fina
(~300 linhas), em vez de um binding de terceiro que possa impor licença ou ficar defasado.

### 2.4 qpdf via processo, não via binding nativo

`qpdf` é Apache-2.0 e excelente, mas encaixar um binding C++ em C# dá trabalho sem ganho.

**Decisão:** invocar `qpdf.exe` como subprocesso, com wrapper assíncrono e parsing de
saída. Cobre: merge, split, cópia de páginas, rotação estrutural, linearização,
criptografia/descriptografia autorizada, reparo de xref, otimização de object streams.

Benefício colateral: dá para atualizar o qpdf trocando um binário.

### 2.5 OCR: RapidOCR (ONNX) em vez de PaddleOCR Python

PaddleOCR é Python-first. Embutir Python + Paddle num app WPF é frágil e pesado.

**Decisão:** usar **RapidOCR** (modelos ONNX derivados do PaddleOCR, ~15–30 MB) executado
por `Microsoft.ML.OnnxRuntime` em C#. Resultado: OCR 100% local, sem Python, sem servidor,
português + inglês, com caixas, ângulo e confiança por linha.

- Backends nesta máquina: **CPU primeiro**, `DirectML` como opção (sem CUDA disponível).
- `Tesseract 5` fica como fallback para casos em que o RapidOCR errar muito — mas só
  depois que o caminho principal estiver estável. Não construir os dois no início.

### 2.6 Fontes: SkiaSharp resolve shaping + render; evite 3 nativos

`HarfBuzz + FreeType + fontTools` é o caminho canônico, mas são três dependências nativas.

**Decisão:** `SkiaSharp` (MIT) já faz shaping (HarfBuzz embutido), medição de glifos,
render e composição. Usamos Skia para:

- medir largura da nova string (decidir Native Edit vs Reflow);
- rasterizar o texto reconstruído (nível 3/4 e foto);
- gerar pré-visualização fiel da edição antes do commit.

`fontTools` fica como **ferramenta de desenvolvimento** (Python, offline) para gerar
subsets em testes — nunca em runtime.

Detecção de fonte fallback: fonte original instalada → equivalente métrica → família
compatível → fallback genérico. Sempre gravando `FontSubstitution` no journal.

### 2.7 UI: overlay WPF sobre bitmap PDFium (não canvas único)

Um canvas que desenha tudo do zero é sedutor e perigoso: é onde a edição "de verdade"
costuma afundar em qualidade de layout.

**Decisão (caminho mais curto para resultado bom):**

- a página renderizada pelo PDFium vira um **bitmap** (camada de fundo);
- ao entrar em "Editar PDF", caixas de objeto são **overlays WPF** (Adorner/ItemsControl);
- ao editar texto, um `RichTextBox`/`TextBox` posicionado sobre a região, com fonte,
  tamanho e cor aproximados do original, mostra a edição **exatamente como ficará**;
- no commit, o TextEngine decide o nível (1–4) e o Patch Writer grava o delta.

`SkiaSharp` entra na composição das operações que realmente produzem pixels novos
(reconstrução, inpainting, compressão com reamostragem), não na UI do dia a dia.

---

## 3. Arquitetura em camadas (versão executável)

```
┌───────────────────────────────────────────────────────────────┐
│  PDFStudio.App  (WPF, MVVM, .NET 10)                          │
│  Shell · Ribbon · PageThumbs · ViewerCanvas · EditOverlay      │
│  PropertiesPanel · MergeDialog · CommandStack (undo/redo)      │
└───────────────────────────┬───────────────────────────────────┘
                            │  Application Services (casos de uso)
┌───────────────────────────▼───────────────────────────────────┐
│  DOCUMENT ENGINE                                              │
│  ┌─────────────┐ ┌──────────────┐ ┌────────────────────────┐  │
│  │ PdfAnalyzer │ │ DocumentModel│ │ TextEngine (4 níveis)  │  │
│  │ (PdfPig)    │ │ (objetos)    │ │ FontEngine (SkiaSharp) │  │
│  └─────────────┘ └──────────────┘ └────────────────────────┘  │
│  ┌─────────────┐ ┌──────────────┐ ┌────────────────────────┐  │
│  │LayoutEngine │ │ TableEngine  │ │ ImageEngine (OpenCV)   │  │
│  └─────────────┘ └──────────────┘ └────────────────────────┘  │
│  ┌──────────────────────────────────────────────────────────┐ │
│  │ PageComposer → IncrementalPatchWriter → Verification     │ │
│  └──────────────────────────────────────────────────────────┘ │
└──────┬───────────────────┬────────────────────┬───────────────┘
       │                   │                    │
┌──────▼──────┐   ┌────────▼────────┐   ┌───────▼──────────┐
│  Rendering  │   │  OCR            │   │  Conversion      │
│  PDFium     │   │  RapidOCR/ONNX  │   │  Open XML SDK    │
│  SkiaSharp  │   │  OpenCV prep.   │   │  qpdf (processo) │
└─────────────┘   └─────────────────┘   └──────────────────┘
```

**Regra de ouro:** PDFium lê e desenha; PdfPig interpreta; qpdf reestrutura;
nós editamos por delta; Skia produz pixels novos quando inevitável.

---

## 4. Estrutura da solução

```
PDFStudioLocal/
├── src/
│   ├── PDFStudio.App/            # WPF: shell, DI, bootstrap
│   ├── PDFStudio.UI/             # controles, overlays, converters, temas
│   ├── PDFStudio.Core/           # abstrações, pipeline, command stack, journal
│   ├── PDFStudio.DocumentModel/  # TextObject, ImageObject, TableObject, Page...
│   ├── PDFStudio.Analysis/       # PdfPig: parser, classificação de página
│   ├── PDFStudio.Rendering/      # P/Invoke PDFium + cache de bitmaps
│   ├── PDFStudio.TextEngine/     # níveis 1–4 de edição
│   ├── PDFStudio.FontEngine/     # matching, subset, medição (Skia)
│   ├── PDFStudio.LayoutEngine/   # blocos, parágrafos, colunas, ordem de leitura
│   ├── PDFStudio.ImageEngine/    # OpenCV: deskew, denoise, máscara, inpaint
│   ├── PDFStudio.OCR/            # RapidOCR/ONNX + modelo de página OCR
│   ├── PDFStudio.Tables/         # detecção e exportação tabular
│   ├── PDFStudio.Office/         # Open XML: DOCX/XLSX/PPTX (ida e volta)
│   ├── PDFStudio.Compression/    # perfis, reamostragem, dedupe
│   ├── PDFStudio.Merge/          # normalização + qpdf
│   ├── PDFStudio.Security/       # senha, permissões, assinatura (aviso)
│   ├── PDFStudio.Storage/        # workspace, autosave, SQLite/FTS5
│   └── PDFStudio.Recovery/       # journal, recovery, backup
├── native/
│   ├── pdfium/                   # pdfium.dll (win-x64)
│   ├── qpdf/                     # qpdf.exe + dependências
│   └── opencv/                   # via NuGet OpenCvSharp runtime
├── models/
│   ├── ocr/                      # RapidOCR det/rec/cls (.onnx)
│   ├── layout/                   # detecção de layout (fase 5+)
│   └── tables/                   # detecção de tabela (fase 6+)
├── tests/
│   ├── unit/  ├── integration/  ├── golden/  └── corpus/
│       └── pdf/  (Word, Excel, Chrome, ERP, scanner, foto, tabela, subset,
│                  rotated, vertical, assinado, com senha, PDF/A, danificado)
└── installer/                    # Inno Setup (última fase)
```

---

## 5. O modelo de edição (o que decide se o editor é bom ou vagabundo)

### 5.1 Campos que eu acrescentaria ao `TextObject` do `projeto.md`

Além dos já listados, são indispensáveis para escrita incremental:

```
SourceStreamId      # qual content stream contém o texto
OperatorRange       # (offsetInicial, offsetFinal) do operador Tj/TJ
ResourceName        # /F1, /F2...
Encoding            # WinAnsi / Identity-H / custom CMap
GlyphIds            # ids originais, para reuso quando possível
TextRenderMode      # 0 fill, 1 stroke, 2 fill+stroke, 3 invisível, 7 clip
HorizScale          # Tz
Rise                # Ts (sobrescrito/subscrito)
WritingMode         # horizontal / vertical
EditCapability      # NATIVE | REFLOW | REBUILT | OCR | VECTOR (com confiança)
```

Sem `OperatorRange` e `ResourceName` não existe escrita incremental segura.

### 5.2 Os quatro níveis — com critério objetivo de escolha

| Nível | Quando | Risco | Critério de aceite |
|---|---|---|---|
| **1 — Native Edit** | Nova string cabe na caixa e todos os glifos existem no subset | mínimo | Pixel diff da região < limiar; resto da página idêntico |
| **2 — Reflow** | Não cabe, mas há fonte utilizável | baixo | Bloco recomposto sem sobrepor vizinhos; colunas preservadas |
| **3 — Font Reconstr.** | Glifo inexistente no subset | médio | Fonte substituída registrada no journal + aviso na UI |
| **4 — Reconstruction** | Texto é vetor/curva ou encoding ilegível | alto | Somente a região é rasterizada; fundo reconstruído; aviso explícito |

Regra de produto: **o editor sempre mostra ao usuário qual nível usou** e, nos níveis
3 e 4, pede confirmação antes do commit.

### 5.3 Contrato de fidelidade (nosso "não quebrar nada")

> Toda região do PDF que não foi editada deve renderizar de forma **praticamente
> idêntica** antes e depois de salvar.

Isso é medido automaticamente (§6) — não é promessa de marketing.

---

## 6. Estratégia de testes (desde a Fase 1)

1. **Corpus próprio**: montar 80–150 PDFs reais desde o início (Word, Excel, Chrome,
   ERP, scanner, foto de celular, multicoluna, tabela, subset, rotated, vertical,
   assinado, com senha, PDF/A, danificado).
2. **Teste de não-regressão visual**: render da página original vs. render após
   salvar sem editar → diff deve ser ~zero. Falhou aqui, nada mergeia.
3. **Teste de edição dirigida**: editar um `TextObject` conhecido e comparar apenas a
   bounding box afetada + verificar que o resto permanece idêntico.
4. **Golden files** para exportação Office (DOCX/XLSX) com texto e tabela conhecidos.
5. **Teste de OCR**: páginas com ground truth (texto digitado à mão) → medir CER/WER.

`xunit` para unit/integration; comparador de pixels próprio (OpenCV `absdiff` +
percentil de pixels diferentes).

---

## 7. Roadmap por fases

Cada fase termina em algo **que roda e pode ser usado**. Esforço em "semanas de uma
pessoa" (SP), part-time.

### Fase 0 — Ambiente (0,5 SP)
- Instalar .NET 10 SDK; confirmar `dotnet --list-sdks`.
- `git init`, `.gitignore` (bin/obj, native/, models/, workspace/).
- Baixar PDFium (win-x64) e qpdf; script `tools/fetch-native.ps1`.
- Criar solution + 4 projetos base; pipeline de build local (`build.ps1`).
- **Pronto quando:** `dotnet build` passa e um `Hello PDF` abre um PDF e mostra o número de páginas.

### Fase 1 — Viewer de verdade (2–3 SP)
- Render PDFium com cache e zoom (fit page / fit width / %), scroll contínuo.
- Miniaturas laterais assíncronas, navegação por teclado, modo página dupla.
- Seleção de texto, busca textual (PdfPig + FTS5), links.
- **Pronto quando:** abrir um PDF de 500 páginas com navegação fluida.

### Fase 2 — Document Model + Análise (2–3 SP)
- Pipeline de abertura: integrity → security → page scan → classificação
  (DIGITAL / SCANNED / MIXED / VECTOR / FORM / TABLE_HEAVY).
- Construção dos objetos (texto, imagem, vetor, tabela, annotation).
- Painel de propriedades + inspeção de fonte/encoding.
- Diagnóstico por página (o "OCR: não necessário" da status bar).
- **Pronto quando:** qualquer PDF do corpus é classificado corretamente e seus objetos
  são listados com coordenadas conferidas visualmente.

### Fase 3 — Edição nativa + Undo/Redo + Salvamento (4–6 SP) ← **fase crítica**
- Overlay de edição, caixas de objeto, edição in-place.
- TextEngine níveis 1 e 2; medição com Skia; decisão automática.
- Command Stack (`EditText`, `MoveObject`, `DeleteObject`, `InsertText`, `ReplaceImage`).
- **Incremental Patch Writer** + journal + autosave em `workspace/`.
- Verificação automática pós-save (pixel diff local da região).
- **Pronto quando:** editar valores em PDF digital preserva fonte/cor/posição e o
  teste de não-regressão passa em todo o corpus digital.

### Fase 4 — Páginas, Merge, Split, Criar PDF (2–3 SP)
- Page Manager: reordenar (drag), duplicar, excluir, girar, extrair, inserir, substituir.
- Merge de PDF + JPG/PNG/WEBP/TIFF/BMP + DOCX/XLSX/PPTX + TXT/RTF, com ordenação.
- Split por faixa/lista; imagem → PDF; Office → PDF.
- **Pronto quando:** criar um PDF único a partir de 6 tipos diferentes de arquivo.

### Fase 5 — OCR e PDF escaneado (3–4 SP)
- Pré-processamento (deskew, denoise, contraste, orientação, perspectiva).
- RapidOCR/ONNX (CPU, DirectML opcional), em lote, com progresso e cancelamento.
- Modelo de página OCR (`OCRObject` completo: caixa, ângulo, baseline, fonte estimada,
  cor, linha, parágrafo, célula).
- Camada de texto pesquisável + busca que funciona em escaneado.
- **Pronto quando:** PDF escaneado fica pesquisável e editável com confiança reportada.

### Fase 6 — Exportação Office (4–5 SP)
- Layout Engine: ordem de leitura, colunas, parágrafos, cabeçalhos.
- **DOCX**: parágrafos, estilos, negrito/itálico, imagens, tabelas, quebras.
- **XLSX**: detecção de tabela real, tipos (moeda/porcentagem/data/número),
  células mescladas, alinhamento, bordas.
- **PPTX**: modo editável e modo fidelidade máxima.
- **Pronto quando:** extrato bancário em PDF vira XLSX com colunas corretas e
  valores numéricos (não texto).

### Fase 7 — Compactação, Segurança, Reconstrução de foto (4–6 SP)
- Perfis (sem perda → extremo) com análise por imagem/stream/fonte; dedupe.
- Senha, permissões, remoção de senha autorizada; aviso de invalidação de assinatura.
- **Visual Reconstruction**: máscara de texto → inpaint do fundo → render do novo texto
  com fonte aproximada (o "content-aware fill de documento").
- Processamento em lote; instalador (Inno Setup); telemetria = **desligada**.

---

## 8. Riscos e mitigação

| # | Risco | Severidade | Mitigação |
|---|---|---|---|
| 1 | Escopo explode e nada fica pronto | Alta | Fases verticais, cada uma utilizável; nada de construir tudo em paralelo |
| 2 | Edição quebra layout (sobreposição/colisão) | Alta | Reflow com verificação de colisão + pixel diff obrigatório no commit |
| 3 | Subset font sem glifo | Alta | Nível 3 com substituição registrada + aviso; nunca falhar silenciosamente |
| 4 | PDF/A e assinados | Alta | Modo somente-leitura com aviso explícito; nunca falsificar assinatura |
| 5 | PDF→DOCX decepcionar em layout complexo | Média | Priorizar PDFs de texto/tabela; modo "fidelidade" para o resto |
| 6 | OCR lento em CPU (400 páginas) | Média | Lote com paralelismo (16 threads), cache, DirectML, rodar em background |
| 7 | Texto em curvas/vetor | Média | Classificar como VECTOR; nível 4 apenas sob confirmação |
| 8 | Dependência nativa quebrar (PDFium/OpenCV) | Média | Versionar binários em `native/`, wrapper isolado, testes de fumaça |
| 9 | Licenças (OpenCV/embutidos) | Média | Planilha de licenças; verificar antes de distribuir; sem AGPL no núcleo |
| 10 | Perda de trabalho (crash) | Baixa | Journal + autosave + original nunca sobrescrito durante a edição |

---

## 9. Stack final (fechada)

| Área | Escolha | Nota |
|---|---|---|
| App / UI | C# .NET 10 · WPF · MVVM (CommunityToolkit) | VS 2026 já instalado |
| Render | PDFium (`bblanchon/pdfium-binaries`, BSD-3) | P/Invoke próprio |
| Composição/texto | SkiaSharp (MIT) | shaping, medição, raster |
| Parsing/análise | **PdfPig** (Apache-2.0) | evita parser próprio |
| Escrita | **Incremental Patch Writer próprio** | Acrobat-like |
| Estrutura | qpdf (Apache-2.0) via subprocesso | merge/split/repair |
| Imagens | OpenCvSharp (verificar licença ao distribuir) | pré-processamento, inpaint |
| OCR | RapidOCR (.onnx) + ONNX Runtime | CPU; DirectML opcional |
| Office | DocumentFormat.OpenXml (MIT) | DOCX/XLSX/PPTX |
| Legados | LibreOffice headless | opcional, detectado em runtime |
| Storage | SQLite + FTS5 | busca, cache, histórico |
| Logs | Serilog | arquivo local |
| Testes | xUnit + diff de pixels próprio | corpus + golden |
| Installer | Inno Setup | Fase 7 |

---

## 10. Decisões que precisam da sua confirmação

1. **Começar por onde?** Minha recomendação é Fase 0 + Fase 1 (viewer) já nesta sessão,
   porque viewer funciona como validação de toda a cadeia nativa (PDFium, build, UI).
2. **Prioridade de produto:** edição de texto digital (Fase 3) ou OCR/escaneado (Fase 5)?
   O `projeto.md` sugere os dois; edição nativa é pré-requisito técnico da reconstrução.
3. **Exportação Office:** quer desde já, ou depois que a edição estiver sólida?
4. **Formato antigo (DOC/XLS/RTF/ODT):** instalo LibreOffice para habilitar, ou deixamos
   fora do escopo?
5. **Idioma da interface:** português (pt-BR) exclusivo, ou bilíngue?

---

## 11. Execução em sessões (uma janela por sessão)

Este plano é executado em **26 sessões independentes**, descritas em `SESSOES/`:

- `SESSOES/INDICE.md` — lista das sessões, dependências e status
- `SESSOES/CONTRATO.md` — regras obrigatórias que toda janela deve seguir
- `SESSOES/S01_...md` até `S26_...md` — escopo fechado de cada sessão
- `SESSOES/REVISAO.md` — checklist de revisão entre sessões
- `BLOQUEIOS.md` — onde a janela de execução registra travamentos
- `DEPENDENCIAS.md` — registro de toda dependência e licença

Fluxo: abre janela nova → cola o prompt do `INDICE.md` com o número da sessão →
deixa executar → volta e pede revisão `revise SXX` → só então abre a próxima.

## 12. Próximo passo imediato

Instalar o .NET 10 SDK e criar o esqueleto da solução (Fase 0), com um teste de fumaça
que carrega `pdfium.dll`, abre um PDF e imprime o número de páginas. Isso valida a cadeia
inteira (build → nativo → UI) antes de qualquer linha de edição.
