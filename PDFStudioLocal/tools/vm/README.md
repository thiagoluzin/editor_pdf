# Laboratório Windows offline

Ferramentas de desenvolvimento; não entram no aplicativo distribuído.
O laboratório usa somente um disco qcow2 próprio, duas mídias somente de leitura,
uma porta serial de saída e QMP limitado a `127.0.0.1:44441`. Não tem placa de
rede ou compartilhamento de diretórios com o host.

## Preparação

1. Obter Windows Enterprise Evaluation no Evaluation Center da Microsoft.
2. Extrair a distribuição oficial de QEMU para Windows em `<lab>/tools/qemu`.
3. Disponibilizar pycdlib 1.14.0 no Python usado para preparar as mídias.
4. Gerar a mídia com `prepare-lab.py --package <pacote> --installer <setup>
   --previous-installer <setup-anterior> --corpus <corpus> --output <lab>/seed.iso`.
5. Opcionalmente usar `prepare-boot.py <iso-original> <iso-noprompt>` para copiar
   a ISO e trocar sua imagem EFI pela variante sem prompt, fornecida na própria
   ISO. O original não é modificado.
6. Executar `start-lab.ps1 -LabDirectory <lab>`. Para iniciar uma VM existente,
   acrescentar `-Resume`. O script recusa sobrescrever disco/firmware existentes.

Os nomes de entrada usados pelo script de partida estão explícitos no próprio
script. O laboratório de 2026-10-20 possui versões anteriores das mídias para
rastrear os ajustes; `seed-v4.iso` é a revisão usada no segundo ensaio TCG.

**Não conectar `Autounattend.xml` a computadores físicos.** O roteiro de instalação
particiona o disco zero do convidado. Somente o script de partida, que conecta
um arquivo qcow2 isolado, deve consumir essa mídia.

## Verificação

O primeiro login copia `guest-qa.ps1` para `C:\PDFStudioLab` e o agenda com token
sem elevação. O script registra ambiente, ausência de SDK/rede, instalação,
integridade, atalhos, abertura, desinstalação, preservação de documentos,
atualização e retorno ao instalador anterior quando fornecido.

Saídas no convidado: `C:\PDFStudioLab\results.jsonl`, `qa.log`, logs do Inno.
O mesmo resultado JSON é transmitido para `<lab>/guest-serial.log`.
Somente `AUTOMATED-QA-PASSED` confirma a conclusão do roteiro; a existência da
VM, da mídia ou dos scripts não confirma aprovação.

`qmp.py query-status` inspeciona o estado do emulador. `qmp.py query-blockstats`
fornece estatísticas dos discos. `qmp.py system_powerdown` pede desligamento
normal do convidado. Não encerrar à força durante instalação ou gravação.

Os fluxos visuais do produto são verificados separadamente, com cópias do corpus.
A conta e senha do XML são exclusivas da VM descartável e não devem ser usadas
em nenhum sistema com dados reais. O Windows de avaliação e os binários das
ferramentas não devem ser incluídos no pacote de distribuição do PDF Studio.
