# S16 — Merge: juntar vários arquivos em um PDF

**Fase 4 · Tamanho: G · Depende de: S15 · Risco: médio**

## Objetivo

Tela "CRIAR PDF": misturar PDF + JPG/JPEG/PNG/WEBP/TIFF/BMP + DOCX/XLSX/PPTX + TXT/RTF
e gerar um único PDF.

## Tarefas

1. Tela `CRIAR PDF` com lista de arquivos, drag-and-drop, ordenar (↑↓), remover,
   e botão `CRIAR PDF`.
2. Pipeline: `entrada → normalização → PDF intermediário → merge → otimização → PDF final`.
3. **Normalização**:
   - imagens → PDF (página dimensionada para caber em A4, preservando proporção);
   - `DOCX/XLSX/PPTX` → PDF (ver S17 se vier antes; caso contrário, usar
     LibreOffice headless **se** estiver instalado; senão erro claro);
   - `TXT/RTF` → PDF com fonte fixa e quebra de página.
4. Merge final via **qpdf** (`--empty --pages ... --`), assíncrono, com progresso.
5. Opções: tamanho de página (A4/Carta/original), orientação, margem, qualidade da imagem.
6. Falha de um item não derruba o lote: relatório final lista o que falhou e por quê.

## Terreno medido em 2026-09-16 (antes de escrever código)

Medição feita com o repositório no commit `71fc4d4` (S15 entregue). Cada item
abaixo mudou uma decisão de design; nenhum é suposição.

1. **Não existe nenhum escritor de PDF do zero** — `IncrementalPatchWriter`
   exige um PDF de partida e tem o alocador de números **privado**;
   `PdfDictionaryText` é `internal`. **Mas `SKDocument.CreatePdf` do
   SkiaSharp funciona e foi medido**: gera `%PDF-1.4`, o PdfPig lê de volta
   (2 páginas, texto extraído corretamente). Portanto a **normalização**
   (imagem → PDF, texto → PDF) sai pelo Skia, e o **merge** continua sendo
   qpdf, como a spec pede. Custo medido: 568 KB num PDF de 2 páginas com
   duas linhas de texto — a fonte é embutida inteira. Aceitável; registrado
   como ressalva em `PENDENCIAS.md`.
2. **`ImageStreamBuilder.Build` recusa alfa** — `AlphaType != Opaque` devolve
   `Warning = "needs /SMask"`. A armadilha 12 (PNG transparente → fundo
   branco, não preto) tem de ser resolvida **antes** da chamada: compor a
   imagem sobre branco e só então pedir o XObject.
3. **`JpegHeader` já lê EXIF orientation e hoje *recusa* o JPEG orientado**
   (`IsOriented => ExifOrientation > 1`). A S16 precisa do comportamento
   oposto: aplicar a rotação. Não há EXIF para PNG/TIFF/WEBP — `SKBitmap.Decode`
   ignora orientação em todos eles.
4. **LibreOffice não está instalado** (`Program Files\LibreOffice` ausente).
   DOCX/XLSX/PPTX entram no relatório como "conversor ausente" e **o lote
   continua** — exatamente o que a `S16a` préviu. `qpdf` **está** disponível
   (12.4.1, `native/qpdf/qpdf.exe`).
5. **`QpdfTool.Run` é síncrono e não tem `CancellationToken`.** Cancelar no
   meio (armadilha 18) exige acrescentar o token ao wrapper — a S15 não
   precisava dele.
6. **O App é uma janela única, sem navegação.** Telas são `UserControl`
   mostrados por `Visibility`. O item de menu **`Converter` já existe e está
   `IsEnabled="False"`** — é o gancho natural do "CRIAR PDF".
7. **Não existe diálogo de múltipla seleção** (`FileDialogService.OpenImage`
   é seleção única). Precisa de um novo.
8. **Não há nenhuma fixture de imagem no repositório** (`tests/` e
   `tests/corpus/` são só PDF). PNG transparente, TIFF de 3 páginas, WEBP e
   JPEG com EXIF terão de ser **sintetizados em código**, no padrão que
   `ImageStreamBuilderTests` já usa (`SolidPng`, `JpegWithExifOrientation`).
