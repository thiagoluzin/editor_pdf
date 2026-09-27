# PDF Studio Local 1.0.1 — entrega de 23/09/2026

## Aplicativo

- Instalador: `PDFStudioLocal/artifacts/release-1.0.1/PDFStudioLocal-1.0.1-Setup.exe`.
- Versão portátil: `PDFStudioLocal/artifacts/release-1.0.1/app/PDFStudio.App.exe` (manter a pasta inteira).
- Instalação por usuário: `C:\Users\PC\AppData\Local\Programs\PDFStudioLocal\PDFStudio.App.exe`.
- Windows x64, publicação self-contained; PDFium, qpdf e modelos OCR incluídos. Não depende de instalar o runtime .NET à parte.

## Correções

| Mapa anterior | Correção entregue |
|---|---|
| B01 — páginas não habilitavam Salvar | Estado sujo inclui PageSequence e eventos da pilha atualizam os comandos. |
| B02 — OCR de outro documento | Troca de sessão limpa o armazém somente após a nova abertura ter sucesso. |
| B03 — origem errada no Salvar como | Todas as etapas começam por uma cópia da origem, inclusive OCR isolado e destino preexistente. |
| B04 — OCR na página errada | Texto e OCR são gravados na ordem original; operações de páginas são aplicadas por último. Duplicatas herdam as edições. |
| B05 — perda das edições ao falhar a escrita | Viewer, modelos e Undo permanecem vivos até a publicação; PDFium lê uma cópia privada, sem bloquear o original. |
| B06 — publicação parcial | Etapas e validação ocorrem em arquivo temporário ao lado do destino, seguido de uma única substituição. |
| B07 — saída/troca sem tratar pendências | Salvar/continuar sem alterações/cancelar antes de trocar ou fechar. Falha ao salvar impede prosseguir. |
| B08 — abertura malsucedida perdia a sessão | Documento candidato é preparado antes de substituir viewer, pilha, páginas e estado de assinatura. |
| B09 — exportação após falha de salvamento | Resultado explícito do salvamento; cancelar ou falhar interrompe a exportação. |
| B10 — menu Editar desabilitado | Desfazer e Refazer ligados aos comandos existentes. |
| B11 — compressão de versão desatualizada | Pergunta sobre alterações pendentes, com possibilidade de salvar ou cancelar. |
| B12 — miniaturas não acompanhavam Undo | Eventos da pilha sincronizam a sequência com as miniaturas. |

Achados adicionais durante a implementação e os testes:

- Identificadores das miniaturas eram todos zero. Agora são associados às identidades das páginas.
- Renderização/cache/navegação usavam a posição visível como índice de origem; agora seguem a página original e publicam no item correto. Página inserida em branco não reutiliza a imagem da primeira página.
- O menu de contexto buscava comandos no item da miniatura, em vez do gerenciador. A ligação foi corrigida e testada com o controle WPF.
- Um comando coalescido podia deixar Redo pendente; a pilha agora invalida Redo também nesse caminho.
- Salvar como também permite copiar um documento ainda não editado.
- A mensagem de salvamento não afirma mais uma verificação visual de pixels que não foi executada naquele salvamento.

## Verificação

**1.479 testes aprovados:** 1.467 testes do motor e 12 testes de sessão/controle WPF. Os últimos 12 foram repetidos após a correção do menu de contexto. Há 20 novos casos em relação à base de 1.459 testes.

Evidências em `artifacts/fix-2026-09-23/`:

- `verification/`: suíte completa, 1.467 testes do motor aprovados e 11 de sessão aprovados antes da última correção de binding.
- `session-ui-final.trx`: 12 testes da sessão/controle, já com a última correção.
- `final-build.log`: compilação da solução com zero erros e avisos; `publish-final.log`: publicação final com `-warnaserror`.
- `transaction.trx`: reproduções iniciais transformadas em regressões do salvamento.
- `performance-isolated.trx`: um teste com teto de 1.000 ms falhou na primeira rodada concorrente com publicação (1.076,15 ms); passou isolado em 35,61 ms e também na repetição completa. O limite do teste não foi alterado. A falha original permanece em `final-tests/`.
- `install.log` e `install-final.log`: registros do instalador por usuário.
- `release-hashes.json`: identificação do pacote e comparação dos arquivos instalados com os publicados.

A inspeção visual foi recuperada ao abrir o executável da instalação correta. Ela permitiu encontrar o binding quebrado do menu de páginas que os testes anteriores do ViewModel não exerciam. O teste `ThumbnailContextMenuInvokesThePageManager` passou a cobrir essa ligação.

**Conferência na instalação final:** menu real de miniaturas girou a primeira página; Desfazer pelo menu restaurou a miniatura; Ctrl+Y refez; Ctrl+S gravou e reabriu o documento. O qpdf confirmou três páginas, `/Rotate: 90` na primeira página e nenhuma falha de sintaxe/stream detectada. Em seguida, uma nova alteração seguida de Alt+F4 exibiu Salvar/Não/Cancelar; Cancelar manteve a janela e a sessão. A alteração temporária foi desfeita, deixando o aplicativo aberto com a cópia de validação salva. Os originais do corpus continuaram com os mesmos hashes.

Instalação final terminou com código 0, sem reinício do Windows. Os hashes de `PDFStudio.App.exe`, `PDFStudio.App.dll`, `PDFStudio.UI.dll`, `PDFStudio.Core.dll` e `PDFStudio.Rendering.dll` instalados correspondem aos da publicação. SHA-256 do instalador: `4536469CF0D6FA744F599E7FDD2C97C82AB962176140A6D82D097412739E6D11`.

## Preservação e limites

- Código anterior às correções: `artifacts/fix-2026-09-23/before-fixes.zip`, 6.028 entradas, integridade ZIP verificada; SHA-256 `7E3F07ED6BD1478AC01E604BAAA819749B05B11A6467DCAC6FDEC5735DE7C5B9`.
- Instalação anterior preservada em `artifacts/fix-2026-09-23/installed-before/`.
- Trabalho preexistente de resgate S28 foi preservado e é utilizado pelo salvamento transacional. Sem commit, reset ou descarte das alterações locais.
- Preenchimento de AcroForm e conversão Office no lote continuam sendo limitações funcionais já registradas no projeto; não foram implementados como parte desta correção.
- A entrega corrige os problemas investigados e testados; não constitui garantia de ausência de qualquer defeito em todo PDF existente. Instalação verificada nesta máquina, não em uma máquina limpa separada.
