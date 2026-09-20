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

## Re-medida do leg K com build escopado (2026-09-20)

O leg `s24` (K01–K26, `PDFStudio.Optimize`) é o maior da casa em número de
mutantes e, como o W, nunca teve custo medido. Re-medido sob o contrato §6b
(build escopado; o timing nativo do `run.sh` estreou num leg grande), em
quatro fatias cronometradas:

- **26/26 PEGA** (7+7+7+5), restauração md5-idêntica, assassinos idênticos à
  rodada original; filtro `~S24` = 75 testes em ~10 s.
- **Medida limpa (máquina livre): ~17 s/mutante.** A/B pareado K01/K05/K10
  (mesmos ids, rodadas em sequência): escopado 17 s vs solution 26 s por
  mutante — **−35%**. As fatias noturnas mediram 41–43 s/mutante com o host
  saturado por 26 ciclos de build+teste seguidos: a variância de carga domina
  a medida; a amostra pareada é a honesta.
- **Verificação final da última fatia acusou 1 falha** — o teste de tempo do
  OCR da S19 (34,7 s contra o teto de 30 s). Provado ser **saturação de
  host**: re-executado sozinho passa em ~4,7 s (padrão já documentado na
  REVISAO_S27a). Na máquina livre o gate fecha verde: build completo
  `--no-incremental -warnaserror` 0/0 (41 s) e suíte **1417/1417** (1m17s).

## Commit

`git commit -m "S24: compressão por perfil com análise por imagem"`