9. **Não existe parser de RTF** em lugar nenhum do repositório.
10. **qpdf não funde `/AcroForm` nem reaponta destinos nomeados.** É
    subprocesso, não biblioteca: não há como reescrever `/Dests` por dentro.

## Decisões de design tomadas a partir da medição

Estas escolhas ficam declaradas aqui para não virarem acidente (armadilha 5).

- **D1 · Tamanho de página.** Padrão **A4** (595,276 × 841,89) para o que o
  pipeline *gera* (imagem, TXT). **PDFs de entrada entram como estão** — o
  qpdf não reescreve `/MediaBox`, e normalizar exigiria recriar a página.
  A opção "tamanho de página" da UI, portanto, vale para imagens e TXT.
- **D2 · DPI alvo.** 200 (mínimo aceitável 150). A imagem é escalada para
  caber na página preservando proporção; se o DPI efetivo do resultado
  **cair abaixo de 150**, o item entra no relatório com aviso — "caiu em A4"
  não é critério (armadilha 10). Imagem maior que o necessário sofre
  downscale antes de virar XObject (armadilha 15).
- **D3 · `/AcroForm`.** Não fundir. Detectar a presença e **avisar no
  relatório** que formulários não foram mesclados. Fundir exigiria renomear
  campos — fora do alcance de um subprocesso.
- **D4 · Links e bookmarks.** Detectar `/Outlines`/`/Dests` nas entradas e
  **avisar no relatório** que destinos podem apontar para página errada.
  Reapontar exigiria reescrever o dicionário de cada destino; remover
  silenciosamente seria pior. Avisar é o meio honesto disponível.
- **D5 · Criptografado.** Detectar `/Encrypt` **antes** de chamar o qpdf e
  marcar o item como falho com motivo claro. Nunca gerar arquivo com páginas
  faltando em silêncio (armadilha 7).
- **D6 · `/ID`.** O qpdf gera `/ID` novo ao criar arquivo. Verificado por
  teste contra o `/ID` de cada entrada (é DoD).
- **D7 · Gravação atômica.** Escrever em `.tmp` ao lado do destino e
  `File.Move(tmp, dest, overwrite: true)`. Cancelamento limpa todos os
  temporários (armadilhas 16 e 18).
- **D8 · Injeção de argumento.** `ArgumentList` (um por um, nunca string
  concatenada) + `--` antes dos caminhos + `Path.GetFullPath` (um nome
  `--output=x.pdf` vira `C:\…\--output=x.pdf`, que não começa com `-`),
  **e** validação explícita recusando o que ainda começar com `-`.
- **D9 · TXT.** Fonte base-14 `/Courier` (WinAnsi, sem embedding — evita
  carregar fonte do host e o problema de subset da S14), corpo 11 pt,
  margem 56 pt, quebra de página por contagem de linhas.
- **D10 · RTF.** Sem parser no repositório → item falha com motivo claro
  ("RTF não suportado nesta versão"). Registrado em `PENDENCIAS.md`.
- **D11 · Cancelamento.** Pipeline com `CancellationToken` em todas as
  etapas; `QpdfTool.Run` ganha sobrecarga com token.
- **D12 · Normalização sai pelo Skia, merge sai pelo qpdf.** Medido:
  `SKDocument.CreatePdf` gera PDF válido e legível. Duas consequências
  assumidas de olhos abertos: (a) a imagem é **recomprimida** pelo Skia em
  vez de entrar como XObject sem perda via `ImageStreamBuilder`; (b) a fonte
  do TXT é embutida inteira (~284 KB/face). Em troca, o PDF intermediário é
  gerado por biblioteca testada em vez de por um writer novo — e "PDF
  inválido" é o pior desfecho possível desta sessão. Se a recompressão
  incomodar, o caminho é trocar só o normalizador de imagem por
  `ImageStreamBuilder` + writer mínimo; o resto do pipeline não muda.

