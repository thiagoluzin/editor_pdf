# Revisão S12 — Incremental Patch Writer

> Relatório de entrega (contrato §78 / §9). Sessão conduzida em gauntlet
> completo: PLAN → IMPLEMENT → BUILD → STATIC → UNIT → INTEGRATION →
> REAL DOCUMENT → VISUAL → BREAK → FIX → REGRESSION.

## FEATURE

Gravar a edição de texto no PDF **sem reescrever o arquivo**: incremental
update que copia o original byte a byte, anexa as novas definições dos content
streams editados e um novo `xref`/`trailer` com `/Prev`, gravando atomicamente.
É o que garante a regra de ouro do contrato (§2): o que não foi editado
permanece byte-identico.

## IMPLEMENTED

- `IncrementalPatchWriter : IPatchWriter` — implementação real de
  `Apply(sourcePath, outputPath, IReadOnlyList<TextEditPlan> plans)`.
- Agrupamento de planos por content stream (número do objeto); várias edições
  no mesmo stream viram **uma** nova definição (armadilha 7).
- Decodificação do stream original (`/FlateDecode` via `ZLibStream`; sem
  filtro também) e substituição do intervalo `OperatorRange` por
  `<encoded> Tj\n` (Literal: `(...)`, HexString: `<...>`).
- **Reuso do número do objeto** nas definições novas — a página, o `/Pages/Kids`
  e o `/Catalog` ficam byte-identicos (não há cascata de redefinição).
- `/Length` correto; xref de 20 bytes/entrada (tolerante a 19 ou 20);
  `/Size`, `/Root`, `/ID` preservados; `/Prev` = `startxref` anterior.
- Recusa (`NotSupportedException`, mensagem clara, sem gravar): `/Encrypt`,
  `/Sig`, `/Linearized`, `/ObjStm`, xref stream (`/Type /XRef`).
- Escrita atômica: `.tmp` + `File.Replace`/`File.Move`.

## FILES CREATED

- `src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs` — implementação.

## FILES MODIFIED

- `src/PDFStudio.Core/Editing/ITextEngine.cs` — `IPatchWriter.Apply` agora
  recebe `sourcePath`/`outputPath`/`plans` (lista) em vez do stub de um plano.
- `src/PDFStudio.Core/Editing/TextEngine.cs` — `NotImplementedPatchWriter.Apply`
  adequado à nova assinatura (ainda lança `NotImplementedException` apontando
  S12; mantido como marcador histórico de que a S11 só planeja).
- `tests/unit/PDFStudio.Tests.Unit/Editing/TextEngineTests.cs` — ajuste da
  chamada do stub para a nova assinatura.
- `tests/unit/PDFStudio.Tests.Unit/Editing/IncrementalPatchWriterTests.cs` —
  suíte S12 (11 testes).
- `MAPA_ESTADO.md` (§12), `SESSOES/INDICE.md` (S12 → `[x]`).

## DEPENDENCIES

- `UglyToad.PdfPig` (leitura/novo texto nos testes) e `PDFStudio.Rendering`
  (`PdfiumDocumentService`, leitura/render do salvo) — já presentes.
- `System.IO.Compression.ZLibStream` (inflate do `/FlateDecode`) — BCL.

## TESTS CREATED

11 em `IncrementalPatchWriterTests.cs`:

| Teste | Quebra |
| --- | --- |
| `EdicaoSimples_TrocaTextoEDeixaPrefixoOriginalByteIdentico` | troca + prefixo byte-identico + PdfPig |
| `TresSavesEncadeados_Funcionam_EGuardamPrefixoOriginal` | 3 incrementais encadeados |
| `DuasEdicoes_MesmoContentStream_CombinadasEmUmStream` | 2 edições → 1 stream |
| `FeaturesForaDoMVP_SaoRecusadasComErroClaro` (Theory) | `/Encrypt`,`/Sig`,`/Linearized`,`/ObjStm`,`/XRef` |
| `DocumentoReal_EdicaoNativaTopLevel_PdfPigEPdfiumLeem` | ponta a ponta no corpus: PdfPig **e** PDFium |
| `Break_PaginaInexistente_RecusaSemGravar` | entrada inválida |
| `Break_OperatorRangeForaDoStream_RecusaSemGravar` | `OperatorRange` fora do stream |

