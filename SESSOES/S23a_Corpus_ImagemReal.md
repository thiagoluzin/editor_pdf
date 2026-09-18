# S23a — corpus, imagem real e evidência da S23

**Fase 6 (fechamento) · Tamanho: P · Depende de: S23 · Risco: baixo**
**Achado em 2026-09-18** na revisão da S23 (ver `SESSOES/REVISAO_S23.md`).

## Objetivo

Fechar as lacunas que a revisão da S23 mediu. O **código de produção não muda** —
o que falta é exercitar o que já existe contra material que não seja o próprio
fixture.

## Os achados, medidos

1. **R1 (ALTO) — não existe leg de mutação.** `artifacts/mut/run.sh` não tem `s23`
   (nem `s22`) e `ls artifacts/mut/run-s23*.log` devolve **0**. O custo está
   localizado: os dois testes de proporção afirmam **só `Cx`** (12 192 000 e
   9 144 000 EMU) e **nunca `Cy`** — 2 ocorrências de `Cx`, **0** de `Cy`. Trocar
   `Cx` por `Cy`, ou fixar a altura, sobrevive. O fundo de fidelidade é afirmado
   como **existência** de um `<a:blip>`, não como conteúdo. E nada prova o negativo
   do "Não fazer": que o modo editável **não** virou imagem.
2. **R2 (ALTO) — zero cobertura de corpus.** `grep -c "corpus\|CorpusPath"` em
   `S23PowerPointExporterTests.cs` → **0**. Os 7 testes partem de `S21.Build(...)`.
   A S21 versionou o `real-04` e a S22 roda o `real-03`; a S23 é a única das três
   sem documento real.
3. **R3 (MÉDIO) — o modo Fidelidade nunca executou a implementação de produção.**
   `ModoFidelidade_ComFonte_UsaFundo` injeta um `FakePageImageSource` com um PNG
   vermelho sólido de 64×64. O `PdfiumPageImageSource` não é usado por **nenhum**
   teste (só a declaração em `src/PDFStudio.Office/`).
4. **R4 (MÉDIO) — "abre no PowerPoint/LibreOffice" foi provado só pelo SDK.** O
   DoD declara o método (não há alegação falsa), mas a S21 provou o item
   equivalente abrindo 27 DOCX no **Word de verdade** por COM. **O LibreOffice
   26.8.0.3 está instalado desde a S16a.**
5. **R5 (MÉDIO) — nenhuma evidência em disco.** `artifacts/analysis/s23/` não
   existe e há **0** `.pptx` em `artifacts/`; `TempPptx()` nunca apaga.
6. **R7 (BAIXO) — a tabela não é conferida por dentro.** O teste afirma que existe
   `GraphicFrame` com `@uri` terminando em `/table`; não afirma linhas, colunas nem
   texto.

## Tarefas

1. **Teste de corpus.** Exportar pelo caminho de produção (`PdfAnalyzer` →
   `LayoutEngine` → `PowerPointExporter`) pelo menos o
   `sample-02-texto-3paginas.pdf` (3 páginas reais) e o `real-01-chromium.pdf`
   (texto denso), afirmando a contagem de slides e que o texto chegou aos `<a:t>`.
   É o teste que a S22 tem e a S23 não.
2. **Teste com o `PdfiumPageImageSource` real.** Construir o `IPdfDocument` do
   corpus e exportar em modo Fidelidade com a fonte **de produção**; afirmar que o
   fundo tem uma parte de imagem e que ela **decodifica** (largura/altura > 0).
   Cuidado: PDFium não é thread-safe — passar pelo `PdfiumLibrary.Gate` como o
   resto do projeto.
3. **Afirmar os dois eixos da proporção** (`Cx` **e** `Cy`) nos dois casos, e
   afirmar o **negativo** do modo editável: nenhuma parte de imagem de página
   inteira no slide editável.
