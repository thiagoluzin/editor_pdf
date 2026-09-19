# S27 — Triagem da recomendação de OCR com slot Jev (System One)

> **Estado:** entregue (2026-09-19). 24 testes novos, suíte completa
> **1381/1381** verde, build Release 0/0, guardião do contrato §5 verde.
> **Reconciliado pela S27a (2026-09-19, R1 da revisão):** a seção "Contrato do
> serviço" descrevia uma API que **não** foi a entregue (`RecomendarOcrAsync`/
> `RecomendacaoOcr`, corte em 0,5) — corrigida abaixo, no lugar. A S27a
> entregou também o **transporte de produção** (subprocesso com kill de
> árvore, dreno de stderr e recusa explícita de exit ≠ 0) com 5 testes de
> PowerShell real; suíte **1386/1386**, leg `s27a` **13/13 PEGA**.

## Por que esta sessão existe

O `herdr-jev` (Flávio Martil) demonstra o padrão **System One** da TypeSafe
(Jev): decisões estruturadas type-safe com probabilidade calibrada — o modelo
**não gera texto** e não vê o documento, só responde perguntas de decisão
sobre *features* numéricas (~70–500 ms). A classificação de página da S08
(`PageClassifier`) é heurística medida (cobertura de tinta, contagem de
blocos) e hoje a barra de status anuncia "OCR recomendado (confiança 100%)"
— um número que heurística não tem como calibrar. A S27 cria o **slot** para
um decisor probabilístico real, **opcional** e sem custo quando ausente.

## A decisão de arquitetura: subprocesso, não HTTP

O guardião do projeto (`ContractSemRedeTests`, contrato §5) proíbe API de
rede em `src/` — e estava **certo** da primeira tentativa (um cliente HTTP
injetável). O padrão que a casa já validou é o qpdf da S16: **o limite da
rede vive fora do processo do app**.

- `PageTriageService` (Analysis) monta o payload JSON com as features da
  página e fala com um **adaptador externo** por stdin/stdout
  (`JevOptions.Comando`, Timeout 1,5 s — o post declara 70–500 ms).
- O adaptador real é `tools/jev-triage.ps1` — o único lugar onde HTTP
  existe (`https://api.typesafe.ai/v1/systemone`, `jev-latest`, Bearer
  `TYPESAFE_API_KEY`, contrato copiado do cliente `src/triage/client.ts`
  do herdr-jev). Qualquer falha → stderr + exit ≠ 0.
- Configuração por variável `PDFSTUDIO_JEV_TOOL` (ex.:
  `pwsh -NoProfile -File "C:\caminho\jev-triage.ps1"`). **Sem a variável o
  comportamento é idêntico ao de hoje**: heurística decide sozinha, zero
  processo filho, zero rede.

## Contrato do serviço (`IPageTriageService`)

**[Corrigido na S27a — R1 da revisão. O texto original descrevia
`RecomendarOcrAsync`/`RecomendacaoOcr` e "ambígua < 0,5" — API e limiar que
não foram os entregues; quem ligar o lote à frente deve escrever contra o
contrato real, abaixo.]**

`DecidirAsync(PageClassification, CancellationToken)` devolve um
`PageTriageDecision` tipado: `{ PageIndex, Kind, RequiresOcr, Confidence,
Reason, Source ("heuristica" | "jev"), JevConsultado }`. Roteamento: página
**ambígua** segundo a semântica da S08 — faixas por tipo (`Ambigua`):
Scanned com confiança em [0,70; 0,95), Digital < 0,95, e sempre Mixed/Unknown;
página confiante → heurística direta (economia de rede/latência, mesma
disciplina do fallback local do herdr-jev). **Nunca lança** por falha do
adaptador: degrada para a heurística com `Source = "heuristica"`,
`JevConsultado = true` e o **motivo em texto corrido** no `Reason` ("Jev
excedeu N ms", "Jev indisponível (…)") — não existem códigos
`jev-indisponivel`/`jev-timeout`. O payload carrega só features numéricas
medidas (`kind`, `image_coverage`, blocos visíveis/invisíveis, `image_count`,
`vector_paths`, `form_widgets`, confiança e veredito da heurística) —
**nenhum conteúdo do documento**.

Fiação: `MainViewModel` despacha a triagem da página corrente
(`UpdateCurrentPageClassification`) e reflete a recomendação na barra de
status; `CloseViewer` cancela a triagem em voo (junto com a classificação).
DI em `App.xaml.cs` (`JevOptions.DoAmbiente()`).

## Verificação

- 24 testes novos (`S27TriagemTests`), todos sem rede: transporte injetado
  como `Func<string, CancellationToken, Task<string>>` — payload montado
  (features, cultura invariante), parsing do envelope de answers, fallback em
  cada modo de falha, roteamento ambíguo/confiante e cancelamento cooperativo
  (o `OCE` do chamador **atravessa** o catch genérico — pego pelo teste, não
  pela sorte).
- Suíte completa 1381/1381 (1357 + 24), guardião §5 verde.
- Build Release 0/0.
- **S27a:** +5 testes de transporte **real** (PowerShell como adaptador:
  stdin→stdout, payload íntegro, exit ≠ 0, teto matando o filho com neto
  órfão como controle) e leg de mutação `s27a` — **13/13 PEGA**; suíte
  **1386/1386**. O transporte de produção que a S27 deixou sem teste agora é
  código exercitado (R2 da revisão resolvida); ver `S27a_Triagem_Transporte.md`.

## O que a S27 **não** faz (intencional)

- Não consulta a API real (precisa de `TYPESAFE_API_KEY`; o adaptador está
  pronto para o teste de mão).
- Não estende a triagem ao lote (S17) nem à sugestão de perfil da S18 — os
  dois próximos encaixes naturais do mesmo serviço.
- Não troca a mensagem da barra de status quando a origem é heurística —
  o texto atual permanece para não perturbar a evidência da S08/S20b.
