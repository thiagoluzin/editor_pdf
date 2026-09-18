# S22a — o leg de mutação e a evidência da S22

**Fase 6 (fechamento) · Tamanho: P · Depende de: S22 · Risco: baixo**
**Achado em 2026-09-18** na revisão da S22 (ver `SESSOES/REVISAO_S22.md`).

## Objetivo

Fechar as três lacunas que a revisão da S22 mediu. O **código de produção não
muda** — o que falta é verificação e um número errado.

## Os achados, medidos

1. **R1 (ALTO) — não existe leg de mutação para a S22.** `artifacts/mut/run.sh` tem
   `s14b, s11c, s14c, s14d, s15, s16, s17, s18, s19, s20, s20a, s21, s24, s25, s26`
   e **não tem `s22`**; não existe `run-s22.log` em lugar nenhum. A S22 é a única
   sessão da Fase 6 sem medição de mutação, entre a S21 (19) e a S24 (26).

   **O custo é concreto e está localizado.** O `ExcelExporter` declara quatro
   formatos (`NumberFormatId` **164** `#,##0.00`, **165** `"R$" #,##0.00`, **10**
   percentual, **14** data) e `ApplyNumberFormat` em cada `CellFormat` — e **nenhum
   teste afirma o formato de uma célula de moeda, percentual ou data**. As únicas
   asserções de `StyleIndex` são `Assert.Equal(1u, a1.Style)` (o negrito do
   cabeçalho), duas vezes. Trocar 164↔165, tirar `ApplyNumberFormat` ou apontar a
   data para o formato 164 **sobrevive hoje**.

2. **R2 (MÉDIO) — nenhuma evidência em disco.** `artifacts/analysis/s22/` não
   existe e não há um único `.xlsx` em `artifacts/`. A S21 e a S24 deixaram a
   delas. Os XLSX dos testes vão para `%TEMP%` e são esquecidos.

3. **R5 (BAIXO) — `MAPA_ESTADO.md` aponta para um §29 que não existe.** O arquivo
   tem 28 seções (a última é `## 28. S19a`) e a linha 159 cita "S22 ✓ (XLSX, §29)".
   Não há seção para S22, S23, S24, S25 nem S26.

## Tarefas

1. **Âncoras de mutação para a S22** em `artifacts/mut/apply.py` e a entrada `s22`
   em `artifacts/mut/run.sh` (`FILTER='FullyQualifiedName~S22'`). Candidatos
   óbvios, todos no `ExcelExporter`/`TableConverter`:
   - trocar o `NumberFormatId` da moeda (164 ↔ 165) — deve ser pego por um teste
     **novo**, porque hoje não há nenhum;
   - tirar `ApplyNumberFormat` de um `CellFormat`;
   - apontar a célula de data para o formato de número (164) em vez do 14;
   - trocar a ordem de precedência da inferência por coluna (moeda antes de
     percentual);
   - desligar a detecção de cabeçalho em negrito;
   - desligar `MergeContinuations` (a continuação de quebra de página vira duas
     folhas);
   - devolver `Success = true` no caminho "sem tabela" (gera arquivo enganoso).
   Seguir as **três regras** do harness: mudar o comportamento, compilar sob
   `-warnaserror` e **âncora única** (rodar o preflight antes).
2. **Testes que faltam** para os mutantes acima — em especial o do **formato**
   (`StyleIndex` 2/3/4/5 e o `NumberingFormat` correspondente, lido **do arquivo
   gravado**, como os outros já fazem). Onde o mutante sobreviver, decidir entre
   reforçar o teste ou **reescrever o mutante**, e dizer qual dos dois foi — a
   revisão da S21 mostrou que os dois casos são indistinguíveis sem essa nota.
3. **Evidência em `artifacts/analysis/s22/`**: um teste que exporte o
   `real-03-excel.pdf` (13×4) e o fixture de 40 linhas e **grave os `.xlsx`** no
   diretório de artefatos, mais um `export.txt` com o resumo por arquivo (folhas,
   linhas, tipos por coluna) — no formato do `artifacts/analysis/s21/export.txt`.
4. **`MAPA_ESTADO.md`**: escrever a seção da S22 (e conferir se a referência `§29`
   é o número certo depois de escrevê-la). Se a seção da S23 não for escrita nesta
   janela, remover a referência a ela em vez de deixá-la apontando para o vazio.

## Definição de pronto

- [x] `artifacts/mut/run.sh s22` roda até o fim e **todo mutante morre**, com
      `RESTAURACAO: identica (nenhum byte mudou)` e a suíte final verde.
- [x] O formato numérico (moeda/percentual/data) tem teste que o afirma **no
      arquivo gravado**, e o mutante que troca o formato é pego por ele.
- [x] `artifacts/analysis/s22/` existe, com os XLSX e um `export.txt`.
- [x] `MAPA_ESTADO.md` sem referência a seção inexistente.
- [x] Build `-warnaserror` 0/0 e suíte completa verde.

## Resultado (2026-09-18)