## Armadilhas do merge

### Segurança (a mais séria)

1. **A linha de comando do qpdf é montada com nomes de arquivo do usuário —
   isso é injeção de argumento.** Um arquivo chamado `--output=/x.pdf` ou
   `-` vira flag. Regras: passar argumentos como **lista** (nunca concatenar
   string), usar `--` antes dos caminhos, e recusar nome que comece com `-`
   sem prefixar `./`. Vale para todo subprocesso (qpdf, soffice), não só aqui.

### Estrutura do PDF resultante

2. **`/AcroForm` não se funde sozinho.** Juntar dois PDFs com formulário:
   campos de mesmo nome **colidem** e o valor de um sobrescreve o outro.
   Decidir explicitamente (renomear com prefixo por arquivo, ou descartar as
   aparências) e registrar no relatório.
3. **Links internos e bookmarks apontam para o número de página do documento
   original.** Depois do merge eles apontam para a página errada. Reapontar
   somando o offset de páginas, ou remover — mas nunca deixar mentindo.
4. **`/Annots` com `/Popup` e `/IRT`** referenciam outros objetos. Mover a
   página sem mover os referenciados quebra a anotação.
5. **Páginas de origens diferentes têm tamanhos diferentes.** Preservar o
   original ou normalizar — é escolha do usuário (opção "tamanho de página"),
   mas o comportamento padrão tem que estar declarado, não ser acidente.
6. **`/Rotate` de cada página tem que ser preservado.** Um PDF de scan com
   `/Rotate 90` misturado com um do Word sem rotação é o caso normal.
7. **PDF criptografado não entra sem senha.** Pedir a senha ou pular com motivo
   no relatório — nunca gerar um arquivo com páginas faltando em silêncio.
8. **PDF danificado:** o qpdf recupera, mas pode devolver **menos páginas** que
   o original. Comparar contagem antes/depois e reportar a diferença.
9. **`/ID` novo no arquivo final.** Reaproveitar o `/ID` do primeiro documento
   causa problema em leitores com cache.

### Imagem → página

10. **"Caber em A4" não é critério de qualidade — DPI é.** Uma foto de 12 MP
    "cabendo" em A4 fica com ~40 DPI efetivo e ilegível. Calcular o **DPI alvo**
    (mínimo 150; 200–300 para documento) e dimensionar por ele, respeitando o
    tamanho de página escolhido.
11. **EXIF orientation.** Foto de celular vem com `/Orientation`; sem aplicar,
    a página sai girada 90°. Este é o bug clássico de "juntar fotos".
12. **PNG com transparência vira fundo preto** em muitos conversores. Compor
    sobre branco.
13. **TIFF multipágina tem N páginas, não 1.** E TIFF pode ser CMYK ou 1-bit
    (fax) — 1-bit sem tratamento vira borrão.
14. **WEBP depende do codec.** Se não houver suporte, falhar claramente em vez
    de gerar página vazia.
15. **Imagem gigante (20000 px) vira XObject enorme.** O PDF tem limite de
    dimensão de página (14400 unidades) e a imagem não deve ser maior que o
    necessário para o DPI alvo — fazer downscale quando passar.

### Operação

16. **Gravação atômica:** `.tmp` + rename. Falha no meio não deixa PDF pela
    metade.
17. **Verificar espaço em disco** antes de começar (50 arquivos geram
    temporários grandes).
18. **Cancelamento tem que limpar os temporários.** 50 arquivos é tempo
    suficiente para o usuário desistir.
19. **Progresso por arquivo, não barra decorativa.** "3 de 50: nota-fiscal.pdf".
20. **Na UI, virtualizar a lista.** Não carregar miniatura de 50 arquivos de
    uma vez — miniatura sob demanda.
21. **`--pages` com a lista na ordem da UI**, e por arquivo usar `1-z`
    (todas as páginas) em vez do arquivo sozinho — o erro clássico é passar só
    o caminho e o qpdf não incluir nada.
