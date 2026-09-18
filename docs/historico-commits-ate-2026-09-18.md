# Histórico de commits — recuperado do reflog em 2026-09-18

O repositório teve `.git/objects` e `.git/refs` apagados em 2026-09-18
(por volta das 09:53). Os objetos voltaram parcialmente da lixeira do Windows,
mas 48 deles não voltaram — inclusive subárvores do HEAD, o que torna o
histórico antigo ilegível. Este arquivo preserva o **reflog**, que é a lista
dos 87 commits com autor, data e mensagem. A árvore de trabalho está íntegra
e foi recommitada como um novo repositório no mesmo dia.

```
0000000000000000000000000000000000000000 7e1f97d40bea8d9b5e57df4c43d85c47d65245a1 PDF Studio <local@pdfstudio> 1789387864 -0300	commit (initial): S01: ambiente .NET 10, repositorio e estrutura de pastas
7e1f97d40bea8d9b5e57df4c43d85c47d65245a1 4b90c8cadcde7e92299767077f7d2c34efac55e0 PDF Studio <local@pdfstudio> 1789389279 -0300	commit: S02: solution, projetos base, DI e logging
4b90c8cadcde7e92299767077f7d2c34efac55e0 ab2b70efcf8314e4a812bd8d745245cbfc32fe3e PDF Studio <local@pdfstudio> 1789390141 -0300	commit: S03: PDFium P/Invoke, render de pagina e smoke test
ab2b70efcf8314e4a812bd8d745245cbfc32fe3e e0213acbdcd1eef6f45d6a8caefd9af6a1d092eb PDF Studio <local@pdfstudio> 1789390253 -0300	commit: S01-S03: relatorio consolidado
e0213acbdcd1eef6f45d6a8caefd9af6a1d092eb 8890129cf5b1fa9e03a6225ea108ad003596bf87 thiagoluzin <thiagoluzin@gmail.com> 1789393812 -0300	commit: revisao S01-S03: helper env-win.sh, relatorio movido para docs/, limpeza de tools/
8890129cf5b1fa9e03a6225ea108ad003596bf87 ee27b94e0d7edf957707196edd8c965789d9b529 thiagoluzin <thiagoluzin@gmail.com> 1789394046 -0300	commit: auditoria de cobertura: S11b (estilo/insercao de texto), S14b (editor de imagens), S16a (Office->PDF)
ee27b94e0d7edf957707196edd8c965789d9b529 90f19e5d949dc51def43227bfc3efddf72866a2d PDF Studio <pdf@studio.local> 1789408527 -0300	commit: S04-S06: viewer shell, miniaturas, busca e selecao de texto
90f19e5d949dc51def43227bfc3efddf72866a2d a26748ff8de13b415ee5a7d491805697033cdcef thiagoluzin <thiagoluzin@gmail.com> 1789411943 -0300	commit: revisao S04-S06: veredito aprovado com ressalvas; S07 endurecida (Form XObject, Type3, CID, Tr 3/7)
a26748ff8de13b415ee5a7d491805697033cdcef 86e54eed65b956eb53bc0bc2d53e5c5c7f7f97b7 thiagoluzin <thiagoluzin@gmail.com> 1789412039 -0300	commit: endurece S11 e S12 (sessoes criticas) com armadilhas de edicao nativa e incremental update
86e54eed65b956eb53bc0bc2d53e5c5c7f7f97b7 fbfee73884ee4c4d7b79a5f95a4ee686af7ceb45 thiagoluzin <thiagoluzin@gmail.com> 1789415710 -0300	commit: parte 3: corpus sintetico dificil (hard-01..10) para destravar a S07
fbfee73884ee4c4d7b79a5f95a4ee686af7ceb45 980239b762335c6eb1be84c9bb89a6db7dbe0f22 thiagoluzin <thiagoluzin@gmail.com> 1789415829 -0300	commit: endurece S10 e S13 (sessoes criticas) com armadilhas de command stack/journal e reflow
980239b762335c6eb1be84c9bb89a6db7dbe0f22 ed09f9f1b0d9467457a133b8df9918b59a6a2dd9 thiagoluzin <thiagoluzin@gmail.com> 1789421783 -0300	commit: revisao parte 3: corrige texto invisivel no corpus (rg nao voltava para preto), da dente ao teste, remove achado falso sobre Form XObject, adiciona MAPA_ESTADO.md
ed09f9f1b0d9467457a133b8df9918b59a6a2dd9 6c54dc3e1a050842d4e056d1ea13e8b8c4174a1c thiagoluzin <thiagoluzin@gmail.com> 1789421944 -0300	commit: endurece S08, S09, S14, S15, S16, S17: armadilhas de classificacao (Tr 3), overlay (AABB rotacionado), fsType, conflito in-place x produtor, injecao de argumento no qpdf
6c54dc3e1a050842d4e056d1ea13e8b8c4174a1c 587f5f3806794ef0c6da81fb3b4a997f83950b0c thiagoluzin <thiagoluzin@gmail.com> 1789426234 -0300	commit: S07: PdfAnalyzer — modelo de objetos e extração
587f5f3806794ef0c6da81fb3b4a997f83950b0c 3c9811b3180717e10c323f3617d17bace615f7da thiagoluzin <thiagoluzin@gmail.com> 1789426373 -0300	commit (amend): S07: PdfAnalyzer — modelo de objetos e extração
3c9811b3180717e10c323f3617d17bace615f7da b5ac45f08aaba1831033ccab6a87a80d3632903a thiagoluzin <thiagoluzin@gmail.com> 1789430097 -0300	commit: revisão S07: REVISAO_S07.md (aprovada com ressalvas)
b5ac45f08aaba1831033ccab6a87a80d3632903a 5727f5e52152989f2ce6eac8779c5b11501f331d thiagoluzin <thiagoluzin@gmail.com> 1789430112 -0300	commit: S08: classificação de página e diagnóstico
5727f5e52152989f2ce6eac8779c5b11501f331d 5daffffc8760b554d6f58d8643dff9db4854ae22 thiagoluzin <thiagoluzin@gmail.com> 1789430348 -0300	commit: revisão S08: REVISAO_S08.md (aprovada com ressalvas)
5daffffc8760b554d6f58d8643dff9db4854ae22 3b7bd2c6f946b40bfb2df6ccafe84292d4873a74 thiagoluzin <thiagoluzin@gmail.com> 1789430624 -0300	commit: prepara S09: medição da caixa de texto e mapeamento de EditCapability
3b7bd2c6f946b40bfb2df6ccafe84292d4873a74 f7c049b620da43bef5642e253f4c9342d205722a thiagoluzin <thiagoluzin@gmail.com> 1789438659 -0300	commit: S09: overlay de objetos e inspetor de propriedades
f7c049b620da43bef5642e253f4c9342d205722a 300f064bd56679f52959235bc149f50c874dbe96 thiagoluzin <thiagoluzin@gmail.com> 1789442774 -0300	commit: corpus real (Word/Excel/Chromium) + 2 defeitos que so documento real expoe
300f064bd56679f52959235bc149f50c874dbe96 772370317606d9d02ccabf9b7d354e0b8d95a52e thiagoluzin <thiagoluzin@gmail.com> 1789443140 -0300	commit: revisao S09 (APROVADO COM RESSALVAS): confirma S09 + encontra 2 defeitos via documento real
772370317606d9d02ccabf9b7d354e0b8d95a52e dbf9a40b5ecd4effa965b5da69367d387068bc49 thiagoluzin <thiagoluzin@gmail.com> 1789460333 -0300	commit: S10: command stack, journal e workspace (273 testes, 0 falhas)
dbf9a40b5ecd4effa965b5da69367d387068bc49 11d180d551402272a95b0fb6e557e0e96f5ece62 thiagoluzin <thiagoluzin@gmail.com> 1789460472 -0300	commit: mapa: S10 entregue (273 testes, build 0/0); S11 e a proxima
11d180d551402272a95b0fb6e557e0e96f5ece62 1340cf799474a53a5e7bf6b75c31bfb25d9ff4fc thiagoluzin <thiagoluzin@gmail.com> 1789469399 -0300	commit: S11: TextEngine nível 1 — Native Edit
1340cf799474a53a5e7bf6b75c31bfb25d9ff4fc 8dda5ce19e32db5b80c16db280a3d869e19f72ed thiagoluzin <thiagoluzin@gmail.com> 1789469438 -0300	commit: mapa: S11 entregue (318 testes, build 0/0); S12 e a proxima
8dda5ce19e32db5b80c16db280a3d869e19f72ed 8b29f36ec58fa97eec1ce676635ce941a2b5ae16 thiagoluzin <thiagoluzin@gmail.com> 1789471535 -0300	commit: S12: Incremental Patch Writer (append + xref)
8b29f36ec58fa97eec1ce676635ce941a2b5ae16 4997d4b85f8160975f1e87b38c839a3c4c899b22 thiagoluzin <thiagoluzin@gmail.com> 1789472814 -0300	commit: S12b: conecta Save/Save As ao IncrementalPatchWriter
4997d4b85f8160975f1e87b38c839a3c4c899b22 be8e094a5c3696b7f4a4ff3e572ac8f33a42fb74 thiagoluzin <thiagoluzin@gmail.com> 1789475118 -0300	commit: docs S12b: relatorio, indice e mapa de estado (Save/Save As conectado)
be8e094a5c3696b7f4a4ff3e572ac8f33a42fb74 d7cf3ea9cdc9f14476c479556e8d6bb5fa274e4a thiagoluzin <thiagoluzin@gmail.com> 1789476191 -0300	commit: S13: LayoutEngine de reflow (quebra, CJK, piso de 80%, colisao) + emissao multilinha
d7cf3ea9cdc9f14476c479556e8d6bb5fa274e4a 80eae79c208247b219ef063f79c8f628d179d390 thiagoluzin <thiagoluzin@gmail.com> 1789476682 -0300	commit: S13: pixel diff (determinismo + reflow em documento real, resto < 0,5%)
80eae79c208247b219ef063f79c8f628d179d390 d22314d0550301542bf9c1693abc9160a0f25a6c thiagoluzin <thiagoluzin@gmail.com> 1789476814 -0300	commit: S13: selo 'Verificado: resto da pagina inalterado' apos salvar
d22314d0550301542bf9c1693abc9160a0f25a6c 18dc3e8d1b10cb3713891c2793b31739188cf628 thiagoluzin <thiagoluzin@gmail.com> 1789477019 -0300	commit: docs S13: relatorio, mapa de estado e indice (reflow + pixel diff entregues)
18dc3e8d1b10cb3713891c2793b31739188cf628 aa33165a942040a9f9874e5eb7cf6e1564163e67 thiagoluzin <thiagoluzin@gmail.com> 1789479013 -0300	commit: S14 (parte 1): IFontResolver com metricas medidas, cobertura por glifo, NFC e gate de fsType
aa33165a942040a9f9874e5eb7cf6e1564163e67 f7f9041fac763cdf627803fb6d6bf51419ad99b7 thiagoluzin <thiagoluzin@gmail.com> 1789479498 -0300	commit: docs S14: relatorio (parcial), BLOQUEIOS.md, mapa de estado e indice
f7f9041fac763cdf627803fb6d6bf51419ad99b7 86771baaed99011febf97aaaec88c05c1e4e2295 thiagoluzin <thiagoluzin@gmail.com> 1789482513 -0300	commit: S14 (parte 3): embutir a fonte nova (objetos novos + redefinicao de /Resources)
86771baaed99011febf97aaaec88c05c1e4e2295 595c97b322f512715a57fc02cdf96dc7736d3002 thiagoluzin <thiagoluzin@gmail.com> 1789490126 -0300	commit: S11b: estilo de texto (fonte/tamanho/cor) e insercao de texto novo
595c97b322f512715a57fc02cdf96dc7736d3002 7412601abf59a27321f3cf2c5de74cb337d516a5 thiagoluzin <thiagoluzin@gmail.com> 1789490491 -0300	commit: docs: corrigir contagem de sessoes (17 de 31) e itens obsoletos do mapa de estado
7412601abf59a27321f3cf2c5de74cb337d516a5 150c3833620e29e35b4f0fe2a75020eca307226d thiagoluzin <thiagoluzin@gmail.com> 1789501871 -0300	commit: S14b: editor de imagens — inserir, substituir, extrair, remover
150c3833620e29e35b4f0fe2a75020eca307226d bf72eb94bba88fce80b84eefedee137504481e23 thiagoluzin <thiagoluzin@gmail.com> 1789501974 -0300	commit (amend): S14b: editor de imagens — inserir, substituir, extrair, remover
bf72eb94bba88fce80b84eefedee137504481e23 9916e07b29f96ca5f06f0d67ff8ec32eb13cb8f2 thiagoluzin <thiagoluzin@gmail.com> 1789509145 -0300	commit: S11c: painel de estilo de texto editável (fonte, corpo, cor)
9916e07b29f96ca5f06f0d67ff8ec32eb13cb8f2 73234acb8e9c3d893e9d75c92574395a9c161985 thiagoluzin <thiagoluzin@gmail.com> 1789512860 -0300	commit: S11d: modo inserir texto novo (arrastar caixa e digitar)
73234acb8e9c3d893e9d75c92574395a9c161985 98a3de3f9dbf09162fe57d7e6e1623c93b591269 thiagoluzin <thiagoluzin@gmail.com> 1789517350 -0300	commit: S14c: imagem no overlay — selecionar, mover, redimensionar, excluir
98a3de3f9dbf09162fe57d7e6e1623c93b591269 257c3f945c246393d8121c1eb70c44a031c4e098 thiagoluzin <thiagoluzin@gmail.com> 1789517394 -0300	commit (amend): S14c: imagem no overlay — selecionar, mover, redimensionar, excluir
257c3f945c246393d8121c1eb70c44a031c4e098 9bf6b7e0798fc2925820da66c23242b2b11045a3 thiagoluzin <thiagoluzin@gmail.com> 1789525491 -0300	commit: S14d: trocar, inserir e extrair imagem pelos dialogos de arquivo
9bf6b7e0798fc2925820da66c23242b2b11045a3 71fc4d464f93723d46e8027ece19f4106b09c566 thiagoluzin <thiagoluzin@gmail.com> 1789548285 -0300	commit: S15: Page Manager — reordenar, girar, extrair, inserir
71fc4d464f93723d46e8027ece19f4106b09c566 326526edcc1d6ce5a804d160aebab192f01ce39e thiagoluzin <thiagoluzin@gmail.com> 1789578817 -0300	commit: S16: merge multi-formato com normalização e qpdf
326526edcc1d6ce5a804d160aebab192f01ce39e 12b0e1aca3415a39a26eb4c2b63b4677c04463da thiagoluzin <thiagoluzin@gmail.com> 1789585113 -0300	commit: S17 — Split (faixas/fixo/um-por-pagina/bookmark) + Criar PDF
12b0e1aca3415a39a26eb4c2b63b4677c04463da 574922357d029b538cd9c004b003ec1a3b3a9965 thiagoluzin <thiagoluzin@gmail.com> 1789590508 -0300	commit: S17 — endurecimento pos-entrega (gauntlet)
574922357d029b538cd9c004b003ec1a3b3a9965 bd9483a87c9000392d2c5c919985f2658c94328d thiagoluzin <thiagoluzin@gmail.com> 1789597225 -0300	commit: S18: pre-processamento de imagem (deskew, denoise, binarizacao)
bd9483a87c9000392d2c5c919985f2658c94328d d9bf63cdfc2ad0738bcc9f4e6645a9de66b70efd thiagoluzin <thiagoluzin@gmail.com> 1789598696 -0300	commit: S18: endurecimento pos-entrega (gauntlet)
d9bf63cdfc2ad0738bcc9f4e6645a9de66b70efd 5685b56398ef6575027be27839799030470b77c9 thiagoluzin <thiagoluzin@gmail.com> 1789599223 -0300	commit: PENDENCIAS: registra flakiness de DoD_1000Comandos_SemDegradacao
5685b56398ef6575027be27839799030470b77c9 1c8e2048836275057814e894f496cd0f9539f2ab thiagoluzin <thiagoluzin@gmail.com> 1789608616 -0300	commit: S19: RapidOCR local, camada pesquisavel e OCR em lote
1c8e2048836275057814e894f496cd0f9539f2ab 036cd79bc55740265602641de92ec3ad043856dc thiagoluzin <thiagoluzin@gmail.com> 1789608646 -0300	commit (amend): S19: RapidOCR local, camada pesquisavel e OCR em lote
036cd79bc55740265602641de92ec3ad043856dc a7d1c30e5d8f34af2c3a88cd8a8d4fac184dcf68 thiagoluzin <thiagoluzin@gmail.com> 1789618097 -0300	commit: S20: edicao de pagina escaneada com reconstrucao de regiao
a7d1c30e5d8f34af2c3a88cd8a8d4fac184dcf68 89c9090aae3a4627bdcd67f46d020fc67fb6ac78 thiagoluzin <thiagoluzin@gmail.com> 1789618211 -0300	commit (amend): S20: edicao de escaneado com reconstrucao de regiao
89c9090aae3a4627bdcd67f46d020fc67fb6ac78 78e3e4ccb0d35158402716257bc1e01a78826111 thiagoluzin <thiagoluzin@gmail.com> 1789637486 -0300	commit: docs S20: revisao (aprovada com ressalvas) — /Rotate grava imagem girada
78e3e4ccb0d35158402716257bc1e01a78826111 1b61ecd86f82e4518f42e0b2dbcd6432e056bb00 thiagoluzin <thiagoluzin@gmail.com> 1789645544 -0300	commit: S20a: correcao da revisao S20 — pagina com /Rotate recusada pelo planejador
1b61ecd86f82e4518f42e0b2dbcd6432e056bb00 baa1c20c3a873c030923a92c74468d921331585e thiagoluzin <thiagoluzin@gmail.com> 1789653808 -0300	commit: S21: Layout Engine e exportação DOCX
baa1c20c3a873c030923a92c74468d921331585e bbc794ef6d17f3899208f627b2e33828248c6b92 thiagoluzin <thiagoluzin@gmail.com> 1789654424 -0300	commit: docs: revisao geral — estado medido, divida de revisao e plano de continuacao
bbc794ef6d17f3899208f627b2e33828248c6b92 bd191fc8300c6af8520139fe75f882663f515e7b thiagoluzin <thiagoluzin@gmail.com> 1789654715 -0300	commit: docs S19: revisao (aprovado com ressalvas) — sem documento real e sem evidencia visual
bd191fc8300c6af8520139fe75f882663f515e7b f6d3b8ad54d55b9f848c5247415ee53212a9456d thiagoluzin <thiagoluzin@gmail.com> 1789660706 -0300	commit: S19a: correcoes da revisao S19 — guarda de rede e bloqueio do R1
f6d3b8ad54d55b9f848c5247415ee53212a9456d ac6427762a9371eb658e2dc90e4b4fc538a95c04 thiagoluzin <thiagoluzin@gmail.com> 1789662514 -0300	commit: S22: tabelas (consome S21) e exportação XLSX
ac6427762a9371eb658e2dc90e4b4fc538a95c04 e13c9465e7a7cafc78e236a00d63acff03d024b4 thiagoluzin <thiagoluzin@gmail.com> 1789665217 -0300	commit: S23: exportação PPTX (editável e fidelidade)
e13c9465e7a7cafc78e236a00d63acff03d024b4 3e8ea010708f89ee4995e301373601be0406b9fb thiagoluzin <thiagoluzin@gmail.com> 1789665829 -0300	commit: S24: analise e reamostragem de compressao (camada de decisao)
3e8ea010708f89ee4995e301373601be0406b9fb f5b3a410c8bb038b7d590e08cc6b1cbcc07840cb thiagoluzin <thiagoluzin@gmail.com> 1789666826 -0300	commit: S24: leitura de pixels do PDF (pre-requisito da reamostragem)
f5b3a410c8bb038b7d590e08cc6b1cbcc07840cb 4a4a347a080b34e613de6bcbf058f0a6d7adecfa thiagoluzin <thiagoluzin@gmail.com> 1789669826 -0300	commit: S24: pipeline que prepara a reamostragem (pre-gravacao)
4a4a347a080b34e613de6bcbf058f0a6d7adecfa b97c171156f062b503240c6807181d7ee1693660 thiagoluzin <thiagoluzin@gmail.com> 1789681282 -0300	commit: S24: a gravacao da compressao e a compactacao que faz o arquivo encolher
b97c171156f062b503240c6807181d7ee1693660 e87dfcc5e4472922b28f56b8718429ecb2b05931 thiagoluzin <thiagoluzin@gmail.com> 1789682526 -0300	commit: S24: deduplicacao real (confirmacao por bytes + redirecionamento do Do)
e87dfcc5e4472922b28f56b8718429ecb2b05931 bd46d4e3d076d4cfde2f2366e70b0145635076da thiagoluzin <thiagoluzin@gmail.com> 1789682550 -0300	commit (amend): S24: deduplicacao real (confirmacao por bytes + redirecionamento do Do)
bd46d4e3d076d4cfde2f2366e70b0145635076da 2d1d1eeed5c5c4c354961306999081043750c355 thiagoluzin <thiagoluzin@gmail.com> 1789683478 -0300	commit: S24: fecha a fronteira da folga de 5% (teste que faltava)
2d1d1eeed5c5c4c354961306999081043750c355 8b853a1fb25955a092dcea9e996b2e8335a3fb49 thiagoluzin <thiagoluzin@gmail.com> 1789683592 -0300	commit: S24: fecha a sessao nos docs (34 de 36)
8b853a1fb25955a092dcea9e996b2e8335a3fb49 c87976952700b4fa9d0c7c56bc915043427f9f6c thiagoluzin <thiagoluzin@gmail.com> 1789684084 -0300	commit: S26 (1o corte): a engrenagem do lote — planejador e execucao
c87976952700b4fa9d0c7c56bc915043427f9f6c 9133a6be437ddb89a7d4b898741265926259384e thiagoluzin <thiagoluzin@gmail.com> 1789684340 -0300	commit: S26 (2o corte): empacotamento (publish, Inno Setup e PRIVACIDADE.md)
9133a6be437ddb89a7d4b898741265926259384e c8b0aff0e87906535a50004be8a0e20f3a811a6a thiagoluzin <thiagoluzin@gmail.com> 1789688238 -0300	commit: S26: operacao real no lote (100 PDFs do DoD) e mutacao 7/7
c8b0aff0e87906535a50004be8a0e20f3a811a6a 467f4bbb417b6e4482a3a34a7ce803c86fab53d2 thiagoluzin <thiagoluzin@gmail.com> 1789691622 -0300	commit: S25: senha, permissoes e tratamento de assinatura
467f4bbb417b6e4482a3a34a7ce803c86fab53d2 d2f77c4dfdb78397a843eb4f32e7e89441b1d4e5 thiagoluzin <thiagoluzin@gmail.com> 1789698180 -0300	commit: docs S20a: revisao (aprovado com ressalvas) — portao fecha o defeito, causa raiz segue viva no OCR
d2f77c4dfdb78397a843eb4f32e7e89441b1d4e5 7cff9c872a04712655f7a23b06bbca8b61d186c7 thiagoluzin <thiagoluzin@gmail.com> 1789699786 -0300	commit: S25 (UI): dialogo de senha, faixa de assinado e portao antes do Save
7cff9c872a04712655f7a23b06bbca8b61d186c7 f39e2600c3ef737f3a8cbbf96a48392dc979cc14 thiagoluzin <thiagoluzin@gmail.com> 1789702367 -0300	commit: S16a: conversor Office->PDF via LibreOffice headless com degradacao
f39e2600c3ef737f3a8cbbf96a48392dc979cc14 18e505b27e8177a2c4ad7fe7c15977192686fd70 thiagoluzin <thiagoluzin@gmail.com> 1789702484 -0300	commit (amend): S16a: conversor Office->PDF via LibreOffice headless com degradacao
18e505b27e8177a2c4ad7fe7c15977192686fd70 c932dea9acfe54edac2563811a81fe5bf8eefa21 thiagoluzin <thiagoluzin@gmail.com> 1789703180 -0300	commit: S26 (tela Lote): catalogo, validacao, pausa e a janela
c932dea9acfe54edac2563811a81fe5bf8eefa21 9894d4f12311b384a6f658b29c64a4ae755ffa12 thiagoluzin <thiagoluzin@gmail.com> 1789724074 -0300	commit: S24 (UI): dialogo de perfil, preview e relatorio medido
9894d4f12311b384a6f658b29c64a4ae755ffa12 b51d308c5e3d56288695ef2265ddf2a535f31f90 thiagoluzin <thiagoluzin@gmail.com> 1789724431 -0300	commit: docs S26: o bloqueio do instalador e um elo antes do ISCC
b51d308c5e3d56288695ef2265ddf2a535f31f90 9bc008146e7114cb7154b01850d8f9560d28f21f thiagoluzin <thiagoluzin@gmail.com> 1789724797 -0300	commit: docs: cache sem lock, OCR sem consumidor e o publish provado
9bc008146e7114cb7154b01850d8f9560d28f21f 242187d18d5a575da46206abcb4466c872613b53 thiagoluzin <thiagoluzin@gmail.com> 1789724837 -0300	commit: docs: o mecanismo do defeito do cache (MaxConcurrentRenders = 4, fire-and-forget)
242187d18d5a575da46206abcb4466c872613b53 f1c7e215f7a857b1d1bc3c971bd2d5c01c0ff70b thiagoluzin <thiagoluzin@gmail.com> 1789725772 -0300	commit: S05a: lock no PageBitmapCache (corrupcao de Dictionary por 4 renders)
f1c7e215f7a857b1d1bc3c971bd2d5c01c0ff70b da651744f6e9525468b7f4181617881cd0ec94ae thiagoluzin <thiagoluzin@gmail.com> 1789728885 -0300	commit: S26a: publish.ps1 100% ASCII (roda no PowerShell 5.1) e idempotente
da651744f6e9525468b7f4181617881cd0ec94ae cef8cdde2f6cd51a1562eab05158bfe4fb0f64e3 thiagoluzin <thiagoluzin@gmail.com> 1789729957 -0300	commit: docs S21: revisao APROVADO COM RESSALVAS (nenhum defeito de codigo)
cef8cdde2f6cd51a1562eab05158bfe4fb0f64e3 6c69f480e9181aa0db4e33c2dffbae1c90253dba thiagoluzin <thiagoluzin@gmail.com> 1789730247 -0300	commit: docs S22: revisao APROVADO COM RESSALVAS + sessao curta S22a
6c69f480e9181aa0db4e33c2dffbae1c90253dba 424f072e0c903beebc70cd4606dc38b1b5607c1a thiagoluzin <thiagoluzin@gmail.com> 1789730365 -0300	commit: docs S23: revisao APROVADO COM RESSALVAS + sessao curta S23a
424f072e0c903beebc70cd4606dc38b1b5607c1a ee358e6fd52f5feb1b75d5e15df1959efcb17076 thiagoluzin <thiagoluzin@gmail.com> 1789731449 -0300	commit: S22a: mutacao e evidencia da S22 (formato numerico sem teste)
ee358e6fd52f5feb1b75d5e15df1959efcb17076 7af6cbc4472fdee3986919c9460efbbd48b3262c thiagoluzin <thiagoluzin@gmail.com> 1789733067 -0300	commit: S23a: corpus, imagem real e evidencia da S23
7af6cbc4472fdee3986919c9460efbbd48b3262c 1b4d03a44282a91324f35b992fb1d73d851dbef0 thiagoluzin <thiagoluzin@gmail.com> 1789733571 -0300	commit: docs S10: revisao APROVADO COM RESSALVAS + sessao curta S10a
1b4d03a44282a91324f35b992fb1d73d851dbef0 461529b99c30599b4ec85d8b1d66b01ee6453fab thiagoluzin <thiagoluzin@gmail.com> 1789733769 -0300	commit: docs S11b: revisao APROVADO COM RESSALVAS + sessao curta S11ba
```
