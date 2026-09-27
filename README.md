# PDF Studio Local

Editor de PDF desktop para Windows 10/11 x64, em C#/.NET 10 e WPF.
Renderização, edição, OCR e exportação são executados localmente.

## Preparar e executar

Requisitos: Windows x64, PowerShell 7, Git e .NET SDK 10.0.401
(ou patch posterior da mesma faixa, conforme `global.json`).
Execute a partir da raiz do repositório:

```powershell
pwsh -File PDFStudioLocal/tools/fetch-native.ps1
pwsh -File PDFStudioLocal/tools/fetch-models.ps1
pwsh -File PDFStudioLocal/tools/build.ps1
dotnet test PDFStudioLocal/PDFStudioLocal.slnx -c Release --no-build
dotnet run --project PDFStudioLocal/src/PDFStudio.App -c Release --no-build
```

O preparo baixa PDFium, qpdf e os modelos RapidOCR. Os modelos são conferidos
por SHA256 antes de substituir arquivos existentes. Binários e modelos ficam
fora do Git; versões, origens e licenças estão em [DEPENDENCIAS.md](DEPENDENCIAS.md).
LibreOffice é opcional para converter arquivos Office em PDF; consulte
[instalação](docs/INSTALACAO.md).

## Publicação local

```powershell
pwsh -File PDFStudioLocal/tools/publish.ps1
```

O pacote fica em `PDFStudioLocal/artifacts/publish/`. O instalador usa
`PDFStudioLocal/installer/setup.iss` e exige Inno Setup. Instaladores, caches,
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
