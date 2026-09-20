# CONTRATO — regras obrigatórias para TODA janela de execução

Cole isto junto com o arquivo da sessão. Nenhuma sessão pode violar estas regras.

## 1. O projeto

Editor de PDF desktop, **local e pessoal**, Windows 10/11 x64, C#/.NET 10 + WPF.
Objetivo: chegar perto de um Acrobat Pro local. Nada de nuvem.

Repositório: `D:\editor_pdf\PDFStudioLocal`
Documento mestre: `D:\editor_pdf\PLANO_IMPLEMENTACAO.md`

## 2. Regra de ouro do PDF

> **O editor NUNCA reescreve o arquivo durante a edição.**

- O original fica intocado em `workspace/document-{GUID}/source.pdf`.
- Edições vão para um **journal** de deltas (`edits.jsonl`).
- Salvar = **incremental update** (append de objetos + novo xref). Nunca reescrever tudo.
- Consequência: regiões não editadas permanecem **byte-idênticas**. Isso é testado.

Divisão de responsabilidade (não inverter):

| Componente | Faz | Não faz |
|---|---|---|
| PDFium | render, geometria, coordenadas, links, annotations | salvar/editar (`FPDF_SaveAsCopy` é proibido) |
| PdfPig | parsing, análise, fontes, encodings | escrever |
| qpdf | merge, split, rotate, repair, encrypt (subprocesso) | editar conteúdo |
| SkiaSharp | medição, shaping, raster de pixels novos | UI do dia a dia |
| Nosso código | modelo, decisão de edição, escrita incremental | parser do zero |

## 3. Stack fixa

.NET 10 · WPF · MVVM (CommunityToolkit.Mvvm) · PDFium (bblanchon, BSD-3, P/Invoke próprio) ·
PdfPig (Apache-2.0) · SkiaSharp (MIT) · OpenCvSharp · ONNX Runtime (CPU; DirectML opcional) ·
DocumentFormat.OpenXml (MIT) · SQLite + FTS5 · Serilog · xUnit · qpdf (subprocesso).

## 3b. Armadilha conhecida de ambiente (leia antes de perder tempo)

Alguns shells de execução não herdam as variáveis de pastas do Windows
(`PROGRAMDATA`, `APPDATA`, `PROGRAMFILES`). Sem elas o NuGet aborta **antes de
restaurar qualquer pacote**:

```
NuGet.targets(782,5): error : Value cannot be null. (Parameter 'path1')
```

**Isso não é defeito do código.** Antes de suspeitar da solução, rode:

```bash
cd PDFStudioLocal
source tools/env-win.sh     # completa as variáveis que faltam
dotnetw build -c Release -warnaserror
dotnetw test
```

Em cmd/PowerShell/Terminal normais essas variáveis já existem e `dotnet build`
funciona direto. Se mesmo com o helper o restore falhar, registre em
`D:\editor_pdf\BLOQUEIOS.md` — não tente "consertar" o projeto por causa disso.

## 4. Regras de código

- C# 14, `<Nullable>enable</Nullable>`, `TreatWarningsAsErrors` nos projetos de domínio.
- Nada de lógica de negócio em code-behind. View → ViewModel → Service.
- Operações longas: `async` + `CancellationToken` + progresso. **Nunca travar a UI.**
- Nomes de código em inglês; textos de interface em pt-BR; comentários em pt-BR.
- Todo serviço nativo (PDFium, qpdf, ONNX) atrás de interface, com wrapper isolado.
- Erros: nunca engolir exceção. Logar com Serilog e mostrar falha na UI.
- `native/` e `models/` não vão para o git (ver `.gitignore`).

## 5. Dependências

- Toda dependência nova (NuGet, binário, modelo) deve ser registrada em
  `D:\editor_pdf\DEPENDENCIAS.md`: nome, versão, licença, por que, quem adicionou (sessão).
- **Proibido no núcleo:** licença AGPL, Python embutido, qualquer chamada de rede,
  telemetria, conta de usuário, servidor local exposto.
- Em caso de dúvida de licença: não adicione, reporte.

## 6. Regras da sessão

1. Faça **somente** o que está no arquivo da sessão. Nada de "enquanto isso aproveitei para...".
2. **Não refatore** código de outras sessões. Se achar um problema, anote em `PENDENCIAS`.
3. **Não altere testes nem golden files** para fazer algo passar.
4. **Não mude a arquitetura.** Se o plano estiver errado: **pare**, escreva o problema em
   `D:\editor_pdf\SESSOES\BLOQUEIOS.md` e encerre. Não improvise uma solução nova.