**Build** `-c Release -warnaserror` **0 avisos / 0 erros** · **suíte 1297
aprovados, 0 falhas** (1291 antes; +6 desta sessão: 5 de formato + 1 de
evidência) · filtro `FullyQualifiedName~S22` **21 aprovados** (15 antes).
**Nenhum arquivo C# de produção mudou** — o diff só acrescenta dois arquivos de
teste.

### Mutação — 10 mutantes, 10 mortos (`artifacts/mut/run-s22.log`)

| id | mutação | pego por |
|---|---|---|
| Q01 | `style = 3` → `2`: a moeda vira número puro | `Moeda_TemFormatoDeMoedaEOSimboloNoCodigo` |
| Q02 | tira o `ApplyNumberFormat` da moeda | `Moeda_TemFormatoDeMoedaEOSimboloNoCodigo` |
| Q03 | a data aponta para o formato de número (164) | `Data_TemFormatoDeDataENaoDeNumero` |
| Q04 | tira o `R$` do `FormatCode` | `Moeda_TemFormatoDeMoedaEOSimboloNoCodigo` |
| Q05 | desliga o negrito do cabeçalho | 3 testes, um deles o novo `Cabecalho_Usa…` |
| Q06 | mescla só quando há 2+ regiões | `MesclagemVertical_VaiParaAPlanilha` |
| Q07 | devolve sucesso no caminho "sem tabela" | `PDFSemTabela_EmiteAvisoESemArquivo` |
| Q08 | desliga `MergeContinuations` | `TabelaLongaComQuebraDePagina_…` |
| Q09 | inverte a precedência moeda × percentual | 5 testes |
| Q10 | desliga a guarda de célula vazia do cabeçalho | 16 testes |

`RESTAURACAO: identica (nenhum byte mudou)` — os dois md5 conferidos
(`ExcelExporter.cs` `78a01652…`, `TableConverter.cs` `da2571d1…`), e o harness
fecha com `build --no-incremental` + suíte completa.

**Nenhum mutante precisou ser reescrito** — o caminho alternativo que a tarefa 2
previa não foi usado. Os quatro do formato morreram todos pelos **testes novos**,
que é exatamente o que a R1 dizia estar faltando. E o relatório nomeia **qual**
teste pegou cada um: sem essa coluna, "pego por 16 testes" (Q10) e "pego pelo
teste do formato" (Q01) seriam indistinguíveis, e o Q10 poderia estar morrendo de
vacuidade por um vizinho.

### Evidência — `artifacts/analysis/s22/` (gitignored, de propósito)

```
### real-03-excel.pdf -> real-03-excel.xlsx (2578 bytes)
   folhas=1 tabelas=1
   folha 'Tabela1' linhas=13 estilosUsados=[1,2]
   cabecalho: Item | Descricao | Qtd | Preco

### tabela-40-linhas (fixture) -> tabela-40-linhas.xlsx (3292 bytes)
   folhas=1 tabelas=1
   folha 'Tabela1' linhas=41 estilosUsados=[1,2,3,5]
   cabecalho: Item | Qtd | Preco | Data
```

O `[1,2,3,5]` é o retrato do que a R1 apontava: o estilo **3** (moeda) existe no
arquivo e, antes desta sessão, **nenhum teste o afirmava**. O `real-03-excel.pdf`
entra pelo caminho de produção inteiro (`PdfAnalyzer` → `LayoutEngine` →
`ExcelExporter`), não por uma tabela montada à mão.

**`MAPA_ESTADO.md`** ganhou a seção **§29** (S22) — que é o número que a linha
159 já citava, então a referência deixou de apontar para o vazio. A S23 continua
sem seção, mas **também sem referência**: nada a remover.

### Armadilha medida nesta janela

O `S22EvidenciaTests` casa o filtro `FullyQualifiedName~S22`, então **cada
mutante regrava** `artifacts/analysis/s22/` com a saída mutada — medido: com o
Q01 aplicado o `export.txt` passou a mostrar `estilosUsados=[1,2,5]` e **3227**
bytes. Não é contaminação: o passo final do harness roda a suíte **completa**
depois de restaurar, e a evidência que fica no disco é a do código original —
conferido depois (`2578` / `3292` e `[1,2,3,5]`). A lição é geral: **um teste que
escreve artefato é reescrito por todo mutante que o filtro alcança**, e quem lê o
diretório antes do fim do harness lê a saída do último mutante.

## Não fazer

- **Não** mexer no `TableConverter` para inferir por **célula**: a inferência por
  coluna é decisão consciente e documentada (R6 da revisão).
- **Não** mexer no `LayoutEngine`/`TableDetector`: os buracos de detecção
  (`hard-06`, cabeçalho do `real-01`) são da S21 e da S22, não desta.
- **Não** "consertar" a contagem de testes de novo no arquivo da S22 — a revisão
  já corrigiu 16 → 15.
- **Não** tentar fechar a S23 aqui: ela tem os mesmos dois buracos e merece a
  própria revisão.

## Escopo de verificação

Nenhum arquivo C# de produção muda; os testes podem ganhar asserções novas (é o
objetivo). Build e suíte rodam no fim. A prova é o log de mutação — é ele que esta
sessão existe para produzir.

## Commit

`S22a: mutacao e evidencia da S22 (formato numerico sem teste)`
