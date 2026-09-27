# S29 — Limpeza e publicação no GitHub (27/09/2026)

Repositório privado: https://github.com/thiagoluzin/editor_pdf

## Alterações

- Preservadas as alterações locais preexistentes da versão 1.0.3, incluindo
  salvamento transacional, correções de exportação, UI e testes de aplicação.
- Mantido o histórico Git anterior. Removido um arquivo de texto vazio da raiz.
- Ignorados metadados locais de agentes, caches Python, credenciais e resultados
  de testes. O harness de mutação continua versionado, sem seus patches temporários.
- Acrescentados README, configuração de SDK e convenções de fim de linha.
- Microsoft.Data.Sqlite atualizado de 10.0.0 para 10.0.12; dependências
  SQLitePCLRaw passam de 2.1.11 para 2.1.12. Retirada a supressão de NU1903.
- `build.ps1` deixa de restaurar pacotes duas vezes na mesma execução.
- Novo `fetch-models.ps1`: baixa os quatro modelos/arquivos OCR da revisão
  v3.9.2, verifica SHA256 e preserva arquivos existentes em caso de download inválido.
- Workflow Windows prepara dependências, compila com avisos como erros, executa
  os testes e guarda TRX. Não publica instaladores automaticamente.

## Verificação local

- Build Release: zero avisos e zero erros.
- Auditoria NuGet, incluindo transitivas: nenhum pacote vulnerável reportado
  após a atualização. Isso não equivale a uma auditoria completa de segurança.
- Modelos: os quatro downloads foram exercitados em diretório vazio e seus
  hashes conferidos; a execução sobre os modelos existentes também passou.
- Revisão de padrões de segredos: nenhum achado nos 636 arquivos originalmente
  rastreados, nos 1.382 objetos do histórico ou nos arquivos preparados para commit.
  Nenhum blob do histórico excedeu 50 MB. A busca por padrões não é prova absoluta
  de ausência de segredos.
- Testes de aplicação: 20 aprovados, zero falhas, zero ignorados.
- Suíte unitária: 1.471 executados, 1.470 aprovados e uma falha no teste
  `S27TriagemTests.Transporte_Real_O_Teto_Mata_O_Filho_De_Verdade`.
  Esse teste conta todos os processos PowerShell da máquina; o download dos
  modelos estava executando PowerShell simultaneamente. A repetição isolada
  passou (1/1), sem alterar código, filtros da suíte ou asserções.
  Portanto todos os 1.491 testes passaram entre a suíte e a repetição, mas
  a execução completa não foi integralmente verde. Essa fragilidade de
  isolamento do teste permanece registrada.
- Evidências locais: `PDFStudioLocal/artifacts/cleanup-2026-09-27/`, com logs
  de build/testes, auditoria de pacotes e TRX separados para suíte e repetição.

## Limites

Binários nativos, modelos, builds, evidências brutas em `artifacts`, documentos
de usuário e o backup `.git-quebrado-20260918` permanecem locais e fora do Git.
Esta manutenção não fez nova validação visual, de instalador ou de OCR manuscrito.
