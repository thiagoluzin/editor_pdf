# S11b — Estilo de texto e inserção de texto novo

**Fase 3 · Tamanho: M · Depende de: S11 · Risco: médio**

## Objetivo

Completar a edição de texto: **mudar** fonte/tamanho/cor de um bloco existente e
**criar** um bloco novo onde não existia.

> A S11 troca o conteúdo preservando o estilo. Aqui o usuário manda no estilo.
> Sem esta sessão, o editor edita o que existe mas não escreve no PDF.

## Tarefas

1. `ChangeTextStyleCommand` (command stack + journal):
   - trocar `Tf` (família e tamanho) e cor de preenchimento (`rg`/`g`) do bloco;
   - lista de fontes = as do documento + as instaladas no sistema;
   - ao trocar fonte: verificar glifos disponíveis (regra do nível 3, S14) e, se
     faltar, avisar antes de aplicar;
   - recalcular largura e passar pelo reflow (S13) — nunca deixar o texto vazar
     da caixa.
2. `InsertTextCommand` (novo bloco):
   - usuário arrasta uma caixa na página ou clica e digita;
   - criar `TextObject` novo com fonte escolhida (embutir subset se necessário);
   - gravar trecho de content stream novo via Patch Writer (S12), **sem tocar**
     nos operadores existentes da página.
3. Alinhamento (esquerda/centro/direita/justificado) e entrelinhas para o bloco novo.
4. Painel de propriedades (S09) passa a **editar**, não só mostrar.
5. Tudo com preview antes do commit e undo/redo.

## Definição de pronto

- [ ] Mudar fonte e tamanho de um bloco e salvar: o PDF abre em outro leitor com a
      fonte nova, sem sobrepor vizinhos
- [ ] Mudar cor: a cor muda de verdade (não é só na tela)
- [ ] Inserir texto novo em página que não tinha texto: aparece no PDF salvo
- [ ] Inserir em página que já tem texto: o conteúdo original continua intacto
- [ ] Undo/redo dos dois comandos
- [ ] Pixel diff: regiões não tocadas continuam idênticas

## Não fazer

- Não reescrever o content stream inteiro da página (é patch incremental).
- Não implementar edição de imagem (S14b).
- Não prometer justificação perfeita em fonte sem métricas: se não der, alinhar
  à esquerda e avisar.

## Commit

`git commit -m "S11b: estilo de texto (fonte/tamanho/cor) e insercao de texto novo"`

---

## Revisão (2026-09-18) — `APROVADO COM RESSALVAS`

Revisada em `SESSOES/REVISAO_S11b.md`. Reproduzido: build `-warnaserror` **0/0**,
suíte **1307/1307**, filtro da sessão **79/79** (com filtro **explícito** — ver
abaixo). Nenhum teste existente alterado (os 6 arquivos de teste/suporte são `A`).

**É a sessão mais bem testada da dívida de revisão:** 79 testes em 5 arquivos, sobre
**documentos reais do corpus** (`hard-09` para o estilo, `hard-12` para a inserção),
com o **par positivo/negativo no mesmo ponto** — `CorTrocada_NaoAlteraNadaForaDaRegiaoEditada`
**e** `CorTrocada_AlteraAPropriaRegiao` — e os comentários dizendo por que o par é
necessário. A evidência em disco existe desde a execução (`artifacts/analysis/s11b/`,
8 arquivos: PNGs antes/depois, PDFs salvos, levantamentos) e é honesta: prefixo
**byte-idêntico**, content stream original conferido **byte a byte**.

**Os três achados:**

1. **Não existe leg de mutação — e o filtro casa 2 dos 79 testes.** `run.sh` não tem
   `s11b`; `--filter "~S11b"` → **2 aprovados** (só o `S11bEvidenceTests`). É **pior**
   que a S10 (lá casava 0, o que é visível): um filtro que roda 2 testes e sai verde
   *parece* funcionar.
2. **A tarefa 2 pedia subset; o medido é fonte inteira.** Levantamento da inserção:
   **4048 B → 574 265 B (+570 217 B)** para uma linha. A política (fonte inteira, sem
   subset) é deliberada e vem da S14, registrada em `PENDENCIAS.md` sob **S16** — mas
   a tarefa 2 desta sessão nunca foi reconciliada, e o número só vive no levantamento,
   que **não é versionado**.
3. **"Abre em outro leitor" tem dois leitores na inserção e nenhum no estilo.**
   `Writer_Insercao_TextoApareceParaOPdfPigEOPdfium` usa PdfPig **e** PDFium; para a
   troca de estilo a prova é o par de PNGs + `qpdf --check`.

**Encaminhamento:** sessão curta **`SESSOES/S11ba_Estilo_Insercao_Mutacao.md`** —
revisão não escreve mutante.
