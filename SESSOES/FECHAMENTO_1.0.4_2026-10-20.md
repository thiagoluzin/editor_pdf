# Fechamento da entrega 1.0.4 — 2026-10-20

## Estado

Validação em andamento. Este registro não substitui a aprovação pendente do
Windows limpo nem declara concluídos os fluxos manuais.

O usuário autorizou terminar a 1.0.4 antes das melhorias de sessão, desfazer e
recuperação, e autorizou criar uma VM neste computador para o ensaio.

## Base preservada

- Branch: `codex/entrega-1.0.4-e-sessao`.
- Commit `9c2ebbd`: preserva as alterações previamente existentes e verificadas.
- Nenhum push executado.
- Pacote congelado:
  `artifacts/candidato-estavel-20261011/package/PDFStudioLocal-1.0.4-win-x64-final`.
- ZIP SHA-256:
  `1DABFA8A59B31CB3A3B67DE74690A2320E4153560EFC6EDA818FA60CB82BF7C0`.
- Fontes exatos: `artifacts/fechamento-1.0.4-20261020/sources-1.0.4-9c2ebbd.zip`.
  SHA-256: `B10F411CF744995823B32B60A0A79A5DE106D8BBD8A635E520F9BCE9F4D293D8`.

## Evidência concluída no host

- `verify.ps1`: build sem avisos/erros; 1490 testes unitários aprovados,
  seis ignorados por ausência de LibreOffice; 85 testes de aplicativo aprovados.
  Log: `artifacts/verificacao-2026-10-20.log`.
- LibreOffice 26.8.1 extraído como imagem administrativa em diretório isolado,
  sem instalação global. Integração direcionada: 15 aprovados, zero ignorados,
  zero falhas. Log e TRX:
  `artifacts/fechamento-1.0.4-20261020/libreoffice-tests.log` e
  `tests/libreoffice.trx` sob essa mesma pasta.
- Instalador gerado com Inno Setup 6.7.3 a partir do pacote congelado.
  Arquivo: `artifacts/fechamento-1.0.4-20261020/installer/PDFStudioLocal-Setup.exe`.
  SHA-256: `DBA35A700BDF83A98EC947C572AB6AD2690FFB9DC697C1F112C8E333C193349E`.
- Instalador anterior localizado:
  `PDFStudioLocal/artifacts/release-1.0.3/PDFStudioLocal-1.0.3-Setup.exe`;
  metadado ProductVersion confirma 1.0.3.

## Laboratório

Scripts reproduzíveis em `PDFStudioLocal/tools/vm`.
Dados descartáveis em `artifacts/fechamento-1.0.4-20261020`.

O host não tem hipervisor ativo. QEMU usa emulação TCG, disco qcow2 de capacidade
virtual de 64 GiB, sem placa de rede, sem pastas compartilhadas e sem discos
físicos expostos. O instalador do Windows só pode particionar esse arquivo.
A VM usa conta local exclusiva de laboratório; sua senha pública de teste
não é credencial do usuário.

Windows obtido no [Evaluation Center da Microsoft](https://www.microsoft.com/en-us/evalcenter/download-windows-11-enterprise).
ISO original preservada, SHA-256 calculado:
`67CEC5865EAA037A72DDC633A717A10A2BED50778862267223DDB9C60EF5DA68`.
Uma cópia usa a imagem EFI `efisys_noprompt.bin` da própria Microsoft para
dispensar a janela de cinco segundos para pressionar uma tecla.
Apenas essa imagem de boot foi trocada; o programa valida o conteúdo original
antes da troca. SHA-256 da cópia:
`07B76CAFE7AD00879A83BFEFB34F12CB72E0FEA29B2824B3A180F13764CCC07B`.

O roteiro preparado verifica token sem elevação, ausência de SDK e rede,
integridade de 489 arquivos instalados, atalhos, abertura do aplicativo,
desinstalação, preservação de PDF criado pelo usuário, atualização da 1.0.3
e retorno à 1.0.3. Resultados serão enviados por porta serial virtual para
`guest-serial.log`; a execução preparada ainda não equivale a aprovação.

A primeira tentativa com TCG de múltiplas threads travou antes do instalador
(CPU parou de avançar, console e QMP sem resposta). O processo exclusivo da VM
foi encerrado e o laboratório reiniciado com TCG de uma thread, dois CPUs
virtuais e 4 GiB de RAM.

## Ainda pendente

- Concluir instalação do Windows e executar o roteiro dentro da VM.
- Ensaios visuais: senha de PDF protegido, busca durante indexação, mover página,
  trocar/fechar documento durante atividade.
- Consolidar hashes, registros e procedimento de retorno.
- Só depois avançar para sessão, desfazer contínuo e recuperação de trabalho.

No ensaio visual preliminar no host, a automação perdeu o foco de uma janela
modal de senha WPF. Isso não foi classificado como defeito do produto nem como
teste aprovado.
