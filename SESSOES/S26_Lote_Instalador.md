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

## Re-medida do leg W com build escopado (2026-09-19)

Um dia depois (2026-09-20), a lição virou ferramenta: o `run.sh` passou a
cronometrar toda rodada — `TEMPO <id>: <s>` por mutante (mutação + build +
teste + restauração) e um resumo `TEMPO total ... média .../mutante` no fim
do loop. Nenhuma rodada futura termina "sem tempo" (validado com o C21
sozinho: 62s, PEGA, restauração idêntica).

O leg `s26` (W01–W22, `PDFStudio.Batch`) rodou em 2026-09-18 **sem tempo
registrado** — o custo nunca foi medido. Re-medido sob o contrato §6b (build
escopado ao grafo do csproj de teste), em fatias cronometradas por o ambiente
não manter processo de fundo:

- **Loop de mutantes: ~8,1 min** para os 22 (fatias de 2m34s + 2m16s + 1m45s +
  ~1m30s; média ~22 s/mutante, com o filtro `~S26` = 37 testes em ~4 s +
  ~7 s de partida do host).
- **Verificação final** (na última fatia): build completo `--no-incremental
  -warnaserror` 0/0 e suíte **1407/1407** (3m48s).
- **22/22 PEGA, restauração md5-idêntica nas quatro fatias.** Contagens de
  assassinos idênticas às da rodada original em todos os 21 que lá rodaram;
  os nomes conferidos linha a linha na primeira fatia (W01–W06).
- **Correção do registro histórico:** na rodada original **W10 não rodou**
  (`NAO-COMPILOU (mutação invalida, não serve)` — log
  `run-s26-antes-escopado.log`, preservado). O "22/22" registrado então era
  **21 PEGA + 1 inválida**. Com o fonte atual, a mesma mutação (trocar
  `Proteger` por `Comprimir` na exigência de senha do `BatchCatalog`) compila
  e é pega por 5 testes — o leg agora é 22/22 genuíno.

**Economia real do build escopado neste leg (A/B pareado, W01/W05/W06, mesma
máquina, rodadas em sequência):** escopado **25,9 s/mutante** vs build da
solution inteira **28,7 s/mutante** — **−2,8 s/mutante (−10%)** em árvore
quente; ~1 min por rodada de 22. A variância entre fatias (17,6–25,6 s/mutante)
é da mesma ordem do delta. **Nota honesta:** o **−52%** do A/B original do §6b
(10 s vs 21 s, medido no leg `s27a`) não se reproduz em árvore quente neste
leg — reflete um estado de build menos quente, não uma lei. O valor dominante
do escopado segue **estrutural**: o grafo compilado é o que o teste carrega, o
bin do teste nunca fica incoerente com o fonte mutado, e uma quebra alheia de
XAML/App (net10.0-windows, sem suíte) não para mais o leg.
