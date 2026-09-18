# S02 — Solution, projetos e base de infraestrutura

**Fase 0 · Tamanho: P · Depende de: S01 · Risco: baixo**

## Objetivo

Criar a solution com os projetos-base, DI, logging e script de build. A aplicação deve
**compilar e abrir uma janela vazia**. Nada de PDF ainda.

## Tarefas

1. `dotnet new sln -n PDFStudioLocal` dentro de `PDFStudioLocal/`.
2. Criar os projetos (todos `net10.0`, App com `net10.0-windows`):

   | Projeto | Tipo | Observação |
   |---|---|---|
   | `PDFStudio.App` | WPF Exe | entry point, DI host |
   | `PDFStudio.Core` | classlib | abstrações, pipeline, command stack |
   | `PDFStudio.DocumentModel` | classlib | objetos de documento (sem dependência externa) |
   | `PDFStudio.Analysis` | classlib | PdfPig |
   | `PDFStudio.Rendering` | classlib | PDFium |
   | `PDFStudio.UI` | classlib (WPF) | controles e overlays |

3. `Directory.Build.props`: `Nullable=enable`, `ImplicitUsings=enable`,
   `TreatWarningsAsErrors=true` (exceto `PDFStudio.App`), versão centralizada.
4. Referências em cascata: App → UI, Analysis, Rendering, Core, DocumentModel;
   Analysis/Rendering → Core, DocumentModel; UI → Core, DocumentModel.
5. DI com `Microsoft.Extensions.Hosting` no `App.xaml.cs`; Serilog com sink de arquivo em
   `%LOCALAPPDATA%\PDFStudioLocal\logs\` e **sem** sink de rede.
6. `tools/build.ps1`: `dotnet build -c Release` + `-warnaserror` no CI local.
7. Janela principal mínima: título "PDF Studio Local", menu Arquivo/Editar/Exibir
   (itens desabilitados), mensagem "Nenhum documento aberto".

## Definição de pronto

- [ ] `dotnet build` na raiz sem erros e sem warnings
- [ ] Aplicação abre e fecha sem exceção
- [ ] Arquivo de log criado em `%LOCALAPPDATA%\PDFStudioLocal\logs\`
- [ ] Nenhum projeto referencia outro de forma cíclica
- [ ] `tools/build.ps1` executa o build completo

## Não fazer

- Não adicionar PDFium ainda (S03).
- Não criar telas funcionais.
- Não adicionar pacotes além de CommunityToolkit.Mvvm e Serilog (registrar no
  `DEPENDENCIAS.md` com versão fixada).

## Commit

`git commit -m "S02: solution, projetos base, DI e logging"`
