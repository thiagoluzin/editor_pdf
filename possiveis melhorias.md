# Possíveis Melhorias — Aprendizados do PdfCraft (ArtCraft) para o PDF Studio Local

Documento de mapeamento técnico e benchmarking entre o projeto de código aberto **PdfCraft** ([storytold/pdfcraft](https://github.com/storytold/pdfcraft) da suíte ArtCraft) e o **PDF Studio Local** (`D:\editor_pdf`).

---

## 1. Contexto e Benchmark

* **PdfCraft (storytold):** Reimplementação *clean-room* do Adobe Acrobat em Rust puro (sem Electron, sem bibliotecas AGPL/proprietárias), orientada pela especificação ISO 32000-1/2. Sua arquitetura adota um design *Engine-First* rigoroso, separando o motor central (`crates/engine`) das interfaces (GUI em `egui`, CLI e WebAssembly).
* **PDF Studio Local:** Aplicativo desktop em C#/.NET 10 e WPF voltado para processamento 100% local, combinando `PDFium` (renderização), `PdfPig` (análise de layout), `qpdf` (estrutural/normalização) e `RapidOCR` / `OpenCV` (visão computacional).

A análise do código do PdfCraft revela padrões arquiteturais e recursos funcionais de alto valor que resolvem diretamente dores identificadas na auditoria e no mapa de bugs do PDF Studio Local.

---

## 2. Melhorias Arquiteturais (Resolução de Débitos e Estabilidade)

### 2.1 Fachada de Sessão Unificada (*Inspirado em `crates/engine`*)
* **Situação Atual:**
  No PDF Studio Local, o `MainViewModel` orquestra diretamente múltiplos estados desconectados: a pilha de comandos (`_stack`), a sequência de páginas (`_pages`), o armazém de OCR (`ScannedEditStore`) e o gravador (`IncrementalPatchWriter`). Essa divisão causou os bugs críticos registrados em `MAPA_BUGS_2026-09-22.md`:
  - **B01:** Alterar apenas páginas não aciona o estado de salvar (pois dependia apenas do viewer de texto).
  - **B02:** Decisões de OCR sobrevivem à troca de documentos.
  - **B04:** OCR gravado na página errada após reordenação de páginas.
  - **B06:** Salvamento composto (texto + páginas + OCR) não atômico.
* **Proposta inspirada no PdfCraft:**
  Criar a abstração `PdfDocumentSession` no `PDFStudio.Core`. O `MainViewModel` deixará de gerenciar coleções soltas e passará a conversar apenas com essa sessão unificada:
  ```text
  [WPF View / MainViewModel]
             │
             ▼
  ┌──────────────────────────────────────────────┐
  │         PdfDocumentSession (Core)            │
  │  - PageSequence (árvore e rotação)           │
  │  - ObjectModel & In-Memory Overlays          │
  │  - ScannedEdit & OCR State                   │
  │  - Unified CommandStack (Undo/Redo global)   │
  │  - Atomic Save Pipeline (transação de disco) │
  └──────────────────────────────────────────────┘
  ```
  **Benefício:** Elimina de raiz o estado zumbi entre arquivos e garante atomicidade no salvamento.

---

### 2.2 Grafo de Objetos COS com Overlay Copy-on-Write (*Inspirado em `crates/cos`*)
* **Situação Atual:**
  O salvamento incremental do `IncrementalPatchWriter` trabalha com manipulação cirúrgica de streams e posições de bytes. Quando encontra arquivos com fluxos de objetos compactados (`/ObjStm`) ou tabelas de referência cruzada cruzadas (`xref stream`), precisa recorrer a uma cópia normalizada prévia via `qpdf` (sessão S26b).
* **Proposta inspirada no PdfCraft:**
  Adotar um modelo simplificado de grafo COS (*Carousel Object System*) com **Copy-on-Write (CoW)**:
  1. Durante a edição, qualquer objeto modificado (dicionário de página, stream de conteúdo, anotação) é armazenado em uma tabela de sobreposição (*dirty overlay*).
  2. No momento do salvamento incremental, o motor apenas serializa os objetos da tabela de sobreposição no final do arquivo original e emite a nova seção `xref` e `trailer`.
  **Benefício:** Permite gravação pura em memória e reduz dependência de subprocessos externos para mutações estruturais simples.

---

## 3. Novas Funcionalidades Mapeadas

### 3.1 Censura Permanente e Segura (*True Redaction — Inspirado em `crates/redact`*)
* **Descrição:**
  Muitos softwares cometem o erro crítico de apenas desenhar retângulos pretos sobre o texto. O `crates/redact` do PdfCraft implementa sanitização real.
* **O que implementar no PDF Studio Local:**
  Criar o projeto `PDFStudio.Redaction` com os seguintes passos:
  1. **Remoção Vetorial:** Identificar e remover os operadores de exibição de texto (`Tj`, `TJ`) e os glifos que interceptam a área do retângulo nos *content streams*.
  2. **Destruição de Imagem:** Para regiões de imagens rasterizadas sob a tarja, sobrescrever os pixels correspondentes (zero/preto) no bitmap antes de regravar o stream da imagem.
  3. **Purga de Metadados:** Remover bookmarks, links, anotações de texto e campos de formulário associados à área censurada.

---

### 3.2 Anotações com Appearance Streams (*Inspirado em `crates/annot`*)
* **Descrição:**
  O PdfCraft suporta o ciclo completo de anotações interativas em conformidade com a ISO 32000.
* **O que implementar no PDF Studio Local:**
  Criar o módulo `PDFStudio.Annotations`:
  - **Tipos de anotações prioritárias:**
    - Marca-texto (`/Highlight`) e sublinhado (`/Underline`).
    - Notas adesivas e comentários (`/Text`).
    - Formas geométricas: retângulos, círculos, setas e linhas (`/Square`, `/Circle`, `/Line`).
    - Desenho livre / caneta digital (`/Ink`).
  - **Geração de Appearance Stream (`/AP` -> `/N`):**
    Sempre compilar o desenho visual vetorial para o dicionário `/AP`. Isso garante que as anotações apareçam com fidelidade visual idêntica em qualquer leitor externo (Adobe Acrobat, navegadores, leitores móveis).

---

### 3.3 Formulários Interativos (*AcroForms — Inspirado em `crates/forms`*)
* **Descrição:**
  Manipulação e preenchimento de campos de formulário interativos.
* **O que implementar no PDF Studio Local:**
  O `PDFStudio.Analysis` já possui classificação para páginas do tipo `FORM`. O próximo passo é permitir:
  1. Leitura de campos existentes no dicionário `/AcroForm` (`/Tx` texto, `/Btn` checkbox/radio, `/Ch` dropdown/lista).
  2. Interface de preenchimento sobreposta no WPF.
  3. **Achatamento de Formulários (*Form Flattening*):** Opção de transformar todos os campos preenchidos em texto e gráficos estáticos da página, impedindo que o destinatário altere os valores enviados.

---

### 3.4 Assinatura Digital Nativa PAdES / PKCS#7 (*Inspirado em `crates/sign`*)
* **Descrição:**
  O PdfCraft realiza a assinatura digital diretamente no motor, calculando os intervalos de bytes (`/ByteRange`) e embutindo o hash criptográfico.
* **O que implementar no PDF Studio Local:**
  Substituir o fluxo dependente do `qpdf` em `PDFStudio.Security` por uma solução .NET nativa via `System.Security.Cryptography.Pkcs`:
  1. Suporte a certificados do usuário: arquivo `.pfx`/`.p12` ou certificados instalados no Windows Certificate Store (`CurrentUser\My`).
  2. Cálculo preciso de `/ByteRange` com reserva de espaço para o contêiner PKCS#7 no incremental update.
  3. Carimbo visual opcional: renderizar carimbo vetorial na página indicando signatário, data/hora e motivo.

---

### 3.5 Superfície de Automação & Servidor MCP (*Inspirado em `crates/automation`*)
* **Descrição:**
  O PdfCraft expõe todo o catálogo de ferramentas do motor por meio de uma interface descrita em JSON-Schema, alimentando tanto a CLI (`pdfcraft-cli`) quanto um servidor **MCP (Model Context Protocol)** para agentes de IA.
* **O que implementar no PDF Studio Local:**
  1. **CLI Headless (`PDFStudio.Cli`):** Executável leve por linha de comando para operações em lote (mesclagem, divisão, OCR, extração de texto estruturado e exportação para Office) sem carregar o runtime WPF.
  2. **Servidor MCP Local:** Permitir que assistentes de IA e agentes locais acessem ferramentas do editor diretamente (por exemplo: *"analisar faturas em PDF e gerar planilha Excel"* ou *"censurar dados sensíveis em lote"*).

---

## 4. Matriz de Priorização e Impacto

| Proposta / Melhoria | Módulo Sugerido | Complexidade | Impacto Técnico / Comercial |
| :--- | :--- | :---: | :---: |
| **Sessão Unificada (`DocumentSession`)** | `PDFStudio.Core` | Média | **Crítico** (Elimina bugs B01-B08 de coordenação) |
| **Tarja Permanente Segura (*True Redaction*)** | `PDFStudio.Redaction` | Média | **Alto** (Diferencial competitivo e privacidade real) |
| **Anotações e Marca-texto (`/Annot`)** | `PDFStudio.Annotations` / `UI` | Média | **Alto** (Recurso diário indispensável para usuários) |
| **Preenchimento e Flatten de Formulários** | `PDFStudio.Core` / `UI` | Média | **Médio** (Muito útil para burocracia/documentos fiscais) |
| **Assinatura Digital Nativa PAdES** | `PDFStudio.Security` | Média | **Alto** (Dispensa dependência externa para assinar) |
| **Superfície de Automação / CLI Headless** | `PDFStudio.Cli` | Baixa | **Médio** (Facilita testes E2E e scripts de automação) |
| **Servidor MCP Local** | `PDFStudio.Mcp` | Baixa | **Inovador** (Integração direta com agentes de IA) |

---

## 5. Roteiro Recomendado de Implementação

1. **Fase 1 — Consolidação da Sessão (Estabilidade):**
   - Refatorar a coordenação do `MainViewModel` para adotar a fachada `PdfDocumentSession`.
   - Garantir que `SaveCommand` e `SaveAsCommand` operem de forma transacional e atômica.
2. **Fase 2 — Recursos Essenciais de Edição:**
   - Adicionar o motor de anotações (`PDFStudio.Annotations`) com marca-texto e caneta livre.
   - Implementar a ferramenta de tarja permanente segura (`PDFStudio.Redaction`).
3. **Fase 3 — Segurança e Conformidade:**
   - Implementar assinatura digital nativa PAdES utilizando `System.Security.Cryptography.Pkcs`.
   - Implementar suporte ao preenchimento e achatamento de `/AcroForm`.
4. **Fase 4 — Extensibilidade:**
   - Expor o motor via `PDFStudio.Cli` para automação em lote e integração headless.