22. **Um item que falha não derruba o lote** — mas o PDF final **não pode ser
    gravado** se algum item obrigatório falhou sem o usuário saber. Ou o
    relatório é mostrado antes de gravar, ou o arquivo sai com um aviso claro.

### Achadas na medição (acrescentadas antes de codar)

23. **`ImageStreamBuilder` recusa alfa — e o motivo vem como `Warning`, não
    como exceção.** Um PNG transparente passaria pelo pipeline "sem erro" e o
    resultado sairia com fundo preto no visualizador. A composição sobre
    branco tem de acontecer **antes**, e o código tem de olhar `Warning`,
    não só o retorno booleano.
24. **O `JpegHeader` de hoje *recusa* JPEG com EXIF orientation.** Reusar a
    leitura é bom; reusar a *decisão* (recusar) seria a armadilha 11 ao
    contrário — a foto de celular sairia do merge por um motivo que só fazia
    sentido na S14.
25. **O qpdf sai com código 0 e ainda assim pode devolver menos páginas** em
    arquivo danificado (armadilha 8). `ExitCode == 0` **não é** prova de que
    o merge está completo: a contagem do resultado tem de ser conferida
    contra a soma das entradas.
26. **Um `.tmp` esquecido é indistinguível de um PDF pela metade** para o
    usuário. Cancelamento, falha e sucesso têm de passar pelo **mesmo**
    bloco `finally` de limpeza — não um `try` por etapa.
27. **A lista da UI é virtualizada, mas o pipeline precisa da ordem real.**
    Se a ordem vier dos containers do `ItemsControl`, itens fora da tela
    podem não estar realizados. A ordem vive na **coleção do view-model**,
    nunca na ordem dos containers visuais.
28. **Passar caminho relativo ao qpdf sem `Path.GetFullPath` resolve contra o
    CWD do processo**, que não é o diretório do arquivo. `Normalize` já faz
    isso — reusar, nunca montar caminho à mão.

## Definição de pronto

- [ ] PDF + JPG + DOCX + XLSX + PNG + TXT → um único PDF com 6+ páginas corretas
- [ ] Ordem respeitada conforme a lista
- [ ] Imagens não ficam esticadas nem cortadas
- [ ] PDF final abre em Chrome/Edge/Acrobat sem erro
- [ ] Relatório de falhas por item
- [ ] 50 arquivos de uma vez sem travar a UI

## Definição de pronto — complemento

> Status 2026-09-16: S16 entregue e medida. O "CRIAR PDF" mergeia **PDF +
> JPG/JPEG/PNG/WEBP/BMP + TXT/RTF**; DOCX/XLSX/PPTX entram no relatório como
> "conversor ausente" (S16a, LibreOffice não instalado). Todos os itens abaixo
> têm teste de evidência em documento real que os segura.

- [x] Teste com nome de arquivo hostil (`--output=x.pdf`, `-`, nome com espaço e
      com `&`) → nenhum deles vira flag; o merge funciona ou falha com mensagem
      legível
- [x] Teste com foto de celular (EXIF orientation 6) → página na orientação
      correta
- [x] Teste com PNG transparente → fundo branco, não preto
- [x] Teste com TIFF de 3 páginas → 3 páginas no resultado
- [x] Teste com PDF `/Rotate 90` + PDF sem rotação → rotação preservada em cada
      página
- [x] Teste com PDF criptografado → aparece no relatório de falhas, não no
      arquivo final pela metade
- [x] DPI efetivo da imagem medida e registrada no relatório (não "caiu em A4")
- [x] `/ID` do arquivo final é diferente do `/ID` de qualquer entrada
- [x] Cancelar no meio deixa zero arquivos `.tmp` para trás
- [x] Contagem de páginas do resultado conferida contra a soma das entradas

## Não fazer

- Sem OCR no merge (S19).
- Sem compactação agressiva (S24) — só a otimização estrutural do qpdf.
- Não usar Ghostscript.

## Commit

`git commit -m "S16: merge multi-formato com normalização e qpdf"`
