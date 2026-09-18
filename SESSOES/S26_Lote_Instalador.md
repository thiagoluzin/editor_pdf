# S26 — Processamento em lote e instalador

**Fase 7 · Tamanho: M · Depende de: várias (S16, S19, S24) · Risco: baixo**

## Objetivo

Aplicar operações em muitos arquivos de uma vez e empacotar o aplicativo.

## Tarefas

1. Tela `Lote`: escolher operação (OCR, comprimir, converter, proteger, mesclar),
   arrastar arquivos/pasta, configurar, executar com fila, progresso global,
   pausar/cancelar e relatório final (sucessos, falhas, motivo).
2. Paralelismo configurável (padrão: metade dos núcleos), sem travar a UI.
3. Nunca sobrescrever originais: sufixo ou pasta de saída; confirmação explícita.
4. Empacotamento:
   - `dotnet publish` self-contained win-x64;
   - script Inno Setup (`installer/setup.iss`) instalando em
     `%LOCALAPPDATA%\Programs\PDFStudioLocal`;
   - incluir `native/` e baixar `models/` no primeiro uso (ou instalar junto).
5. Verificação final de privacidade: o instalador não cria atalhos de nuvem, não
   registra telemetria, não cria serviço, não exige conta.
6. Documento `docs/PRIVACIDADE.md` afirmando: sem internet, sem nuvem, sem upload,
   sem telemetria, sem conta.

## Definição de pronto

- [ ] 100 PDFs comprimidos em lote com progresso e relatório
- [ ] Cancelar no meio não deixa arquivos corrompidos
- [ ] Instalador instala e o app abre em máquina limpa
- [ ] App funciona **com a internet desligada**
- [ ] Nenhuma requisição de rede detectada (verificar no firewall/monitor)

## Não fazer

- Nenhuma feature nova de edição.
- Nenhum serviço em background, nenhum auto-update silencioso.

## Commit

`git commit -m "S26: processamento em lote e instalador Inno Setup"`
