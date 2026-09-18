# S17 — Split e criação de PDF

**Fase 4 · Tamanho: M · Depende de: S15 · Risco: baixo**

## Objetivo

Dividir um PDF em vários e criar PDF a partir de imagens.

## Tarefas

1. `Split`:
   - por faixa (`1-10, 15, 32-74`);
   - por número fixo de páginas por arquivo;
   - por página (um arquivo por página);
   - por marcador (bookmark) de nível 1, se existir.
   Nomeação configurável (`documento_parte_{n}.pdf`).
2. `Imagens → PDF`: selecionar várias imagens, ordenar, gerar PDF
   (tamanho de página, margem, orientação, uma imagem por página ou 2-up).
3. `PDF → imagens` (exportar páginas como PNG/JPEG com DPI escolhido).
4. Todos via qpdf + nosso gerador de PDF simples; assíncrono com progresso.
5. Nada sobrescreve arquivo existente sem confirmação.

## Armadilhas do split e da criação

1. **O parser de faixas precisa ser hostil.** `1-10, 15, 32-74` — rejeitar
   faixa invertida (`74-32`), página fora do documento (`0`, `501` em doc de
   500), token vazio, duplicata; normalizar sobreposição (`1-10, 5-15` → 1-15).
   Erro por **token**, com a posição ("token 3: página 501 não existe, o
   documento tem 500"). Um parser que aceita tudo e gera um PDF vazio é pior
   que um que recusa.
2. **Split por bookmark exige resolver a árvore de outlines e os destinos
   nomeados.** O `/Dest` de um bookmark pode ser uma referência direta a página
   **ou** um destino nomeado (`/Dests` no Catalog, ou `/Names /Dests`). Sem
   resolver os nomeados, o split por bookmark simplesmente não funciona em
   metade dos PDFs reais. Bookmarks aninhados: "nível 1" é decisão explícita.
   Bookmark sem destino válido → registrar e pular, não gerar arquivo vazio.
3. **Título de bookmark como nome de arquivo é lixo.** Títulos contêm `/`,
   `:`, `*`, `?`, emoji, podem ser vazios ou repetidos. Sanitizar, deduplicar
   com sufixo e **nunca** confiar no título como caminho.
4. **MAX_PATH do Windows.** 500 páginas em "um arquivo por página" num caminho
   já longo estoura 260 caracteres. Detectar antes de começar e avisar.
5. **PDF → imagens a 300 DPI explode memória.** 500 páginas × 2480×3508 px não
   cabem. Processar **uma página por vez** (nunca a lista toda) e informar o
   tamanho estimado antes de começar.
6. **PNG exportado com fundo transparente** fica preto em visualizador de fundo
   escuro. Compor sobre branco.
7. **Nomes de saída podem colidir dentro da mesma operação** (dois bookmarks com
   o mesmo título sanitizado). Deduplicar, não sobrescrever.
8. **Atomicidade em N arquivos:** falha no meio deixa um conjunto parcial que
   parece completo. Gravar num diretório temporário e mover só no fim.
9. **Cancelamento no meio** deixa temporários — limpar.
10. **Zero-padding no nome** (`parte_001.pdf`) senão a ordem alfabética da pasta
    não corresponde à ordem das páginas.
11. **Split lê o arquivo original ou o estado editado?** Se o documento está
    aberto no workspace com edições não salvas, o split do arquivo em disco
    ignora essas edições. Decidir explicitamente e **avisar na UI** — é o tipo
    de divergência que faz o usuário perder trabalho.
12. **PDF protegido por senha:** pedir a senha ou recusar com motivo. Não gerar
    arquivos vazios.
13. **Split usa qpdf (operação produtora)** — coerente com a separação
    in-place × produtora definida na S15: gera documentos novos, não grava por
    incremental no origem.
14. **`2-up` precisa de definição.** Duas páginas reduzidas em uma folha: qual
    tamanho de folha (dobro da original? A4?), qual orientação, e como fica a
    página ímpar final. Sem isso, o resultado é imprevisível.
15. **Imagens → PDF reusa a normalização da S16** (EXIF orientation, DPI alvo,
    transparência, TIFF multipágina). **Uma implementação só** — duplicar essa
    lógica aqui garante que as duas divirjam.
16. **Confirmação de sobrescrita em lote:** 500 arquivos não podem gerar 500
    diálogos. Uma pergunta pelo conjunto, listando quantos serão sobrescritos.

## Definição de pronto

- [ ] `1-10, 15, 32-74` gera os arquivos esperados com as páginas certas
- [ ] Split por bookmark respeita os títulos
- [ ] Exportar página como PNG a 300 DPI gera imagem nítida e com tamanho correto
- [ ] Nomes de arquivo sem colisão; confirmação antes de sobrescrever
- [ ] 500 páginas divididas em < 30 s

## Definição de pronto — complemento

- [ ] Parser testado com entradas hostis: `74-32`, `0`, `501`, `1,,2`, `1-10,5-15`
      → cada uma dá erro legível (ou normalização documentada), nunca PDF vazio
- [ ] Split por bookmark em PDF cujo `/Dest` é **destino nomeado** (`/Names /Dests`)
- [ ] Bookmark com título contendo `/`, `:`, `*` → nome de arquivo válido no
      Windows
- [ ] Dois bookmarks com títulos iguais → dois arquivos, sem sobrescrita
- [ ] Split de 500 páginas em arquivos por página: caminho dentro do limite do
      Windows, nomes com zero-padding, ordem alfabética = ordem das páginas
- [ ] Export 300 DPI de documento grande: memória medida (uma página por vez) e
      registrada no relatório
- [ ] PNG exportado tem fundo branco, não transparente
- [ ] Cancelar no meio não deixa arquivos temporários nem conjunto parcial
- [ ] Documento aberto com edição não salva: o split avisa qual estado está
      usando
- [ ] `2-up` documentado: tamanho de folha, orientação e tratamento da página
      ímpar
- [ ] Imagens → PDF usa a **mesma** função de normalização da S16 (verificável
      por chamada, não por semelhança de código)

## Não fazer

- Sem merge (S16).
- Sem Office → PDF completo (ficou em S16 via LibreOffice; um conversor próprio de
  DOCX→PDF, se vier a existir, é outra sessão — registrar em PENDENCIAS).

## Commit

`git commit -m "S17: split por faixa/bookmark e criação de PDF por imagens"`
