# S26b — a cópia editável é oferecida na **abertura** (extensão, 2026-09-21)

**Por que existe.** A S26 achou o defeito no laudo real do usuário: o arquivo tem
objetos comprimidos (`/ObjStm`), o gravador incremental da S12 **recusa** gravar
esses arquivos, e a recusa só aparecia no `Ctrl+S` — **depois** de o usuário
editar e inserir texto. O marcador está no arquivo desde o primeiro byte: a
informação existia na abertura e não chegava à tela. Ficou registrado que "o app
já embarca o qpdf e já tem `QpdfTool`; a decodificação podia ser oferecida pela
janela". É o que esta janela faz.

## O que foi entregue

1. **`SuporteDeGravacao`** (`src/PDFStudio.Core/Editing/`): a **medida única** de
   "o gravador aceita este PDF?" — motivo com nome (`RecusaDeGravacao`), rótulo
   curto, a mensagem que a recusa lança e a explicação da oferta. O
   `IncrementalPatchWriter` passou a **delegar** (`RejectUnsupportedFeatures`
   chama `Avaliar` e lança a mensagem dele) e a abertura consulta a **mesma**
   medida: duas listas de marcadores divergiriam no primeiro marcador novo, com a
   tela prometendo um Salvar que o writer recusa. Um teste de **invariante de
   fonte** prende isso (os marcadores existem em um arquivo só).
   *Medido:* `--object-streams=disable` resolve **três** recusas — `/ObjStm`,
   xref stream e `/Linearized`. Criptografado (fluxo de senha da S25) e assinado
   (decisão do usuário) ficam de fora **de propósito**.
2. **`EditableCopyPreparer` + `IEditableCopyTool`**: chama o qpdf para um arquivo
   **novo** ao lado do original — **nunca sobrescreve** (sufixo numerado), com o
   temporário da sessão como segunda tentativa quando a pasta não aceita escrita
   — e **reconfere o resultado** com a mesma medida. "O qpdf saiu com zero" não
   prova que a cópia ficou gravável, e uma cópia-isca faria o usuário editar para
   descobrir a recusa no fim. A costura com o qpdf é **estreita** de propósito:
   `IQpdfTool` é a interface do merge/split/páginas e um membro novo lá obrigaria
   os falsos de S16a/S17 a mudar sem necessidade.
3. **`MainViewModel.OferecerCopiaEditavelAsync`**: mede **antes** de abrir, pergunta
   (o texto vem do motor) e o aviso é propriedade do **documento** — sobrevive ao
   próximo `BuildStatus`, que roda no zoom, na rolagem e no fim da classificação.
   "Sim" prepara a cópia e abre **ela**; "Não" abre o original e a barra passa a
   dizer que o Salvar vai recusar; falha no preparo **nunca** impede a abertura
   (a recusa do Salvar continua sendo a rede embaixo, e a mensagem dela agora
   aponta o caminho de dentro do app).

## Verificação (números medidos)

| Prova | Medida |
|---|---|
| Suíte completa / build | **1452/1452** (22 novos), build 0/0 |
| Leg de mutação (novo caso `s26b`) | âncoras `S01..S10`, filtro com **33 testes** (`S26bSuporteDeGravacaoTests` + `S26bCopiaEditavelTests` + `IncrementalPatchWriterTests`) — **10/10 mortas**, restauração idêntica, build final `--no-incremental` 0 erros + suíte completa no fim do run |
| Evidência de janela (app **instalado**, laudo real, resposta "Sim") | diálogo `#32770` modal com o texto do motor; nasce `laudo-objstm-editavel.pdf` (**474 456** bytes); a barra diz "copia editavel: … o original nao foi alterado"; a cópia perde `/ObjStm` **e** xref stream; original com **mesmo sha256** |
| Evidência de janela (resposta "Não") | **nenhuma** cópia criada; o original abre; a barra diz "salvar indisponivel: objetos comprimidos (/ObjStm) — abra o arquivo de novo para preparar a copia editavel" |
| Fluxo completo **na cópia que o próprio app preparou** | editar + inserir + salvar com **ERROS 0** e zero `Fatal`: **474 456 → 574 089** bytes |
| Conferência com o `pdfium.dll` embarcado | "LAUDO REVISADO 2026" = **1**, "BLOCO NOVO 456" = **1**, "LAUDO CARACTERIZADOR" = **0**; zona do bloco: **100% branca → 95,68%**; **5612 pixels diferentes, todos nas duas regiões editadas, 0 fora** |
| O qpdf é neutro em pixels | cópia preparada vs original: **0 pixels diferentes**, mesma tinta (188 003 px) |

Ferramentas: `artifacts/uia_evidencia_s26b.ps1` (a oferta, nas duas respostas),
`artifacts/uia_evidencia_fluxo_laudo.ps1` (o fluxo completo, apontado para a
cópia preparada) e `tools/pdfium-probe.py` (conferência do arquivo gravado).
`artifacts/` não é versionado; o que a casa versiona é o **resultado**, que está
nesta tabela.

## Pendências

- Quem responde "Não" e volta a editar **na mesma sessão** só descobre a recusa no
  Salvar (a oferta não é refeita); abrir de novo oferece. É consequência de o aviso
  ser por documento — deliberado, mas anotado.
- O caminho "PDF em pasta somente-leitura" cai no temporário da sessão por
  **segunda tentativa do qpdf**, não por pré-checagem de permissão: o teste de
  unidade não monta pasta somente-leitura, então esse ramo é medido só pelo
  código (nota no `apply.py`).
- A fiação na tela (`MainViewModel`) não tem teste unitário: o projeto de teste
  não referencia `PDFStudio.App` (mesmo recorte da S20b). Quem prova é a
  evidência de janela.

## Lição (a que custou tempo nesta janela)

**A UIA não vê este diálogo.** `AutomationElement.RootElement.FindAll(Children,
pid)` devolveu **zero** janelas `#32770` enquanto o `EnumWindows` passivo mostrava
o diálogo modal, visível, habilitado, com a janela principal **desabilitada**
atrás dele — e o log do app mostrava a cópia sendo preparada, ou seja, a resposta
chegou ao `MessageBox` por outro caminho. Detecção **e** clique passaram a ser de
Win32 (`EnumWindows`/`EnumChildWindows` + `BM_CLICK`): além de enxergarem, não
dependem de o provedor de acessibilidade responder. E o rótulo tem acento
(`&Não`): comparar com `"Nao"` custou uma rodada.
