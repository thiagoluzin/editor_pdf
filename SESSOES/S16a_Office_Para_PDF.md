# S16a — Office → PDF (destravar a conversão no merge)

**Fase 4 · Tamanho: P/M · Depende de: S16 · Risco: médio (decisão de dependência)**

## Contexto

A S16 (merge) aceita DOCX/XLSX/PPTX na lista de arquivos, mas a conversão depende do
**LibreOffice headless**, que **não está instalado nesta máquina** (verificado na
leitura de ambiente). Como está, o item Office do merge falha.

## Decisão do usuário (confirmar antes de executar)

- **(a) Instalar LibreOffice** e usar `--headless --convert-to pdf` — recomendado.
- **(b) Conversor próprio** — caro, é outro produto. Não recomendado agora.

Esta sessão implementa **(a)** com degradação honesta. Se você escolher (b), pare e
registre em `BLOQUEIOS.md`: a decisão muda o plano.

## Tarefas

1. `IExternalConverter` em `PDFStudio.Office`:
   - localizar `soffice.exe` (PATH, `Program Files\LibreOffice\program`, registry);
   - `IsAvailable` e `Version`;
   - converter para PDF numa pasta temporária, com timeout e `CancellationToken`;
   - falhar com exceção tipada, nunca travar o processo.
2. Se o LibreOffice **não** estiver disponível:
   - o item Office do merge é marcado como "não convertido (conversor ausente)" no
     relatório final;
   - **os demais itens do lote continuam** (PDF, imagens, TXT) — um item não derruba
     o lote;
   - oferecer link/lembrete de instalação na UI.
3. Instalação: instrução documentada em `docs/INSTALACAO.md` (não instalar nada sem o
   usuário pedir; apenas documentar e detectar).
4. Registrar LibreOffice em `DEPENDENCIAS.md` (MPL-2.0, executado **fora** do processo
   como ferramenta externa — OK para uso pessoal, não é linkagem).

## Definição de pronto

- [ ] Com LibreOffice instalado: DOCX, XLSX e PPTX convertem e entram no merge
- [ ] Sem LibreOffice: o merge continua com os demais itens e o relatório diz
      claramente quais não foram convertidos e por quê
- [ ] Timeout não deixa `soffice.exe` pendurado (processo é morto)
- [ ] Nenhuma conversão depende de internet
- [ ] `docs/INSTALACAO.md` com o passo a passo

## Não fazer

- Não embutir o LibreOffice no instalador nesta sessão.
- Não tentar converter DOC/XLS/RTF/ODT aqui (mesma infra cobre, mas só depois de
  validar DOCX/XLSX/PPTX).
- Não usar serviço online de conversão. Jamais.

## Commit

`git commit -m "S16a: conversor Office->PDF via LibreOffice headless com degradacao"`
