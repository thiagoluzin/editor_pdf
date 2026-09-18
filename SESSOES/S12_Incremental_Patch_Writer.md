# S12 — Incremental Patch Writer

**Fase 3 · Tamanho: G · Depende de: S11 · Risco: ALTO**

## Objetivo

Gravar a edição no PDF **sem reescrever o arquivo**: incremental update.
É o que garante que o resto do documento permaneça intacto.

## Tarefas

1. `IPatchWriter.Apply(string sourcePath, IReadOnlyList<EditPlan> plans, string outputPath)`:
   - copiar o arquivo original byte a byte;
   - **anexar** (append): novos objetos (novo content stream da página editada,
     atualização do dicionário da página, novos recursos se necessário),
     nova `xref` e novo `trailer` apontando para o `startxref` anterior;
   - manter `/Prev`, `/Size` corretos, `/ID` preservado quando existir.
2. Nunca reescrever objetos não afetados. Nunca renumerar objetos existentes.
3. Assinatura: se o documento tiver `/Sig`, **avisar antes** (a edição invalida) e exigir
   confirmação. Nunca tentar preservar assinatura falsamente.
4. Criptografia: se o arquivo for criptografado e o usuário tiver a senha, regravar
   mantendo o mesmo handler (se não for possível → erro claro, não corromper).
5. `Save` / `Save As`: salvar incremental por padrão. "Reconstruir arquivo" (reescrita
   completa) fica como opção separada e explícita, avisando que perde assinatura/metadados.
6. Falha atômica: escrever em `.tmp` e mover só no sucesso. Nunca deixar PDF pela metade.

## Armadilhas do incremental update (é aqui que se corrompe PDF)

1. **`/Length` do stream novo.** Todo stream escrito precisa de `/Length` correto.
   Se errar, o leitor come o conteúdo errado — e o erro só aparece em outro leitor.
2. **Objeto atualizado mais de uma vez.** Se o mesmo objeto já foi alterado num
   incremental anterior, o novo tem que **suceder**, não duplicar. A cadeia `/Prev`
   tem que estar coerente do fim para o início.
3. **Object streams (`/ObjStm`) e xref streams.** Em PDF 1.5+, objetos vivem
   comprimidos dentro de `ObjStm` e o xref pode ser stream, não tabela.
   Não se mexe no que está lá dentro — anexa-se objeto novo. Mas o xref novo precisa
   ser aceito por leitores que esperam xref stream: se houver problema, gerar também
   xref stream, não só tabela.
4. **Arquivo linearizado.** O incremental quebra a dica de linearização
   (`/Linearized`). Aceitável, mas tem que remover/atualizar a dica em vez de deixar
   mentindo.
5. **Criptografia.** Regravar exige reaplicar o mesmo crypt filter. Se o handler não
   for suportado: erro claro, **não** gravar desprotegido por acidente.
6. **Cópia byte-exact.** O original tem que ser copiado byte a byte, incluindo
   `%%EOF` e qualquer lixo depois dele. Um byte a menos no `startxref` corrompe.
7. **Duas edições na mesma página na mesma sessão.** Gerar **um** objeto novo de
   conteúdo por salvamento, não um por edição — senão o arquivo cresce e a ordem
   deixa de ser óbvia.
8. **Recursos novos (fonte/imagem).** Entram no `/Resources` da página. Se a página
   estiver em `ObjStm`, é preciso criar objeto novo de página — nunca editar o antigo.

## Definição de pronto

- [ ] Após editar um texto e salvar, o PDF abre em Acrobat/Edge/Chrome sem aviso de erro
- [ ] O texto editado aparece com fonte/cor/posição corretas
- [ ] **Resto das páginas byte-idêntico** nas partes não tocadas (verificado por teste)
- [ ] Salvar 3 vezes seguidas funciona (incrementais encadeados)
- [ ] Arquivo com senha: erro claro, sem corromper
- [ ] Arquivo assinado: aviso e confirmação
- [ ] Teste: abrir o PDF salvo com PdfPig e com PDFium — ambos leem sem erro

## Não fazer

- Nenhuma UI nova além de Salvar/Salvar Como.
- Não usar qpdf aqui (qpdf reescreve; ele entra em S16/S24).
- Não "otimizar" o arquivo nesta sessão.

## Commit

`git commit -m "S12: Incremental Patch Writer (append + xref)"`
