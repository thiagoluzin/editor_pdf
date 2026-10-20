# PDF Studio Local

Editor de PDF desktop para Windows 10/11 x64, em C#/.NET 10 e WPF.
Renderização, edição, OCR e exportação são executados localmente.

## Preparar e executar

Requisitos: Windows x64, PowerShell 7, Git e .NET SDK 10.0.401
(ou patch posterior da mesma faixa, conforme `global.json`).
Execute a partir da raiz do repositório:

```powershell
pwsh -File PDFStudioLocal/tools/install-local-dotnet.ps1
pwsh -File PDFStudioLocal/tools/fetch-native.ps1
pwsh -File PDFStudioLocal/tools/fetch-models.ps1
pwsh -File PDFStudioLocal/tools/build.ps1
pwsh -File PDFStudioLocal/tools/verify.ps1
pwsh -File PDFStudioLocal/tools/run-dotnet.ps1 run --project PDFStudioLocal/src/PDFStudio.App -c Release --no-build
```

A instalação local verifica o SHA512 do pacote oficial e usa
`%LOCALAPPDATA%/PDFStudioLocal/dotnet`. Os scripts também aceitam um SDK estável
compatível já disponível no PATH. `verify.ps1` compila com avisos como erros e
executa as duas suítes; publicar exige uma chamada explícita ao script de publicação.

O preparo baixa PDFium, qpdf e os modelos RapidOCR. Os modelos são conferidos
por SHA256 antes de substituir arquivos existentes. Binários e modelos ficam
fora do Git; versões, origens e licenças estão em [DEPENDENCIAS.md](DEPENDENCIAS.md).
LibreOffice é opcional para converter arquivos Office em PDF; consulte
[instalação](docs/INSTALACAO.md).

## Candidato local 1.0.4

A revisão de 11/10/2026 corrigiu o encerramento da busca SQLite, o fechamento
da compressão e a recuperação de publicação interrompida. A verificação completa
aprovou 1.490 testes do motor e 85 da aplicação, com seis testes ignorados por
ausência do LibreOffice; build Release com zero avisos e erros.
O candidato ainda exige a validação de instalação em ambiente limpo.
Consulte o [relatório de entrega](SESSOES/ENTREGA_CANDIDATO_1.0.4_2026-10-11.md)
para evidências, matriz de capacidades e etapas pendentes.

Salvar reinicia o histórico de desfazer. O OCR mantém histórico local separado.
A recuperação cobre a publicação de uma revisão já preparada; edições ainda
não salvas não têm recuperação integrada. Formulários completos, assinatura
criptográfica e OCR/Office pelo lote permanecem fora do escopo.
O menu **Ajuda > Capacidades e limitações** apresenta esses limites.

## Empacotamento local

```powershell
pwsh -File PDFStudioLocal/tools/publish.ps1 -OutputDirectory D:/editor_pdf/artifacts/candidates/minha-versao
```

O destino deve ser novo: o script recusa pastas existentes. Sem argumento, cria
`PDFStudioLocal/artifacts/candidates/<data-hora>/`. A distribuição Windows x64
é self-contained e inclui PDFium, qpdf, modelos OCR e manifesto SHA-256.
O instalador usa `PDFStudioLocal/installer/setup.iss`, exige Inno Setup e recebe
o diretório candidato por `/DPublishDir=<caminho>`. Compile com `/O<caminho-novo>`
para preservar instaladores anteriores. Instaladores, caches,
documentos pessoais, credenciais e resultados de testes não são versionados.
Os PDFs em `tests/corpus` são fixtures de testes do projeto.

## Organização e validação

- `PDFStudioLocal/src`: aplicativo, UI e módulos de processamento.
- `PDFStudioLocal/tests`: testes unitários, testes de aplicação e corpus.
- `PDFStudioLocal/tools`: preparo, compilação, publicação e diagnósticos.
- `SESSOES`: histórico técnico e pendências.
- `.github/workflows/ci.yml`: build e testes em Windows.

O histórico de correções foi preservado. O mapa de bugs original está em
[MAPA_BUGS_2026-09-22.md](MAPA_BUGS_2026-09-22.md), com correções posteriores
documentadas em [ENTREGA_1.0.1.md](ENTREGA_1.0.1.md).
Testes automatizados não comprovam todos os fluxos visuais, fidelidade de layout
ou qualidade de OCR manuscrito. Consulte [privacidade](docs/PRIVACIDADE.md)
e [registro de manutenção](SESSOES/S29_Limpeza_GitHub.md).