5. Se não conseguir completar: pare e registre até onde foi + o travamento em `BLOQUEIOS.md`.
   É melhor uma sessão incompleta e honesta que uma sessão que finge que funcionou.
6. Nunca invente dado de teste que não exista; se faltar PDF de teste, peça ao usuário.
7. **Filtro de mutação é a lista de classes de teste, nunca `~SXX`.** Um `~SXX`
   quase nunca é o conjunto que a sessão mede: medido em 2026-09-18, `~S10` casava
   **0** testes e `~S11b` casava **2** (só a evidência) — e o run saía verde. Casar
   zero aparece; **casar poucos e passar é pior**, porque parece cobertura. Ao
   registrar o filtro no `run.sh`, rode `dotnetw test --filter ...` e **escreva a
   contagem** no documento da sessão.
8. **O resultado da mutação vai para dentro do documento da sessão.** `artifacts/` é
   ignorado pelo git: o log que o harness grava (`artifacts/mut/run-<sessao>.log`)
   não é durável. O que o commit afirma (N âncoras, N mortas, md5 da restauração)
   tem de estar escrito no `.md` da sessão, que é versionado.

## 6b. Modo rápido — cadência de verificação e custo (adotado 2026-09-19)

Medido na janela da S27a: quase metade do custo foi **re-trabalho** (reinícios
de sessão, refação por erro de execução, re-execuções de verificação já verde)
— não rigor. Estas regras atacam o re-trabalho **sem cortar as provas que pegam
defeito**: suíte completa no fim, leg de mutação, evidência visual nas sessões
de UI e oráculos de byte-identity continuam obrigatórios.

1. **Um ciclo de verificação completo por janela.** Durante o desenvolvimento,
   rode apenas o filtro da sessão. Suíte completa + build `-warnaserror` + leg
   de mutação rodam **uma vez, no fim** — e são esses números que o documento
   da sessão registra. Não re-execute leg nem suíte "para conferir o que já
   está verde"; re-medida só existe quando algo mudou depois da medição.
2. **Doc enxuto nas sessões de correção/extensão** (as de sufixo "a"/"b"):
   por que existe, o que foi entregue, verificação com as contagens medidas
   (regra 7) e pendências — nada mais. Análises longas moram nos docs de
   revisão. Sessões do plano (tamanho G, risco ALTO) mantêm o formato completo
   com o terreno medido antes das armadilhas.
3. **Commit a cada marco estável.** Em sessão longa, commite quando código +
   testes da sessão estão verdes (o marco é o ponto recuperável): queda de
   conexão, reinício da janela ou um checkout errado **não pode apagar
   trabalho** — medido na S27a, onde um `git checkout` apagou a entrega não
   commitada e a recuperação custou mais que o commit custaria. O commit final
   da sessão (item 7) continua sendo o que fecha a janela.
4. **Uma atualização de registros por janela.** `INDICE`/`MAPA_ESTADO`/
   `PENDENCIAS` são atualizados uma única vez, no fim — nunca a cada passo.
5. **Backup antes de operação destrutiva.** Antes de `git checkout`,
   restauração de mutante ou regeneração de arquivo em edição, o estado do
   trabalho vai para fora do alvo (ex.: `artifacts/`). "Está salvo" é
   propriedade do commit, não da memória da janela.

## 7. Commits

- Um commit por sessão: `git commit -m "S07: PdfAnalyzer — extração de objetos"`.
- Emenda do modo rápido (6b.3): em sessão longa, **commits de marco** são
  permitidos e esperados; o commit final segue o padrão `SXX: ...` e é o que
  a contabilidade da casa registra.
- Nunca commitar: `bin/`, `obj/`, `native/`, `models/`, `workspace/`, `.vs/`.
- O `git status` deve ficar limpo ao final (sem arquivos esquecidos).

## 8. Só diga "pronto" quando

- `dotnet build` passa **sem warnings novos**;
- os critérios de "Definição de pronto" da sessão foram **executados**, não presumidos;
- o commit foi feito.

## 9. Relatório final (sempre entregue ao terminar)

1. O que foi feito (bullets curtos).
2. Arquivos criados/alterados (caminhos).
3. Decisões técnicas tomadas e por quê.
4. Riscos / pontos que o revisor deve olhar.
5. Pendências (o que ficou de fora e por quê).

## 10. Como abrir a janela de execução

```
Leia D:\editor_pdf\SESSOES\CONTRATO.md e D:\editor_pdf\SESSOES\SXX_Nome.md.
Execute APENAS a sessão SXX, seguindo o contrato. Não invente escopo extra.
Se algo do plano estiver errado, pare e registre em
D:\editor_pdf\SESSOES\BLOQUEIOS.md. Ao terminar, entregue o relatório final
do item 9 do contrato.
```