4. **Controle independente do SDK com o LibreOffice** (R4): gravar o PPTX e
   convertê-lo com `soffice --headless --convert-to pdf` no perfil privado
   (`-env:UserInstallation`), **exigindo que o arquivo exista** — a S16a mediu que
   o exit code é 0 mesmo quando nada é escrito. Registrar o tempo (a 1ª conversão
   da máquina custa ~66 s; o teto é 5 min, não 30 s).
5. **Mutação**: entrada `s23` no `run.sh` (`FILTER='FullyQualifiedName~S23'`) e
   âncoras no `apply.py`. Candidatos óbvios: trocar `Cx` por `Cy` na proporção;
   fixar a proporção em 16:9; tirar o `Background` do modo Fidelidade; emitir
   imagem de página no modo editável; trocar `/table` por `/chart` no
   `GraphicData`; usar só o primeiro slide (a ordem das páginas). Seguir as três
   regras do harness — comportamento, `-warnaserror`, **âncora única** — e, onde
   um mutante sobreviver, dizer se o teste foi reforçado ou o mutante reescrito.
6. **Evidência em `artifacts/analysis/s23/`**: os `.pptx` gerados, o PDF que saiu
   do LibreOffice e um `export.txt` com o resumo por arquivo (slides, textos,
   proporção, fundo sim/não) — no formato do `artifacts/analysis/s21/export.txt`.

## Definição de pronto

- [x] `artifacts/mut/run.sh s23` roda até o fim, **todo mutante morre**, com
      `RESTAURACAO: identica` e a suíte final verde.
- [x] Pelo menos **um PDF do corpus** exportado pelo caminho de produção, com a
      contagem de slides afirmada.
- [x] O `PdfiumPageImageSource` **de produção** exercitado por um teste.
- [x] Os dois eixos da proporção afirmados, e o negativo do modo editável testado.
- [x] `artifacts/analysis/s23/` com os `.pptx`, o PDF do LibreOffice e um
      `export.txt`.
- [x] Build `-warnaserror` 0/0 e suíte completa verde.

## Resultado (2026-09-18)

**Build** `-c Release -warnaserror` **0 avisos / 0 erros** · **suíte 1307
aprovados, 0 falhas** (1297 antes; +10 desta sessão) · filtro
`FullyQualifiedName~S23` **17 aprovados** (7 antes). **Nenhum arquivo C# de
produção mudou** — o diff só acrescenta dois arquivos de teste.

### Mutação — 11 âncoras, 11 mortas

`artifacts/mut/run-s23.log` (a rodada completa) e `run-s23-fix.log` (o `R05`
reescrito, ver abaixo). O relatório nomeia **qual** teste pegou cada uma:

| id | mutação | pego por |
|---|---|---|
| R01 | `Cx`/`Cy` trocados no `SlideSize` | 4 testes (a razão inverte) |
| R02 | detecção de deitada desligada | 2 testes |
| R03 | detecção de em pé desligada | 2 testes |
| R04 | o fundo passa a valer no modo **editável** | `Editavel_NaoViraImagemDePagina` |
| R05 | a fonte é consultada numa página inexistente | `Fidelidade_ComPdfiumDeProducao_FundoDecodifica` |
| R06 | todo slide recebe o fundo da **página 1** | idem (fundos distintos) |
| R07 | só a primeira página vira slide | 4 testes |
| R08 | nenhum bloco de texto é emitido | 6 testes |
| R09 | `/table` vira `/chart` no `GraphicData` | `Tabela_ViraGraphicFrameComTabela` |
| R10 | a grade sai com uma coluna a menos | `Tabela_TemLinhasColunasETexto` |
| R11 | o portão de confiança sobe para 1,1 | `Fidelidade_ComPdfiumDeProducao_FundoDecodifica` |

`RESTAURACAO: identica (nenhum byte mudou)` — md5 `b91c160c4803da2e84c9ad24aaa2ed25`
nas **duas** execuções, com `build --no-incremental` + suíte completa no fim de cada.

