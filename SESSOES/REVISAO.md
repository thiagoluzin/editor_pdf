# Checklist de revisão (engenheiro)

Aplicado a cada sessão antes de liberar a próxima. Revisão é de **código e risco**, não de estilo.

## 1. Escopo

- [ ] Fez **só** o que a sessão pedia? (procurar por arquivos mexidos fora do escopo)
- [ ] Não refatorou módulos de outras sessões?
- [ ] Não alterou teste/golden para passar?
- [ ] Nenhuma "melhoria" não pedida?

## 2. Arquitetura

- [ ] Respeitou a divisão: PDFium não salva, PdfPig não escreve, qpdf não edita conteúdo?
- [ ] Nenhum reescrita completa de PDF no caminho de edição? (procurar "SaveAs", "rewrite")
- [ ] Serviço novo atrás de interface? Sem dependência nativa vazando para a UI?
- [ ] Nada de lógica de negócio em code-behind?
- [ ] Operações longas com async + CancellationToken, sem travar UI?

## 3. PDF — sinais de cagada clássica

- [ ] Preserva `SourceStreamId` / `ResourceName` / `OperatorRange`?
- [ ] Trata `Identity-H`, CMap custom, WinAnsi? Não assume encoding?
- [ ] Trata rotação de página e `UserUnit`?
- [ ] Trata texto em modo invisível (Tr 3) e modo clipping (Tr 7)?
- [ ] Não assume que 1 `Tj` = 1 palavra?
- [ ] PDF com senha / PDF/A / assinado: avisa em vez de quebrar?

## 4. Dependências e licença

- [ ] Registrado em `DEPENDENCIAS.md`?
- [ ] Versão fixada?
- [ ] Nenhuma AGPL no núcleo? Nenhuma chamada de rede?

## 5. Build e testes

- [ ] `dotnet build` sem warnings novos?
- [ ] Critérios de "pronto" da sessão realmente executados?
- [ ] Testes que deveriam existir existem?
- [ ] `git status` limpo e commit com padrão `SXX: ...`?

## 6. Riscos a nomear em voz alta

- [ ] Acoplamento novo e perigoso?
- [ ] Dívida técnica assumida está escrita em `PENDENCIAS.md`?
- [ ] A sessão deixou o sistema em estado utilizável (não pela metade que não compila)?

## Veredito

`APROVADO` · `APROVADO COM RESSALVAS (lista)` · `REFAZER (motivo)` · `BLOQUEADO (redesenhar)`

Só avance para a próxima sessão com `APROVADO` ou `APROVADO COM RESSALVAS`.
