# S24 — Compressão de PDF

**Fase 7 · Tamanho: M · Depende de: S12 · Risco: médio**

## Objetivo

Reduzir o tamanho do arquivo com controle de qualidade, analisando o que realmente pesa.

## Tarefas

1. `ICompressionAnalyzer.Analyze(path)` → relatório: tamanho por imagem, por fonte,
   por stream, metadados, objetos duplicados/não utilizados, e o que é comprimível.
2. Perfis:
   | Perfil | Comportamento |
   |---|---|
   | Sem perda | otimização estrutural + object streams + remoção de objetos não usados |
   | Alta qualidade | imagens ~200–300 DPI |
   | Equilibrado | ~150–200 DPI |
   | Compacto | ~100–150 DPI |
   | Extremo | máxima redução (avisar que degrada) |
3. Decisão **por imagem** (não global): reamostrar só as que têm DPI acima do alvo,
   escolhendo codec por conteúdo (JPEG para foto, CCITT/JBIG2-like para preto e branco,
   PNG para desenho sem perda).
4. Deduplicação de imagens e fontes idênticas.
5. Preview: mostrar "antes 45 MB → depois 6,2 MB" e amostra da página a 100% antes
   de confirmar.
6. qpdf para object streams/linearização; o resto é nosso.
   **Ghostscript é plugin opcional — não usar por padrão.**

## Definição de pronto

- [ ] PDF de 45 MB com fotos cai para < 10 MB no perfil equilibrado, com qualidade
      aceitável a 100% de zoom
- [ ] Perfil "sem perda" **nunca** degrada imagem
- [ ] Relatório mostra o que pesava antes
- [ ] PDF escaneado P&B cai muito mais que PDF de texto (comprovar com números)
- [ ] Texto permanece selecionável após comprimir (não rasterizar a página)
- [ ] Nunca perder texto/ OCR layer

## Não fazer

- Nunca rasterizar página de texto (isso é trapaça e destrói busca).
- Não usar Ghostscript por padrão.
- Não remover marcadores/metadados sem perguntar.

## Commit

`git commit -m "S24: compressão por perfil com análise por imagem"`
