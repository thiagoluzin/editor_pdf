# S27 — Triagem da recomendação de OCR com slot Jev (System One)

> **Estado:** entregue (2026-09-19). 24 testes novos, suíte completa
> **1381/1381** verde, build Release 0/0, guardião do contrato §5 verde.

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

`RecomendarOcrAsync(PageClassification)` devolve um `RecomendacaoOcr` tipado:
`{ RecomendaOcr, Confianca (0..1), Origem = Heuristica | Jev, Motivo }`.
Roteamento: página **ambígua** (confiança heurística < 0,5) e Jev ativo →
consulta; página confiante → heurística direta (economia de rede/latência,
mesma disciplina do fallback local do herdr-jev). **Nunca lança**: qualquer
falha do subprocesso degrada para a heurística com o motivo registrado
(`jev-indisponivel`, `jev-timeout`, etc.). O payload carrega só features
numéricas (largura/altura, contagem de blocos, cobertura, temTexto) —
**nenhum conteúdo do documento**.

Fiação: `MainViewModel` despacha a triagem da página corrente
(`UpdateCurrentPageClassification`) e reflete a recomendação na barra de
status; `CloseViewer` cancela a triagem em voo (junto com a classificação).
DI em `App.xaml.cs` (`JevOptions.DoAmbiente()`).

## Verificação

- 24 testes novos (`S27TriagemTests`), todos sem rede: transporte injetado
  como `Func<string,string>` — payload montado (features, cultura invariante,
  enriquecimento), parsing do envelope de answers, fallback em cada modo de
  falha (sem comando, exit ≠ 0, stdout vazio, JSON inválido, timeout),
  roteamento ambíguo/confiante e cancelamento cooperativo (o `OCE` do
  chamador **atravessa** o catch genérico — pego pelo teste, não pela sorte).
- Suíte completa 1381/1381 (1357 + 24), guardião §5 verde.
- Build Release 0/0.

## O que a S27 **não** faz (intencional)

- Não consulta a API real (precisa de `TYPESAFE_API_KEY`; o adaptador está
  pronto para o teste de mão).
- Não estende a triagem ao lote (S17) nem à sugestão de perfil da S18 — os
  dois próximos encaixes naturais do mesmo serviço.
- Não troca a mensagem da barra de status quando a origem é heurística —
  o texto atual permanece para não perturbar a evidência da S08/S20b.