## PASSED

11/11 S12; **327/327** no total (318 herdados + 11 novos). Build `-warnaserror`
**0 Aviso(s) 0 Erro(s)**.

## FAILED

0.

## REAL PDFs TESTED

- Corpus completo (`tests/corpus/pdf/*.pdf`): a S12 varre e edita o primeiro
  arquivo compatível (xref tradicional, objeto Native top-level). O PDF do Word
  cai em `/ObjStm` e é **recusado corretamente** (MVP fora de escopo — reabertura
  via qpdf fica na S16); a suíte pega um arquivo tradicional e edita ponta a
  ponta, confirmando leitura pelos dois motores.

## KNOWN LIMITATIONS

- `/ObjStm` e xref stream: recusados (corpus do Word). S16 reabre com qpdf.
- Assinatura: recusada com erro; o "avisar e confirmar" na UI é S15.
- Criptografia: recusada.
- Form XObject aninhado (`p0/c0/Fm1`): fora do MVP (S14).
- Save/Save As na UI ainda não conectado ao writer (micro-passo S12b).

## REGRESSIONS FOUND

Nenhuma.

## FIXED (defeitos encontrados e corrigidos DURANTE o gauntlet S12)

1. **`ParseXrefSection` começava no `xref` e não no cabeçalho de subseção.**
   O offset do `startxref` aponta para a palavra `xref`; o parser lia `x` como
   dígito e não montava o mapa de objetos → "Nao foi possivel construir o
   mapa". Corrigido pulando a palavra `xref`.
2. **Mapa de objetos apontava para a seção mais ANTIGA em saves encadeados.**
   Seguia `/Prev` sobrescrevendo por último, então o offset do content stream
   era o original e não o redefinido. Corrigido para registrar só se ausente
   (a seção mais recente, lida primeiro, prevalece).
3. **`ReadRootAndInfo` buscava o `trailer` ANTES do xref** (`FindLastTokenBefore`)
   — onde ele não está — e quebrava com índice negativo. Corrigido para
   `FindTokenAfter`.
4. **`objectMap.Keys.Count`** não existe em `IEnumerable` → CS0019. Corrigido
   para `objectMap.Count`.
5. **`TextEditPlan.OperatorRange`** não existe (é `State.OperatorRange`) →
   CS1061. Corrigido.
6. **`StringBuilder.Append(byte[])`** não existe → operando vazio. Corrigido
   para anexar byte a byte.

## PERFORMANCE

Append puro (cópia O(n) + parse do xref). Nenhuma reescrita do corpo. Para um
PDF de algumas dezenas de KB o save é sub-milissegundo em teste.

## MEMORY

A técnica "reusar o número do objeto no incremental update" (em vez de criar
objeto novo e reescrever `/Pages/Kids`) é a decisão central que manteve o
prefixo byte-identico e evitou a cascata de redefinição — vale registrar como
padrão para S16/S24/S25.

## NEXT STEP

Conectar `Save`/`Save As` da UI ao `IncrementalPatchWriter` (S12b) e seguir para
**S13 — Reflow**.

---

## §9 — itens exigidos pelo contrato

1. **O que foi feito:** `IncrementalPatchWriter` grava o `TextEditPlan` por
   incremental update (copia + append + xref/trailer novos, atômico), preservando
   byte-identidade do não editado e recusando `/Encrypt`, `/Sig`, `/Linearized`,
   `/ObjStm` e xref stream.
2. **Arquivos:** criados/modificados listados em FILES CREATED / MODIFIED.
3. **Decisões:** reuso do número do objeto (página/`/Pages`/`/Catalog`
   byte-identicos); `/Length` correto; xref tolerante a 19/20 bytes; escrita
   atômica `.tmp`+replace.
4. **Riscos:** MVP não mexe em `/ObjStm`/xref stream/cripto/assinatura (recusados);
   Form XObject aninhado fora de escopo; Save na UI ainda não conectado.
5. **Pendências:** conectar Save na UI (S12b); `/ObjStm`/cripto/assinatura em
   S16/S15/S25.