**`R05` não compilou na primeira rodada — e o mutante foi reescrito, não o
teste.** A âncora original trocava `_pages is not null` por `_pages is null`, o
que faz o compilador enxergar a desreferência seguinte como possível nula
(`CS8602`) — e sob `-warnaserror` isso é erro de build, ou seja, **o mutante não
media nada**. O `R05` passou a ser a página pedida à fonte (`int.MaxValue`, que
não existe), que é a mesma ideia sem o problema de fluxo de nulos, e morreu pelo
teste de fidelidade. O md5 idêntico entre as duas rodadas é o que prova que a
**correção foi no mutante, e não no código** — sem essa nota, os dois casos são
indistinguíveis (a lição da revisão da S21).

### Evidência — `artifacts/analysis/s23/` (gitignored, de propósito)

```
### sample-02-texto-3paginas.pdf (editavel) -> sample-02-texto-3paginas.pptx (6008 bytes)
   slides=3 proporcao=9144000x6858000 EMU fundo=0/3
   textos=15
### sample-02-texto-3paginas.pdf (fidelidade) -> sample-02-texto-3paginas-fidelidade.pptx (128720 bytes)
   slides=3 proporcao=9144000x6858000 EMU fundo=3/3
   fundo do slide 1: 1240x1754 px
   textos=15
### real-01-chromium.pdf (editavel) -> real-01-chromium.pptx (5403 bytes)
   slides=1 proporcao=9144000x6858000 EMU fundo=0/1
   textos=225
```

**Controle independente (R4) — `libreoffice.txt`:** LibreOffice **26.8.0.3**,
`sample-02-texto-3paginas.pptx` → `sample-02-texto-3paginas-libreoffice.pdf`
(50 771 bytes, **3 páginas** lidas pelo PdfPig). Medido em **3,4 s** na primeira
execução e **16,2 s** na última — a variação é da máquina, e as duas estão muito
abaixo do teto de 5 min do conversor. **O caminho é o `LibreOfficeConverter` da
S16a, não um `Process.Start` escrito no teste**: ele já traz o perfil privado
(`-env:UserInstallation`), o teto largo e a regra medida de que o **exit code 0
não prova nada** — o arquivo existir é que prova. Ele só nunca tinha sido
exercitado com um `.pptx`.

### Notas de método

- **O gate do PDFium não é tomado no teste.** `PdfiumDocumentService`/
  `PdfiumDocument` já tomam `PdfiumLibrary.Gate` por dentro; tomar de novo seria
  uma segunda aquisição do mesmo `SemaphoreSlim` na mesma thread — trava para
  sempre. O teste usa a implementação de produção e deixa o gate onde ele mora.
- **A `TemTinta` existe porque decodificar não prova desenho.** Um PNG branco do
  tamanho certo passa em qualquer asserção de dimensão; a varredura de 3 em 3 px
  para no primeiro pixel escuro e responde o que importa.
- **Armadilha já conhecida, repetida aqui:** o teste de evidência casa o filtro
  `~S23`, então **cada mutante regrava `artifacts/analysis/s23/`** com a saída
  mutada (e a conversão do LibreOffice roda uma vez por mutante, o que é a maior
  parte dos ~35 s de cada id). O passo final do harness roda a suíte **completa**
  depois de restaurar e regrava tudo a partir do código original — conferido
  (`fundo=3/3`, 128 720 bytes, PDF de 3 páginas).

## Não fazer

- **Não** trocar `IPageImageSource` por acoplamento direto ao PDFium para
  "facilitar" o teste: a interface é o que impede o PDFium de vazar para o
  escritor — o teste é que tem de usar a implementação real.
- **Não** mexer na degradação de fidelidade sem fonte: ela avisa e devolve texto,
  que é o comportamento pedido pelo DoD.
- **Não** implementar hiperlinks aqui: depende de o `LayoutDocument` expor âncoras,
  e isso é `PENDENCIAS.md` linha 2350 (S21→S23).
- **Não** tentar fechar a S22 no mesmo commit: a `S22a` é outra sessão.

## Escopo de verificação

Nenhum arquivo C# de produção muda; os testes ganham asserções novas. A prova é o
log de mutação e a evidência em disco.

## Commit

`S23a: corpus, imagem real e evidencia da S23`
