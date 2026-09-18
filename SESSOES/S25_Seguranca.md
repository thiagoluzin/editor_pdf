# S25 — Segurança: senha, permissões e assinatura

**Fase 7 · Tamanho: P · Depende de: S12 · Risco: médio (ético/jurídico)**

## Objetivo

Proteger e desproteger PDFs **quando o usuário tem a senha**, e tratar assinatura
digital com honestidade.

## Tarefas

1. Abrir PDF com senha: pedir senha, erro claro se errada, sem travar.
2. Adicionar senha (abertura) e senha de permissão, com seleção de permissões
   (imprimir, copiar, editar, preencher formulário).
3. Remover senha **apenas** quando o usuário a forneceu.
4. Assinatura digital:
   - detectar `/Sig` e mostrar faixa "DOCUMENTO ASSINADO DIGITALMENTE";
   - antes de qualquer edição, avisar que **a assinatura será invalidada** e pedir
     confirmação;
   - **nunca** tentar preservar ou falsificar assinatura após alteração de conteúdo.
5. Nenhuma dessas operações pode contornar proteção sem senha. Se o arquivo estiver
   protegido e não houver senha: erro claro. **Sem "burlar" proteção alheia.**
6. Registrar no log apenas o fato (nunca a senha).

## Definição de pronto

- [ ] PDF com senha abre com a senha correta e falha com mensagem clara na errada
- [ ] Adicionar senha: PDF não abre sem ela em outro leitor
- [ ] Remover senha: funciona e o arquivo passa a abrir livre
- [ ] PDF assinado: aviso antes de editar, e o aviso aparece **antes** de salvar
- [ ] Nenhuma senha escrita em log (verificar o arquivo de log)

## Não fazer

- Nenhuma funcionalidade de quebra/remoção de senha sem conhecê-la.
- Nenhuma falsificação de assinatura.
- Nenhuma chamada de rede (ex.: validação de certificado online) sem consentimento.

## Commit

`git commit -m "S25: senha, permissões e tratamento de assinatura"`
